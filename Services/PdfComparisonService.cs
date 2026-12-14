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
    Removed,
    Reordered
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
/// Local, source-preserving comparison. Text fingerprints align native-text pages, while
/// compact visual fingerprints help align scanned/image-only pages across insertions and
/// moves. The rendered diff remains the final measure of page changes.
/// </summary>
public static class PdfComparisonService
{
    private const double GapCost = 0.53;
    private const double ReorderMatchThreshold = 0.72;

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
        var originalMetas = PdfRenderService.GetPageMetas(originalPdf);
        var revisedMetas = PdfRenderService.GetPageMetas(revisedPdf);
        var originalTexts = Enumerable.Range(1, originalCount)
            .Select(page => NormalizeText(originalTextPdf.GetPage(page).Text)).ToArray();
        var revisedTexts = Enumerable.Range(1, revisedCount)
            .Select(page => NormalizeText(revisedTextPdf.GetPage(page).Text)).ToArray();
        // Textless scans need a visual fingerprint so inserted/reordered scanned pages
        // can be matched instead of relying only on their ordinal position.
        var originalVisualHashes = ComputeVisualFingerprints(originalPdf, originalTexts, cancellationToken);
        var revisedVisualHashes = ComputeVisualFingerprints(revisedPdf, revisedTexts, cancellationToken);

        var aligned = AlignPages(originalTexts, revisedTexts, originalMetas, revisedMetas,
            originalVisualHashes, revisedVisualHashes, cancellationToken);
        MatchMovedPages(aligned, originalTexts, revisedTexts, originalMetas, revisedMetas,
            originalVisualHashes, revisedVisualHashes, cancellationToken);
        aligned = aligned.OrderBy(pair => pair.OriginalIndex ?? int.MaxValue)
            .ThenBy(pair => pair.RevisedIndex ?? int.MaxValue).ToList();

        var results = new List<PdfPageComparisonResult>(aligned.Count);
        foreach (var pair in aligned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool hasOriginal = pair.OriginalIndex.HasValue;
            bool hasRevised = pair.RevisedIndex.HasValue;
            int oldIndex = pair.OriginalIndex ?? -1;
            int newIndex = pair.RevisedIndex ?? -1;

            if (!hasOriginal || !hasRevised)
            {
                string oldText = hasOriginal ? originalTexts[oldIndex] : string.Empty;
                string newText = hasRevised ? revisedTexts[newIndex] : string.Empty;
                var (added, removed) = GetTextChanges(oldText, newText);
                results.Add(new PdfPageComparisonResult(
                    hasOriginal ? oldIndex + 1 : null,
                    hasRevised ? newIndex + 1 : null,
                    hasOriginal ? PdfPageDifferenceKind.Removed : PdfPageDifferenceKind.Added,
                    100d, false, added, removed, null));
                continue;
            }

            string originalText = originalTexts[oldIndex];
            string revisedText = revisedTexts[newIndex];
            var (addedText, removedText) = GetTextChanges(originalText, revisedText);
            var oldMeta = originalMetas[oldIndex];
            var newMeta = revisedMetas[newIndex];
            bool sizeChanged = Math.Abs(oldMeta.WidthPt - newMeta.WidthPt) > 0.5 ||
                               Math.Abs(oldMeta.HeightPt - newMeta.HeightPt) > 0.5 ||
                               oldMeta.Rotation != newMeta.Rotation;

            byte[] oldPng = PdfRenderService.RenderPagePngBytes(originalPdf, oldIndex, dpi);
            byte[] newPng = PdfRenderService.RenderPagePngBytes(revisedPdf, newIndex, dpi);
            using var oldBitmap = SKBitmap.Decode(oldPng)
                ?? throw new InvalidDataException($"Could not decode original page {oldIndex + 1}.");
            using var newBitmap = SKBitmap.Decode(newPng)
                ?? throw new InvalidDataException($"Could not decode revised page {newIndex + 1}.");

            byte[] diffPng = CreateDifferenceImage(oldBitmap, newBitmap, threshold, cancellationToken, out double visualDifference);
            bool textChanged = addedText.Count > 0 || removedText.Count > 0;
            bool moved = pair.IsReordered;
            bool changed = moved || sizeChanged || visualDifference > 0.01 || textChanged;
            results.Add(new PdfPageComparisonResult(
                oldIndex + 1,
                newIndex + 1,
                moved ? PdfPageDifferenceKind.Reordered :
                    changed ? PdfPageDifferenceKind.Changed : PdfPageDifferenceKind.Unchanged,
                visualDifference, sizeChanged, addedText, removedText, diffPng));
        }

        return new PdfComparisonResult(
            originalCount,
            revisedCount,
            results.Count(page => page.Difference is PdfPageDifferenceKind.Changed or PdfPageDifferenceKind.Reordered),
            results.Count(page => page.Difference == PdfPageDifferenceKind.Added),
            results.Count(page => page.Difference == PdfPageDifferenceKind.Removed),
            results);
    }

    private static ulong?[] ComputeVisualFingerprints(
        byte[] pdfBytes,
        IReadOnlyList<string> pageTexts,
        CancellationToken cancellationToken)
    {
        var hashes = new ulong?[pageTexts.Count];
        // Reuse one fixed-size sample buffer across pages; stackalloc inside this
        // loop accumulates stack usage until the method returns on long PDFs.
        Span<double> samples = stackalloc double[64];
        for (int pageIndex = 0; pageIndex < pageTexts.Count; pageIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(pageTexts[pageIndex])) continue;

            byte[] png = PdfRenderService.RenderPagePngBytes(pdfBytes, pageIndex, 48);
            using var bitmap = SKBitmap.Decode(png)
                ?? throw new InvalidDataException($"Could not decode scanned page {pageIndex + 1} for comparison.");
            double average = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    int px = Math.Clamp((int)((x + 0.5) * bitmap.Width / 8), 0, bitmap.Width - 1);
                    int py = Math.Clamp((int)((y + 0.5) * bitmap.Height / 8), 0, bitmap.Height - 1);
                    SKColor pixel = bitmap.GetPixel(px, py);
                    double luminance = 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
                    samples[y * 8 + x] = luminance;
                    average += luminance;
                }
            }

            average /= samples.Length;
            ulong hash = 0;
            for (int i = 0; i < samples.Length; i++)
                if (samples[i] >= average) hash |= 1UL << i;
            hashes[pageIndex] = hash;
        }

        return hashes;
    }

    private static List<PagePair> AlignPages(
        string[] original,
        string[] revised,
        IReadOnlyList<(double WidthPt, double HeightPt, int Rotation)> oldMetas,
        IReadOnlyList<(double WidthPt, double HeightPt, int Rotation)> newMetas,
        ulong?[] oldVisualHashes,
        ulong?[] newVisualHashes,
        CancellationToken cancellationToken)
    {
        int m = original.Length, n = revised.Length;
        if ((long)(m + 1) * (n + 1) > 25_000_000)
            return AlignOrdinalFallback(m, n);

        // Keep only two score rows in memory; the compact byte backtrace is bounded
        // above so very large PDFs cannot allocate a quadratic double matrix.
        var step = new byte[m + 1, n + 1]; // 1=match, 2=remove, 3=add
        var previous = new double[n + 1];
        var current = new double[n + 1];
        for (int j = 1; j <= n; j++) { previous[j] = j * GapCost; step[0, j] = 3; }

        for (int i = 1; i <= m; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current[0] = i * GapCost;
            step[i, 0] = 2;
            for (int j = 1; j <= n; j++)
            {
                double similarity = PageSimilarity(original[i - 1], revised[j - 1],
                    oldMetas[i - 1], newMetas[j - 1], i - 1 == j - 1,
                    oldVisualHashes[i - 1], newVisualHashes[j - 1]);
                double matchCost = previous[j - 1] + (1.08 - similarity);
                double removeCost = previous[j] + GapCost;
                double addCost = current[j - 1] + GapCost;
                if (matchCost <= removeCost && matchCost <= addCost)
                {
                    current[j] = matchCost; step[i, j] = 1;
                }
                else if (removeCost <= addCost)
                {
                    current[j] = removeCost; step[i, j] = 2;
                }
                else
                {
                    current[j] = addCost; step[i, j] = 3;
                }
            }

            (previous, current) = (current, previous);
        }

        var pairs = new List<PagePair>();
        int x = m, y = n;
        while (x > 0 || y > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte action = step[x, y];
            if (x > 0 && y > 0 && action == 1)
            {
                pairs.Add(new PagePair(x - 1, y - 1, false)); x--; y--;
            }
            else if (x > 0 && (y == 0 || action == 2))
            {
                pairs.Add(new PagePair(x - 1, null, false)); x--;
            }
            else
            {
                pairs.Add(new PagePair(null, y - 1, false)); y--;
            }
        }

        pairs.Reverse();
        // Textless pages cannot be fingerprinted reliably. Keep same-position scan pages
        // paired when both documents have equal page counts, rather than reporting all as add/remove.
        if (original.Length == revised.Length)
        {
            var pairedOld = pairs.Where(p => p.OriginalIndex.HasValue).Select(p => p.OriginalIndex!.Value).ToHashSet();
            var pairedNew = pairs.Where(p => p.RevisedIndex.HasValue).Select(p => p.RevisedIndex!.Value).ToHashSet();
            for (int i = 0; i < original.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(original[i]) && string.IsNullOrWhiteSpace(revised[i]) &&
                    !pairedOld.Contains(i) && !pairedNew.Contains(i))
                {
                    pairs.Add(new PagePair(i, i, false));
                }
            }
        }
        return pairs;
    }

    private static List<PagePair> AlignOrdinalFallback(int originalCount, int revisedCount)
    {
        var fallback = new List<PagePair>(Math.Max(originalCount, revisedCount));
        int total = Math.Max(originalCount, revisedCount);
        for (int index = 0; index < total; index++)
        {
            bool hasOld = index < originalCount;
            bool hasNew = index < revisedCount;
            fallback.Add(new PagePair(hasOld ? index : null, hasNew ? index : null, false));
        }
        return fallback;
    }

    private static void MatchMovedPages(
        List<PagePair> pairs,
        string[] original,
        string[] revised,
        IReadOnlyList<(double WidthPt, double HeightPt, int Rotation)> oldMetas,
        IReadOnlyList<(double WidthPt, double HeightPt, int Rotation)> newMetas,
        ulong?[] oldVisualHashes,
        ulong?[] newVisualHashes,
        CancellationToken cancellationToken)
    {
        var removed = pairs.Where(p => p.OriginalIndex.HasValue && !p.RevisedIndex.HasValue).ToList();
        var added = pairs.Where(p => !p.OriginalIndex.HasValue && p.RevisedIndex.HasValue).ToList();
        foreach (var oldPair in removed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int oldIndex = oldPair.OriginalIndex!.Value;
            var best = added.Select(candidate =>
                (Pair: candidate, Score: PageSimilarity(original[oldIndex], revised[candidate.RevisedIndex!.Value],
                    oldMetas[oldIndex], newMetas[candidate.RevisedIndex.Value], false,
                    oldVisualHashes[oldIndex], newVisualHashes[candidate.RevisedIndex.Value])))
                .OrderByDescending(item => item.Score).FirstOrDefault();
            if (best.Pair is null || best.Score < ReorderMatchThreshold) continue;
            pairs.Remove(oldPair);
            pairs.Remove(best.Pair);
            pairs.Add(new PagePair(oldIndex, best.Pair.RevisedIndex, true));
            added.Remove(best.Pair);
        }
    }

    private static double PageSimilarity(
        string original,
        string revised,
        (double WidthPt, double HeightPt, int Rotation) oldMeta,
        (double WidthPt, double HeightPt, int Rotation) newMeta,
        bool sameOrdinal,
        ulong? oldVisualHash,
        ulong? newVisualHash)
    {
        var oldWords = original.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        var newWords = revised.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        double textScore;
        if (oldWords.Count == 0 && newWords.Count == 0)
        {
            if (oldVisualHash.HasValue && newVisualHash.HasValue)
            {
                int differingBits = System.Numerics.BitOperations.PopCount(oldVisualHash.Value ^ newVisualHash.Value);
                textScore = 1d - differingBits / 64d;
            }
            else
            {
                textScore = sameOrdinal ? 0.72 : 0.05;
            }
        }
        else if (oldWords.Count == 0 || newWords.Count == 0)
            textScore = 0;
        else
            textScore = oldWords.Intersect(newWords, StringComparer.Ordinal).Count() /
                        (double)oldWords.Union(newWords, StringComparer.Ordinal).Count();

        double oldRatio = oldMeta.WidthPt / Math.Max(1, oldMeta.HeightPt);
        double newRatio = newMeta.WidthPt / Math.Max(1, newMeta.HeightPt);
        double geometry = Math.Clamp(1 - Math.Abs(oldRatio - newRatio), 0, 1) * 0.08;
        return Math.Clamp(textScore * 0.92 + geometry, 0, 1);
    }

    private sealed record PagePair(int? OriginalIndex, int? RevisedIndex, bool IsReordered);

    private static byte[] CreateDifferenceImage(
        SKBitmap original,
        SKBitmap revised,
        byte threshold,
        CancellationToken cancellationToken,
        out double differencePercent)
    {
        // Normalize each page into a shared canvas while preserving aspect ratio. This
        // prevents a page-size change from shifting all pixels and inflating the diff.
        int width = Math.Max(original.Width, revised.Width);
        int height = Math.Max(original.Height, revised.Height);
        using var normalizedOld = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var normalizedNew = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        DrawContained(normalizedOld, original);
        DrawContained(normalizedNew, revised);
        using var output = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        int different = 0;
        int compared = checked(width * height);
        using (var canvas = new SKCanvas(output)) { canvas.Clear(SKColors.White); canvas.Flush(); }

        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                SKColor a = normalizedOld.GetPixel(x, y);
                SKColor b = normalizedNew.GetPixel(x, y);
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

    private static void DrawContained(SKBitmap destination, SKBitmap source)
    {
        using var canvas = new SKCanvas(destination);
        canvas.Clear(SKColors.White);
        float scale = Math.Min(destination.Width / (float)source.Width, destination.Height / (float)source.Height);
        float width = source.Width * scale;
        float height = source.Height * scale;
        float left = (destination.Width - width) / 2;
        float top = (destination.Height - height) / 2;
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawBitmap(source, new SKRect(left, top, left + width, top + height), paint);
        canvas.Flush();
    }

    private static string NormalizeText(string text) =>
        string.Join(" ", text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static (IReadOnlyList<string> Added, IReadOnlyList<string> Removed) GetTextChanges(
        string original,
        string revised)
    {
        var oldWords = original.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var newWords = revised.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // A bounded LCS diff preserves word order and repeated occurrences. For very
        // large text pages, fall back to the bounded multiset comparison rather than
        // allocating an unbounded quadratic matrix.
        if ((long)oldWords.Length * newWords.Length > 2_000_000)
            return GetMultisetTextChanges(oldWords, newWords);

        var lengths = new int[oldWords.Length + 1, newWords.Length + 1];
        for (int i = oldWords.Length - 1; i >= 0; i--)
        {
            for (int j = newWords.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = string.Equals(oldWords[i], newWords[j], StringComparison.Ordinal)
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var added = new List<string>();
        var removed = new List<string>();
        int oldIndex = 0;
        int newIndex = 0;
        while (oldIndex < oldWords.Length && newIndex < newWords.Length &&
               added.Count + removed.Count < 1000)
        {
            if (string.Equals(oldWords[oldIndex], newWords[newIndex], StringComparison.Ordinal))
            {
                oldIndex++;
                newIndex++;
            }
            else if (lengths[oldIndex + 1, newIndex] >= lengths[oldIndex, newIndex + 1])
            {
                removed.Add(oldWords[oldIndex++]);
            }
            else
            {
                added.Add(newWords[newIndex++]);
            }
        }

        while (oldIndex < oldWords.Length && removed.Count + added.Count < 1000)
            removed.Add(oldWords[oldIndex++]);
        while (newIndex < newWords.Length && removed.Count + added.Count < 1000)
            added.Add(newWords[newIndex++]);

        return (added, removed);
    }

    private static (IReadOnlyList<string> Added, IReadOnlyList<string> Removed) GetMultisetTextChanges(
        IReadOnlyList<string> oldWords,
        IReadOnlyList<string> newWords)
    {
        var oldCounts = oldWords.GroupBy(word => word, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var newCounts = newWords.GroupBy(word => word, StringComparer.Ordinal)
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