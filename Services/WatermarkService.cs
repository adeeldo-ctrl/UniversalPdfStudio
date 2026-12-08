using System.IO;
using System.Text.Json;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public static class WatermarkService
{
    private const string MetadataInfoKey = "/UPS_Watermarks";
    private const string StreamTagKey = "/UPS_WM_ID";

    public static List<WatermarkConfig> ReadWatermarks(byte[] pdfBytes)
    {
        try
        {
            using var ms = new MemoryStream(pdfBytes);
            using var doc = PdfReader.Open(ms, PdfDocumentOpenMode.Import);
            if (!doc.Info.Elements.ContainsKey(MetadataInfoKey))
                return [];

            var json = doc.Info.Elements.GetString(MetadataInfoKey);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            return JsonSerializer.Deserialize<List<WatermarkConfig>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Non-destructively strips previously tagged watermark content streams and applies the active
    /// watermark definitions into dedicated tagged PDF content streams without modifying original content.
    /// </summary>
    public static byte[] SyncWatermarksToPdf(byte[] pdfBytes, IReadOnlyList<WatermarkConfig> watermarks, int currentPageIndex = 0, IReadOnlyCollection<int>? selectedPages = null)
    {
        PdfFontHelper.EnsureInitialized();

        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);

        // 1. Remove any previously tagged watermark streams cleanly without touching original content
        for (int p = 0; p < doc.PageCount; p++)
        {
            var page = doc.Pages[p];
            var elements = page.Contents.Elements;
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                var item = elements[i];
                PdfDictionary? dict = item is PdfReference pdfRef ? pdfRef.Value as PdfDictionary : item as PdfDictionary;
                if (dict is not null && dict.Elements.ContainsKey(StreamTagKey))
                    elements.RemoveAt(i);
            }
        }

        // 2. Apply enabled watermarks onto dedicated tagged content streams
        foreach (var wm in watermarks.Where(w => w.IsEnabled))
        {
            var targetPages = ResolveTargetPages(wm, doc.PageCount, currentPageIndex, selectedPages);
            foreach (int pageIdx in targetPages)
            {
                var page = doc.Pages[pageIdx];
                int beforeCount = page.Contents.Elements.Count;

                using (var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
                {
                    PdfEditorService.ApplyVisualTransform(gfx, page);
                    var (vw, vh) = PdfEditorService.GetVisualSize(page);
                    DrawWatermarkOnGraphics(gfx, wm, vw, vh);
                }

                // Tag all newly appended content streams with this watermark ID
                var elements = page.Contents.Elements;
                for (int i = beforeCount; i < elements.Count; i++)
                {
                    var item = elements[i];
                    PdfDictionary? dict = item is PdfReference pdfRef ? pdfRef.Value as PdfDictionary : item as PdfDictionary;
                    if (dict is not null)
                        dict.Elements[StreamTagKey] = new PdfString(wm.Id);
                }
            }
        }

        // 3. Persist watermark metadata in Document Info for future editing/removal
        if (watermarks.Count > 0)
            doc.Info.Elements[MetadataInfoKey] = new PdfString(JsonSerializer.Serialize(watermarks));
        else if (doc.Info.Elements.ContainsKey(MetadataInfoKey))
            doc.Info.Elements.Remove(MetadataInfoKey);

        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    public static List<int> ResolveTargetPages(WatermarkConfig wm, int pageCount, int currentPageIndex, IReadOnlyCollection<int>? selectedPages)
    {
        if (pageCount <= 0) return [];
        return wm.PageScope switch
        {
            WatermarkPageScope.CurrentPage => [Math.Clamp(currentPageIndex, 0, pageCount - 1)],
            WatermarkPageScope.SelectedPages => selectedPages is { Count: > 0 }
                ? selectedPages.Where(p => p >= 0 && p < pageCount).Distinct().OrderBy(p => p).ToList()
                : wm.TargetPages.Where(p => p >= 0 && p < pageCount).Distinct().OrderBy(p => p).ToList(),
            WatermarkPageScope.PageRange => PageRangeParser.Parse(wm.PageRangeText, pageCount),
            _ => Enumerable.Range(0, pageCount).ToList()
        };
    }

    private static void DrawWatermarkOnGraphics(XGraphics gfx, WatermarkConfig wm, double pageWidth, double pageHeight)
    {
        if (wm.IsImage)
        {
            var imgBytes = wm.GetImageBytes();
            if (imgBytes is not { Length: > 0 }) return;
            using var ms = new MemoryStream(imgBytes);
            using var ximg = XImage.FromStream(ms);

            double baseScale = wm.ImageScalePercent / 100.0;
            double maxDim = Math.Min(pageWidth, pageHeight) * baseScale;
            double aspect = ximg.PixelWidth > 0 && ximg.PixelHeight > 0
                ? (double)ximg.PixelWidth / ximg.PixelHeight
                : 1.0;

            double drawW = aspect >= 1 ? maxDim : maxDim * aspect;
            double drawH = aspect >= 1 ? maxDim / aspect : maxDim;

            // Note: PDFsharp draws XImage with opacity via GS alpha state on color/transparency mask or semi-transparent PNG
            // Apply opacity cleanly by pre-multiplying alpha into a PNG stream via SkiaSharp
            byte[] alphaPng = ApplyOpacityToPng(imgBytes, wm.Opacity);
            using var alphaMs = new MemoryStream(alphaPng);
            using var alphaImg = XImage.FromStream(alphaMs);

            if (wm.LayoutMode == WatermarkLayoutMode.Tiled)
            {
                double stepX = Math.Max(drawW + 24, wm.TileSpacingX);
                double stepY = Math.Max(drawH + 24, wm.TileSpacingY);
                for (double y = stepY * 0.4; y < pageHeight + drawH; y += stepY)
                {
                    for (double x = stepX * 0.4; x < pageWidth + drawW; x += stepX)
                        DrawRotatedImage(gfx, alphaImg, x, y, drawW, drawH, wm.RotationDegrees);
                }
            }
            else
            {
                var (cx, cy, angle) = ComputePlacement(wm, pageWidth, pageHeight, drawW, drawH);
                DrawRotatedImage(gfx, alphaImg, cx, cy, drawW, drawH, angle);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(wm.Text)) return;
            var font = PdfFontHelper.CreateXFont(wm.FontFamily, wm.FontSize, wm.IsBold, wm.IsItalic);
            var brush = new XSolidBrush(PdfEditorService.ParseXColor(wm.ColorHex, wm.Opacity));
            var size = gfx.MeasureString(wm.Text, font);

            if (wm.LayoutMode == WatermarkLayoutMode.Tiled)
            {
                double stepX = Math.Max(size.Width + 30, wm.TileSpacingX);
                double stepY = Math.Max(size.Height + 30, wm.TileSpacingY);
                for (double y = stepY * 0.35; y < pageHeight + size.Height; y += stepY)
                {
                    for (double x = stepX * 0.35; x < pageWidth + size.Width; x += stepX)
                        DrawRotatedText(gfx, wm.Text, font, brush, x, y, wm.RotationDegrees);
                }
            }
            else
            {
                var (cx, cy, angle) = ComputePlacement(wm, pageWidth, pageHeight, size.Width, size.Height);
                DrawRotatedText(gfx, wm.Text, font, brush, cx, cy, angle);
            }
        }
    }

    public static (double CenterX, double CenterY, double Angle) ComputePlacement(
        WatermarkConfig wm, double pageWidth, double pageHeight, double itemWidth, double itemHeight)
    {
        const double margin = 36;
        double angle = wm.LayoutMode == WatermarkLayoutMode.Diagonal && Math.Abs(wm.RotationDegrees) < 0.01
            ? -45
            : wm.RotationDegrees;

        return wm.LayoutMode switch
        {
            WatermarkLayoutMode.Diagonal => (pageWidth / 2.0 + wm.OffsetX, pageHeight / 2.0 + wm.OffsetY, angle),
            WatermarkLayoutMode.Centered => (pageWidth / 2.0 + wm.OffsetX, pageHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.TopLeft => (margin + itemWidth / 2.0 + wm.OffsetX, margin + itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.TopCenter => (pageWidth / 2.0 + wm.OffsetX, margin + itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.TopRight => (pageWidth - margin - itemWidth / 2.0 + wm.OffsetX, margin + itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.BottomLeft => (margin + itemWidth / 2.0 + wm.OffsetX, pageHeight - margin - itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.BottomCenter => (pageWidth / 2.0 + wm.OffsetX, pageHeight - margin - itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.BottomRight => (pageWidth - margin - itemWidth / 2.0 + wm.OffsetX, pageHeight - margin - itemHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            WatermarkLayoutMode.Custom => (pageWidth / 2.0 + wm.OffsetX, pageHeight / 2.0 + wm.OffsetY, wm.RotationDegrees),
            _ => (pageWidth / 2.0 + wm.OffsetX, pageHeight / 2.0 + wm.OffsetY, wm.RotationDegrees)
        };
    }

    private static void DrawRotatedText(XGraphics gfx, string text, XFont font, XBrush brush, double cx, double cy, double angleDeg)
    {
        var state = gfx.Save();
        gfx.TranslateTransform(cx, cy);
        gfx.RotateTransform(angleDeg);
        gfx.DrawString(text, font, brush, new XPoint(0, 0), XStringFormats.Center);
        gfx.Restore(state);
    }

    private static void DrawRotatedImage(XGraphics gfx, XImage img, double cx, double cy, double w, double h, double angleDeg)
    {
        var state = gfx.Save();
        gfx.TranslateTransform(cx, cy);
        gfx.RotateTransform(angleDeg);
        gfx.DrawImage(img, -w / 2.0, -h / 2.0, w, h);
        gfx.Restore(state);
    }

    private static byte[] ApplyOpacityToPng(byte[] srcBytes, double opacity)
    {
        if (opacity >= 0.99) return srcBytes;
        using var src = SkiaSharp.SKBitmap.Decode(srcBytes);
        if (src is null) return srcBytes;

        using var dst = new SkiaSharp.SKBitmap(src.Width, src.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        using (var canvas = new SkiaSharp.SKCanvas(dst))
        {
            canvas.Clear(SkiaSharp.SKColors.Transparent);
            using var paint = new SkiaSharp.SKPaint
            {
                Color = new SkiaSharp.SKColor(255, 255, 255, (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255))
            };
            canvas.DrawBitmap(src, 0, 0, paint);
        }
        using var img = SkiaSharp.SKImage.FromBitmap(dst);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
