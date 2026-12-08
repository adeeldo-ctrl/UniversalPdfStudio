using System.IO;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace UniversalPdfStudio.Services;

public static class OcrService
{
    public static IReadOnlyList<string> GetAvailableLanguages() =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    public static async Task<(byte[] SearchablePdfBytes, string ExtractedText, int RecognizedWordCount)> RunOcrAsync(
        byte[] pdfBytes,
        IReadOnlyList<int> pageIndices,
        string? languageTag = null,
        int renderDpi = 240,
        string? fontFamily = null)
    {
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
        double ptPerPixel = 72.0 / renderDpi;

        foreach (int pageIdx in pageIndices.Distinct().OrderBy(x => x))
        {
            if (pageIdx < 0 || pageIdx >= doc.PageCount) continue;

            byte[] pngBytes = await Task.Run(() => PdfRenderService.RenderPagePngBytes(pdfBytes, pageIdx, renderDpi));
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(pngBytes.AsBufferFromBytes());
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var ocrResult = await engine.RecognizeAsync(softwareBitmap);

            sb.AppendLine($"--- Page {pageIdx + 1} ---");
            sb.AppendLine(ocrResult.Text);
            sb.AppendLine();

            var page = doc.Pages[pageIdx];
            // Prepend invisible searchable text layer behind the scanned page content
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Prepend);
            PdfEditorService.ApplyVisualTransform(gfx, page);
            var invisibleBrush = new XSolidBrush(XColor.FromArgb(1, 0, 0, 0));
            string selectedFontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily.Trim();

            foreach (var line in ocrResult.Lines)
            {
                foreach (var word in line.Words)
                {
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;
                    totalWords++;
                    double x = word.BoundingRect.X * ptPerPixel;
                    double y = word.BoundingRect.Y * ptPerPixel;
                    double h = Math.Max(6, word.BoundingRect.Height * ptPerPixel);
                    double fontSize = Math.Clamp(h * 0.85, 6, 72);
                    var font = PdfFontHelper.CreateXFont(selectedFontFamily, fontSize, false, false);
                    gfx.DrawString(word.Text, font, invisibleBrush, new XPoint(x, y + fontSize));
                }
            }
        }

        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return (outMs.ToArray(), sb.ToString().Trim(), totalWords);
    }

    private static IBuffer AsBufferFromBytes(this byte[] bytes) =>
        System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes);
}
