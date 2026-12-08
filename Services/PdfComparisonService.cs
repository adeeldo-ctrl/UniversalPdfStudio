using System.IO;
using System.Linq;
using SkiaSharp;
using UglyToad.PdfPig;

namespace UniversalPdfStudio.Services;

public enum PdfPageDifferenceKind
{
    Unchanged,
    Changed,
    Added,
    Removed
}

public sealed record PdfPageComparisonResult(
    int? OriginalPageNumber,
    int? RevisedPageNumber,
    PdfPageDifferenceKind Difference,
    double VisualDifferencePercent,
    bool PageSizeChanged,
    IReadOnlyList<string> AddedText,
    IReadOnlyList<string> RemovedText,
    byte[]? DifferenceImagePng);

public sealed record PdfComparisonResult(
    int OriginalPageCount,
    int RevisedPageCount,
    int ChangedPageCount,
    int AddedPageCount,
    int RemovedPageCount,
    IReadOnlyList<PdfPageComparisonResult> Pages);

/// <summary>
/// Local, source-preserving comparison of two PDF documents.
/// Page alignment is ordinal in this first version; inserted/reordered page matching
/// is intentionally left to a later fingerprint-based alignment layer.
/// </summary>
public static class PdfComparisonService
{
    public static Task<PdfComparisonResult> CompareAsync(
        byte[] originalPdf,
        byte[] revisedPdf,
        int renderDpi = 110,
        byte pixelThreshold = 28,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originalPdf);
        ArgumentNullException.ThrowIfNull(revisedPdf);
        if (originalPdf.Length == 0 || revisedPdf.Length == 0)
            throw new ArgumentException("Both PDF files must contain data.");
        if (renderDpi is < 36 or > 300)
            throw new ArgumentOutOfRangeException(nameof(renderDpi), "Comparison resolution must be between 36 and 300 DPI.");

        return Task.Run(() => CompareCore(
            originalPdf, revisedPdf, renderDpi, pixelThreshold, cancellationToken), cancellationToken);
    }

    private static PdfComparisonResult CompareCore(
        byte[] originalPdf,
        byte[] revisedPdf,
        int dpi,
        byte threshold,
        CancellationToken cancellationToken)
    {
        using var originalTextPdf = PdfDocument.Open(originalPdf);
        using var revisedTextPdf = PdfDocument.Open(revisedPdf);

        int originalCount = originalTextPdf.NumberOfPages;
        int revisedCount = revisedTextPdf.NumberOfPages;
        var originalPageMetas = PdfRenderService.GetPageMetas(originalPdf);
        var revisedPageMetas = PdfRenderService.GetPageMetas(revisedPdf);
        int total = Math.Max(originalCount, revisedCount);
        var results = new List<PdfPageComparisonResult>(total);

        for (int index = 0; index < total; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool hasOriginal = index < originalCount;
            bool hasRevised = index < revisedCount;
            string oldText = hasOriginal ? NormalizeText(originalTextPdf.GetPage(index + 1).Text) : string.Empty;
            string newText = hasRevised ? NormalizeText(revisedTextPdf.GetPage(index + 1).Text) : string.Empty;
            var (added, removed) = GetTextChanges(oldText, newText);

            if (!hasOriginal || !hasRevised)
            {
                results.Add(new PdfPageComparisonResult(
                    hasOriginal ? index + 1 : null,
                    hasRevised ? index + 1 : null,
                    hasOriginal ? PdfPageDifferenceKind.Removed : PdfPageDifferenceKind.Added,
                    100d,
                    false,
                    added,
                    removed,
                    null));
                continue;
            }

            byte[] originalPng = PdfRenderService.RenderPagePngBytes(originalPdf, index, dpi);
            byte[] revisedPng = PdfRenderService.RenderPagePngBytes(revisedPdf, index, dpi);
            using var oldBitmap = SKBitmap.Decode(originalPng)
                ?? throw new InvalidDataException($"Could not decode original page {index + 1}.");
            using var newBitmap = SKBitmap.Decode(revisedPng)
                ?? throw new InvalidDataException($"Could not decode revised page {index + 1}.");

            var oldMeta = originalPageMetas[index];
            var newMeta = revisedPageMetas[index];
            bool sizeChanged = Math.Abs(oldMeta.WidthPt - newMeta.WidthPt) > 0.5 ||
                               Math.Abs(oldMeta.HeightPt - newMeta.HeightPt) > 0.5 ||
                               oldMeta.Rotation != newMeta.Rotation;
            byte[] diffPng = CreateDifferenceImage(oldBitmap, newBitmap, threshold, out double differencePercent);
            bool textChanged = added.Count > 0 || removed.Count > 0;
            bool changed = sizeChanged || differencePercent > 0.01 || textChanged;

            results.Add(new PdfPageComparisonResult(
                index + 1,
                index + 1,
                changed ? PdfPageDifferenceKind.Changed : PdfPageDifferenceKind.Unchanged,
                differencePercent,
                sizeChanged,
                added,
                removed,
                diffPng));
        }

        return new PdfComparisonResult(
            originalCount,
            revisedCount,
            results.Count(page => page.Difference == PdfPageDifferenceKind.Changed),
            results.Count(page => page.Difference == PdfPageDifferenceKind.Added),
            results.Count(page => page.Difference == PdfPageDifferenceKind.Removed),
            results);
    }

    private static byte[] CreateDifferenceImage(
        SKBitmap original,
        SKBitmap revised,
        byte threshold,
        out double differencePercent)
    {
        int width = Math.Max(original.Width, revised.Width);
        int height = Math.Max(original.Height, revised.Height);
        using var output = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        int different = 0;
        int compared = checked(width * height);

        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(SKColors.White);
            canvas.Flush();
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                SKColor a = x < original.Width && y < original.Height
                    ? original.GetPixel(x, y) : SKColors.White;
                SKColor b = x < revised.Width && y < revised.Height
                    ? revised.GetPixel(x, y) : SKColors.White;

                int delta = Math.Max(
                    Math.Max(Math.Abs(a.Red - b.Red), Math.Abs(a.Green - b.Green)),
                    Math.Max(Math.Abs(a.Blue - b.Blue), Math.Abs(a.Alpha - b.Alpha)));

                if (delta <= threshold) continue;
                different++;
                output.SetPixel(x, y, new SKColor(235, 45, 55, 210));
            }
        }

        differencePercent = compared == 0 ? 0 : different * 100d / compared;
        using var encoded = output.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static string NormalizeText(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static (IReadOnlyList<string> Added, IReadOnlyList<string> Removed) GetTextChanges(
        string original,
        string revised)
    {
        var oldCounts = original.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(word => word, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var newCounts = revised.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(word => word, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var added = newCounts.SelectMany(pair =>
                Enumerable.Repeat(pair.Key, Math.Max(0, pair.Value - oldCounts.GetValueOrDefault(pair.Key))))
            .Take(500).ToList();
        var removed = oldCounts.SelectMany(pair =>
                Enumerable.Repeat(pair.Key, Math.Max(0, pair.Value - newCounts.GetValueOrDefault(pair.Key))))
            .Take(500).ToList();

        return (added, removed);
    }
}
