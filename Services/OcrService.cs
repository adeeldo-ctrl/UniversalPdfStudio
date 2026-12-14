using System.IO;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using SkiaSharp;
using UglyToad.PdfPig;

namespace UniversalPdfStudio.Services;

public sealed record OcrWordReview(int WordIndex, string Text, double Confidence);

public sealed record OcrProgressUpdate(
    int CurrentPageNumber,
    int TotalDocumentPages,
    int CompletedScannedPages,
    int TotalScannedPages,
    int RecognizedWords,
    string Stage);

public static class OcrService
{
    public static IReadOnlyList<string> GetAvailableLanguages() =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    public static Task<IReadOnlyList<int>> DetectScannedPagesAsync(
        byte[] pdfBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        return Task.Run<IReadOnlyList<int>>(async () =>
        {
            using var document = PdfDocument.Open(pdfBytes);
            var scannedPages = new List<int>();
            for (int index = 0; index < document.NumberOfPages; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(index + 1);
                string text = page.Text?.Trim() ?? string.Empty;
                double pageArea = Math.Max(1, page.Width * page.Height);
                double textDensity = text.Length / pageArea;

                // A page with a substantial selectable text layer is not a scan,
                // even when its text is sparse on a large page. Without this guard,
                // the rendered native glyphs themselves look like image ink and cause
                // a false-positive OCR prompt. Sparse/short text pages still get the
                // visual check so image-only scans and mixed pages are detected.
                int nativeWordCount = page.GetWords().Count();
                bool hasSubstantialNativeText = text.Length >= 80 && nativeWordCount >= 8;
                if (!hasSubstantialNativeText && (text.Length < 80 || textDensity < 0.00025))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await HasVisiblePageContentAsync(pdfBytes, index, cancellationToken))
                        scannedPages.Add(index);
                }
            }

            return scannedPages;
        }, cancellationToken);
    }

    private static async Task<bool> HasVisiblePageContentAsync(
        byte[] pdfBytes,
        int pageIndex,
        CancellationToken cancellationToken)
    {
        byte[] preview = await Task.Run(
            () => PdfRenderService.RenderPagePngBytes(pdfBytes, pageIndex, 36),
            cancellationToken);
        using var bitmap = SKBitmap.Decode(preview)
            ?? throw new InvalidDataException($"Could not inspect PDF page {pageIndex + 1} for OCR detection.");

        long inkPixels = 0;
        long coloredPixels = 0;
        int stride = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 300);
        for (int y = 0; y < bitmap.Height; y += stride)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < bitmap.Width; x += stride)
            {
                SKColor pixel = bitmap.GetPixel(x, y);
                int luminance = (int)Math.Round(
                    0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue);
                if (luminance < 238) inkPixels++;
                if (Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue)) -
                    Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) > 18)
                    coloredPixels++;
            }
        }

        long sampledPixels = Math.Max(1, (long)Math.Ceiling(bitmap.Width / (double)stride) *
                                         (long)Math.Ceiling(bitmap.Height / (double)stride));
        double inkRatio = inkPixels / (double)sampledPixels;
        double colorRatio = coloredPixels / (double)sampledPixels;

        // Tiny scanner dust and isolated specks should not trigger OCR, while faint
        // scans and colored documents still pass the conservative content threshold.
        return inkRatio >= 0.0002 || colorRatio >= 0.0005;
    }

    public static async Task<(byte[] SearchablePdfBytes, string ExtractedText, int RecognizedWordCount, bool UsedFallbackFont, double AverageConfidence, int LowConfidenceWordCount, string LowConfidenceReview)> RunOcrAsync(
        byte[] pdfBytes,
        IReadOnlyList<int> pageIndices,
        string? languageTag = null,
        int renderDpi = 300,
        string? fontFamily = null,
        bool visibleEditableText = false,
        IProgress<OcrProgressUpdate>? progress = null,
        int totalDocumentPages = 0,
        CancellationToken cancellationToken = default,
        Func<int, IReadOnlyList<OcrWordReview>, IReadOnlyDictionary<int, string>?>? reviewLowConfidenceWords = null)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (renderDpi is < 72 or > 450)
            throw new ArgumentOutOfRangeException(nameof(renderDpi), "OCR resolution must be between 72 and 450 DPI.");
        if (pageIndices.Count == 0)
            throw new ArgumentException("Select at least one page to recognize.", nameof(pageIndices));

        cancellationToken.ThrowIfCancellationRequested();
        PdfFontHelper.EnsureInitialized();

        OcrEngine? engine = !string.IsNullOrWhiteSpace(languageTag)
            ? OcrEngine.TryCreateFromLanguage(new Language(languageTag))
            : OcrEngine.TryCreateFromUserProfileLanguages();

        engine ??= OcrEngine.AvailableRecognizerLanguages.Count > 0
            ? OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0])
            : null;

        if (engine is null)
            throw new InvalidOperationException("No Windows OCR language pack is available on this system.");

        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);

        var sb = new StringBuilder();
        int totalWords = 0;
        double confidenceTotal = 0;
        int confidenceWordCount = 0;
        int lowConfidenceWordCount = 0;
        var lowConfidenceReviewSamples = new List<string>();
        double ptPerPixel = 72.0 / renderDpi;

        var orderedPages = pageIndices.Distinct().OrderBy(x => x).ToList();
        if (orderedPages.Any(pageIndex => pageIndex < 0 || pageIndex >= doc.PageCount))
            throw new ArgumentOutOfRangeException(
                nameof(pageIndices),
                $"Every OCR page index must be between 0 and {doc.PageCount - 1}.");

        int completedScannedPages = 0;
        bool documentUsedFallbackFont = false;
        foreach (int pageIdx in orderedPages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new OcrProgressUpdate(
                pageIdx + 1,
                totalDocumentPages > 0 ? totalDocumentPages : doc.PageCount,
                completedScannedPages,
                orderedPages.Count,
                totalWords,
                "Scanning page image and preparing text recognition"));

            byte[] pngBytes = await Task.Run(
                () => PdfRenderService.RenderPagePngBytes(pdfBytes, pageIdx, renderDpi),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            byte[] enhancedPng = EnhanceForOcr(pngBytes);
            cancellationToken.ThrowIfCancellationRequested();
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(enhancedPng.AsBufferFromBytes());
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            cancellationToken.ThrowIfCancellationRequested();
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            cancellationToken.ThrowIfCancellationRequested();
            var ocrResult = await engine.RecognizeAsync(softwareBitmap);
            cancellationToken.ThrowIfCancellationRequested();
            int firstPassWords = ocrResult.Lines.Sum(line => line.Words.Count(word => !string.IsNullOrWhiteSpace(word.Text)));

            // Low-quality scans can respond differently to contrast stretching,
            // global thresholding, and inverted thresholding (for light text on dark paper).
            // Retry sparse results and retain the pass that recognizes the most words.
            if (firstPassWords < 12 || ocrResult.Text.Trim().Length < 80)
            {
                progress?.Report(new OcrProgressUpdate(
                    pageIdx + 1,
                    totalDocumentPages > 0 ? totalDocumentPages : doc.PageCount,
                    completedScannedPages,
                    orderedPages.Count,
                    totalWords,
                    "Low-confidence scan — comparing enhanced and thresholded OCR passes"));

                // Word count alone can prefer a noisy thresholded pass. Rank each OCR
                // candidate by both recognized word volume and the recognizer's confidence.
                double bestRecognitionScore = ScoreRecognition(ocrResult);
                byte[] binaryPng = CreateBinaryOcrImage(enhancedPng);
                foreach (byte[] candidatePng in new[] { binaryPng, InvertOcrImage(binaryPng) })
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var retryStream = new InMemoryRandomAccessStream();
                    await retryStream.WriteAsync(candidatePng.AsBufferFromBytes());
                    retryStream.Seek(0);
                    var retryDecoder = await BitmapDecoder.CreateAsync(retryStream);
                    cancellationToken.ThrowIfCancellationRequested();
                    using var retryBitmap = await retryDecoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                    cancellationToken.ThrowIfCancellationRequested();
                    var retryResult = await engine.RecognizeAsync(retryBitmap);
                    cancellationToken.ThrowIfCancellationRequested();
                    double retryScore = ScoreRecognition(retryResult);
                    if (retryScore > bestRecognitionScore)
                    {
                        bestRecognitionScore = retryScore;
                        ocrResult = retryResult;
                    }
                }
            }

            // Offer low-confidence words for correction before any OCR text is
            // reconstructed into the PDF. WordIndex is stable within this page.
            var reviewItems = new List<OcrWordReview>();
            int reviewWordIndex = 0;
            foreach (var line in ocrResult.Lines)
            {
                foreach (var word in line.Words)
                {
                    if (!string.IsNullOrWhiteSpace(word.Text))
                    {
                        double estimatedConfidence = EstimateWordConfidence(word);
                        if (estimatedConfidence < 0.50)
                            reviewItems.Add(new OcrWordReview(reviewWordIndex, word.Text, estimatedConfidence));
                    }
                    if (!string.IsNullOrWhiteSpace(word.Text))
                        reviewWordIndex++;
                }
            }

            IReadOnlyDictionary<int, string> pageCorrections =
                reviewItems.Count > 0 && reviewLowConfidenceWords is not null
                    ? reviewLowConfidenceWords(pageIdx + 1, reviewItems) ?? new Dictionary<int, string>()
                    : new Dictionary<int, string>();

            sb.AppendLine($"--- Page {pageIdx + 1} ---");
            int extractionWordIndex = 0;
            foreach (var line in ocrResult.Lines)
            {
                var correctedLine = new List<string>();
                foreach (var word in line.Words)
                {
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;
                    correctedLine.Add(pageCorrections.TryGetValue(extractionWordIndex, out string? replacement)
                        ? replacement : word.Text);
                    extractionWordIndex++;
                }
                sb.AppendLine(string.Join(" ", correctedLine));
            }
            sb.AppendLine();

            var page = doc.Pages[pageIdx];
            // PDFsharp does not provide the shaping/bidi layout required for reliable
            // visible Urdu/Arabic/Hebrew reconstruction. Keep those pages visually intact
            // and add only the searchable text layer until a shaping engine is integrated.
            string recognizedPageText = string.Join(" ", ocrResult.Lines.SelectMany(line => line.Words).Select(word => word.Text));
            bool reconstructVisiblePage = visibleEditableText && !ContainsRightToLeftScript(recognizedPageText);
            if (visibleEditableText && !reconstructVisiblePage)
            {
                progress?.Report(new OcrProgressUpdate(
                    pageIdx + 1,
                    totalDocumentPages > 0 ? totalDocumentPages : doc.PageCount,
                    completedScannedPages,
                    orderedPages.Count,
                    totalWords,
                    "Right-to-left script detected — preserving the original scan and adding searchable text only; visible text reconstruction is not yet supported for this script."));
            }

            // Editable reconstruction masks recognized word areas and places visible PDF text
            // above it. Searchable-only mode retains the original scan untouched.
            using var sourceBitmap = reconstructVisiblePage ? SKBitmap.Decode(pngBytes) : null;
            using var gfx = XGraphics.FromPdfPage(
                page,
                reconstructVisiblePage ? XGraphicsPdfPageOptions.Append : XGraphicsPdfPageOptions.Prepend);
            PdfEditorService.ApplyVisualTransform(gfx, page);
            var invisibleBrush = new XSolidBrush(XColor.FromArgb(1, 0, 0, 0));
            string selectedFontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily.Trim();
            // Match fonts per visual line/size band instead of forcing one family on the
            // entire document. This helps keep headings, captions, and body text distinct.
            var matchedFamiliesByStyle = new Dictionary<(int HeightBand, bool Bold, bool Italic), string>();
            bool usedFontFallback = false;

            int reconstructionWordIndex = 0;
            foreach (var line in ocrResult.Lines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lineWords = line.Words
                    .Where(word => !string.IsNullOrWhiteSpace(word.Text))
                    .ToList();
                if (lineWords.Count == 0) continue;

                double lineHeightPt = lineWords.Average(word => Math.Max(6, word.BoundingRect.Height * ptPerPixel));
                int heightBand = (int)Math.Round(lineHeightPt / 2.0);
                bool lineBold = reconstructVisiblePage && sourceBitmap is not null &&
                    lineWords.Take(4).Count(word => EstimateBold(
                        sourceBitmap,
                        (int)Math.Floor(word.BoundingRect.X),
                        (int)Math.Floor(word.BoundingRect.Y),
                        Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Width)),
                        Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Height)),
                        SampleBorderColor(sourceBitmap,
                            (int)Math.Floor(word.BoundingRect.X),
                            (int)Math.Floor(word.BoundingRect.Y),
                            Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Width)),
                            Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Height))))) > lineWords.Take(4).Count() / 2;

                bool lineItalic = reconstructVisiblePage && sourceBitmap is not null &&
                    lineWords.Take(4).Count(word => EstimateItalic(
                        sourceBitmap,
                        (int)Math.Floor(word.BoundingRect.X),
                        (int)Math.Floor(word.BoundingRect.Y),
                        Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Width)),
                        Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Height)))) > lineWords.Take(4).Count() / 2;

                var styleKey = (heightBand, lineBold, lineItalic);
                if (!matchedFamiliesByStyle.TryGetValue(styleKey, out string? matchedFontFamily))
                {
                    var fontSamples = lineWords.Take(8)
                        .Select(word => (
                            word.Text,
                            Math.Max(2, word.BoundingRect.Width * ptPerPixel),
                            Math.Max(6, word.BoundingRect.Height * ptPerPixel)))
                        .ToList();
                    if (reconstructVisiblePage)
                    {
                        matchedFontFamily = PdfFontHelper.FindClosestInstalledFamily(
                            gfx, fontSamples, selectedFontFamily, lineBold, lineItalic, out bool usedFallback);
                        usedFontFallback |= usedFallback;
                    }
                    else
                    {
                        matchedFontFamily = selectedFontFamily;
                    }
                    matchedFamiliesByStyle[styleKey] = matchedFontFamily;
                }

                foreach (var word in lineWords)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;
                    string recognizedText = pageCorrections.TryGetValue(reconstructionWordIndex, out string? correctedText)
                        ? correctedText : word.Text;
                    reconstructionWordIndex++;
                    if (string.IsNullOrWhiteSpace(recognizedText)) recognizedText = word.Text;
                    totalWords++;
                    double confidence = EstimateWordConfidence(word);
                    confidenceTotal += confidence;
                    confidenceWordCount++;
                    if (confidence < 0.50)
                    {
                        lowConfidenceWordCount++;
                        if (lowConfidenceReviewSamples.Count < 50)
                            lowConfidenceReviewSamples.Add($"Page {pageIdx + 1}: {recognizedText} ({confidence:P0})");
                    }
                    double x = word.BoundingRect.X * ptPerPixel;
                    double y = word.BoundingRect.Y * ptPerPixel;
                    double width = Math.Max(2, word.BoundingRect.Width * ptPerPixel);
                    double height = Math.Max(6, word.BoundingRect.Height * ptPerPixel);

                    if (reconstructVisiblePage && sourceBitmap is not null)
                    {
                        int pixelX = (int)Math.Floor(word.BoundingRect.X);
                        int pixelY = (int)Math.Floor(word.BoundingRect.Y);
                        int pixelWidth = Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Width));
                        int pixelHeight = Math.Max(1, (int)Math.Ceiling(word.BoundingRect.Height));
                        SKColor background = SampleBorderColor(sourceBitmap, pixelX, pixelY, pixelWidth, pixelHeight);
                        if (!IsBackgroundMaskSafe(sourceBitmap, pixelX, pixelY, pixelWidth, pixelHeight, background))
                        {
                            // Do not paint over table rules, nearby graphics, or uneven
                            // backgrounds. Keep the original scan intact and add searchable
                            // invisible text for this word instead.
                            double fallbackSize = Math.Clamp(height * 0.85, 6, 72);
                            var fallbackFont = PdfFontHelper.CreateXFont(matchedFontFamily, fallbackSize, false, false);
                            gfx.DrawString(recognizedText, fallbackFont, invisibleBrush, new XPoint(x, y + fallbackSize));
                            continue;
                        }

                        SKColor foreground = SampleTextColor(sourceBitmap, pixelX, pixelY, pixelWidth, pixelHeight, background);
                        double padding = 0.35;
                        gfx.DrawRectangle(
                            new XSolidBrush(XColor.FromArgb(255, background.Red, background.Green, background.Blue)),
                            new XRect(x - padding, y - padding, width + padding * 2, height + padding * 2));

                        double fontSize = Math.Clamp(height * 0.82, 6, 72);
                        bool bold = EstimateBold(sourceBitmap, pixelX, pixelY, pixelWidth, pixelHeight, background);
                        bool italic = EstimateItalic(sourceBitmap, pixelX, pixelY, pixelWidth, pixelHeight);
                        var font = PdfFontHelper.CreateXFont(matchedFontFamily, fontSize, bold, italic);
                        XSize measured = gfx.MeasureString(recognizedText, font);
                        if (measured.Width > width && measured.Width > 0)
                        {
                            fontSize = Math.Max(5, fontSize * width / measured.Width * 0.96);
                            font = PdfFontHelper.CreateXFont(matchedFontFamily, fontSize, bold, italic);
                        }

                        gfx.DrawString(
                            recognizedText,
                            font,
                            new XSolidBrush(XColor.FromArgb(255, foreground.Red, foreground.Green, foreground.Blue)),
                            new XRect(x, y, width, height),
                            XStringFormats.Center);
                    }
                    else
                    {
                        double fontSize = Math.Clamp(height * 0.85, 6, 72);
                        var font = PdfFontHelper.CreateXFont(matchedFontFamily, fontSize, false, false);
                        gfx.DrawString(recognizedText, font, invisibleBrush, new XPoint(x, y + fontSize));
                    }
                }
            }

            documentUsedFallbackFont |= usedFontFallback;
            completedScannedPages++;
            progress?.Report(new OcrProgressUpdate(
                pageIdx + 1,
                totalDocumentPages > 0 ? totalDocumentPages : doc.PageCount,
                completedScannedPages,
                orderedPages.Count,
                totalWords,
                usedFontFallback
                    ? "No close installed font match was found for one or more styles; the selected fallback font was used."
                    : "Recognizing text and rebuilding editable page content"));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return (outMs.ToArray(), sb.ToString().Trim(), totalWords, documentUsedFallbackFont, confidenceWordCount == 0 ? 0 : confidenceTotal / confidenceWordCount, lowConfidenceWordCount, string.Join(Environment.NewLine, lowConfidenceReviewSamples));
    }

    /// <summary>
    /// Detects scripts that require right-to-left bidirectional layout or contextual
    /// glyph shaping before visible text can safely replace scan pixels.
    /// </summary>
    public static bool ContainsRightToLeftScript(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var rune in text.EnumerateRunes())
        {
            int value = rune.Value;
            if ((value >= 0x0590 && value <= 0x08FF) ||
                (value >= 0xFB1D && value <= 0xFDFF) ||
                (value >= 0xFE70 && value <= 0xFEFF) ||
                (value >= 0x1EE00 && value <= 0x1EEFF))
                return true;
        }
        return false;
    }

    private static double EstimateWordConfidence(OcrWord word)
    {
        string text = word.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (text.Contains('\uFFFD')) return 0.15;

        int meaningful = text.Count(char.IsLetterOrDigit);
        double ratio = meaningful / (double)Math.Max(1, text.Length);
        double score = 0.55 + (ratio * 0.35);
        if (text.Length == 1 && !char.IsLetterOrDigit(text[0])) score -= 0.20;
        if (text.Any(char.IsControl)) score -= 0.25;
        return Math.Clamp(score, 0.10, 0.90);
    }

    private static double ScoreRecognition(OcrResult result)
    {
        var words = result.Lines
            .SelectMany(line => line.Words)
            .Where(word => !string.IsNullOrWhiteSpace(word.Text))
            .ToList();
        if (words.Count == 0) return 0;

        // Windows.Media.Ocr.OcrWord exposes text and bounds, but no confidence score.
        // Use a conservative text-quality estimate rather than calling a nonexistent API.
        double averageConfidence = words.Average(EstimateWordConfidence);
        return words.Count * (0.75 + averageConfidence * 0.25);
    }

    private static byte[] EnhanceForOcr(byte[] sourcePng)
    {
        using var source = SKBitmap.Decode(sourcePng)
            ?? throw new InvalidDataException("Could not decode a rendered PDF page for OCR.");

        var histogram = new int[256];
        int pixelCount = checked(source.Width * source.Height);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                int gray = (int)Math.Clamp(
                    0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue,
                    0, 255);
                histogram[gray]++;
            }
        }

        int low = FindPercentile(histogram, pixelCount, 0.02);
        int high = FindPercentile(histogram, pixelCount, 0.98);
        if (high <= low + 8)
        {
            low = 0;
            high = 255;
        }

        using var enhanced = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        double scale = 255d / Math.Max(1, high - low);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                double gray = 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
                byte value = (byte)Math.Clamp(Math.Round((gray - low) * scale), 0, 255);
                enhanced.SetPixel(x, y, new SKColor(value, value, value, 255));
            }
        }

        using var encoded = enhanced.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static byte[] CreateBinaryOcrImage(byte[] sourcePng)
    {
        using var source = SKBitmap.Decode(sourcePng)
            ?? throw new InvalidDataException("Could not decode the enhanced OCR image.");

        var histogram = new int[256];
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                int gray = (int)Math.Clamp(
                    0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue,
                    0, 255);
                histogram[gray]++;
            }
        }

        int total = checked(source.Width * source.Height);
        double sum = 0;
        for (int i = 0; i < histogram.Length; i++)
            sum += i * histogram[i];

        double sumBackground = 0;
        int weightBackground = 0;
        double bestVariance = -1;
        int threshold = 180;
        for (int value = 0; value < 256; value++)
        {
            weightBackground += histogram[value];
            if (weightBackground == 0) continue;
            int weightForeground = total - weightBackground;
            if (weightForeground == 0) break;

            sumBackground += value * histogram[value];
            double meanBackground = sumBackground / weightBackground;
            double meanForeground = (sum - sumBackground) / weightForeground;
            double variance = (double)weightBackground * weightForeground *
                              Math.Pow(meanBackground - meanForeground, 2);
            if (variance > bestVariance)
            {
                bestVariance = variance;
                threshold = value;
            }
        }

        using var binary = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                double gray = 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
                byte value = gray <= threshold ? (byte)0 : (byte)255;
                binary.SetPixel(x, y, new SKColor(value, value, value, 255));
            }
        }

        using var encoded = binary.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static byte[] InvertOcrImage(byte[] sourcePng)
    {
        using var source = SKBitmap.Decode(sourcePng)
            ?? throw new InvalidDataException("Could not decode the thresholded OCR image.");
        using var inverted = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                inverted.SetPixel(x, y, new SKColor(
                    (byte)(255 - pixel.Red),
                    (byte)(255 - pixel.Green),
                    (byte)(255 - pixel.Blue),
                    255));
            }
        }

        using var encoded = inverted.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static SKColor SampleBorderColor(SKBitmap bitmap, int x, int y, int width, int height)
    {
        var samples = new List<SKColor>();
        int left = Math.Max(0, x - 3);
        int top = Math.Max(0, y - 3);
        int right = Math.Min(bitmap.Width - 1, x + width + 2);
        int bottom = Math.Min(bitmap.Height - 1, y + height + 2);

        for (int px = left; px <= right; px++)
        {
            for (int py = top; py <= Math.Min(bitmap.Height - 1, y - 1); py++)
                samples.Add(bitmap.GetPixel(px, py));
            for (int py = Math.Max(0, y + height); py <= bottom; py++)
                samples.Add(bitmap.GetPixel(px, py));
        }

        for (int py = Math.Max(0, y); py < Math.Min(bitmap.Height, y + height); py++)
        {
            for (int px = left; px < Math.Min(bitmap.Width, x); px++)
                samples.Add(bitmap.GetPixel(px, py));
            for (int px = Math.Max(0, x + width); px <= right; px++)
                samples.Add(bitmap.GetPixel(px, py));
        }

        if (samples.Count == 0) return SKColors.White;
        byte red = Median(samples.Select(color => color.Red));
        byte green = Median(samples.Select(color => color.Green));
        byte blue = Median(samples.Select(color => color.Blue));
        return new SKColor(red, green, blue, 255);
    }

    private static bool IsBackgroundMaskSafe(
        SKBitmap bitmap, int x, int y, int width, int height, SKColor background)
    {
        int left = Math.Max(0, x - 3);
        int top = Math.Max(0, y - 3);
        int right = Math.Min(bitmap.Width - 1, x + width + 2);
        int bottom = Math.Min(bitmap.Height - 1, y + height + 2);
        int samples = 0;
        int consistent = 0;

        void Check(SKColor pixel)
        {
            samples++;
            int difference = Math.Abs(pixel.Red - background.Red) +
                             Math.Abs(pixel.Green - background.Green) +
                             Math.Abs(pixel.Blue - background.Blue);
            if (difference <= 42) consistent++;
        }

        for (int px = left; px <= right; px += 2)
        {
            if (y - 2 >= 0) Check(bitmap.GetPixel(px, y - 2));
            if (y + height + 1 < bitmap.Height) Check(bitmap.GetPixel(px, y + height + 1));
        }
        for (int py = top; py <= bottom; py += 2)
        {
            if (x - 2 >= 0) Check(bitmap.GetPixel(x - 2, py));
            if (x + width + 1 < bitmap.Width) Check(bitmap.GetPixel(x + width + 1, py));
        }

        return samples >= 4 && consistent / (double)samples >= 0.90;
    }

    private static SKColor SampleTextColor(SKBitmap bitmap, int x, int y, int width, int height, SKColor background)
    {
        int left = Math.Clamp(x, 0, bitmap.Width - 1);
        int top = Math.Clamp(y, 0, bitmap.Height - 1);
        int right = Math.Clamp(x + width, left + 1, bitmap.Width);
        int bottom = Math.Clamp(y + height, top + 1, bitmap.Height);
        double backgroundLuma = 0.2126 * background.Red + 0.7152 * background.Green + 0.0722 * background.Blue;
        var ink = new List<SKColor>();

        for (int py = top; py < bottom; py++)
        {
            for (int px = left; px < right; px++)
            {
                var color = bitmap.GetPixel(px, py);
                double luma = 0.2126 * color.Red + 0.7152 * color.Green + 0.0722 * color.Blue;
                if (Math.Abs(luma - backgroundLuma) > 24)
                    ink.Add(color);
            }
        }

        if (ink.Count == 0) return new SKColor(20, 20, 20, 255);
        return new SKColor(
            (byte)ink.Average(color => color.Red),
            (byte)ink.Average(color => color.Green),
            (byte)ink.Average(color => color.Blue),
            255);
    }

    private static bool EstimateBold(SKBitmap bitmap, int x, int y, int width, int height, SKColor background)
    {
        int left = Math.Clamp(x, 0, bitmap.Width - 1);
        int top = Math.Clamp(y, 0, bitmap.Height - 1);
        int right = Math.Clamp(x + width, left + 1, bitmap.Width);
        int bottom = Math.Clamp(y + height, top + 1, bitmap.Height);
        double backgroundLuma = 0.2126 * background.Red + 0.7152 * background.Green + 0.0722 * background.Blue;
        int inkPixels = 0;
        int totalPixels = Math.Max(1, (right - left) * (bottom - top));

        for (int py = top; py < bottom; py++)
        {
            for (int px = left; px < right; px++)
            {
                var color = bitmap.GetPixel(px, py);
                double luma = 0.2126 * color.Red + 0.7152 * color.Green + 0.0722 * color.Blue;
                if (Math.Abs(luma - backgroundLuma) > 24) inkPixels++;
            }
        }

        return inkPixels / (double)totalPixels > 0.22;
    }

    private static bool EstimateItalic(SKBitmap bitmap, int x, int y, int width, int height)
    {
        int left = Math.Clamp(x, 0, bitmap.Width - 1);
        int top = Math.Clamp(y, 0, bitmap.Height - 1);
        int right = Math.Clamp(x + width, left + 1, bitmap.Width);
        int bottom = Math.Clamp(y + height, top + 1, bitmap.Height);
        var rowCenters = new List<(double Y, double X)>();

        for (int py = top; py < bottom; py++)
        {
            int firstInk = -1;
            int lastInk = -1;
            for (int px = left; px < right; px++)
            {
                var color = bitmap.GetPixel(px, py);
                int luminance = (int)Math.Round(
                    0.2126 * color.Red + 0.7152 * color.Green + 0.0722 * color.Blue);
                if (luminance < 180)
                {
                    if (firstInk < 0) firstInk = px;
                    lastInk = px;
                }
            }

            if (firstInk >= 0 && lastInk >= firstInk)
                rowCenters.Add((py, (firstInk + lastInk) / 2d));
        }

        if (rowCenters.Count < Math.Max(3, height / 4)) return false;
        double meanY = rowCenters.Average(point => point.Y);
        double meanX = rowCenters.Average(point => point.X);
        double covariance = rowCenters.Sum(point => (point.Y - meanY) * (point.X - meanX));
        double varianceY = rowCenters.Sum(point => Math.Pow(point.Y - meanY, 2));
        if (varianceY <= 0) return false;

        // Italic glyphs generally shear their visual center horizontally as rows descend.
        double horizontalShearPerRow = covariance / varianceY;
        return Math.Abs(horizontalShearPerRow) >= 0.12;
    }

    private static byte Median(IEnumerable<byte> values)
    {
        byte[] sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static int FindPercentile(int[] histogram, int total, double percentile)
    {
        int target = (int)Math.Round(total * percentile);
        int cumulative = 0;
        for (int value = 0; value < histogram.Length; value++)
        {
            cumulative += histogram[value];
            if (cumulative >= target) return value;
        }

        return histogram.Length - 1;
    }

    private static IBuffer AsBufferFromBytes(this byte[] bytes) =>
        System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes);
}
