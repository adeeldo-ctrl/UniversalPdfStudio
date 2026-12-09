using System.Text;
using System.Text.RegularExpressions;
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
        string? query = null,
        int maxPages = 12,
        int maxCharacters = 24000,
        int maxCharactersPerPage = 4000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            return new AiPdfContextResult(string.Empty, "No PDF content was available.", 0, Array.Empty<int>(), false);

        maxPages = Math.Clamp(maxPages, 2, 12);
        maxCharacters = Math.Clamp(maxCharacters, 1000, 24000);
        maxCharactersPerPage = Math.Clamp(maxCharactersPerPage, 500, 4000);

        using var pdf = PdfDocument.Open(pdfBytes);
        int totalPages = pdf.NumberOfPages;
        if (totalPages <= 0)
            return new AiPdfContextResult(string.Empty, "The PDF contains no readable pages.", 0, Array.Empty<int>(), false);

        int currentPage = Math.Clamp(currentPageNumber, 1, totalPages);
        var queryTerms = GetQueryTerms(query);
        var requestedPages = GetRequestedPageNumbers(query, totalPages)
            .Take(Math.Max(0, maxPages - 2))
            .ToArray();
        var selectedPages = new HashSet<int> { 1, currentPage };
        foreach (int requestedPage in requestedPages) selectedPages.Add(requestedPage);
        var pageTextCache = new Dictionary<int, string>();
        var queryMatchedPages = new List<int>();
        bool searchScanLimited = false;

        string ReadPageText(int pageNumber)
        {
            if (pageTextCache.TryGetValue(pageNumber, out string? cached)) return cached;
            cancellationToken.ThrowIfCancellationRequested();
            string pageText = pdf.GetPage(pageNumber).Text ?? string.Empty;
            pageTextCache[pageNumber] = pageText;
            return pageText;
        }

        if (totalPages <= maxPages)
        {
            for (int pageNumber = 1; pageNumber <= totalPages; pageNumber++)
                selectedPages.Add(pageNumber);
        }
        else
        {
            int initialTarget = queryTerms.Count > 0 ? Math.Max(selectedPages.Count, maxPages / 2) : maxPages;
            for (int distance = 1; selectedPages.Count < initialTarget; distance++)
            {
                bool added = false;
                int before = currentPage - distance;
                int after = currentPage + distance;
                if (before >= 2) added |= selectedPages.Add(before);
                if (after <= totalPages) added |= selectedPages.Add(after);
                if (!added && before < 2 && after > totalPages) break;
            }

            if (queryTerms.Count > 0 && selectedPages.Count < maxPages)
            {
                int scanLimit = Math.Min(totalPages, 300);
                searchScanLimited = scanLimit < totalPages;
                var candidates = new List<(int PageNumber, int Score)>();
                for (int pageNumber = 1; pageNumber <= scanLimit; pageNumber++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (selectedPages.Contains(pageNumber)) continue;
                    string pageText = ReadPageText(pageNumber);
                    int score = ScoreQueryMatches(pageText, queryTerms);
                    if (score > 0) candidates.Add((pageNumber, score));
                }

                foreach (var candidate in candidates
                    .OrderByDescending(candidate => candidate.Score)
                    .ThenBy(candidate => Math.Abs(candidate.PageNumber - currentPage))
                    .Take(maxPages - selectedPages.Count))
                {
                    selectedPages.Add(candidate.PageNumber);
                    queryMatchedPages.Add(candidate.PageNumber);
                }
            }

            // Fill any remaining slots with nearby pages after query matches.
            for (int distance = 1; selectedPages.Count < maxPages; distance++)
            {
                bool added = false;
                int before = currentPage - distance;
                int after = currentPage + distance;
                if (before >= 2) added |= selectedPages.Add(before);
                if (after <= totalPages) added |= selectedPages.Add(after);
                if (!added && before < 2 && after > totalPages) break;
            }
        }

        var builder = new StringBuilder();
        var includedPages = new List<int>();
        var pagesWithoutText = new List<int>();
        bool truncated = selectedPages.Count < totalPages || searchScanLimited;

        foreach (int pageNumber in selectedPages.OrderBy(number => number))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string pageText = ReadPageText(pageNumber);
            if (string.IsNullOrWhiteSpace(pageText))
            {
                pagesWithoutText.Add(pageNumber);
                continue;
            }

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
              (requestedPages.Length > 0 ? $" Explicitly requested page(s): {string.Join(", ", requestedPages)}." : string.Empty) +
              (queryMatchedPages.Count > 0 ? $" Query-matched page(s): {string.Join(", ", queryMatchedPages.OrderBy(number => number))}." : string.Empty) +
              (pagesWithoutText.Count > 0 ? $" No text layer was found on page(s) {string.Join(", ", pagesWithoutText)}; OCR may be needed." : string.Empty) +
              (truncated ? " This is a bounded excerpt; pages or text may be omitted." : " All pages fit within the context limit.");

        return new AiPdfContextResult(builder.ToString(), scope, totalPages, includedPages, truncated);
    }

    private static IReadOnlyList<int> GetRequestedPageNumbers(string? query, int totalPages)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<int>();
        return Regex.Matches(query, @"(?:page(?:\s+number)?|safha|صفحہ(?:\s+نمبر)?)\s*#?\s*(\d+)", RegexOptions.IgnoreCase)
            .Select(match => int.TryParse(match.Groups[1].Value, out int pageNumber) ? pageNumber : 0)
            .Where(pageNumber => pageNumber >= 1 && pageNumber <= totalPages)
            .Distinct()
            .Take(10)
            .ToArray();
    }

    private static IReadOnlyList<string> GetQueryTerms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<string>();
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "for", "what", "when", "where", "which", "who", "why", "how",
            "are", "was", "were", "with", "from", "that", "this", "have", "has", "into",
            "please", "show", "tell", "about", "page", "pdf", "document", "kya", "hai", "ka", "ki", "ko"
        };
        return Regex.Matches(query.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}")
            .Select(match => match.Value)
            .Where(term => !ignored.Contains(term))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();
    }

    private static int ScoreQueryMatches(string text, IReadOnlyList<string> queryTerms)
    {
        if (string.IsNullOrWhiteSpace(text) || queryTerms.Count == 0) return 0;
        int score = 0;
        foreach (string term in queryTerms)
        {
            int offset = 0;
            while ((offset = text.IndexOf(term, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                score++;
                offset += term.Length;
                if (score >= 100) return score;
            }
        }
        return score;
    }

}
