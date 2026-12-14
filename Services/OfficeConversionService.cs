using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UniversalPdfStudio.Models;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace UniversalPdfStudio.Services;

public static class OfficeConversionService
{
    private static void WriteOfficeOutputAtomically(string outputPath, Action<string> writeDocument)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Choose an output file path.", nameof(outputPath));

        string fullPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The output folder could not be determined.");
        Directory.CreateDirectory(directory);

        string extension = Path.GetExtension(fullPath);
        string temporaryPath = Path.Combine(directory,
            $".{Path.GetFileNameWithoutExtension(fullPath)}.{Guid.NewGuid():N}.tmp{extension}");

        try
        {
            writeDocument(temporaryPath);
            var info = new FileInfo(temporaryPath);
            if (!info.Exists || info.Length == 0)
                throw new IOException("The conversion did not produce a valid output file.");

            // Same-directory replacement keeps the final destination untouched until
            // the complete Office package has been written and closed successfully.
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Do not hide the original conversion/replacement exception.
            }
        }
    }

    public static void PdfToWord(
        byte[] pdfBytes,
        string outputDocxPath,
        IReadOnlyList<int>? pageIndices = null,
        IProgress<(int Current, int Total)>? progress = null)
        => WriteOfficeOutputAtomically(outputDocxPath,
            temporaryPath => PdfToWordCore(pdfBytes, temporaryPath, pageIndices, progress));

    private static void PdfToWordCore(
        byte[] pdfBytes,
        string outputDocxPath,
        IReadOnlyList<int>? pageIndices,
        IProgress<(int Current, int Total)>? progress)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pdf.NumberOfPages).Distinct()
            : Enumerable.Range(0, pdf.NumberOfPages)).ToList();
        if (targets.Count == 0) throw new InvalidOperationException("The selected page range contains no pages.");

        // Rebuild PDF text as native Word paragraphs and runs. Text remains editable.
        using var wordDoc = WordprocessingDocument.Create(outputDocxPath, WordprocessingDocumentType.Document);
        var mainPart = wordDoc.AddMainDocumentPart();
        mainPart.Document = new W.Document(new W.Body());
        var body = mainPart.Document.Body!;

        // ParagraphStyleId references are not enough in a newly-created DOCX:
        // define the styles explicitly so Word exposes real Title/Heading styles
        // (including the navigation outline) instead of silently treating them as
        // undefined style names.
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new W.Styles();

        var normalStyle = new W.Style
        {
            Type = W.StyleValues.Paragraph,
            StyleId = "Normal",
            Default = true
        };
        normalStyle.Append(new W.Name { Val = "Normal" });
        styles.Append(normalStyle);

        var titleStyle = new W.Style
        {
            Type = W.StyleValues.Paragraph,
            StyleId = "Title"
        };
        titleStyle.Append(new W.Name { Val = "Title" });
        titleStyle.Append(new W.BasedOn { Val = "Normal" });
        titleStyle.Append(new W.NextParagraphStyle { Val = "Normal" });
        titleStyle.Append(new W.StyleRunProperties(
            new W.RunFonts { Ascii = "Arial", HighAnsi = "Arial" },
            new W.FontSize { Val = "56" },
            new W.Bold()));
        styles.Append(titleStyle);

        var headingStyle = new W.Style
        {
            Type = W.StyleValues.Paragraph,
            StyleId = "Heading1"
        };
        headingStyle.Append(new W.Name { Val = "Heading 1" });
        headingStyle.Append(new W.BasedOn { Val = "Normal" });
        headingStyle.Append(new W.NextParagraphStyle { Val = "Normal" });
        headingStyle.Append(new W.StyleParagraphProperties(
            new W.OutlineLevel { Val = 0 },
            new W.KeepNext()));
        headingStyle.Append(new W.StyleRunProperties(
            new W.RunFonts { Ascii = "Arial", HighAnsi = "Arial" },
            new W.FontSize { Val = "28" },
            new W.Bold()));
        styles.Append(headingStyle);

        stylesPart.Styles = styles;
        stylesPart.Styles.Save();

        for (int pagePosition = 0; pagePosition < targets.Count; pagePosition++)
        {
            int pageIndex = targets[pagePosition];
            progress?.Report((pagePosition + 1, targets.Count));
            var page = pdf.GetPage(pageIndex + 1);
            var lines = GroupWordsIntoLines(page.GetWords().ToList());
            double typicalHeight = lines.Count == 0 ? 10 :
                lines.Select(line => line.Average(word => word.BoundingBox.Height))
                     .OrderBy(height => height).ElementAt(lines.Count / 2);
            var documentFontSizes = lines.SelectMany(line => line)
                .SelectMany(word => word.Letters)
                .Select(letter => letter.PointSize)
                .Where(size => size > 0)
                .OrderBy(size => size)
                .ToList();
            double typicalFontSize = documentFontSizes.Count == 0
                ? typicalHeight
                : documentFontSizes[documentFontSizes.Count / 2];
            double? previousLineTop = null;
            double previousLineHeight = 0;

            for (int lineIndex = 0; lineIndex < lines.Count;)
            {
                if (TryCreateWordTable(lines, lineIndex, page.Width, out var detectedTable, out int consumedLines))
                {
                    body.Append(detectedTable);
                    var lastTableLine = lines[lineIndex + consumedLines - 1];
                    previousLineTop = page.Height - lastTableLine.Max(word => word.BoundingBox.Top);
                    previousLineHeight = lastTableLine.Average(word => word.BoundingBox.Height);
                    lineIndex += consumedLines;
                    continue;
                }

                var line = lines[lineIndex++];
                var ordered = line.OrderBy(word => word.BoundingBox.Left).ToList();
                if (ordered.Count == 0) continue;
                string lineText = string.Join(" ", ordered.Select(word => word.Text)).Trim();
                if (lineText.Length == 0) continue;

                double lineHeight = ordered.Average(word => word.BoundingBox.Height);
                var lineLetters = ordered.SelectMany(word => word.Letters).ToList();
                var lineSizes = lineLetters.Select(letter => letter.PointSize).Where(size => size > 0).ToList();
                double lineFontSize = lineSizes.Count == 0
                    ? lineHeight
                    : lineSizes.OrderBy(size => size).ElementAt(lineSizes.Count / 2);
                bool boldLine = lineLetters.Any(letter =>
                    !string.IsNullOrWhiteSpace(letter.FontName) &&
                    (letter.FontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Semibold", StringComparison.OrdinalIgnoreCase)));
                int headingWordCount = lineText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                bool allCapsHeading = headingWordCount is > 0 and <= 18 &&
                    lineText.Any(char.IsLetter) &&
                    lineText.Where(char.IsLetter).All(char.IsUpper);
                bool heading = headingWordCount <= 18 &&
                    (lineHeight >= typicalHeight * 1.22 ||
                     lineFontSize >= typicalFontSize * 1.18 ||
                     boldLine || allCapsHeading);
                bool title = heading &&
                    (lineHeight >= typicalHeight * 1.55 ||
                     lineFontSize >= typicalFontSize * 1.45);
                int fontHalfPoints = (int)Math.Clamp(Math.Round(lineHeight * 2), heading ? 24 : 18, 56);
                double lineTop = page.Height - ordered.Max(word => word.BoundingBox.Top);
                double verticalGap = previousLineTop is null
                    ? Math.Max(0, lineTop)
                    : Math.Max(0, lineTop - previousLineTop.Value - previousLineHeight);
                int beforeTwips = (int)Math.Clamp(Math.Round(verticalGap * 20), 0, 24000);
                int leftIndentTwips = (int)Math.Clamp(Math.Round(ordered[0].BoundingBox.Left * 20), 0, 18000);

                var paragraphProperties = new W.ParagraphProperties(
                    new W.Indentation { Left = leftIndentTwips.ToString(CultureInfo.InvariantCulture) },
                    new W.SpacingBetweenLines
                    {
                        Before = beforeTwips.ToString(CultureInfo.InvariantCulture),
                        After = "0",
                        Line = Math.Max(120, fontHalfPoints * 10).ToString(CultureInfo.InvariantCulture),
                        LineRule = W.LineSpacingRuleValues.Auto
                    });
                double lineLeft = ordered[0].BoundingBox.Left;
                double lineRight = ordered[^1].BoundingBox.Right;
                double lineCenter = (lineLeft + lineRight) / 2d;
                bool centeredLine = lineText.Length < 180 &&
                    Math.Abs(lineCenter - page.Width / 2d) <= page.Width * 0.075 &&
                    lineRight - lineLeft <= page.Width * 0.86;
                bool rightAlignedLine = !centeredLine &&
                    page.Width - lineRight <= page.Width * 0.07 &&
                    lineLeft >= page.Width * 0.35;
                if (centeredLine)
                    paragraphProperties.Append(new W.Justification { Val = W.JustificationValues.Center });
                else if (rightAlignedLine)
                    paragraphProperties.Append(new W.Justification { Val = W.JustificationValues.Right });

                if (heading)
                    paragraphProperties.Append(new W.ParagraphStyleId { Val = title ? "Title" : "Heading1" });

                // Preserve per-word PDF font metadata instead of forcing the entire
                // document to Arial and one font size.
                var paragraph = new W.Paragraph(paragraphProperties);
                for (int wordIndex = 0; wordIndex < ordered.Count; wordIndex++)
                {
                    var word = ordered[wordIndex];
                    var firstLetter = word.Letters.FirstOrDefault();
                    string sourceFontName = firstLetter?.FontName ?? "Arial";
                    string fontFamily = NormalizePdfFontFamily(sourceFontName);
                    double sourceFontSize = firstLetter is not null && firstLetter.PointSize > 0
                        ? firstLetter.PointSize
                        : lineHeight;
                    int runFontHalfPoints = (int)Math.Clamp(Math.Round(sourceFontSize * 2), 10, 144);
                    bool runBold = heading ||
                        sourceFontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Semibold", StringComparison.OrdinalIgnoreCase);
                    bool runItalic =
                        sourceFontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase);

                    var runProperties = new W.RunProperties(
                        new W.RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily },
                        new W.FontSize { Val = runFontHalfPoints.ToString(CultureInfo.InvariantCulture) },
                        new W.Color { Val = GetPdfLetterColorHex(firstLetter) });
                    if (runBold) runProperties.Append(new W.Bold());
                    if (runItalic) runProperties.Append(new W.Italic());
                    paragraph.Append(new W.Run(runProperties,
                        new W.Text(word.Text) { Space = SpaceProcessingModeValues.Preserve }));
                    if (wordIndex < ordered.Count - 1)
                        paragraph.Append(new W.Run(new W.Text(" ") { Space = SpaceProcessingModeValues.Preserve }));
                }

                body.Append(paragraph);
                previousLineTop = lineTop;
                previousLineHeight = lineHeight;
            }

            // Keep source PDF pictures as independent Word picture objects, positioned
            // against the page rather than flattening them into a page screenshot.
            uint wordImageId = (uint)(pagePosition * 10000 + 1);
            foreach (var imageItem in ExtractPageImages(page))
            {
                var imagePart = mainPart.AddImagePart(ImagePartType.Png);
                using (var imageStream = new MemoryStream(imageItem.PngBytes))
                    imagePart.FeedData(imageStream);
                string relationshipId = mainPart.GetIdOfPart(imagePart);
                body.Append(CreateWordFloatingImageParagraph(
                    relationshipId,
                    wordImageId++,
                    (long)Math.Round(imageItem.X * 12700d),
                    (long)Math.Round(imageItem.Y * 12700d),
                    Math.Max(2000, (long)Math.Round(imageItem.Width * 12700d)),
                    Math.Max(10000, (long)Math.Round(imageItem.Height * 12700d))));
            }

            if (pagePosition < targets.Count - 1)
            {
                // A Word section break preserves each source page's own dimensions,
                // including mixed portrait/landscape documents.
                var sectionBreak = new W.Paragraph(
                    new W.ParagraphProperties(CreateWordSectionProperties(page, nextPage: true)));
                body.Append(sectionBreak);
            }
        }

        body.Append(CreateWordSectionProperties(pdf.GetPage(targets[^1] + 1), nextPage: false));
        mainPart.Document.Save();
    }

    private static bool TryCreateWordTable(
        IReadOnlyList<List<Word>> lines,
        int startIndex,
        double pageWidth,
        out W.Table table,
        out int consumedLines)
    {
        table = new W.Table();
        consumedLines = 0;
        var detectedRows = new List<List<List<Word>>>();
        var columnAnchors = new List<double>();
        double previousBaseline = 0;
        double previousHeight = 0;
        int scanIndex = startIndex;

        // GroupWordsIntoLines already separates large horizontal gaps into
        // paragraph segments. Recombine adjacent segments sharing a baseline
        // into visual rows, then compare those rows for stable column anchors.
        while (scanIndex < lines.Count)
        {
            var firstSegment = lines[scanIndex];
            if (firstSegment.Count == 0) break;

            double rowBaseline = firstSegment.Average(word => word.BoundingBox.Bottom);
            double rowHeight = firstSegment.Average(word => word.BoundingBox.Height);
            var rowSegments = new List<List<Word>> { firstSegment };
            int nextIndex = scanIndex + 1;

            while (nextIndex < lines.Count)
            {
                var candidate = lines[nextIndex];
                if (candidate.Count == 0) break;

                double candidateBaseline = candidate.Average(word => word.BoundingBox.Bottom);
                double candidateHeight = candidate.Average(word => word.BoundingBox.Height);
                double baselineTolerance = Math.Max(3.0, Math.Max(rowHeight, candidateHeight) * 0.45);
                if (Math.Abs(candidateBaseline - rowBaseline) > baselineTolerance) break;

                rowSegments.Add(candidate);
                rowHeight = Math.Max(rowHeight, candidateHeight);
                nextIndex++;
            }

            if (rowSegments.Count < 2) break;

            var anchors = rowSegments
                .Select(segment => segment.Min(word => word.BoundingBox.Left))
                .ToList();

            if (detectedRows.Count == 0)
            {
                columnAnchors = anchors;
            }
            else
            {
                if (anchors.Count != columnAnchors.Count) break;

                double verticalGap = previousBaseline - rowBaseline - previousHeight;
                if (verticalGap > Math.Max(18, previousHeight * 2.5)) break;

                double alignmentTolerance = Math.Max(16, pageWidth * 0.025);
                if (anchors.Where((anchor, index) =>
                        Math.Abs(anchor - columnAnchors[index]) > alignmentTolerance).Any())
                    break;
            }

            detectedRows.Add(rowSegments);
            consumedLines += rowSegments.Count;
            previousBaseline = rowBaseline;
            previousHeight = rowHeight;
            scanIndex = nextIndex;
        }

        // Require at least two consecutive visual rows with two or more aligned
        // text blocks so ordinary single-column paragraphs remain paragraphs.
        if (detectedRows.Count < 2) return false;

        int columnCount = columnAnchors.Count;
        int tableWidthTwips = (int)Math.Clamp(Math.Round(pageWidth * 20), 1200, 16000);
        var estimatedColumnWidths = new double[columnCount];
        for (int column = 0; column < columnCount; column++)
        {
            double rightAnchor = column + 1 < columnCount ? columnAnchors[column + 1] : pageWidth;
            estimatedColumnWidths[column] = Math.Max(24, rightAnchor - columnAnchors[column]);
        }
        double estimatedWidthTotal = estimatedColumnWidths.Sum();
        var cellWidthsTwips = estimatedColumnWidths
            .Select(width => Math.Max(400, (int)Math.Round(width / estimatedWidthTotal * tableWidthTwips)))
            .ToArray();
        cellWidthsTwips[^1] = Math.Max(400, tableWidthTwips - cellWidthsTwips.Take(columnCount - 1).Sum());

        var tableProperties = new W.TableProperties(
            new W.TableWidth
            {
                Width = "5000",
                Type = W.TableWidthUnitValues.Pct
            },
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.RightBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4 }));

        table.Append(tableProperties);
        var grid = new W.TableGrid();
        for (int column = 0; column < columnCount; column++)
            grid.Append(new W.GridColumn { Width = cellWidthsTwips[column].ToString(CultureInfo.InvariantCulture) });
        table.Append(grid);

        for (int rowIndex = 0; rowIndex < detectedRows.Count; rowIndex++)
        {
            var row = new W.TableRow();
            for (int columnIndex = 0; columnIndex < detectedRows[rowIndex].Count; columnIndex++)
            {
                var cellWords = detectedRows[rowIndex][columnIndex];
                var cell = new W.TableCell();
                cell.Append(new W.TableCellProperties(
                    new W.TableCellWidth
                    {
                        Width = cellWidthsTwips[columnIndex].ToString(CultureInfo.InvariantCulture),
                        Type = W.TableWidthUnitValues.Dxa
                    }));

                var paragraph = new W.Paragraph();
                for (int wordIndex = 0; wordIndex < cellWords.Count; wordIndex++)
                {
                    var word = cellWords[wordIndex];
                    var firstLetter = word.Letters.FirstOrDefault();
                    string sourceFontName = firstLetter?.FontName ?? "Arial";
                    string fontFamily = NormalizePdfFontFamily(sourceFontName);
                    double sourceFontSize = firstLetter is not null && firstLetter.PointSize > 0
                        ? firstLetter.PointSize
                        : word.BoundingBox.Height;
                    int fontHalfPoints = (int)Math.Clamp(Math.Round(sourceFontSize * 2), 10, 144);
                    var runProperties = new W.RunProperties(
                        new W.RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily },
                        new W.FontSize { Val = fontHalfPoints.ToString(CultureInfo.InvariantCulture) },
                        new W.Color { Val = GetPdfLetterColorHex(firstLetter) });
                    if (sourceFontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Semibold", StringComparison.OrdinalIgnoreCase))
                        runProperties.Append(new W.Bold());
                    if (sourceFontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                        sourceFontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase))
                        runProperties.Append(new W.Italic());

                    paragraph.Append(new W.Run(runProperties,
                        new W.Text(word.Text) { Space = SpaceProcessingModeValues.Preserve }));
                    if (wordIndex < cellWords.Count - 1)
                        paragraph.Append(new W.Run(new W.Text(" ") { Space = SpaceProcessingModeValues.Preserve }));
                }

                cell.Append(paragraph);
                row.Append(cell);
            }
            table.Append(row);
        }

        return true;
    }

    public static async Task<byte[]> WordToPdfAsync(string docxPath)
    {
        Exception? nativeFailure = null;
        if (OfficeNativePdfExport.IsWordAvailable)
        {
            try
            {
                return await Task.Run(() => OfficeNativePdfExport.TryExportWordToPdf(docxPath)
                    ?? throw new InvalidOperationException("Microsoft Word native PDF export returned no document."));
            }
            catch (Exception ex) { nativeFailure = ex; }
        }

        try
        {
            var libreOfficePdf = await LibreOfficePdfExport.TryExportToPdfAsync(docxPath).ConfigureAwait(false);
            if (libreOfficePdf is not null) return libreOfficePdf;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (nativeFailure is not null) nativeFailure = new AggregateException(
                "Both Microsoft Word and LibreOffice PDF export failed.", nativeFailure, ex);
            else nativeFailure = ex;
        }

        try { return WordToPdf(docxPath); }
        catch (Exception fallbackFailure) when (nativeFailure is not null)
        {
            throw new AggregateException(
                "Word-to-PDF export failed in the available native, LibreOffice, and built-in conversion paths.",
                nativeFailure, fallbackFailure);
        }
    }

    public static async Task<byte[]> PowerPointToPdfAsync(string pptxPath)
    {
        Exception? nativeFailure = null;
        if (OfficeNativePdfExport.IsPowerPointAvailable)
        {
            try
            {
                return await Task.Run(() => OfficeNativePdfExport.TryExportPowerPointToPdf(pptxPath)
                    ?? throw new InvalidOperationException("Microsoft PowerPoint native PDF export returned no document."));
            }
            catch (Exception ex) { nativeFailure = ex; }
        }

        try
        {
            var libreOfficePdf = await LibreOfficePdfExport.TryExportToPdfAsync(pptxPath).ConfigureAwait(false);
            if (libreOfficePdf is not null) return libreOfficePdf;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (nativeFailure is not null) nativeFailure = new AggregateException(
                "Both Microsoft PowerPoint and LibreOffice PDF export failed.", nativeFailure, ex);
            else nativeFailure = ex;
        }

        if (nativeFailure is not null)
            throw new InvalidOperationException(
                "PowerPoint-to-PDF export failed. The native Office and LibreOffice conversion paths were attempted.",
                nativeFailure);

        throw new InvalidOperationException(
            "PowerPoint-to-PDF requires Microsoft PowerPoint or the free LibreOffice desktop application.");
    }

    public static byte[] WordToPdf(string docxPath)
    {
        PdfFontHelper.EnsureInitialized();
        using var wordDoc = WordprocessingDocument.Open(docxPath, false);
        var mainPart = wordDoc.MainDocumentPart ?? throw new InvalidOperationException("Invalid Word document.");
        var body = mainPart.Document.Body ?? throw new InvalidOperationException("Word document has no body.");

        using var pdf = new PdfSharp.Pdf.PdfDocument();
        const double pageW = 595; // A4 pt
        const double pageH = 842;
        const double margin = 48;
        double contentW = pageW - margin * 2;

        PdfPage currentPage = pdf.AddPage();
        currentPage.Width = XUnit.FromPoint(pageW);
        currentPage.Height = XUnit.FromPoint(pageH);
        XGraphics gfx = XGraphics.FromPdfPage(currentPage);
        double y = margin;

        void EnsureSpace(double neededHeight)
        {
            if (y + neededHeight > pageH - margin)
            {
                gfx.Dispose();
                currentPage = pdf.AddPage();
                currentPage.Width = XUnit.FromPoint(pageW);
                currentPage.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(currentPage);
                y = margin;
            }
        }

        try
        {
            foreach (var elem in body.ChildElements)
            {
                if (elem is W.Paragraph para)
                {
                    // Page break check
                    if (para.Descendants<W.Break>().Any(b => b.Type?.Value == BreakValues.Page))
                    {
                        EnsureSpace(pageH);
                    }

                    // Embedded images inside paragraph
                    foreach (var blip in para.Descendants<A.Blip>())
                    {
                        string? relId = blip.Embed?.Value;
                        if (string.IsNullOrEmpty(relId)) continue;
                        if (mainPart.GetPartById(relId) is ImagePart imgPart)
                        {
                            using var imgStream = imgPart.GetStream();
                            using var ms = new MemoryStream();
                            imgStream.CopyTo(ms);
                            var safePng = NormalizeImageForXImage(ms.ToArray());
                            if (safePng is not null)
                            {
                                using var xms = new MemoryStream(safePng);
                                using var ximg = XImage.FromStream(xms);
                                double ratio = ximg.PixelWidth > 0 ? (double)ximg.PixelHeight / ximg.PixelWidth : 0.75;
                                double drawW = Math.Min(contentW, ximg.PointWidth > 0 ? ximg.PointWidth : 300);
                                double drawH = drawW * ratio;
                                if (drawH > pageH - margin * 2)
                                {
                                    drawH = pageH - margin * 2;
                                    drawW = drawH / Math.Max(0.1, ratio);
                                }
                                EnsureSpace(drawH + 8);
                                gfx.DrawImage(ximg, margin, y, drawW, drawH);
                                y += drawH + 8;
                            }
                        }
                    }

                    var styleId = para.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
                    double defaultSize = styleId switch
                    {
                        "Title" => 22,
                        "Heading1" => 18,
                        "Heading2" => 15,
                        "Heading3" => 13,
                        _ => 11
                    };
                    bool defaultBold = styleId is not null && (styleId.StartsWith("Heading") || styleId == "Title");

                    var runs = para.Elements<W.Run>().ToList();
                    if (runs.Count == 0)
                    {
                        y += 8;
                        continue;
                    }

                    var fullText = string.Concat(runs.Select(r => string.Concat(r.Elements<W.Text>().Select(t => t.Text))));
                    if (string.IsNullOrWhiteSpace(fullText))
                    {
                        y += 8;
                        continue;
                    }

                    var firstProps = runs[0].RunProperties;
                    double fontSize = defaultSize;
                    if (double.TryParse(firstProps?.FontSize?.Val?.Value, out double halfPts) && halfPts > 0)
                        fontSize = halfPts / 2.0;

                    bool bold = defaultBold || firstProps?.Bold is not null;
                    bool italic = firstProps?.Italic is not null;
                    string colorHex = firstProps?.Color?.Val?.Value is { Length: 6 } hex && hex != "auto" ? $"#{hex}" : "#111827";

                    var font = PdfFontHelper.CreateXFont("Segoe UI", Math.Clamp(fontSize, 8, 36), bold, italic);
                    var brush = new XSolidBrush(PdfEditorService.ParseXColor(colorHex));
                    double lineHeight = fontSize * 1.38;

                    foreach (var wrapped in WrapText(gfx, fullText, font, contentW))
                    {
                        EnsureSpace(lineHeight);
                        gfx.DrawString(wrapped, font, brush, new XPoint(margin, y + fontSize));
                        y += lineHeight;
                    }
                    y += defaultBold ? 8 : 5;
                }
                else if (elem is W.Table table)
                {
                    var rows = table.Elements<W.TableRow>().ToList();
                    if (rows.Count == 0) continue;
                    int maxCols = Math.Max(1, rows.Max(r => r.Elements<W.TableCell>().Count()));
                    double colW = contentW / maxCols;
                    var cellFont = PdfFontHelper.CreateXFont("Segoe UI", 9.5, false, false);
                    var headerFont = PdfFontHelper.CreateXFont("Segoe UI", 9.5, true, false);
                    var pen = new XPen(XColors.Gray, 0.6);

                    for (int rIdx = 0; rIdx < rows.Count; rIdx++)
                    {
                        var cells = rows[rIdx].Elements<W.TableCell>().ToList();
                        var font = rIdx == 0 ? headerFont : cellFont;

                        var cellLines = cells.Select(c =>
                            WrapText(gfx, c.InnerText.Trim(), font, Math.Max(20, colW - 8))).ToList();
                        int maxLines = Math.Max(1, cellLines.DefaultIfEmpty([]).Max(l => l.Count));
                        double rowH = maxLines * 13 + 8;

                        EnsureSpace(rowH);

                        for (int cIdx = 0; cIdx < maxCols; cIdx++)
                        {
                            double cx = margin + cIdx * colW;
                            if (rIdx == 0)
                                gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(240, 244, 250)), cx, y, colW, rowH);
                            gfx.DrawRectangle(pen, cx, y, colW, rowH);

                            if (cIdx < cellLines.Count)
                            {
                                double ly = y + 12;
                                foreach (var ln in cellLines[cIdx])
                                {
                                    gfx.DrawString(ln, font, XBrushes.Black, new XPoint(cx + 4, ly));
                                    ly += 13;
                                }
                            }
                        }
                        y += rowH;
                    }
                    y += 8;
                }
            }
        }
        finally
        {
            gfx.Dispose();
        }

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static void PdfToExcel(
        byte[] pdfBytes,
        string outputXlsxPath,
        IReadOnlyList<int>? pageIndices = null,
        IProgress<(int Current, int Total)>? progress = null,
        bool separateWorksheets = true)
        => WriteOfficeOutputAtomically(outputXlsxPath,
            temporaryPath => PdfToExcelCore(pdfBytes, temporaryPath, pageIndices, progress, separateWorksheets));

    private static void PdfToExcelCore(
        byte[] pdfBytes,
        string outputXlsxPath,
        IReadOnlyList<int>? pageIndices,
        IProgress<(int Current, int Total)>? progress,
        bool separateWorksheets)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        // Keep the caller's page order but remove duplicates. Duplicate page
        // entries create duplicate worksheet names (for example, "Page 1"),
        // which Excel rejects when opening the generated workbook.
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pdf.NumberOfPages).Distinct().ToList()
            : Enumerable.Range(0, pdf.NumberOfPages).ToList());
        if (targets.Count == 0)
            throw new InvalidOperationException("The selected page range contains no valid pages.");

        string fullOutputPath = Path.GetFullPath(outputXlsxPath);
        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
            Directory.CreateDirectory(outputDirectory);

        using var spreadsheet = SpreadsheetDocument.Create(fullOutputPath, SpreadsheetDocumentType.Workbook);
        var workbookPart = spreadsheet.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = CreatePdfExcelStylesheet();
        stylesPart.Stylesheet.Save();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        WorksheetPart? combinedPart = null;
        S.SheetData? combinedData = null;
        uint combinedRow = 1;
        if (!separateWorksheets)
        {
            combinedPart = workbookPart.AddNewPart<WorksheetPart>();
            combinedData = new S.SheetData();
            combinedPart.Worksheet = new S.Worksheet(combinedData);
            sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(combinedPart), SheetId = 1, Name = "All Pages" });
        }

        for (int idx = 0; idx < targets.Count; idx++)
        {
            int p = targets[idx] + 1;
            progress?.Report((idx + 1, targets.Count));

            var page = pdf.GetPage(p);
            var words = page.GetWords().ToList();
            var lines = GroupWordsIntoVisualRows(words);

            // Infer column start X positions across the page
            var cellChunksPerRow = new List<List<(double X, string Text)>>();
            var lineHeights = new List<double>();
            var lineFontSizes = new List<double>();
            var lineHasBoldFont = new List<bool>();
            foreach (var line in lines)
            {
                var ordered = line.OrderBy(w => w.BoundingBox.Left).ToList();
                var chunks = new List<(double X, string Text)>();
                if (ordered.Count == 0) continue;
                lineHeights.Add(ordered.Average(w => w.BoundingBox.Height));
                var lineLetters = ordered.SelectMany(word => word.Letters).ToList();
                var detectedFontSizes = lineLetters.Select(letter => letter.PointSize).Where(size => size > 0).ToList();
                lineFontSizes.Add(detectedFontSizes.Count > 0
                    ? detectedFontSizes.Average()
                    : ordered.Average(word => word.BoundingBox.Height));
                lineHasBoldFont.Add(lineLetters.Any(letter =>
                    !string.IsNullOrWhiteSpace(letter.FontName) &&
                    (letter.FontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Semibold", StringComparison.OrdinalIgnoreCase))));

                var sb = new StringBuilder(ordered[0].Text);
                double chunkX = ordered[0].BoundingBox.Left;
                for (int i = 1; i < ordered.Count; i++)
                {
                    double gap = ordered[i].BoundingBox.Left - ordered[i - 1].BoundingBox.Right;
                    double splitThreshold = Math.Max(12.0, ordered[i - 1].BoundingBox.Height * 1.4);
                    if (gap > splitThreshold)
                    {
                        chunks.Add((chunkX, sb.ToString()));
                        sb.Clear();
                        sb.Append(ordered[i].Text);
                        chunkX = ordered[i].BoundingBox.Left;
                    }
                    else
                    {
                        sb.Append(' ').Append(ordered[i].Text);
                    }
                }
                chunks.Add((chunkX, sb.ToString()));
                cellChunksPerRow.Add(chunks);
            }

            // Cluster chunk X coordinates into column anchors
            var colAnchors = new List<double>();
            foreach (var x in cellChunksPerRow.SelectMany(r => r.Select(c => c.X)).OrderBy(x => x))
            {
                if (colAnchors.Count == 0 || x - colAnchors[^1] > 28)
                    colAnchors.Add(x);
            }
            if (colAnchors.Count == 0) colAnchors.Add(0);
            double typicalLineHeight = lineHeights.Count == 0
                ? 10
                : lineHeights.OrderBy(h => h).ElementAt(lineHeights.Count / 2);
            double typicalFontSize = lineFontSizes.Count == 0
                ? typicalLineHeight
                : lineFontSizes.OrderBy(size => size).ElementAt(lineFontSizes.Count / 2);

            WorksheetPart wsPart;
            S.SheetData sheetData;
            uint rowIndex;
            if (separateWorksheets)
            {
                wsPart = workbookPart.AddNewPart<WorksheetPart>();
                sheetData = new S.SheetData();
                wsPart.Worksheet = new S.Worksheet(sheetData);
                sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(wsPart), SheetId = (uint)(idx + 1), Name = $"Page {p}" });
                rowIndex = 1;
            }
            else
            {
                wsPart = combinedPart!; sheetData = combinedData!; rowIndex = combinedRow;
                if (idx > 0) rowIndex++;
                sheetData.Append(new S.Row { RowIndex = rowIndex, Height = 8, CustomHeight = true });
                rowIndex++;
                combinedRow = rowIndex;
            }
            if (separateWorksheets || idx == 0)
            {
                var columns = new S.Columns();
                for (int columnIndex = 0; columnIndex < colAnchors.Count; columnIndex++)
                {
                    double pointWidth = columnIndex + 1 < colAnchors.Count
                        ? colAnchors[columnIndex + 1] - colAnchors[columnIndex]
                        : Math.Max(70, page.Width - colAnchors[columnIndex]);
                    double excelWidth = Math.Clamp(pointWidth / 6.5, 10, 48);
                    uint excelColumn = (uint)columnIndex + 1;
                    columns.Append(new S.Column
                    {
                        Min = excelColumn,
                        Max = excelColumn,
                        Width = excelWidth,
                        CustomWidth = true
                    });
                }
                wsPart.Worksheet.InsertBefore(columns, sheetData);
            }

            int outputLineIndex = 0;
            foreach (var rowChunks in cellChunksPerRow)
            {
                double lineHeight = outputLineIndex < lineHeights.Count ? lineHeights[outputLineIndex] : typicalLineHeight;
                double lineFontSize = outputLineIndex < lineFontSizes.Count ? lineFontSizes[outputLineIndex] : lineHeight;
                bool hasBoldFont = outputLineIndex < lineHasBoldFont.Count && lineHasBoldFont[outputLineIndex];
                string rowTextForHeading = string.Join(" ", rowChunks.Select(chunk => chunk.Text)).Trim();
                int headingWordCount = rowTextForHeading.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                bool allCapsHeading = headingWordCount is > 0 and <= 18 &&
                    rowTextForHeading.Any(char.IsLetter) &&
                    rowTextForHeading.Where(char.IsLetter).All(char.IsUpper);
                bool isHeadingRow = headingWordCount <= 18 &&
                    (lineHeight >= typicalLineHeight * 1.22 ||
                     lineFontSize >= typicalFontSize * 1.18 ||
                     hasBoldFont ||
                     allCapsHeading);
                outputLineIndex++;
                var row = new S.Row { RowIndex = rowIndex };
                var colValues = new Dictionary<int, string>();

                foreach (var (x, text) in rowChunks)
                {
                    int nearestCol = 0;
                    double bestDist = double.MaxValue;
                    for (int c = 0; c < colAnchors.Count; c++)
                    {
                        double d = Math.Abs(x - colAnchors[c]);
                        if (d < bestDist) { bestDist = d; nearestCol = c; }
                    }
                    colValues[nearestCol] = colValues.TryGetValue(nearestCol, out var existing)
                        ? $"{existing} {text}"
                        : text;
                }

                foreach (var kv in colValues.OrderBy(k => k.Key))
                {
                    string cellRef = $"{GetExcelColumnName(kv.Key + 1)}{rowIndex}";
                    double numericValue;
                    bool isNumeric =
                        double.TryParse(kv.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out numericValue) ||
                        double.TryParse(kv.Value, NumberStyles.Any, CultureInfo.CurrentCulture, out numericValue);
                    row.Append(new S.Cell
                    {
                        CellReference = cellRef,
                        StyleIndex = isHeadingRow && !isNumeric ? 2U : isNumeric ? 1U : 0U,
                        DataType = isNumeric ? S.CellValues.Number : S.CellValues.InlineString,
                        InlineString = isNumeric ? null : new S.InlineString(new S.Text(kv.Value)),
                        CellValue = isNumeric
                            ? new S.CellValue(numericValue.ToString("G", CultureInfo.InvariantCulture))
                            : null
                    });
                }

                sheetData.Append(row);
                rowIndex++;
            }
            if (!separateWorksheets) combinedRow = rowIndex;
            wsPart.Worksheet.Save();
        }

        workbookPart.Workbook.Save();
    }

    public static void PdfToExcelVisual(
        byte[] pdfBytes,
        string outputXlsxPath,
        IReadOnlyList<int>? pageIndices = null,
        int dpi = 200,
        IProgress<(int Current, int Total)>? progress = null)
        => WriteOfficeOutputAtomically(outputXlsxPath,
            temporaryPath => PdfToExcelVisualCore(pdfBytes, temporaryPath, pageIndices, dpi, progress));

    private static void PdfToExcelVisualCore(
        byte[] pdfBytes,
        string outputXlsxPath,
        IReadOnlyList<int>? pageIndices,
        int dpi,
        IProgress<(int Current, int Total)>? progress)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        var pageMetas = PdfRenderService.GetPageMetas(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pageMetas.Count).Distinct().ToList()
            : Enumerable.Range(0, pageMetas.Count).ToList());
        if (targets.Count == 0)
            throw new InvalidOperationException("The selected page range contains no pages.");

        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";

        string outputFullPath = Path.GetFullPath(outputXlsxPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputFullPath)!);
        using var file = new FileStream(outputFullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);

        var contentTypes = new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")));

        var workbookSheets = new XElement(main + "sheets");
        var workbookRelationships = new XElement(rel + "Relationships");

        AddOpenXmlPart(archive, "_rels/.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));

        for (int i = 0; i < targets.Count; i++)
        {
            int pageIndex = targets[i];
            int pageNumber = pageIndex + 1;
            progress?.Report((i + 1, targets.Count));

            var meta = pageMetas[pageIndex];
            long imageWidthEmu = Math.Max(1, (long)Math.Ceiling(meta.WidthPt * 12700d));
            long imageHeightEmu = Math.Max(1, (long)Math.Ceiling(meta.HeightPt * 12700d));
            byte[] pagePng = PdfRenderService.RenderPagePngBytes(pdfBytes, pageIndex, Math.Clamp(dpi, 72, 600));

            string sheetPath = $"xl/worksheets/sheet{i + 1}.xml";
            string sheetRelsPath = $"xl/worksheets/_rels/sheet{i + 1}.xml.rels";
            string drawingPath = $"xl/drawings/drawing{i + 1}.xml";
            string drawingRelsPath = $"xl/drawings/_rels/drawing{i + 1}.xml.rels";
            string imagePath = $"xl/media/page{i + 1}.png";

            var worksheet = new XElement(main + "worksheet",
                new XAttribute(XNamespace.Xmlns + "r", r),
                new XElement(main + "sheetViews",
                    new XElement(main + "sheetView", new XAttribute("workbookViewId", "0"))),
                new XElement(main + "sheetFormatPr", new XAttribute("defaultRowHeight", "15")),
                new XElement(main + "sheetData"),
                new XElement(main + "drawing", new XAttribute(r + "id", "rId1")));
            AddOpenXmlPart(archive, sheetPath, worksheet);

            AddOpenXmlPart(archive, sheetRelsPath,
                new XElement(rel + "Relationships",
                    new XElement(rel + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing"),
                        new XAttribute("Target", $"../drawings/drawing{i + 1}.xml"))));

            var picture = new XElement(xdr + "pic",
                new XElement(xdr + "nvPicPr",
                    new XElement(xdr + "cNvPr", new XAttribute("id", "1"), new XAttribute("name", $"PDF page {pageNumber}")),
                    new XElement(xdr + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1"))),
                    new XElement(xdr + "nvPr")),
                new XElement(xdr + "blipFill",
                    new XElement(a + "blip", new XAttribute(r + "embed", "rId1")),
                    new XElement(a + "stretch", new XElement(a + "fillRect"))),
                new XElement(xdr + "spPr",
                    new XElement(a + "xfrm",
                        new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                        new XElement(a + "ext", new XAttribute("cx", imageWidthEmu), new XAttribute("cy", imageHeightEmu))),
                    new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));

            var drawing = new XElement(xdr + "wsDr",
                new XAttribute(XNamespace.Xmlns + "xdr", xdr),
                new XAttribute(XNamespace.Xmlns + "a", a),
                new XAttribute(XNamespace.Xmlns + "r", r),
                new XElement(xdr + "oneCellAnchor",
                    new XElement(xdr + "from",
                        new XElement(xdr + "col", "0"),
                        new XElement(xdr + "colOff", "0"),
                        new XElement(xdr + "row", "0"),
                        new XElement(xdr + "rowOff", "0")),
                    new XElement(xdr + "ext", new XAttribute("cx", imageWidthEmu), new XAttribute("cy", imageHeightEmu)),
                    picture,
                    new XElement(xdr + "clientData")));
            AddOpenXmlPart(archive, drawingPath, drawing);

            AddOpenXmlPart(archive, drawingRelsPath,
                new XElement(rel + "Relationships",
                    new XElement(rel + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"),
                        new XAttribute("Target", $"../media/page{i + 1}.png"))));

            var imageEntry = archive.CreateEntry(imagePath, System.IO.Compression.CompressionLevel.Optimal);
            using (var imageStream = imageEntry.Open())
                imageStream.Write(pagePng);

            workbookSheets.Add(new XElement(main + "sheet",
                new XAttribute("name", $"Page {pageNumber}"),
                new XAttribute("sheetId", i + 1),
                new XAttribute(r + "id", $"rId{i + 1}")));

            workbookRelationships.Add(new XElement(rel + "Relationship",
                new XAttribute("Id", $"rId{i + 1}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i + 1}.xml")));

            contentTypes.Add(
                new XElement(ct + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", $"/xl/drawings/drawing{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.drawing+xml")));
        }

        AddOpenXmlPart(archive, "xl/workbook.xml",
            new XElement(main + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", r),
                new XElement(main + "bookViews", new XElement(main + "workbookView")),
                workbookSheets));
        AddOpenXmlPart(archive, "xl/_rels/workbook.xml.rels", workbookRelationships);
        AddOpenXmlPart(archive, "[Content_Types].xml", contentTypes);
    }

    private static S.Stylesheet CreatePdfExcelStylesheet()
    {
        var stylesheet = new S.Stylesheet();

        var fonts = new S.Fonts();
        var bodyFont = new S.Font();
        bodyFont.Append(new S.FontName { Val = "Aptos" });
        bodyFont.Append(new S.FontSize { Val = 10D });
        fonts.Append(bodyFont);
        // Heading emphasis must remain monochrome: do not introduce a theme
        // color when the source PDF itself uses black text on a white page.
        var headingFont = new S.Font();
        headingFont.Append(new S.Bold());
        headingFont.Append(new S.FontName { Val = "Aptos" });
        headingFont.Append(new S.FontSize { Val = 12D });
        headingFont.Append(new S.Color { Rgb = "FF000000" });
        fonts.Append(headingFont);
        fonts.Count = (uint)fonts.ChildElements.Count;

        var fills = new S.Fills();
        var noFill = new S.Fill();
        noFill.Append(new S.PatternFill { PatternType = S.PatternValues.None });
        fills.Append(noFill);
        var gray125 = new S.Fill();
        gray125.Append(new S.PatternFill { PatternType = S.PatternValues.Gray125 });
        fills.Append(gray125);
        // Keep heading cells on the same white/no-fill background as body cells.
        // The heading distinction is typography only (bold), not a decorative color band.
        fills.Count = (uint)fills.ChildElements.Count;

        var borders = new S.Borders();
        borders.Append(new S.Border());
        var gridBorder = new S.Border();
        var gridColor = new S.Color { Rgb = "FFD9E1EA" };
        gridBorder.Append(new S.LeftBorder { Style = S.BorderStyleValues.Thin, Color = (S.Color)gridColor.CloneNode(true) });
        gridBorder.Append(new S.RightBorder { Style = S.BorderStyleValues.Thin, Color = (S.Color)gridColor.CloneNode(true) });
        gridBorder.Append(new S.TopBorder { Style = S.BorderStyleValues.Thin, Color = (S.Color)gridColor.CloneNode(true) });
        gridBorder.Append(new S.BottomBorder { Style = S.BorderStyleValues.Thin, Color = (S.Color)gridColor.CloneNode(true) });
        gridBorder.Append(new S.DiagonalBorder());
        borders.Append(gridBorder);
        borders.Count = (uint)borders.ChildElements.Count;

        var cellStyleFormats = new S.CellStyleFormats();
        cellStyleFormats.Append(new S.CellFormat());
        cellStyleFormats.Count = 1U;

        var cellFormats = new S.CellFormats();
        cellFormats.Append(new S.CellFormat { FontId = 0U, FillId = 0U, BorderId = 1U, ApplyBorder = true });
        cellFormats.Append(new S.CellFormat
        {
            FontId = 0U,
            FillId = 0U,
            BorderId = 1U,
            NumberFormatId = 4U,
            ApplyBorder = true,
            ApplyNumberFormat = true
        });
        cellFormats.Append(new S.CellFormat
        {
            FontId = 1U,
            FillId = 0U,
            BorderId = 1U,
            ApplyFont = true,
            ApplyBorder = true
        });
        cellFormats.Count = (uint)cellFormats.ChildElements.Count;

        var cellStyles = new S.CellStyles();
        cellStyles.Append(new S.CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U });
        cellStyles.Count = 1U;

        stylesheet.Append(fonts);
        stylesheet.Append(fills);
        stylesheet.Append(borders);
        stylesheet.Append(cellStyleFormats);
        stylesheet.Append(cellFormats);
        stylesheet.Append(cellStyles);
        return stylesheet;
    }

    public static async Task<byte[]> ExcelToPdfAsync(string xlsxPath)
    {
        Exception? nativeFailure = null;

        // Native Excel automation is preferred because it understands workbook
        // print areas, formulas, page setup, scaling, and installed fonts.
        if (ExcelNativePdfExport.IsAvailable)
        {
            try
            {
                return await Task.Run(() => ExcelNativePdfExport.TryExportWithInstalledExcel(xlsxPath)
                    ?? throw new InvalidOperationException("Microsoft Excel native PDF export returned no document."));
            }
            catch (Exception ex) { nativeFailure = ex; }
        }

        try
        {
            var libreOfficePdf = await LibreOfficePdfExport.TryExportToPdfAsync(xlsxPath).ConfigureAwait(false);
            if (libreOfficePdf is not null) return libreOfficePdf;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (nativeFailure is not null) nativeFailure = new AggregateException(
                "Both Microsoft Excel and LibreOffice PDF export failed.", nativeFailure, ex);
            else nativeFailure = ex;
        }

        // Keep the Open XML/PdfSharp fallback on the caller's dispatcher because
        // its Windows font backend can touch WPF-owned fonts. This fallback is
        // best-effort and may not reproduce advanced workbook print layout.
        try { return ExcelToPdfFallback(xlsxPath); }
        catch (Exception fallbackFailure) when (nativeFailure is not null)
        {
            throw new AggregateException(
                "Excel-to-PDF export failed in the available native, LibreOffice, and built-in conversion paths.",
                nativeFailure, fallbackFailure);
        }
    }

    public static byte[] ExcelToPdf(string xlsxPath)
    {
        // Synchronous compatibility entry point. Call ExcelToPdfAsync from UI code.
        var nativePdf = ExcelNativePdfExport.TryExportWithInstalledExcel(xlsxPath);
        return nativePdf ?? ExcelToPdfFallback(xlsxPath);
    }

    private static byte[] ExcelToPdfFallback(string xlsxPath)
    {
        PdfFontHelper.EnsureInitialized();
        using var spreadsheet = SpreadsheetDocument.Open(xlsxPath, false);
        var wbPart = spreadsheet.WorkbookPart ?? throw new InvalidOperationException("Invalid Excel workbook.");
        var sharedStrings = wbPart.SharedStringTablePart?.SharedStringTable?
            .Elements<S.SharedStringItem>()
            .Select(s => s.InnerText)
            .ToList() ?? [];

        using var pdf = new PdfSharp.Pdf.PdfDocument();

        foreach (var sheet in wbPart.Workbook.Descendants<S.Sheet>())
        {
            if (sheet.Id?.Value is null) continue;
            if (wbPart.GetPartById(sheet.Id.Value) is not WorksheetPart wsPart) continue;

            var rows = wsPart.Worksheet.Descendants<S.Row>().ToList();
            if (rows.Count == 0) continue;

            var tableData = new List<List<string>>();
            int maxCols = 1;

            foreach (var r in rows)
            {
                var rowVals = new Dictionary<int, string>();
                foreach (var cell in r.Elements<S.Cell>())
                {
                    int colIdx = GetColumnIndexFromRef(cell.CellReference?.Value);
                    maxCols = Math.Max(maxCols, colIdx + 1);
                    rowVals[colIdx] = ReadCellText(cell, sharedStrings);
                }
                var list = new List<string>(maxCols);
                for (int c = 0; c < maxCols; c++)
                    list.Add(rowVals.GetValueOrDefault(c, string.Empty));
                tableData.Add(list);
            }

            // Normalize row lengths
            foreach (var row in tableData)
                while (row.Count < maxCols) row.Add(string.Empty);

            bool landscape = maxCols > 5;
            double pageW = landscape ? 842 : 595;
            double pageH = landscape ? 595 : 842;
            const double margin = 36;
            double availW = pageW - margin * 2;
            double colW = Math.Max(48, availW / maxCols);

            // Split wide tables across column bands if needed, or shrink to fit cleanly up to 12 cols
            double effectiveColW = availW / maxCols;
            double fontSize = maxCols > 8 ? 7.5 : 9.0;
            var headerFont = PdfFontHelper.CreateXFont("Segoe UI", fontSize + 0.5, true, false);
            var cellFont = PdfFontHelper.CreateXFont("Segoe UI", fontSize, false, false);
            var titleFont = PdfFontHelper.CreateXFont("Segoe UI", 13, true, false);
            var gridPen = new XPen(XColor.FromArgb(200, 208, 220), 0.6);

            PdfPage page = pdf.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            XGraphics gfx = XGraphics.FromPdfPage(page);
            double y = margin;

            gfx.DrawString(sheet.Name?.Value ?? "Sheet", titleFont, XBrushes.Black, new XPoint(margin, y + 12));
            y += 26;

            try
            {
                for (int r = 0; r < tableData.Count; r++)
                {
                    var font = r == 0 ? headerFont : cellFont;
                    double rowH = fontSize * 1.9 + 4;

                    if (y + rowH > pageH - margin)
                    {
                        gfx.Dispose();
                        page = pdf.AddPage();
                        page.Width = XUnit.FromPoint(pageW);
                        page.Height = XUnit.FromPoint(pageH);
                        gfx = XGraphics.FromPdfPage(page);
                        y = margin;
                    }

                    for (int c = 0; c < maxCols; c++)
                    {
                        double cx = margin + c * effectiveColW;
                        if (r == 0)
                            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(232, 238, 248)), cx, y, effectiveColW, rowH);
                        else if (r % 2 == 1)
                            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(250, 251, 253)), cx, y, effectiveColW, rowH);

                        gfx.DrawRectangle(gridPen, cx, y, effectiveColW, rowH);

                        string val = tableData[r][c];
                        if (!string.IsNullOrEmpty(val))
                        {
                            string clipped = ClipToWidth(gfx, val, font, effectiveColW - 6);
                            gfx.DrawString(clipped, font, XBrushes.Black, new XPoint(cx + 3, y + fontSize + 4));
                        }
                    }

                    y += rowH;
                }
            }
            finally
            {
                gfx.Dispose();
            }
        }

        if (pdf.PageCount == 0)
            pdf.AddPage();

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] ImagesToPdf(IReadOnlyList<string> imagePaths)
    {
        PdfFontHelper.EnsureInitialized();
        using var pdf = new PdfSharp.Pdf.PdfDocument();
        const double margin = 24;

        foreach (var path in imagePaths)
        {
            if (!File.Exists(path)) continue;
            byte[] raw = File.ReadAllBytes(path);
            byte[]? pngBytes = NormalizeImageForXImage(raw);
            if (pngBytes is null) continue;

            using var ms = new MemoryStream(pngBytes);
            using var ximg = XImage.FromStream(ms);

            bool landscape = ximg.PixelWidth > ximg.PixelHeight;
            double pageW = landscape ? 792 : 612;
            double pageH = landscape ? 612 : 792;

            var page = pdf.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);

            double availW = pageW - margin * 2;
            double availH = pageH - margin * 2;
            double scale = Math.Min(availW / Math.Max(1, ximg.PointWidth), availH / Math.Max(1, ximg.PointHeight));
            double drawW = ximg.PointWidth * scale;
            double drawH = ximg.PointHeight * scale;
            double x = (pageW - drawW) / 2.0;
            double y = (pageH - drawH) / 2.0;

            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(ximg, x, y, drawW, drawH);
        }

        if (pdf.PageCount == 0)
            throw new InvalidOperationException("No valid images were provided.");

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static List<string> PdfToImages(
        byte[] pdfBytes,
        string outputDir,
        string baseName,
        ExportImageFormat format,
        IReadOnlyList<int>? pageIndices = null,
        int dpi = 200,
        IProgress<(int Current, int Total)>? progress = null)
    {
        Directory.CreateDirectory(outputDir);
        int count = PdfRenderService.GetPageMetas(pdfBytes).Count;
        // A page should produce exactly one output file even if a caller
        // accidentally supplies the same page index more than once.
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < count).Distinct()
            : Enumerable.Range(0, count)).ToList();

        string ext = format switch
        {
            ExportImageFormat.Jpg => "jpg",
            ExportImageFormat.Bmp => "bmp",
            ExportImageFormat.Webp => "webp",
            _ => "png"
        };

        var paths = new List<string>(targets.Count);
        string safeBaseName = Path.GetFileName(baseName);
        if (string.IsNullOrWhiteSpace(safeBaseName))
            safeBaseName = "document";

        try
        {
            for (int idx = 0; idx < targets.Count; idx++)
            {
                int pageIndex = targets[idx];
                progress?.Report((idx + 1, targets.Count));
                string fileName = $"{safeBaseName}_page_{pageIndex + 1}.{ext}";
                string outPath = ReserveUniqueImageOutputPath(outputDir, fileName);
                try
                {
                    PdfRenderService.ExportPageAsImage(pdfBytes, pageIndex, outPath, format, dpi);
                    paths.Add(outPath);
                }
                catch
                {
                    // The reserved file is an empty placeholder unless the atomic
                    // renderer successfully replaced it. Remove only that placeholder.
                    try
                    {
                        if (File.Exists(outPath) && new FileInfo(outPath).Length == 0)
                            File.Delete(outPath);
                    }
                    catch
                    {
                        // Preserve the original rendering exception.
                    }
                    throw;
                }
            }

            return paths;
        }
        catch
        {
            // Treat a multi-page export as one operation: do not leave a partial
            // set of newly created images when a later page or progress callback fails.
            foreach (string createdPath in paths)
            {
                try
                {
                    if (File.Exists(createdPath))
                        File.Delete(createdPath);
                }
                catch
                {
                    // Preserve the original export/cancellation exception.
                }
            }
            throw;
        }
    }

    private static string ReserveUniqueImageOutputPath(string outputDirectory, string fileName)
    {
        string extension = Path.GetExtension(fileName);
        string name = Path.GetFileNameWithoutExtension(fileName);
        for (int suffix = 1; ; suffix++)
        {
            string candidateName = suffix == 1 ? fileName : $"{name} ({suffix}){extension}";
            string candidatePath = Path.Combine(outputDirectory, candidateName);
            try
            {
                using var reservation = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return candidatePath;
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                // Another export or existing user file owns this name; try the next.
            }
        }
    }

    public static void PdfToPowerPoint(
        byte[] pdfBytes,
        string outputPptxPath,
        IReadOnlyList<int>? pageIndices = null,
        int dpi = 200,
        IProgress<(int Current, int Total)>? progress = null)
        => WriteOfficeOutputAtomically(outputPptxPath,
            temporaryPath => PdfToPowerPointCore(pdfBytes, temporaryPath, pageIndices, dpi, progress));

    private static void PdfToPowerPointCore(
        byte[] pdfBytes,
        string outputPptxPath,
        IReadOnlyList<int>? pageIndices,
        int dpi,
        IProgress<(int Current, int Total)>? progress)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        var pageMetas = PdfRenderService.GetPageMetas(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pageMetas.Count).Distinct().ToList()
            : Enumerable.Range(0, pageMetas.Count).ToList());
        if (targets.Count == 0) throw new InvalidOperationException("The selected page range contains no pages.");

        // Use a custom presentation size based on the widest and tallest selected page.
        // Each slide image is fitted inside that canvas without changing its aspect ratio.
        long slideW = (long)Math.Ceiling(targets.Max(i => pageMetas[i].WidthPt) * 12700d);
        long slideH = (long)Math.Ceiling(targets.Max(i => pageMetas[i].HeightPt) * 12700d);
        slideW = Math.Clamp(slideW, 914400L, 51206400L);
        slideH = Math.Clamp(slideH, 914400L, 51206400L);

        XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";

        string outputFullPath = Path.GetFullPath(outputPptxPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputFullPath)!);
        using var file = new FileStream(outputFullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);

        var contentTypes = new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/presentation.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/slideMasters/slideMaster1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/slideLayouts/slideLayout1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/theme/theme1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.theme+xml")));
        for (int i = 0; i < targets.Count; i++)
            contentTypes.Add(new XElement(ct + "Override", new XAttribute("PartName", $"/ppt/slides/slide{i + 1}.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slide+xml")));
        AddOpenXmlPart(archive, "[Content_Types].xml", contentTypes);

        AddOpenXmlPart(archive, "_rels/.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "ppt/presentation.xml"))));

        var slideIds = new XElement(p + "sldIdLst");
        for (int i = 0; i < targets.Count; i++)
            slideIds.Add(new XElement(p + "sldId", new XAttribute("id", 256 + i), new XAttribute(r + "id", $"rId{i + 2}")));

        AddOpenXmlPart(archive, "ppt/presentation.xml",
            new XElement(p + "presentation",
                new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
                new XElement(p + "sldMasterIdLst", new XElement(p + "sldMasterId", new XAttribute("id", 2147483648U), new XAttribute(r + "id", "rId1"))),
                slideIds,
                new XElement(p + "sldSz", new XAttribute("cx", slideW), new XAttribute("cy", slideH), new XAttribute("type", "custom")),
                new XElement(p + "notesSz", new XAttribute("cx", 6858000), new XAttribute("cy", 9144000)),
                new XElement(p + "defaultTextStyle")));

        var presentationRels = new XElement(rel + "Relationships",
            new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"), new XAttribute("Target", "slideMasters/slideMaster1.xml")));
        for (int i = 0; i < targets.Count; i++)
            presentationRels.Add(new XElement(rel + "Relationship", new XAttribute("Id", $"rId{i + 2}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide"), new XAttribute("Target", $"slides/slide{i + 1}.xml")));
        AddOpenXmlPart(archive, "ppt/_rels/presentation.xml.rels", presentationRels);

        AddOpenXmlPart(archive, "ppt/slideMasters/slideMaster1.xml", CreateImageDeckSlideMaster(p, a, r));
        AddOpenXmlPart(archive, "ppt/slideMasters/_rels/slideMaster1.xml.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout"), new XAttribute("Target", "../slideLayouts/slideLayout1.xml")),
                new XElement(rel + "Relationship", new XAttribute("Id", "rId2"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme"), new XAttribute("Target", "../theme/theme1.xml"))));
        AddOpenXmlPart(archive, "ppt/slideLayouts/slideLayout1.xml", CreateImageDeckSlideLayout(p, a, r));
        AddOpenXmlPart(archive, "ppt/slideLayouts/_rels/slideLayout1.xml.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"), new XAttribute("Target", "../slideMasters/slideMaster1.xml"))));
        AddOpenXmlPart(archive, "ppt/theme/theme1.xml", CreateImageDeckTheme(a));

        for (int i = 0; i < targets.Count; i++)
        {
            int pageIndex = targets[i];
            progress?.Report((i + 1, targets.Count));
            var meta = pageMetas[pageIndex];
            var sourcePage = pdf.GetPage(pageIndex + 1);
            var words = sourcePage.GetWords().ToList();
            var fontSizes = words.Select(word => word.Letters.FirstOrDefault()?.PointSize ?? word.BoundingBox.Height)
                .Where(size => size > 0).OrderBy(size => size).ToList();
            double typicalFontSize = fontSizes.Count == 0 ? 10 : fontSizes[fontSizes.Count / 2];
            // Keep word-level rectangles for cleanly removing the rasterized source
            // glyphs, but create one editable text box per visual line/column paragraph.
            var textMaskItems = words.Select(word =>
            {
                var letter = word.Letters.FirstOrDefault();
                string sourceFont = letter?.FontName ?? "Arial";
                double fontSize = letter is not null && letter.PointSize > 0 ? letter.PointSize : word.BoundingBox.Height;
                return new PowerPointTextItem(
                    word.Text,
                    word.BoundingBox.Left,
                    meta.HeightPt - word.BoundingBox.Top,
                    Math.Max(1, word.BoundingBox.Width),
                    Math.Max(1, word.BoundingBox.Height),
                    NormalizePdfFontFamily(sourceFont),
                    GetPdfLetterColorHex(letter),
                    Math.Clamp(fontSize, 5, 72),
                    sourceFont.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                        sourceFont.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                        fontSize >= typicalFontSize * 1.22,
                    sourceFont.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                        sourceFont.Contains("Oblique", StringComparison.OrdinalIgnoreCase));
            }).ToList();

            var textItems = GroupWordsIntoLines(words).Select(line =>
            {
                var ordered = line.OrderBy(word => word.BoundingBox.Left).ToList();
                var letters = ordered.SelectMany(word => word.Letters).ToList();
                var firstLetter = letters.FirstOrDefault();
                string sourceFont = firstLetter?.FontName ?? "Arial";
                var sizes = letters.Select(letter => letter.PointSize).Where(size => size > 0).ToList();
                double fontSize = sizes.Count > 0 ? sizes.OrderBy(size => size).ElementAt(sizes.Count / 2)
                    : ordered.Average(word => word.BoundingBox.Height);
                bool bold = letters.Count > 0 && letters.Count(letter =>
                    !string.IsNullOrWhiteSpace(letter.FontName) &&
                    (letter.FontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Semibold", StringComparison.OrdinalIgnoreCase))) > letters.Count / 2;
                bool italic = letters.Count > 0 && letters.Count(letter =>
                    !string.IsNullOrWhiteSpace(letter.FontName) &&
                    (letter.FontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                     letter.FontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase))) > letters.Count / 2;
                return new PowerPointTextItem(
                    string.Join(" ", ordered.Select(word => word.Text)),
                    ordered[0].BoundingBox.Left,
                    meta.HeightPt - ordered.Max(word => word.BoundingBox.Top),
                    Math.Max(1, ordered[^1].BoundingBox.Right - ordered[0].BoundingBox.Left),
                    Math.Max(1, ordered.Max(word => word.BoundingBox.Height)),
                    NormalizePdfFontFamily(sourceFont),
                    GetPdfLetterColorHex(firstLetter),
                    Math.Clamp(fontSize, 5, 72),
                    bold || fontSize >= typicalFontSize * 1.22,
                    italic);
            }).ToList();

            var imageItems = ExtractPageImages(sourcePage);

            int renderDpi = Math.Clamp(dpi, 72, 600);
            double renderScale = renderDpi / 72d;
            var pagePng = PdfRenderService.RenderPagePngBytes(pdfBytes, pageIndex, renderDpi);
            pagePng = MaskPdfTextAndImagesForPowerPoint(pagePng, textMaskItems, imageItems, renderScale);
            double scale = Math.Min(slideW / (meta.WidthPt * 12700d), slideH / (meta.HeightPt * 12700d));
            long pictureW = (long)Math.Round(meta.WidthPt * 12700d * scale);
            long pictureH = (long)Math.Round(meta.HeightPt * 12700d * scale);
            long offsetX = Math.Max(0, (slideW - pictureW) / 2);
            long offsetY = Math.Max(0, (slideH - pictureH) / 2);

            var slideXml = CreateImageDeckSlide(p, a, r, i + 1, offsetX, offsetY, pictureW, pictureH);
            var slideShapeTree = slideXml.Element(p + "cSld")?.Element(p + "spTree")
                ?? throw new InvalidDataException("Could not create the PowerPoint slide shape tree.");
            var slideRelationships = new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"),
                    new XAttribute("Target", $"../media/page{i + 1}.png")));
            int shapeId = 3;
            for (int imageIndex = 0; imageIndex < imageItems.Count; imageIndex++)
            {
                var imageItem = imageItems[imageIndex];
                string relationshipId = $"rId{imageIndex + 2}";
                long x = offsetX + (long)Math.Round(imageItem.X * 12700d * scale);
                long y = offsetY + (long)Math.Round(imageItem.Y * 12700d * scale);
                long width = Math.Max(2000, (long)Math.Round(imageItem.Width * 12700d * scale));
                long height = Math.Max(10000, (long)Math.Round(imageItem.Height * 12700d * scale));
                slideShapeTree.Add(CreateEditablePowerPointImageShape(p, a, r, shapeId++, relationshipId, imageIndex + 1, x, y, width, height));
                slideRelationships.Add(new XElement(rel + "Relationship",
                    new XAttribute("Id", relationshipId),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"),
                    new XAttribute("Target", $"../media/page{i + 1}_object{imageIndex + 1}.png")));
            }

            foreach (var textItem in textItems)
            {
                long x = offsetX + (long)Math.Round(textItem.X * 12700d * scale);
                long y = offsetY + (long)Math.Round(textItem.Y * 12700d * scale);
                long width = Math.Max(2000, (long)Math.Round(textItem.Width * 12700d * scale));
                long height = Math.Max(10000, (long)Math.Round(textItem.Height * 12700d * scale));
                slideShapeTree.Add(CreateEditablePowerPointTextShape(p, a, shapeId++, textItem, x, y, width, height));
            }

            AddOpenXmlPart(archive, $"ppt/slides/slide{i + 1}.xml", slideXml);
            AddOpenXmlPart(archive, $"ppt/slides/_rels/slide{i + 1}.xml.rels", slideRelationships);

            var imageEntry = archive.CreateEntry($"ppt/media/page{i + 1}.png", System.IO.Compression.CompressionLevel.Optimal);
            using (var imageStream = imageEntry.Open())
                imageStream.Write(pagePng);

            for (int imageIndex = 0; imageIndex < imageItems.Count; imageIndex++)
            {
                var imageObjectEntry = archive.CreateEntry($"ppt/media/page{i + 1}_object{imageIndex + 1}.png", System.IO.Compression.CompressionLevel.Optimal);
                using var imageStream = imageObjectEntry.Open();
                imageStream.Write(imageItems[imageIndex].PngBytes);
            }
        }
    }

    private static void AddOpenXmlPart(ZipArchive archive, string path, XElement xml)
    {
        var entry = archive.CreateEntry(path, System.IO.Compression.CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false });
        new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), xml).Save(writer);
    }

    private sealed record PowerPointTextItem(
        string Text, double X, double Y, double Width, double Height,
        string FontFamily, string ColorHex, double FontSize, bool Bold, bool Italic);

    private sealed record PdfImageItem(byte[] PngBytes, double X, double Y, double Width, double Height);

    private static List<PdfImageItem> ExtractPageImages(UglyToad.PdfPig.Content.Page page)
    {
        var images = new List<PdfImageItem>();
        foreach (var pdfImage in page.GetImages())
        {
            byte[]? imagePng = null;
            if (!pdfImage.TryGetPng(out imagePng) || imagePng is null)
            {
                using var decoded = SKBitmap.Decode(pdfImage.RawBytes.ToArray());
                if (decoded is not null)
                {
                    using var decodedImage = SKImage.FromBitmap(decoded);
                    using var encoded = decodedImage.Encode(SKEncodedImageFormat.Png, 100);
                    imagePng = encoded.ToArray();
                }
            }

            if (imagePng is null) continue;
            var bounds = pdfImage.Bounds;
            images.Add(new PdfImageItem(
                imagePng,
                bounds.Left,
                page.Height - bounds.Top,
                Math.Max(1, bounds.Width),
                Math.Max(1, bounds.Height)));
        }

        return images;
    }

    private static byte[] MaskPdfTextAndImagesForPowerPoint(
        byte[] pagePng,
        IReadOnlyList<PowerPointTextItem> textItems,
        IReadOnlyList<PdfImageItem> imageItems,
        double renderScale)
    {
        using var renderedBitmap = SKBitmap.Decode(pagePng)
            ?? throw new InvalidDataException("Could not decode a rendered PDF page for editable PowerPoint export.");

        // PDFium may return transparent pixels whose stored RGB channels are black.
        // Some PowerPoint renderers expose those uncomposited pixels as black specks.
        // Composite the page onto an opaque white canvas before masking editable objects.
        var opaqueInfo = new SKImageInfo(renderedBitmap.Width, renderedBitmap.Height,
            SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(opaqueInfo);
        using (var flattenCanvas = new SKCanvas(bitmap))
        {
            flattenCanvas.Clear(SKColors.White);
            flattenCanvas.DrawBitmap(renderedBitmap, 0, 0);
            flattenCanvas.Flush();
        }

        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };

        foreach (var item in imageItems)
        {
            int x = (int)Math.Floor(item.X * renderScale);
            int y = (int)Math.Floor(item.Y * renderScale);
            int width = Math.Max(1, (int)Math.Ceiling(item.Width * renderScale));
            int height = Math.Max(1, (int)Math.Ceiling(item.Height * renderScale));
            paint.Color = SamplePageBackground(bitmap, x, y, width, height);
            canvas.DrawRect(new SKRect(x, y, x + width, y + height), paint);
        }

        foreach (var item in textItems)
        {
            int x = (int)Math.Floor(item.X * renderScale);
            int y = (int)Math.Floor(item.Y * renderScale);
            int width = Math.Max(1, (int)Math.Ceiling(item.Width * renderScale));
            int height = Math.Max(1, (int)Math.Ceiling(item.Height * renderScale));
            paint.Color = SamplePageBackground(bitmap, x, y, width, height);
            canvas.DrawRect(new SKRect(x, y, x + width, y + height), paint);
        }

        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKColor SamplePageBackground(SKBitmap bitmap, int x, int y, int width, int height)
    {
        // Sample a ring outside the glyph/image bounds and use per-channel medians.
        // An arithmetic mean is easily pulled toward black by a few anti-aliased
        // glyph pixels, which paints dark pinholes into the slide background.
        int left = Math.Clamp(x - 5, 0, bitmap.Width - 1);
        int right = Math.Clamp(x + width + 4, 0, bitmap.Width - 1);
        int top = Math.Clamp(y - 5, 0, bitmap.Height - 1);
        int bottom = Math.Clamp(y + height + 4, 0, bitmap.Height - 1);
        int stepX = Math.Max(1, width / 24);
        int stepY = Math.Max(1, height / 12);
        var reds = new List<byte>();
        var greens = new List<byte>();
        var blues = new List<byte>();

        void AddSample(int px, int py)
        {
            var color = bitmap.GetPixel(px, py);
            reds.Add(color.Red);
            greens.Add(color.Green);
            blues.Add(color.Blue);
        }

        for (int px = left; px <= right; px += stepX)
        {
            AddSample(px, top);
            AddSample(px, bottom);
        }
        for (int py = top; py <= bottom; py += stepY)
        {
            AddSample(left, py);
            AddSample(right, py);
        }

        if (reds.Count == 0) return SKColors.White;
        reds.Sort();
        greens.Sort();
        blues.Sort();
        int middle = reds.Count / 2;
        return new SKColor(reds[middle], greens[middle], blues[middle], 255);
    }

    private static XElement CreateEditablePowerPointImageShape(
        XNamespace p, XNamespace a, XNamespace r, int id, string relationshipId,
        int imageNumber, long x, long y, long width, long height) =>
        new XElement(p + "pic",
            new XElement(p + "nvPicPr",
                new XElement(p + "cNvPr", new XAttribute("id", id), new XAttribute("name", $"PDF image {imageNumber}")),
                new XElement(p + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1"))),
                new XElement(p + "nvPr")),
            new XElement(p + "blipFill",
                new XElement(a + "blip", new XAttribute(r + "embed", relationshipId)),
                new XElement(a + "stretch", new XElement(a + "fillRect"))),
            new XElement(p + "spPr",
                new XElement(a + "xfrm",
                    new XElement(a + "off", new XAttribute("x", x), new XAttribute("y", y)),
                    new XElement(a + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));

    private static XElement CreateEditablePowerPointTextShape(
        XNamespace p, XNamespace a, int id, PowerPointTextItem item,
        long x, long y, long width, long height)
    {
        int sizeHundredths = (int)Math.Clamp(Math.Round(item.FontSize * 100), 500, 7200);
        var runProperties = new XElement(a + "rPr",
            new XAttribute("lang", "en-US"),
            new XAttribute("sz", sizeHundredths),
            item.Bold ? new XElement(a + "b") : null,
            item.Italic ? new XElement(a + "i") : null,
            new XElement(a + "solidFill", new XElement(a + "srgbClr", new XAttribute("val", item.ColorHex))),
            new XElement(a + "latin", new XAttribute("typeface", item.FontFamily)));

        return new XElement(p + "sp",
            new XElement(p + "nvSpPr",
                new XElement(p + "cNvPr", new XAttribute("id", id), new XAttribute("name", $"Editable PDF text {id - 2}")),
                new XElement(p + "cNvSpPr", new XAttribute("txBox", "1")),
                new XElement(p + "nvPr")),
            new XElement(p + "spPr",
                new XElement(a + "xfrm",
                    new XElement(a + "off", new XAttribute("x", x), new XAttribute("y", y)),
                    new XElement(a + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst")),
                new XElement(a + "noFill"),
                new XElement(a + "ln", new XElement(a + "noFill"))),
            new XElement(p + "txBody",
                new XElement(a + "bodyPr",
                    new XAttribute("wrap", "none"),
                    new XAttribute("lIns", "0"),
                    new XAttribute("rIns", "0"),
                    new XAttribute("tIns", "0"),
                    new XAttribute("bIns", "0"),
                    new XElement(a + "noAutofit")),
                new XElement(a + "lstStyle"),
                new XElement(a + "p",
                    new XElement(a + "pPr", new XAttribute("algn", "l"), new XElement(a + "buNone")),
                    new XElement(a + "r", runProperties, new XElement(a + "t", item.Text)),
                    new XElement(a + "endParaRPr", new XAttribute("lang", "en-US"), new XAttribute("sz", sizeHundredths)))));
    }

    private static XElement CreateImageDeckSlideMaster(XNamespace p, XNamespace a, XNamespace r) =>
        new(p + "sldMaster",
            new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XElement(p + "cSld", CreateImageDeckShapeTreeGroup(p, a)),
            new XElement(p + "clrMap", new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"),
                new XAttribute("accent1", "accent1"), new XAttribute("accent2", "accent2"), new XAttribute("accent3", "accent3"), new XAttribute("accent4", "accent4"),
                new XAttribute("accent5", "accent5"), new XAttribute("accent6", "accent6"), new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink")),
            new XElement(p + "sldLayoutIdLst", new XElement(p + "sldLayoutId", new XAttribute("id", 2147483649U), new XAttribute(r + "id", "rId1"))),
            new XElement(p + "txStyles", new XElement(p + "titleStyle"), new XElement(p + "bodyStyle"), new XElement(p + "otherStyle")));

    private static XElement CreateImageDeckSlideLayout(XNamespace p, XNamespace a, XNamespace r) =>
        new(p + "sldLayout", new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XAttribute("type", "blank"), new XAttribute("preserve", "1"),
            new XElement(p + "cSld", new XAttribute("name", "Blank"), CreateImageDeckShapeTreeGroup(p, a)),
            new XElement(p + "clrMapOvr", new XElement(a + "masterClrMapping")));

    private static XElement CreateImageDeckShapeTreeGroup(XNamespace p, XNamespace a) =>
        new XElement(p + "spTree",
            new XElement(p + "nvGrpSpPr", new XElement(p + "cNvPr", new XAttribute("id", "1"), new XAttribute("name", "")), new XElement(p + "cNvGrpSpPr"), new XElement(p + "nvPr")),
            new XElement(p + "grpSpPr", new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(a + "ext", new XAttribute("cx", "0"), new XAttribute("cy", "0")), new XElement(a + "chOff", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(a + "chExt", new XAttribute("cx", "0"), new XAttribute("cy", "0")))));

    private static XElement CreateImageDeckSlide(XNamespace p, XNamespace a, XNamespace r, int pageNumber, long x, long y, long width, long height) =>
        CreateImageDeckSlideCore(p, a, r, pageNumber, x, y, width, height);

    private static XElement CreateImageDeckSlideCore(XNamespace p, XNamespace a, XNamespace r, int pageNumber, long x, long y, long width, long height)
    {
        var shapeTree = CreateImageDeckShapeTreeGroup(p, a);
        shapeTree.Add(new XElement(p + "pic",
            new XElement(p + "nvPicPr", new XElement(p + "cNvPr", new XAttribute("id", "2"), new XAttribute("name", $"PDF page {pageNumber}")),
                new XElement(p + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(p + "nvPr")),
            new XElement(p + "blipFill", new XElement(a + "blip", new XAttribute(r + "embed", "rId1")), new XElement(a + "stretch", new XElement(a + "fillRect"))),
            new XElement(p + "spPr", new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(a + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst")))));
        return new XElement(p + "sld", new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XElement(p + "cSld", shapeTree), new XElement(p + "clrMapOvr", new XElement(a + "masterClrMapping")));
    }

    private static XElement CreateImageDeckTheme(XNamespace a)
    {
        var colors = new XElement(a + "clrScheme", new XAttribute("name", "PDF EDITOR"),
            new XElement(a + "dk1", new XElement(a + "srgbClr", new XAttribute("val", "000000"))),
            new XElement(a + "lt1", new XElement(a + "srgbClr", new XAttribute("val", "FFFFFF"))),
            new XElement(a + "dk2", new XElement(a + "srgbClr", new XAttribute("val", "1F1F1F"))),
            new XElement(a + "lt2", new XElement(a + "srgbClr", new XAttribute("val", "F2F2F2"))));
        string[] accents = ["146C43", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5"];
        for (int i = 0; i < accents.Length; i++) colors.Add(new XElement(a + $"accent{i + 1}", new XElement(a + "srgbClr", new XAttribute("val", accents[i]))));
        colors.Add(new XElement(a + "hlink", new XElement(a + "srgbClr", new XAttribute("val", "0563C1"))));
        colors.Add(new XElement(a + "folHlink", new XElement(a + "srgbClr", new XAttribute("val", "954F72"))));

        var fmt = new XElement(a + "fmtScheme", new XAttribute("name", "PDF EDITOR"),
            new XElement(a + "fillStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))))),
            new XElement(a + "lnStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "ln", new XAttribute("w", "6350"), new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))), new XElement(a + "prstDash", new XAttribute("val", "solid"))))),
            new XElement(a + "effectStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "effectStyle", new XElement(a + "effectLst")))),
            new XElement(a + "bgFillStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))))));
        return new XElement(a + "theme", new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute("name", "PDF EDITOR Page Images"),
            new XElement(a + "themeElements", colors,
                new XElement(a + "fontScheme", new XAttribute("name", "PDF EDITOR"),
                    new XElement(a + "majorFont", new XElement(a + "latin", new XAttribute("typeface", "Arial")), new XElement(a + "ea", new XAttribute("typeface", "")), new XElement(a + "cs", new XAttribute("typeface", ""))),
                    new XElement(a + "minorFont", new XElement(a + "latin", new XAttribute("typeface", "Arial")), new XElement(a + "ea", new XAttribute("typeface", "")), new XElement(a + "cs", new XAttribute("typeface", "")))), fmt));
    }

    public static byte[]? NormalizeImageForXImage(byte[] rawBytes)
    {
        using var bmp = SKBitmap.Decode(rawBytes);
        if (bmp is null) return null;
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string GetPdfLetterColorHex(Letter? letter)
    {
        if (letter is null) return "000000";
        try
        {
            var (red, green, blue) = letter.Color.ToRGBValues();
            return string.Concat(
                ((int)Math.Clamp(Math.Round(red * 255), 0, 255)).ToString("X2", CultureInfo.InvariantCulture),
                ((int)Math.Clamp(Math.Round(green * 255), 0, 255)).ToString("X2", CultureInfo.InvariantCulture),
                ((int)Math.Clamp(Math.Round(blue * 255), 0, 255)).ToString("X2", CultureInfo.InvariantCulture));
        }
        catch
        {
            // Pattern and unsupported color spaces use a safe black fallback.
            return "000000";
        }
    }

    private static string NormalizePdfFontFamily(string sourceFontName)
    {
        string name = sourceFontName ?? string.Empty;
        int subsetSeparator = name.IndexOf('+');
        if (subsetSeparator >= 0 && subsetSeparator < name.Length - 1)
            name = name[(subsetSeparator + 1)..];

        foreach (string suffix in new[] { "-BoldItalic", "-BoldOblique", "-Bold", "-Italic", "-Oblique", ",Bold", ",Italic" })
            name = name.Replace(suffix, string.Empty, StringComparison.OrdinalIgnoreCase);

        if (name.Contains("Arial", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Helvetica", StringComparison.OrdinalIgnoreCase))
            return "Arial";
        if (name.Contains("TimesNewRoman", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Times-Roman", StringComparison.OrdinalIgnoreCase))
            return "Times New Roman";
        if (name.Contains("Courier", StringComparison.OrdinalIgnoreCase))
            return "Courier New";
        if (name.Contains("Calibri", StringComparison.OrdinalIgnoreCase)) return "Calibri";
        if (name.Contains("Cambria", StringComparison.OrdinalIgnoreCase)) return "Cambria";
        if (name.Contains("Georgia", StringComparison.OrdinalIgnoreCase)) return "Georgia";
        if (name.Contains("Verdana", StringComparison.OrdinalIgnoreCase)) return "Verdana";
        return string.IsNullOrWhiteSpace(name) ? "Arial" : name;
    }

    private static List<List<Word>> GroupWordsIntoVisualRows(List<Word> words)
    {
        var segments = GroupWordsIntoLines(words);
        var rows = new List<List<Word>>();

        for (int index = 0; index < segments.Count; index++)
        {
            var row = segments[index].ToList();
            double baseline = row.Average(word => word.BoundingBox.Bottom);
            double rowHeight = row.Average(word => word.BoundingBox.Height);

            // GroupWordsIntoLines deliberately separates large horizontal gaps.
            // Recombine only segments on the same visual baseline so Excel can
            // map them into distinct worksheet columns rather than separate rows.
            while (index + 1 < segments.Count)
            {
                var candidate = segments[index + 1];
                if (candidate.Count == 0) break;

                double candidateBaseline = candidate.Average(word => word.BoundingBox.Bottom);
                double candidateHeight = candidate.Average(word => word.BoundingBox.Height);
                double tolerance = Math.Max(3.0, Math.Max(rowHeight, candidateHeight) * 0.45);
                if (Math.Abs(candidateBaseline - baseline) > tolerance) break;

                row.AddRange(candidate);
                rowHeight = Math.Max(rowHeight, candidateHeight);
                index++;
            }

            rows.Add(row.OrderBy(word => word.BoundingBox.Left).ToList());
        }

        return rows;
    }

    private static List<List<Word>> GroupWordsIntoLines(List<Word> words)
    {
        var visualLines = new List<List<Word>>();
        foreach (var word in words.OrderByDescending(word => word.BoundingBox.Bottom)
                                  .ThenBy(word => word.BoundingBox.Left))
        {
            var matched = visualLines.FirstOrDefault(line =>
                Math.Abs(line[0].BoundingBox.Bottom - word.BoundingBox.Bottom) <=
                Math.Max(3.0, line[0].BoundingBox.Height * 0.45));
            if (matched is not null)
                matched.Add(word);
            else
                visualLines.Add([word]);
        }

        // Split a visual baseline into separate text blocks when a large horizontal
        // gap indicates columns or table cells. This prevents two columns being
        // concatenated into one long paragraph during Word export.
        var paragraphs = new List<List<Word>>();
        foreach (var visualLine in visualLines)
        {
            var ordered = visualLine.OrderBy(word => word.BoundingBox.Left).ToList();
            var segment = new List<Word>();
            foreach (var word in ordered)
            {
                if (segment.Count > 0)
                {
                    var previous = segment[^1];
                    double gap = word.BoundingBox.Left - previous.BoundingBox.Right;
                    double typicalHeight = Math.Max(previous.BoundingBox.Height, word.BoundingBox.Height);
                    double columnGapThreshold = Math.Max(18, typicalHeight * 2.6);
                    if (gap > columnGapThreshold)
                    {
                        paragraphs.Add(segment);
                        segment = [];
                    }
                }
                segment.Add(word);
            }

            if (segment.Count > 0)
                paragraphs.Add(segment);
        }

        return paragraphs;
    }

    private static List<string> WrapText(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        var result = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Split('\n');
        foreach (var para in paragraphs)
        {
            if (string.IsNullOrEmpty(para)) { result.Add(string.Empty); continue; }
            var words = para.Split(' ');
            var line = new StringBuilder();
            foreach (var word in words)
            {
                string candidate = line.Length == 0 ? word : $"{line} {word}";
                if (gfx.MeasureString(candidate, font).Width <= maxWidth || line.Length == 0)
                {
                    if (line.Length > 0) line.Append(' ');
                    line.Append(word);
                }
                else
                {
                    result.Add(line.ToString());
                    line.Clear();
                    line.Append(word);
                }
            }
            if (line.Length > 0) result.Add(line.ToString());
        }
        return result;
    }

    private static string ClipToWidth(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        if (maxWidth <= 8) return string.Empty;
        if (gfx.MeasureString(text, font).Width <= maxWidth) return text;
        int len = text.Length;
        while (len > 1 && gfx.MeasureString(text[..len] + "…", font).Width > maxWidth)
            len--;
        return len <= 1 ? text[..1] : text[..len] + "…";
    }

    private static string ReadCellText(S.Cell cell, List<string> sharedStrings)
    {
        if (cell.DataType is not null && cell.DataType.Value == S.CellValues.InlineString)
            return cell.InlineString?.InnerText ?? cell.InnerText;

        string raw = cell.CellValue?.Text ?? cell.InnerText;
        if (cell.DataType is null) return raw;

        if (cell.DataType.Value == S.CellValues.SharedString &&
            int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count)
            return sharedStrings[idx];

        if (cell.DataType.Value == S.CellValues.Boolean)
            return raw == "1" ? "TRUE" : "FALSE";

        return raw;
    }

    private static int GetColumnIndexFromRef(string? cellRef)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return 0;
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (!char.IsLetter(ch)) break;
            col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return Math.Max(0, col - 1);
    }

    private static string GetExcelColumnName(int colNumber)
    {
        var sb = new StringBuilder();
        while (colNumber > 0)
        {
            int mod = (colNumber - 1) % 26;
            sb.Insert(0, (char)('A' + mod));
            colNumber = (colNumber - mod) / 26;
        }
        return sb.ToString();
    }

    private static W.SectionProperties CreateWordSectionProperties(UglyToad.PdfPig.Content.Page page, bool nextPage)
    {
        uint pageWidth = (uint)Math.Clamp(Math.Round(page.Width * 20), 7200, 31680);
        uint pageHeight = (uint)Math.Clamp(Math.Round(page.Height * 20), 7200, 31680);
        var section = new W.SectionProperties();
        if (nextPage)
            section.Append(new W.SectionType { Val = W.SectionMarkValues.NextPage });
        section.Append(new W.PageSize
        {
            Width = pageWidth,
            Height = pageHeight,
            Orient = page.Width > page.Height ? W.PageOrientationValues.Landscape : W.PageOrientationValues.Portrait
        });
        // Zero margins keep PDF point coordinates aligned with the source page.
        section.Append(new W.PageMargin
        {
            Top = 0, Bottom = 0, Left = 0, Right = 0,
            Header = 0, Footer = 0, Gutter = 0
        });
        return section;
    }

    private static W.Paragraph CreateWordFloatingImageParagraph(
        string relationshipId, uint id, long xEmu, long yEmu, long widthEmu, long heightEmu)
    {
        var picture = new A.Graphic(
            new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(
                        new PIC.NonVisualDrawingProperties { Id = id, Name = $"PDF image {id}" },
                        new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(
                        new A.Blip { Embed = relationshipId },
                        new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(
                        new A.Transform2D(
                            new A.Offset { X = 0L, Y = 0L },
                            new A.Extents { Cx = widthEmu, Cy = heightEmu }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" });

        var anchor = new DW.Anchor(
            new DW.SimplePosition { X = 0L, Y = 0L },
            new DW.HorizontalPosition(new DW.PositionOffset(xEmu.ToString(CultureInfo.InvariantCulture)))
                { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
            new DW.VerticalPosition(new DW.PositionOffset(yEmu.ToString(CultureInfo.InvariantCulture)))
                { RelativeFrom = DW.VerticalRelativePositionValues.Page },
            new DW.Extent { Cx = widthEmu, Cy = heightEmu },
            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new DW.WrapNone(),
            new DW.DocProperties { Id = id, Name = $"PDF image {id}" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            picture)
        {
            DistanceFromTop = 0U,
            DistanceFromBottom = 0U,
            DistanceFromLeft = 0U,
            DistanceFromRight = 0U,
            SimplePos = false,
            RelativeHeight = id,
            BehindDoc = true,
            Locked = false,
            LayoutInCell = true,
            AllowOverlap = true
        };

        return new W.Paragraph(new W.Run(new W.Drawing(anchor)));
    }

    private static W.Paragraph CreateWordImageParagraph(string relId, uint id, long emuWidth, long emuHeight)
    {
        var element = new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = emuWidth, Cy = emuHeight },
                new DW.DocProperties { Id = id, Name = $"Image {id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = id, Name = $"Image_{id}.png" },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = emuWidth, Cy = emuHeight }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }))
                    )
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });

        return new W.Paragraph(new W.Run(element));
    }
}
