using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace UniversalPdfStudio.Services;

public sealed record PdfBookmarkInfo(string Title, int PageNumber, int Depth);

/// <summary>
/// Reads and updates standard PDF document outlines (bookmarks).
/// Action-based and named-destination outlines are reported as unsupported when
/// PDFsharp cannot resolve them to a page in the current document.
/// </summary>
public static class PdfBookmarkService
{
    public static IReadOnlyList<PdfBookmarkInfo> List(byte[] pdfBytes)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0) throw new InvalidDataException("The PDF is empty.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var result = new List<PdfBookmarkInfo>();
        int visited = 0;
        AddItems(document.Outlines, document, result, 0, ref visited);
        return result;
    }

    public static byte[] Add(byte[] pdfBytes, string title, int pageNumber)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        string safeTitle = (title ?? string.Empty).Trim();
        if (safeTitle.Length == 0) throw new ArgumentException("Enter a bookmark title.", nameof(title));
        if (safeTitle.Length > 512) throw new ArgumentOutOfRangeException(nameof(title), "Bookmark titles are limited to 512 characters.");
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        if (pageNumber < 1 || pageNumber > document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber), "Choose a page in the document.");
        document.Outlines.Add(safeTitle, document.Pages[pageNumber - 1], true);
        return Save(document);
    }

    public static byte[] Rename(byte[] pdfBytes, IReadOnlyList<int> rootBookmarkPath, string title)
    {
        ArgumentNullException.ThrowIfNull(rootBookmarkPath);
        string safeTitle = (title ?? string.Empty).Trim();
        if (safeTitle.Length == 0) throw new ArgumentException("Enter a bookmark title.", nameof(title));
        if (safeTitle.Length > 512) throw new ArgumentOutOfRangeException(nameof(title), "Bookmark titles are limited to 512 characters.");
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        PdfOutline item = Find(document.Outlines, rootBookmarkPath);
        item.Title = safeTitle;
        return Save(document);
    }

    public static byte[] Remove(byte[] pdfBytes, IReadOnlyList<int> rootBookmarkPath)
    {
        ArgumentNullException.ThrowIfNull(rootBookmarkPath);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        if (rootBookmarkPath.Count == 0)
            throw new ArgumentException("Choose a bookmark.", nameof(rootBookmarkPath));
        var collection = document.Outlines;
        for (int depth = 0; depth < rootBookmarkPath.Count - 1; depth++)
        {
            int index = rootBookmarkPath[depth];
            if (index < 0 || index >= collection.Count)
                throw new ArgumentOutOfRangeException(nameof(rootBookmarkPath), "The selected bookmark no longer exists.");
            collection = collection[index].Outlines;
        }
        int target = rootBookmarkPath[^1];
        if (target < 0 || target >= collection.Count)
            throw new ArgumentOutOfRangeException(nameof(rootBookmarkPath), "The selected bookmark no longer exists.");
        collection.RemoveAt(target);
        return Save(document);
    }

    private static PdfOutline Find(PdfOutlineCollection roots, IReadOnlyList<int> path)
    {
        if (path.Count == 0) throw new ArgumentException("Choose a bookmark.", nameof(path));
        var collection = roots;
        PdfOutline? item = null;
        foreach (int index in path)
        {
            if (index < 0 || index >= collection.Count)
                throw new ArgumentOutOfRangeException(nameof(path), "The selected bookmark no longer exists.");
            item = collection[index];
            collection = item.Outlines;
        }
        return item!;
    }

    private static void AddItems(
        PdfOutlineCollection collection,
        PdfDocument document,
        List<PdfBookmarkInfo> output,
        int depth,
        ref int visited)
    {
        if (depth > 32 || visited >= 10000) return;
        for (int i = 0; i < collection.Count && visited < 10000; i++)
        {
            visited++;
            var item = collection[i];
            int pageNumber = 0;
            if (item.DestinationPage is not null)
            {
                for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
                {
                    if (ReferenceEquals(document.Pages[pageIndex].Elements, item.DestinationPage.Elements))
                    {
                        pageNumber = pageIndex + 1;
                        break;
                    }
                }
            }
            output.Add(new PdfBookmarkInfo(item.Title, pageNumber, depth));
            if (item.HasChildren)
                AddItems(item.Outlines, document, output, depth + 1, ref visited);
        }
    }

    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }
}
