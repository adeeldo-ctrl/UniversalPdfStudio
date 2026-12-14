using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Infrastructure;

namespace UniversalPdfStudio.Services;

public static class PdfEditorService
{
public sealed record ExtractedPdfImage(string FilePath, int PageNumber, int ImageNumber, int Width, int Height, string Format);

    public static IReadOnlyList<ExtractedPdfImage> ExtractImages(byte[] pdfBytes, string outputDirectory)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("The active PDF is empty.");
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("Choose an output folder.", nameof(outputDirectory));

        Directory.CreateDirectory(outputDirectory);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = UglyToad.PdfPig.PdfDocument.Open(input);
        var extracted = new List<ExtractedPdfImage>();
        const int maxImageBytes = 100 * 1024 * 1024;

        try
        {
            foreach (var page in document.GetPages())
            {
                int imageNumber = 0;
            foreach (var image in page.GetImages())
            {
                imageNumber++;
                byte[] bytes;
                string extension;
                string format;
                if (image.TryGetPng(out var png) && png is { Length: > 0 })
                {
                    bytes = png;
                    extension = ".png";
                    format = "PNG";
                }
                else
                {
                    bytes = image.RawBytes.ToArray();
                    if (bytes.Length < 3 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
                        continue; // Do not mislabel undecoded PDF pixel streams as image files.
                    extension = ".jpg";
                    format = "JPEG";
                }

                if (bytes.Length > maxImageBytes)
                    throw new InvalidDataException($"Image {imageNumber} on page {page.Number} exceeds the 100 MB extraction limit.");

                string fileName = $"page_{page.Number:D3}_image_{imageNumber:D3}{extension}";
                string path = ReserveUniqueExtractedImagePath(outputDirectory, fileName);
                try
                {
                    // Preserve any image already present in the destination folder.
                    // The atomic writer replaces only this job's zero-byte reservation
                    // after the complete image bytes have been flushed and verified.
                    AtomicFileWriter.WriteAllBytesAsync(path, bytes).GetAwaiter().GetResult();
                    extracted.Add(new ExtractedPdfImage(path, page.Number, imageNumber,
                        image.WidthInSamples, image.HeightInSamples, format));
                }
                catch
                {
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length == 0)
                            File.Delete(path);
                    }
                    catch
                    {
                        // Preserve the original extraction failure.
                    }
                    throw;
                }
            }
            }
        }
        catch
        {
            // A multi-image extraction is one user operation. If a later image fails,
            // remove only files successfully created by this run; earlier user files
            // and files from previous extractions are never touched.
            foreach (var createdImage in extracted)
            {
                try
                {
                    if (File.Exists(createdImage.FilePath))
                        File.Delete(createdImage.FilePath);
                }
                catch
                {
                    // Preserve the original extraction exception.
                }
            }
            throw;
        }

        return extracted;
    }

    private static string ReserveUniqueExtractedImagePath(string outputDirectory, string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int suffix = 1; suffix < 10000; suffix++)
        {
            string candidateName = suffix == 1
                ? fileName
                : $"{name} ({suffix}){extension}";
            string candidate = Path.Combine(outputDirectory, candidateName);
            try
            {
                using var reservation = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // A prior extraction or another process owns this name; try the next.
            }
        }

        throw new IOException("Could not reserve a unique filename for the extracted image.");
    }

    public static byte[] CreateBlankPdf(double widthPt = 612, double heightPt = 792)
    {
        PdfFontHelper.EnsureInitialized();
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(widthPt);
        page.Height = XUnit.FromPoint(heightPt);
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    public static byte[] InsertBlankPage(byte[] pdfBytes, int insertAtIndex, double widthPt = 612, double heightPt = 792)
    {
        PdfFontHelper.EnsureInitialized();
        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);
        var page = new PdfPage
        {
            Width = XUnit.FromPoint(widthPt),
            Height = XUnit.FromPoint(heightPt)
        };
        int idx = Math.Clamp(insertAtIndex, 0, doc.PageCount);
        doc.Pages.Insert(idx, page);
        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] RotatePage(byte[] pdfBytes, int pageIndex, int deltaDegrees)
    {
        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);
        if (pageIndex >= 0 && pageIndex < doc.PageCount)
        {
            var page = doc.Pages[pageIndex];
            page.Rotate = ((page.Rotate + deltaDegrees) % 360 + 360) % 360;
        }
        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    /// <summary>Rotates a validated set of pages in one document pass.</summary>
    public static byte[] RotatePages(byte[] pdfBytes, IReadOnlyCollection<int> pageIndices, int deltaDegrees)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (deltaDegrees % 90 != 0)
            throw new ArgumentOutOfRangeException(nameof(deltaDegrees), "Page rotation must be a multiple of 90 degrees.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var indices = pageIndices.Distinct().Order().ToArray();
        if (indices.Length == 0 || indices.Any(index => index < 0 || index >= document.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices), "Select at least one valid page.");

        foreach (int index in indices)
        {
            var page = document.Pages[index];
            page.Rotate = ((page.Rotate + deltaDegrees) % 360 + 360) % 360;
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Changes the physical page dimensions while keeping existing PDF coordinates unchanged.
    /// Enlarging adds page area; shrinking may clip content outside the new page bounds.
    /// Existing content is never scaled or distorted.
    /// </summary>
    public static byte[] ResizePagesPreserveContent(byte[] pdfBytes, IReadOnlyCollection<int> pageIndices,
        double widthPoints, double heightPoints)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (!double.IsFinite(widthPoints) || !double.IsFinite(heightPoints) ||
            widthPoints <= 0 || heightPoints <= 0 || widthPoints > 14400 || heightPoints > 14400)
            throw new ArgumentOutOfRangeException(nameof(widthPoints),
                "Page dimensions must be positive finite values no larger than 14,400 points.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var indices = pageIndices.Distinct().Order().ToList();
        if (indices.Count == 0 || indices.Any(index => index < 0 || index >= document.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices), "Select at least one valid page.");

        // MediaBox is an inheritable page-tree entry. Materialize each page's
        // original value locally before resizing, otherwise changing an inherited
        // value can unintentionally resize sibling pages that were not selected.
        foreach (var page in document.Pages)
        {
            var inheritedBox = page.MediaBox;
            // Use a fresh rectangle object for each page. Reusing the inherited
            // PdfRectangle instance can leave pages sharing the same mutable PDF array.
            page.Elements["/MediaBox"] = new PdfRectangle(
                new XPoint(inheritedBox.X1, inheritedBox.Y1),
                new XPoint(inheritedBox.X2, inheritedBox.Y2));
        }

        foreach (int index in indices)
        {
            var page = document.Pages[index];
            // Keep the original lower-left coordinate origin so existing page content
            // remains in the same PDF coordinate space, including PDFs with offset boxes.
            double originX = page.MediaBox.X1;
            double originY = page.MediaBox.Y1;
            page.MediaBox = new PdfRectangle(
                new XPoint(originX, originY),
                new XPoint(originX + widthPoints, originY + heightPoints));
            // Do not materialize a CropBox when the source relied on the PDF default.
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Scales page content to a target page size. Fit preserves all content with possible margins;
    /// Fill covers the target page and clips overflow. Pages with annotations or rotation are rejected
    /// because their independent coordinate systems require separate transformation handling.
    /// </summary>
    public static byte[] ResizePagesWithContentTransform(byte[] pdfBytes,
        IReadOnlyCollection<int> pageIndices, double widthPoints, double heightPoints, bool fill)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (!double.IsFinite(widthPoints) || !double.IsFinite(heightPoints) ||
            widthPoints <= 0 || heightPoints <= 0 || widthPoints > 14400 || heightPoints > 14400)
            throw new ArgumentOutOfRangeException(nameof(widthPoints),
                "Page dimensions must be positive finite values no larger than 14,400 points.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var indices = pageIndices.Distinct().Order().ToArray();
        if (indices.Length == 0 || indices.Any(index => index < 0 || index >= document.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices), "Select at least one valid page.");

        foreach (int index in indices)
        {
            var page = document.Pages[index];
            if (page.Rotate != 0)
                throw new InvalidOperationException($"Page {index + 1} is rotated. Reset its rotation before using Fit or Fill.");
            if (page.Annotations.Count > 0)
                throw new InvalidOperationException($"Page {index + 1} contains annotations or form fields. Flatten or remove them before using Fit or Fill.");

            var sourceBox = page.CropBox;
            double sourceWidth = sourceBox.Width;
            double sourceHeight = sourceBox.Height;
            if (!double.IsFinite(sourceWidth) || !double.IsFinite(sourceHeight) || sourceWidth <= 0 || sourceHeight <= 0)
            {
                sourceBox = page.MediaBox;
                sourceWidth = sourceBox.Width;
                sourceHeight = sourceBox.Height;
            }
            if (!double.IsFinite(sourceWidth) || !double.IsFinite(sourceHeight) || sourceWidth <= 0 || sourceHeight <= 0)
                throw new InvalidDataException($"Page {index + 1} has invalid page dimensions.");

            double scaleX = widthPoints / sourceWidth;
            double scaleY = heightPoints / sourceHeight;
            double scale = fill ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);
            double translateX = (widthPoints - sourceWidth * scale) / 2d - sourceBox.X1 * scale;
            double translateY = (heightPoints - sourceHeight * scale) / 2d - sourceBox.Y1 * scale;
            string matrix = string.Join(" ", new[] { scale, 0d, 0d, scale, translateX, translateY }
                .Select(value => value.ToString("0.########", CultureInfo.InvariantCulture)));

            var opening = page.Contents.PrependContent();
            opening.CreateStream(Encoding.ASCII.GetBytes($"q\n{matrix} cm\n"));
            var closing = page.Contents.AppendContent();
            closing.CreateStream(Encoding.ASCII.GetBytes("\nQ\n"));

            page.MediaBox = new PdfRectangle(new XPoint(0, 0), new XPoint(widthPoints, heightPoints));
            page.CropBox = page.MediaBox;
            page.Elements.Remove("/ArtBox");
            page.Elements.Remove("/BleedBox");
            page.Elements.Remove("/TrimBox");
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Applies a non-destructive PDF page CropBox to the requested pages.
    /// The underlying MediaBox and page content remain intact and can be restored by clearing the CropBox.
    /// Margins are measured in PDF points from the visible page edges.
    /// </summary>
    public static byte[] CropPages(byte[] pdfBytes, IReadOnlyCollection<int> pageIndices,
        double left, double top, double right, double bottom)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (new[] { left, top, right, bottom }.Any(value => !double.IsFinite(value) || value < 0))
            throw new ArgumentOutOfRangeException(nameof(left), "Crop margins must be finite, non-negative point values.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var indices = pageIndices.Distinct().Order().ToList();
        if (indices.Count == 0 || indices.Any(index => index < 0 || index >= document.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices), "Select at least one valid page.");

        foreach (int index in indices)
        {
            var page = document.Pages[index];
            // Use the current visible box so repeated crops are cumulative and
            // pages with non-zero MediaBox origins remain correctly positioned.
            var visibleBox = page.CropBox;
            double width = visibleBox.Width;
            double height = visibleBox.Height;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            {
                visibleBox = page.MediaBox;
                width = visibleBox.Width;
                height = visibleBox.Height;
            }
            if (left + right >= width || top + bottom >= height)
                throw new ArgumentException($"Crop margins leave no visible content on page {index + 1}.");

            // PDF page coordinates use a bottom-left origin.
            page.CropBox = new PdfRectangle(
                new XPoint(visibleBox.X1 + left, visibleBox.Y1 + bottom),
                new XPoint(visibleBox.X2 - right, visibleBox.Y2 - top));
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Restores the selected pages' visible area to their full MediaBox.
    /// This does not alter or discard any page content.
    /// </summary>
    public static byte[] ResetCropPages(byte[] pdfBytes, IReadOnlyCollection<int> pageIndices)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var indices = pageIndices.Distinct().Order().ToList();
        if (indices.Count == 0 || indices.Any(index => index < 0 || index >= document.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices), "Select at least one valid page.");

        foreach (int index in indices)
        {
            var page = document.Pages[index];
            page.CropBox = page.MediaBox;
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    public static byte[] DeletePages(byte[] pdfBytes, IReadOnlyCollection<int> pageIndices)
    {
        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);
        if (doc.PageCount <= pageIndices.Count)
            throw new InvalidOperationException("Cannot delete all pages from a PDF document.");

        foreach (int idx in pageIndices.Distinct().OrderByDescending(x => x))
        {
            if (idx >= 0 && idx < doc.PageCount)
                doc.Pages.RemoveAt(idx);
        }
        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] ReorderPage(byte[] pdfBytes, int fromIndex, int toIndex)
    {
        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);
        if (fromIndex < 0 || fromIndex >= doc.PageCount || toIndex < 0 || toIndex >= doc.PageCount || fromIndex == toIndex)
            return pdfBytes;

        doc.Pages.MovePage(fromIndex, toIndex);
        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] ReorderPages(byte[] pdfBytes, IReadOnlyList<int> pageOrder)
    {
        using var input = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        if (pageOrder.Count != doc.PageCount ||
            pageOrder.Distinct().Count() != doc.PageCount ||
            pageOrder.Any(index => index < 0 || index >= doc.PageCount))
            throw new ArgumentException("Page order must contain every source page exactly once.", nameof(pageOrder));

        // Move pages inside the original document so document-level metadata,
        // bookmarks, and other catalog entries are not discarded by re-import.
        var currentOrder = Enumerable.Range(0, doc.PageCount).ToList();
        for (int targetIndex = 0; targetIndex < pageOrder.Count; targetIndex++)
        {
            int currentIndex = currentOrder.IndexOf(pageOrder[targetIndex]);
            if (currentIndex == targetIndex) continue;
            doc.Pages.MovePage(currentIndex, targetIndex);
            int movedPage = currentOrder[currentIndex];
            currentOrder.RemoveAt(currentIndex);
            currentOrder.Insert(targetIndex, movedPage);
        }

        using var outputStream = new MemoryStream();
        doc.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] DuplicatePage(byte[] pdfBytes, int sourceIndex)
    {
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        if (sourceIndex < 0 || sourceIndex >= source.PageCount)
            throw new ArgumentOutOfRangeException(nameof(sourceIndex));

        using var output = new PdfDocument();
        for (int i = 0; i < source.PageCount; i++)
        {
            output.AddPage(source.Pages[i]);
            if (i == sourceIndex) output.AddPage(source.Pages[i]);
        }

        using var outputStream = new MemoryStream();
        output.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] InsertPageFromPdf(byte[] destinationPdf, byte[] sourcePdf, int sourcePageIndex, int insertAtIndex)
    {
        using var destinationStream = new MemoryStream(destinationPdf, writable: false);
        using var sourceStream = new MemoryStream(sourcePdf, writable: false);
        using var destination = PdfReader.Open(destinationStream, PdfDocumentOpenMode.Import);
        using var source = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Import);
        if (sourcePageIndex < 0 || sourcePageIndex >= source.PageCount)
            throw new ArgumentOutOfRangeException(nameof(sourcePageIndex));

        int insertAt = Math.Clamp(insertAtIndex, 0, destination.PageCount);
        using var output = new PdfDocument();
        for (int i = 0; i <= destination.PageCount; i++)
        {
            if (i == insertAt) output.AddPage(source.Pages[sourcePageIndex]);
            if (i < destination.PageCount) output.AddPage(destination.Pages[i]);
        }

        using var outputStream = new MemoryStream();
        output.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] InsertPdfPages(byte[] destinationPdf, byte[] sourcePdf, int insertAtIndex)
    {
        using var destinationStream = new MemoryStream(destinationPdf, writable: false);
        using var sourceStream = new MemoryStream(sourcePdf, writable: false);
        using var destination = PdfReader.Open(destinationStream, PdfDocumentOpenMode.Import);
        using var source = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Import);
        int insertAt = Math.Clamp(insertAtIndex, 0, destination.PageCount);

        using var output = new PdfDocument();
        for (int i = 0; i <= destination.PageCount; i++)
        {
            if (i == insertAt)
                for (int sourceIndex = 0; sourceIndex < source.PageCount; sourceIndex++)
                    output.AddPage(source.Pages[sourceIndex]);
            if (i < destination.PageCount)
                output.AddPage(destination.Pages[i]);
        }

        using var outputStream = new MemoryStream();
        output.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] ReplacePagesFromPdf(byte[] destinationPdf, byte[] sourcePdf, IReadOnlyList<int> targetPageIndices, IReadOnlyList<int> sourcePageIndices)
    {
        ArgumentNullException.ThrowIfNull(destinationPdf);
        ArgumentNullException.ThrowIfNull(sourcePdf);
        ArgumentNullException.ThrowIfNull(targetPageIndices);
        ArgumentNullException.ThrowIfNull(sourcePageIndices);
        if (targetPageIndices.Count == 0 || targetPageIndices.Count != sourcePageIndices.Count)
            throw new ArgumentException("Target and replacement ranges must contain the same non-zero number of pages.");

        using var destinationStream = new MemoryStream(destinationPdf, writable: false);
        using var sourceStream = new MemoryStream(sourcePdf, writable: false);
        using var destination = PdfReader.Open(destinationStream, PdfDocumentOpenMode.Import);
        using var source = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Import);

        var targets = targetPageIndices.Distinct().Order().ToList();
        var replacements = sourcePageIndices.Distinct().Order().ToList();
        if (targets.Count != targetPageIndices.Count || replacements.Count != sourcePageIndices.Count ||
            targets.Any(index => index < 0 || index >= destination.PageCount) ||
            replacements.Any(index => index < 0 || index >= source.PageCount))
            throw new ArgumentOutOfRangeException(nameof(targetPageIndices), "One or more selected pages are outside the PDF.");

        var replacementByTarget = targets.Zip(replacements).ToDictionary(pair => pair.First, pair => pair.Second);
        using var output = new PdfDocument();
        for (int index = 0; index < destination.PageCount; index++)
            output.AddPage(replacementByTarget.TryGetValue(index, out int sourceIndex)
                ? source.Pages[sourceIndex]
                : destination.Pages[index]);

        using var outputStream = new MemoryStream();
        output.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] ReplacePageFromPdf(byte[] destinationPdf, byte[] sourcePdf, int targetPageIndex, int sourcePageIndex)
    {
        using var destinationStream = new MemoryStream(destinationPdf, writable: false);
        using var sourceStream = new MemoryStream(sourcePdf, writable: false);
        using var destination = PdfReader.Open(destinationStream, PdfDocumentOpenMode.Import);
        using var source = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Import);
        if (targetPageIndex < 0 || targetPageIndex >= destination.PageCount)
            throw new ArgumentOutOfRangeException(nameof(targetPageIndex));
        if (sourcePageIndex < 0 || sourcePageIndex >= source.PageCount)
            throw new ArgumentOutOfRangeException(nameof(sourcePageIndex));

        using var output = new PdfDocument();
        for (int i = 0; i < destination.PageCount; i++)
            output.AddPage(i == targetPageIndex ? source.Pages[sourcePageIndex] : destination.Pages[i]);

        using var outputStream = new MemoryStream();
        output.Save(outputStream, false);
        return outputStream.ToArray();
    }

    public static byte[] ExtractPages(byte[] pdfBytes, IReadOnlyList<int> pageIndices)
    {
        using var inMs = new MemoryStream(pdfBytes);
        using var src = PdfReader.Open(inMs, PdfDocumentOpenMode.Import);
        using var dest = new PdfDocument();
        foreach (int idx in pageIndices)
        {
            if (idx >= 0 && idx < src.PageCount)
                dest.AddPage(src.Pages[idx]);
        }
        if (dest.PageCount == 0)
            throw new InvalidOperationException("No valid pages selected for extraction.");

        using var outMs = new MemoryStream();
        dest.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] MergePdfs(IReadOnlyList<byte[]> pdfByteList)
    {
        using var dest = new PdfDocument();
        foreach (var bytes in pdfByteList)
        {
            using var ms = new MemoryStream(bytes);
            using var src = PdfReader.Open(ms, PdfDocumentOpenMode.Import);
            for (int i = 0; i < src.PageCount; i++)
                dest.AddPage(src.Pages[i]);
        }
        using var outMs = new MemoryStream();
        dest.Save(outMs, false);
        return outMs.ToArray();
    }

    public static List<string> SplitPdfAdvanced(
        byte[] pdfBytes,
        string outputDir,
        string baseName,
        int pagesPerSplit,
        double maxFileSizeMb,
        bool splitAtBookmarks)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        Directory.CreateDirectory(outputDir);

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        if (source.PageCount == 0)
            throw new InvalidDataException("The source PDF has no pages.");

        List<List<int>> groups;
        if (splitAtBookmarks)
        {
            var bookmarkStarts = source.Outlines
                .Cast<PdfOutline>()
                .Select(outline => FindPageIndex(source, outline.DestinationPage))
                .Where(index => index >= 0)
                .Distinct()
                .Order()
                .ToList();
            if (bookmarkStarts.Count == 0)
                throw new InvalidOperationException("No top-level PDF bookmarks with page destinations were found. Choose page-count or file-size splitting instead.");

            var starts = new SortedSet<int> { 0 };
            foreach (int index in bookmarkStarts)
                starts.Add(index);
            var orderedStarts = starts.ToList();
            groups = new List<List<int>>();
            for (int i = 0; i < orderedStarts.Count; i++)
            {
                int start = orderedStarts[i];
                int end = i + 1 < orderedStarts.Count ? orderedStarts[i + 1] : source.PageCount;
                if (end > start)
                    groups.Add(Enumerable.Range(start, end - start).ToList());
            }
        }
        else if (maxFileSizeMb > 0)
        {
            long maxBytes = checked((long)(maxFileSizeMb * 1024d * 1024d));
            groups = [];
            var current = new List<int>();
            for (int pageIndex = 0; pageIndex < source.PageCount; pageIndex++)
            {
                var candidate = current.Append(pageIndex).ToList();
                using var candidateDocument = new PdfDocument();
                foreach (int index in candidate)
                    candidateDocument.AddPage(source.Pages[index]);
                using var candidateStream = new MemoryStream();
                candidateDocument.Save(candidateStream, false);

                if (current.Count > 0 && candidateStream.Length > maxBytes)
                {
                    groups.Add(current);
                    current = [pageIndex];
                }
                else
                {
                    current = candidate;
                }
            }
            if (current.Count > 0)
                groups.Add(current);
        }
        else
        {
            int step = Math.Max(1, pagesPerSplit);
            groups = Enumerable.Range(0, (source.PageCount + step - 1) / step)
                .Select(part => Enumerable.Range(part * step, Math.Min(step, source.PageCount - part * step)).ToList())
                .ToList();
        }

        var createdFiles = new List<string>();
        int partNumber = 1;
        foreach (var group in groups)
        {
            using var destination = new PdfDocument();
            var pageMap = new Dictionary<int, PdfPage>();
            foreach (int sourceIndex in group)
                pageMap[sourceIndex] = destination.AddPage(source.Pages[sourceIndex]);

            CopySplitBookmarks(source.Outlines, destination.Outlines, source, pageMap);
            string path = Path.Combine(outputDir, $"{baseName}_part{partNumber++}.pdf");
            destination.Save(path);
            createdFiles.Add(path);
        }

        return createdFiles;
    }

    private static int FindPageIndex(PdfDocument document, PdfPage? page)
    {
        if (page is null) return -1;
        for (int index = 0; index < document.PageCount; index++)
            if (ReferenceEquals(document.Pages[index], page))
                return index;
        return -1;
    }

    private static void CopySplitBookmarks(
        PdfOutlineCollection sourceOutlines,
        PdfOutlineCollection destinationOutlines,
        PdfDocument source,
        IReadOnlyDictionary<int, PdfPage> pageMap)
    {
        foreach (PdfOutline outline in sourceOutlines)
        {
            int sourcePageIndex = FindPageIndex(source, outline.DestinationPage);
            PdfOutlineCollection childDestination = destinationOutlines;
            if (pageMap.TryGetValue(sourcePageIndex, out var destinationPage))
            {
                var copied = destinationOutlines.Add(outline.Title, destinationPage, outline.Opened);
                childDestination = copied.Outlines;
            }

            if (outline.Outlines.Count > 0)
                CopySplitBookmarks(outline.Outlines, childDestination, source, pageMap);
        }
    }

    public static List<string> SplitPdf(byte[] pdfBytes, string outputDir, string baseName, int pagesPerSplit, List<List<int>>? customGroups = null)
    {
        Directory.CreateDirectory(outputDir);
        var createdFiles = new List<string>();
        using var inMs = new MemoryStream(pdfBytes);
        using var src = PdfReader.Open(inMs, PdfDocumentOpenMode.Import);

        if (customGroups is { Count: > 0 })
        {
            int part = 1;
            foreach (var group in customGroups)
            {
                using var dest = new PdfDocument();
                foreach (int idx in group)
                {
                    if (idx >= 0 && idx < src.PageCount)
                        dest.AddPage(src.Pages[idx]);
                }
                if (dest.PageCount == 0) continue;
                string path = Path.Combine(outputDir, $"{baseName}_part{part++}.pdf");
                dest.Save(path);
                createdFiles.Add(path);
            }
            return createdFiles;
        }

        int step = Math.Max(1, pagesPerSplit);
        int fileNum = 1;
        for (int start = 0; start < src.PageCount; start += step)
        {
            using var dest = new PdfDocument();
            int end = Math.Min(src.PageCount, start + step);
            for (int i = start; i < end; i++)
                dest.AddPage(src.Pages[i]);
            string path = Path.Combine(outputDir, $"{baseName}_part{fileNum++}.pdf");
            dest.Save(path);
            createdFiles.Add(path);
        }
        return createdFiles;
    }

    public static byte[] BakeAnnotations(byte[] pdfBytes, IReadOnlyList<PageAnnotation> annotations)
    {
        if (annotations.Count == 0) return pdfBytes;
        PdfFontHelper.EnsureInitialized();

        // Route native text edits through the existing searchable cover-and-redraw
        // path. PDFium's page-content regeneration can subtly alter the coordinates
        // of unrelated text objects even when only one page object is transformed.
        // The geometry-only PDFium path failed the neighbour-position regressions,
        // so do not use it for persisted edits until it can preserve untouched glyphs.
        var effectiveAnnotations = annotations.Select(annotation =>
        {
            if (!annotation.IsNativePdfTextEdit)
                return annotation;

            var replacement = annotation.Clone();
            replacement.IsNativePdfTextEdit = false;
            replacement.PdfiumObjectIndex = -1;
            return replacement;
        }).ToList();

        var nativeTextEdits = effectiveAnnotations.Where(a => a.IsNativePdfTextEdit).ToList();
        if (nativeTextEdits.Count > 0)
            pdfBytes = PdfiumTextEditingService.ApplyEdits(pdfBytes, nativeTextEdits);

        // A geometry-only native edit is already a complete PDFium document edit.
        // Do not round-trip it through PdfSharp: saving an otherwise untouched
        // document rewrites existing page content streams and can shift unrelated
        // glyph coordinates even though those text objects were never edited.
        if (effectiveAnnotations.All(annotation => annotation.IsNativePdfTextEdit))
            return pdfBytes;

        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);

        foreach (var group in effectiveAnnotations.GroupBy(a => a.PageIndex))
        {
            if (group.Key < 0 || group.Key >= doc.PageCount) continue;
            var page = doc.Pages[group.Key];

            var coveredTextBoxes = group
                .Where(a => a.Type == AnnotationType.EditedText && !a.IsNativePdfTextEdit && a.OriginalBounds is not null)
                .Select(a => a.OriginalBounds!)
                .ToList();
            if (coveredTextBoxes.Count > 0)
                StripReplacedTextFromPageStreams(page, coveredTextBoxes);

            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            ApplyVisualTransform(gfx, page);

            foreach (var ann in group.Where(a => !a.IsNativePdfTextEdit))
                DrawAnnotation(gfx, ann);
        }

        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    public static void ApplyVisualTransform(XGraphics gfx, PdfPage page)
    {
        int rot = ((page.Rotate % 360) + 360) % 360;
        double rawW = page.Width.Point;
        double rawH = page.Height.Point;

        switch (rot)
        {
            case 90:
                gfx.TranslateTransform(0, rawH);
                gfx.RotateTransform(-90);
                break;
            case 180:
                gfx.TranslateTransform(rawW, rawH);
                gfx.RotateTransform(180);
                break;
            case 270:
                gfx.TranslateTransform(rawW, 0);
                gfx.RotateTransform(90);
                break;
        }
    }

    public static (double VisualWidth, double VisualHeight) GetVisualSize(PdfPage page)
    {
        int rot = ((page.Rotate % 360) + 360) % 360;
        return rot is 90 or 270
            ? (page.Height.Point, page.Width.Point)
            : (page.Width.Point, page.Height.Point);
    }

    private static void DrawAnnotation(XGraphics gfx, PageAnnotation ann)
    {
        // Cover original bounds cleanly when editing/deleting existing PDF content
        if (!ann.IsNativePdfTextEdit && ann.OriginalBounds is { } orig &&
            ann.Type is AnnotationType.EditedText or AnnotationType.EditedImage)
        {
            var bgColor = ParseXColor(ann.BackgroundColorHex, 1.0);
            gfx.DrawRectangle(new XSolidBrush(bgColor), orig.X - 1, orig.Y - 1, orig.Width + 2, orig.Height + 2);
            if (ann.IsDeletedReplacement) return;
        }

        // Keep the replacement cover aligned with the original PDF content, then
        // rotate only the replacement artwork around its own center.
        var annotationState = gfx.Save();
        if (Math.Abs(ann.RotationDegrees) > 0.01)
        {
            gfx.TranslateTransform(ann.X + ann.Width / 2, ann.Y + ann.Height / 2);
            gfx.RotateTransform(ann.RotationDegrees);
            gfx.TranslateTransform(-(ann.X + ann.Width / 2), -(ann.Y + ann.Height / 2));
        }

        switch (ann.Type)
        {
            case AnnotationType.Stamp:
            {
                var stampColor = ParseXColor(ann.ColorHex, ann.Opacity);
                var stampPen = new XPen(stampColor, ann.StrokeThickness);
                gfx.DrawRectangle(stampPen, ann.X, ann.Y, ann.Width, ann.Height);
                var stampFont = PdfFontHelper.CreateXFont("Arial", ann.FontSize, true, false);
                gfx.DrawString(ann.Text, stampFont, new XSolidBrush(stampColor),
                    new XRect(ann.X + 3, ann.Y + 2, Math.Max(10, ann.Width - 6), Math.Max(10, ann.Height - 4)),
                    XStringFormats.Center);
                break;
            }

            case AnnotationType.StickyNote:
            {
                var noteBackground = ParseXColor(ann.BackgroundColorHex, 1.0);
                var noteBorder = new XPen(XColor.FromArgb(255, 202, 138, 4), 0.8);
                gfx.DrawRectangle(noteBorder, new XSolidBrush(noteBackground), ann.X, ann.Y, ann.Width, ann.Height);
                var noteFont = PdfFontHelper.CreateXFont(ann.FontFamily, ann.FontSize, ann.IsBold, ann.IsItalic);
                var noteBrush = new XSolidBrush(ParseXColor(ann.ColorHex, ann.Opacity));
                var noteLines = ann.Text.Replace("\r\n", "\n").Split('\n');
                double noteY = ann.Y + 8;
                foreach (var line in noteLines)
                {
                    gfx.DrawString(line, noteFont, noteBrush,
                        new XRect(ann.X + 8, noteY, Math.Max(10, ann.Width - 16), ann.FontSize * 1.3),
                        XStringFormats.TopLeft);
                    noteY += ann.FontSize * 1.3;
                }
                break;
            }

            case AnnotationType.AddedText:
            case AnnotationType.EditedText:
            {
                if (string.IsNullOrEmpty(ann.Text)) break;
                // Edited text must stay inside its explicit box. In particular, a long
                // replacement must never paint over neighbouring PDF objects. The user
                // can enlarge the box deliberately with its resize handle when needed.
                var textState = gfx.Save();
                if (ann.Type == AnnotationType.EditedText)
                    gfx.IntersectClip(new XRect(ann.X, ann.Y, Math.Max(1, ann.Width), Math.Max(1, ann.Height)));

                var font = PdfFontHelper.CreateXFont(ann.FontFamily, ann.FontSize, ann.IsBold, ann.IsItalic);
                var brush = new XSolidBrush(ParseXColor(ann.ColorHex, ann.Opacity));
                var lines = ann.Text.Replace("\r\n", "\n").Split('\n');
                double lineHeight = ann.FontSize * 1.25;
                double y = ann.Y;

                var format = ann.TextAlign switch
                {
                    TextAlignMode.Center => XStringFormats.TopCenter,
                    TextAlignMode.Right => XStringFormats.TopRight,
                    _ => XStringFormats.TopLeft
                };

                foreach (var line in lines)
                {
                    // Existing PDF text bounds are already measured to the glyph edge.
                    // Added text retains its small inset; edited text must start at the
                    // original X coordinate or every saved replacement shifts right.
                    double textInset = ann.Type == AnnotationType.EditedText ? 0 : 2;
                    if (ann.Type == AnnotationType.EditedText)
                    {
                        // Edited-text Y is the top of the measured source bounds, while
                        // XPoint is a baseline anchor. Use the same baseline for every
                        // alignment; XRect TopLeft/TopCenter/TopRight applies font-metric
                        // padding that can move replacement glyphs vertically.
                        double lineWidth = gfx.MeasureString(line, font).Width;
                        double alignedX = ann.TextAlign switch
                        {
                            TextAlignMode.Center => ann.X + (ann.Width - lineWidth) / 2,
                            TextAlignMode.Right => ann.X + ann.Width - lineWidth,
                            _ => ann.X + textInset
                        };
                        gfx.DrawString(line, font, brush, new XPoint(alignedX, y + ann.FontSize));
                    }
                    else
                    {
                        var layout = new XRect(ann.X + textInset, y,
                            Math.Max(1, ann.Width - textInset * 2), lineHeight);
                        gfx.DrawString(line, font, brush, layout, format);
                    }
                    y += lineHeight;
                }

                gfx.Restore(textState);
                break;
            }

            case AnnotationType.AddedImage:
            case AnnotationType.EditedImage:
            case AnnotationType.Signature:
            {
                if (ann.ImageBytes is not { Length: > 0 }) break;
                using var ms = new MemoryStream(ann.ImageBytes);
                using var ximg = XImage.FromStream(ms);
                gfx.DrawImage(ximg, ann.X, ann.Y, ann.Width, ann.Height);
                break;
            }

            case AnnotationType.Ink:
            {
                if (ann.InkPoints.Count < 2) break;
                var pen = new XPen(ParseXColor(ann.ColorHex, ann.Opacity), ann.StrokeThickness)
                {
                    LineCap = XLineCap.Round
                };
                for (int i = 1; i < ann.InkPoints.Count; i++)
                {
                    var previous = ann.InkPoints[i - 1];
                    var current = ann.InkPoints[i];
                    gfx.DrawLine(pen, ann.X + previous.X * ann.Width, ann.Y + previous.Y * ann.Height,
                        ann.X + current.X * ann.Width, ann.Y + current.Y * ann.Height);
                }
                break;
            }

            case AnnotationType.Highlight:
            {
                var fill = ParseXColor(ann.ColorHex, Math.Min(0.45, ann.Opacity));
                gfx.DrawRectangle(new XSolidBrush(fill), ann.X, ann.Y, ann.Width, ann.Height);
                break;
            }

            case AnnotationType.ShapeRect:
            {
                var pen = new XPen(ParseXColor(ann.ColorHex, ann.Opacity), ann.StrokeThickness);
                var fill = ParseOptionalBrush(ann.FillColorHex, ann.Opacity);
                if (fill is not null)
                    gfx.DrawRectangle(pen, fill, ann.X, ann.Y, ann.Width, ann.Height);
                else
                    gfx.DrawRectangle(pen, ann.X, ann.Y, ann.Width, ann.Height);
                break;
            }

            case AnnotationType.ShapeEllipse:
            {
                var pen = new XPen(ParseXColor(ann.ColorHex, ann.Opacity), ann.StrokeThickness);
                var fill = ParseOptionalBrush(ann.FillColorHex, ann.Opacity);
                if (fill is not null)
                    gfx.DrawEllipse(pen, fill, ann.X, ann.Y, ann.Width, ann.Height);
                else
                    gfx.DrawEllipse(pen, ann.X, ann.Y, ann.Width, ann.Height);
                break;
            }

            case AnnotationType.Underline:
            case AnnotationType.Strikeout:
            case AnnotationType.ShapeLine:
            {
                var pen = new XPen(ParseXColor(ann.ColorHex, ann.Opacity), ann.StrokeThickness);
                gfx.DrawLine(pen, ann.X, ann.Y, ann.X + ann.Width, ann.Y + ann.Height);
                break;
            }

            case AnnotationType.ShapeArrow:
            {
                var color = ParseXColor(ann.ColorHex, ann.Opacity);
                var pen = new XPen(color, ann.StrokeThickness);
                double x1 = ann.X, y1 = ann.Y, x2 = ann.X + ann.Width, y2 = ann.Y + ann.Height;
                gfx.DrawLine(pen, x1, y1, x2, y2);

                double angle = Math.Atan2(y2 - y1, x2 - x1);
                double headLen = Math.Max(10, ann.StrokeThickness * 4.0);
                double spread = Math.PI / 6.5;
                var p1 = new XPoint(x2 - headLen * Math.Cos(angle - spread), y2 - headLen * Math.Sin(angle - spread));
                var p2 = new XPoint(x2 - headLen * Math.Cos(angle + spread), y2 - headLen * Math.Sin(angle + spread));
                gfx.DrawPolygon(new XSolidBrush(color), [new XPoint(x2, y2), p1, p2], XFillMode.Winding);
                break;
            }
        }

        gfx.Restore(annotationState);
    }

    public enum PdfPageNumberPosition
    {
        TopLeft,
        TopCenter,
        TopRight,
        BottomLeft,
        BottomCenter,
        BottomRight
    }

    public static byte[] AddPageNumbers(
        byte[] pdfBytes,
        string prefix,
        string suffix,
        string headerText,
        string footerText,
        int startingNumber,
        int digitWidth,
        bool includeTotalPages,
        double fontSize,
        PdfPageNumberPosition position)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0) throw new ArgumentException("The PDF is empty.", nameof(pdfBytes));
        if (startingNumber < 0) throw new ArgumentOutOfRangeException(nameof(startingNumber));
        if (digitWidth is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(digitWidth));
        if (fontSize is < 5 or > 48) throw new ArgumentOutOfRangeException(nameof(fontSize));

        PdfFontHelper.EnsureInitialized();
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        int totalPages = document.PageCount;

        for (int index = 0; index < totalPages; index++)
        {
            var page = document.Pages[index];
            using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            ApplyVisualTransform(graphics, page);
            var (visualWidth, visualHeight) = GetVisualSize(page);
            string number = ((long)startingNumber + index).ToString("D" + digitWidth, CultureInfo.InvariantCulture);
            string label = (prefix ?? string.Empty) + number + (includeTotalPages
                ? " / " + totalPages.ToString(CultureInfo.InvariantCulture)
                : string.Empty) + (suffix ?? string.Empty);

            double margin = Math.Min(22, Math.Max(4, visualWidth * 0.05));
            double boxWidth = Math.Min(240, Math.Max(20, visualWidth - margin * 2));
            const double boxHeight = 26;
            double x = position switch
            {
                PdfPageNumberPosition.TopLeft or PdfPageNumberPosition.BottomLeft => margin,
                PdfPageNumberPosition.TopRight or PdfPageNumberPosition.BottomRight => visualWidth - margin - boxWidth,
                _ => (visualWidth - boxWidth) / 2
            };
            double y = position switch
            {
                PdfPageNumberPosition.TopLeft or PdfPageNumberPosition.TopCenter or PdfPageNumberPosition.TopRight => margin,
                _ => visualHeight - margin - boxHeight
            };

            var font = PdfFontHelper.CreateXFont("Arial", fontSize, false, false);
            if (!string.IsNullOrWhiteSpace(headerText))
                graphics.DrawString(headerText, font, XBrushes.DimGray,
                    new XRect(margin, margin, Math.Max(20, visualWidth - margin * 2), boxHeight),
                    XStringFormats.TopLeft);
            if (!string.IsNullOrWhiteSpace(footerText))
                graphics.DrawString(footerText, font, XBrushes.DimGray,
                    new XRect(margin, visualHeight - margin - boxHeight,
                        Math.Max(20, visualWidth - margin * 2), boxHeight),
                    XStringFormats.BottomLeft);
            graphics.DrawString(label, font, XBrushes.DimGray,
                new XRect(x, y, boxWidth, boxHeight), XStringFormats.Center);
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    public static byte[] CompressPdf(byte[] pdfBytes, UniversalPdfStudio.Models.CompressionLevel level)
    {
        using var inMs = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);

        doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
        doc.Options.CompressContentStreams = true;
        doc.Options.NoCompression = false;
        doc.Options.UseFlateDecoderForJpegImages = PdfUseFlateDecoderForJpegImages.Never;

        if (level != UniversalPdfStudio.Models.CompressionLevel.Low)
        {
            int jpegQuality = level == UniversalPdfStudio.Models.CompressionLevel.Medium ? 70 : 42;
            double scale = level == UniversalPdfStudio.Models.CompressionLevel.Medium ? 0.85 : 0.60;
            RecompressEmbeddedJpegs(doc, jpegQuality, scale);
        }

        // Deflate uncompressed content streams
        foreach (var obj in doc.Internals.GetAllObjects())
        {
            if (obj is PdfDictionary dict && dict.Stream is { Value.Length: > 128 } stream &&
                !dict.Elements.ContainsKey("/Filter") &&
                dict.Elements.GetName("/Subtype") != "/Image")
            {
                byte[] compressed = DeflateZlib(stream.Value);
                if (compressed.Length < stream.Value.Length)
                {
                    stream.Value = compressed;
                    dict.Elements["/Filter"] = new PdfName("/FlateDecode");
                }
            }
        }

        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        return outMs.ToArray();
    }

    private static void RecompressEmbeddedJpegs(PdfDocument doc, int quality, double scale)
    {
        foreach (var obj in doc.Internals.GetAllObjects())
        {
            if (obj is not PdfDictionary dict) continue;
            if (dict.Elements.GetName("/Subtype") != "/Image") continue;
            if (dict.Elements.GetBoolean("/ImageMask")) continue;
            if (dict.Elements.ContainsKey("/SMask")) continue;

            var filter = dict.Elements.GetName("/Filter");
            if (filter != "/DCTDecode" || dict.Stream?.Value is not { Length: > 8192 } raw)
                continue;

            try
            {
                using var skBmp = SKBitmap.Decode(raw);
                if (skBmp is null || skBmp.Width < 120 || skBmp.Height < 120) continue;

                int newW = Math.Max(64, (int)Math.Round(skBmp.Width * scale));
                int newH = Math.Max(64, (int)Math.Round(skBmp.Height * scale));
                using var resized = scale < 0.99
                    ? skBmp.Resize(new SKImageInfo(newW, newH), SKSamplingOptions.Default)
                    : skBmp;
                if (resized is null) continue;

                using var img = SKImage.FromBitmap(resized);
                using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, quality);
                byte[] candidate = encoded.ToArray();

                if (candidate.Length < raw.Length * 0.92)
                {
                    dict.Stream.Value = candidate;
                    dict.Elements["/Width"] = new PdfInteger(resized.Width);
                    dict.Elements["/Height"] = new PdfInteger(resized.Height);
                    dict.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
                    dict.Elements["/BitsPerComponent"] = new PdfInteger(8);
                    dict.Elements["/Filter"] = new PdfName("/DCTDecode");
                    dict.Elements["/Length"] = new PdfInteger(candidate.Length);
                }
            }
            catch
            {
                // Keep original stream untouched if decode/re-encode fails
            }
        }
    }

    private static byte[] DeflateZlib(byte[] input)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(input, 0, input.Length);
        return ms.ToArray();
    }

    public static XColor ParseXColor(string hex, double opacity = 1.0)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return XColor.FromArgb((byte)(opacity * 255), 0, 0, 0);

        var h = hex.Trim().TrimStart('#');
        byte a = 255, r = 0, g = 0, b = 0;

        if (h.Length == 6 &&
            byte.TryParse(h[0..2], NumberStyles.HexNumber, null, out r) &&
            byte.TryParse(h[2..4], NumberStyles.HexNumber, null, out g) &&
            byte.TryParse(h[4..6], NumberStyles.HexNumber, null, out b))
        {
            a = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        }
        else if (h.Length == 8 &&
                 byte.TryParse(h[0..2], NumberStyles.HexNumber, null, out a) &&
                 byte.TryParse(h[2..4], NumberStyles.HexNumber, null, out r) &&
                 byte.TryParse(h[4..6], NumberStyles.HexNumber, null, out g) &&
                 byte.TryParse(h[6..8], NumberStyles.HexNumber, null, out b))
        {
            a = (byte)Math.Clamp(Math.Round(a * opacity), 0, 255);
        }

        return XColor.FromArgb(a, r, g, b);
    }

    private static XBrush? ParseOptionalBrush(string hex, double opacity)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var color = ParseXColor(hex, opacity);
        return color.A == 0 ? null : new XSolidBrush(color);
    }

    private readonly record struct PdfMatrix2D(double A, double B, double C, double D, double E, double F)
    {
        public static readonly PdfMatrix2D Identity = new(1, 0, 0, 1, 0, 0);

        public static PdfMatrix2D Multiply(PdfMatrix2D m1, PdfMatrix2D m2) => new(
            m1.A * m2.A + m1.B * m2.C,
            m1.A * m2.B + m1.B * m2.D,
            m1.C * m2.A + m1.D * m2.C,
            m1.C * m2.B + m1.D * m2.D,
            m1.E * m2.A + m1.F * m2.C + m2.E,
            m1.E * m2.B + m1.F * m2.D + m2.F);
    }

    private static void StripReplacedTextFromPageStreams(PdfPage page, List<RectPt> coveredBoxes)
    {
        double rawW = page.Width.Point;
        double rawH = page.Height.Point;
        int rot = ((page.Rotate % 360) + 360) % 360;

        foreach (var item in page.Contents.Elements)
        {
            PdfDictionary? dict = item is PdfReference pdfRef ? pdfRef.Value as PdfDictionary : item as PdfDictionary;
            if (dict?.Stream is null) continue;
            if (dict.Elements.ContainsKey("/UPS_WM_ID")) continue; // Never alter watermark streams

            try
            {
                byte[] raw = dict.Stream.UnfilteredValue;
                if (raw is not { Length: > 0 }) continue;
                var seq = ContentReader.ReadContent(raw);
                if (seq is null || seq.Count == 0) continue;

                var ctmStack = new Stack<PdfMatrix2D>();
                var ctm = PdfMatrix2D.Identity;
                var tm = PdfMatrix2D.Identity;
                var tlm = PdfMatrix2D.Identity;
                double leading = 0;
                bool modified = false;
                var kept = new CSequence();

                foreach (var obj in seq)
                {
                    if (obj is not COperator op)
                    {
                        kept.Add(obj);
                        continue;
                    }

                    string name = op.OpCode.Name;
                    switch (name)
                    {
                        case "q":
                            ctmStack.Push(ctm);
                            kept.Add(op);
                            break;
                        case "Q":
                            if (ctmStack.Count > 0) ctm = ctmStack.Pop();
                            kept.Add(op);
                            break;
                        case "cm":
                            if (TryReadMatrix(op, out var cm))
                                ctm = PdfMatrix2D.Multiply(cm, ctm);
                            kept.Add(op);
                            break;
                        case "BT":
                            tm = PdfMatrix2D.Identity;
                            tlm = PdfMatrix2D.Identity;
                            kept.Add(op);
                            break;
                        case "Tm":
                            if (TryReadMatrix(op, out var newTm))
                            {
                                tm = newTm;
                                tlm = newTm;
                            }
                            kept.Add(op);
                            break;
                        case "Td":
                            if (TryReadTwo(op, out double tx, out double ty))
                            {
                                tlm = PdfMatrix2D.Multiply(new PdfMatrix2D(1, 0, 0, 1, tx, ty), tlm);
                                tm = tlm;
                            }
                            kept.Add(op);
                            break;
                        case "TD":
                            if (TryReadTwo(op, out double tx2, out double ty2))
                            {
                                leading = -ty2;
                                tlm = PdfMatrix2D.Multiply(new PdfMatrix2D(1, 0, 0, 1, tx2, ty2), tlm);
                                tm = tlm;
                            }
                            kept.Add(op);
                            break;
                        case "TL":
                            if (op.Operands.Count >= 1 && TryGetDouble(op.Operands[0], out double tl))
                                leading = tl;
                            kept.Add(op);
                            break;
                        case "T*":
                            tlm = PdfMatrix2D.Multiply(new PdfMatrix2D(1, 0, 0, 1, 0, -leading), tlm);
                            tm = tlm;
                            kept.Add(op);
                            break;
                        case "Tj":
                        case "TJ":
                        case "'":
                        case "\"":
                        {
                            if (name is "'" or "\"")
                            {
                                tlm = PdfMatrix2D.Multiply(new PdfMatrix2D(1, 0, 0, 1, 0, -leading), tlm);
                                tm = tlm;
                            }

                            var full = PdfMatrix2D.Multiply(tm, ctm);
                            var (vx, vy) = PdfPointToVisualTopLeft(full.E, full.F, rawW, rawH, rot);
                            bool insideCovered = coveredBoxes.Any(b =>
                                vx >= b.X - 8 && vx <= b.X + b.Width + 8 &&
                                vy >= b.Y - 6 && vy <= b.Y + b.Height + 6);

                            if (insideCovered)
                                modified = true;
                            else
                                kept.Add(op);
                            break;
                        }
                        default:
                            kept.Add(op);
                            break;
                    }
                }

                if (modified)
                {
                    dict.Stream.Value = kept.ToContent();
                    if (dict.Elements.ContainsKey("/Filter")) dict.Elements.Remove("/Filter");
                    if (dict.Elements.ContainsKey("/DecodeParms")) dict.Elements.Remove("/DecodeParms");
                }
            }
            catch
            {
                // Preserve stream intact if content parsing encounters unsupported syntax
            }
        }
    }

    private static (double Vx, double Vy) PdfPointToVisualTopLeft(double px, double py, double rawW, double rawH, int rot) => rot switch
    {
        90 => (rawH - py, px),
        180 => (rawW - px, py),
        270 => (py, rawW - px),
        _ => (px, rawH - py)
    };

    private static bool TryReadMatrix(COperator op, out PdfMatrix2D m)
    {
        m = PdfMatrix2D.Identity;
        if (op.Operands.Count < 6) return false;
        if (TryGetDouble(op.Operands[0], out double a) &&
            TryGetDouble(op.Operands[1], out double b) &&
            TryGetDouble(op.Operands[2], out double c) &&
            TryGetDouble(op.Operands[3], out double d) &&
            TryGetDouble(op.Operands[4], out double e) &&
            TryGetDouble(op.Operands[5], out double f))
        {
            m = new PdfMatrix2D(a, b, c, d, e, f);
            return true;
        }
        return false;
    }

    private static bool TryReadTwo(COperator op, out double x, out double y)
    {
        x = y = 0;
        if (op.Operands.Count < 2) return false;
        return TryGetDouble(op.Operands[0], out x) && TryGetDouble(op.Operands[1], out y);
    }

    private static bool TryGetDouble(CObject obj, out double val)
    {
        switch (obj)
        {
            case CReal r: val = r.Value; return true;
            case CInteger i: val = i.Value; return true;
            default: val = 0; return false;
        }
    }
}
