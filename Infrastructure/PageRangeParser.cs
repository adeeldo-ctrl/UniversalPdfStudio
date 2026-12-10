namespace UniversalPdfStudio.Infrastructure;

public static class PageRangeParser
{
    /// <summary>
    /// Parses 1-based page range strings like "1, 3-5, 8" into sorted distinct 0-based page indices.
    /// </summary>
    public static List<int> Parse(string? rangeText, int pageCount)
    {
        if (pageCount <= 0) return [];
        if (string.IsNullOrWhiteSpace(rangeText))
            return Enumerable.Range(0, pageCount).ToList();

        var result = new SortedSet<int>();
        var parts = rangeText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            var dashIdx = part.IndexOf('-');
            if (dashIdx > 0)
            {
                var left = part[..dashIdx].Trim();
                var right = part[(dashIdx + 1)..].Trim();
                if (int.TryParse(left, out int start) && int.TryParse(right, out int end))
                {
                    if (start > end) (start, end) = (end, start);
                    start = Math.Max(1, start);
                    end = Math.Min(pageCount, end);
                    for (int p = start; p <= end; p++)
                        result.Add(p - 1);
                }
            }
            else if (int.TryParse(part, out int single))
            {
                if (single >= 1 && single <= pageCount)
                    result.Add(single - 1);
            }
        }

        return result.ToList();
    }
}
