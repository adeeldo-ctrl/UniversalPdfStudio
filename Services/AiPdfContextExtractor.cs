using System.Text;
using UglyToad.PdfPig;

namespace UniversalPdfStudio.Services;

public sealed record AiPdfContextResult(
    string Text,
    string Scope,
    int TotalPages,
    IReadOnlyList<int> IncludedPages,
    bool IsTruncated);

/// <summary>
/// Extracts a bounded, text-only snapshot of PDF pages for an explicitly opted-in AI request.
/// It never performs OCR or sends images; scanned pages without a text layer remain empty.
/// </summary>
public static class AiPdfContextExtractor
{
    public static AiPdfContextResult Extract(
        byte[] pdfBytes,
        int currentPageNumber,
        int maxPages = 12,
        int maxCharacters = 24000,
        int maxCharactersPerPage = 4000)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            return new AiPdfContextResult(string.Empty, "No PDF content was available.", 0, Array.Empty<int>(), false);

        maxPages = Math.Clamp(maxPages, 1, 12);
        maxCharacters = Math.Clamp(maxCharacters, 1000, 24000);
        maxCharactersPerPage = Math.Clamp(maxCharactersPerPage, 500, 4000);

        using var pdf = PdfDocument.Open(pdfBytes);
        int totalPages = pdf.NumberOfPages;
        if (totalPages <= 0)
            return new AiPdfContextResult(string.Empty, "The PDF contains no readable pages.", 0, Array.Empty<int>(), false);

        int currentPage = Math.Clamp(currentPageNumber, 1, totalPages);
        var pageNumbers = new List<int>();
        if (totalPages <= maxPages)
        {
            pageNumbers.AddRange(Enumerable.Range(1, totalPages));
        }
        else
        {
            pageNumbers.Add(1);
            int windowCount = Math.Max(1, maxPages - 1);
            int maxStart = Math.Max(2, totalPages - windowCount + 1);
            int start = Math.Clamp(currentPage - windowCount / 2, 2, maxStart);
            int end = Math.Min(totalPages, start + windowCount - 1);
            pageNumbers.AddRange(Enumerable.Range(start, end - start + 1));
        }

        var builder = new StringBuilder();
        var includedPages = new List<int>();
        bool truncated = pageNumbers.Count < totalPages;

        foreach (int pageNumber in pageNumbers.Distinct())
        {
            string pageText = pdf.GetPage(pageNumber).Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(pageText)) continue;

            pageText = pageText.Trim();
            if (pageText.Length > maxCharactersPerPage)
            {
                pageText = pageText[..maxCharactersPerPage];
                truncated = true;
            }

            string pageHeader = $"[PDF page {pageNumber}]\n";
            int remaining = maxCharacters - builder.Length - pageHeader.Length;
            if (remaining <= 0)
            {
                truncated = true;
                break;
            }

            if (pageText.Length > remaining)
            {
                pageText = pageText[..remaining];
                truncated = true;
            }

            if (builder.Length > 0) builder.Append("\n\n");
            builder.Append(pageHeader).Append(pageText);
            includedPages.Add(pageNumber);

            if (builder.Length >= maxCharacters)
            {
                truncated = true;
                break;
            }
        }

        string scope = builder.Length == 0
            ? "No extractable PDF text was found in the included pages. Scanned pages may need OCR first."
            : $"Text extracted from PDF page(s) {string.Join(", ", includedPages)} of {totalPages}." +
              (truncated ? " This is a bounded excerpt; pages or text may be omitted." : " All pages fit within the context limit.");

        return new AiPdfContextResult(builder.ToString(), scope, totalPages, includedPages, truncated);
    }
}
