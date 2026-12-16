using System.IO;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public static class PdfInspectService
{
    public static (List<DetectedTextBlock> TextBlocks, List<DetectedPdfImage> Images) InspectPage(byte[] pdfBytes, int pageIndex)
    {
        // Native PDFium inspection must run first: it supplies stable page-object
        // indexes required by the native text-edit save path. PdfPig is only used
        // for optional image discovery and must never block text editing.
        var textBlocks = PdfiumTextEditingService.InspectPage(pdfBytes, pageIndex);
        var images = new List<DetectedPdfImage>();

        try
        {
            using var doc = PdfDocument.Open(pdfBytes);
            if (pageIndex < 0 || pageIndex >= doc.NumberOfPages)
                return (textBlocks, images);

            var page = doc.GetPage(pageIndex + 1);
            double rawW = page.Width;
            double rawH = page.Height;
            int rot = ((page.Rotation.Value % 360) + 360) % 360;

            foreach (var img in page.GetImages())
            {
                var rect = ToVisualTopLeftRect(img.Bounds, rawW, rawH, rot);
                if (rect.Width < 4 || rect.Height < 4) continue;

                byte[]? pngBytes = null;
                if (img.TryGetPng(out var png))
                    pngBytes = png;
                else if (img.RawMemory.Length > 0)
                    pngBytes = img.RawMemory.ToArray();

                images.Add(new DetectedPdfImage
                {
                    PageIndex = pageIndex,
                    X = rect.X,
                    Y = rect.Y,
                    Width = rect.Width,
                    Height = rect.Height,
                    PngBytes = pngBytes
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
        {
            // Image extraction is optional. Preserve native text objects even when
            // PdfPig cannot parse an unusual or damaged PDF structure.
            System.Diagnostics.Debug.WriteLine($"Optional PDF image inspection failed on page {pageIndex + 1}: {ex}");
        }

        return (textBlocks, images);
    }

    public static List<SearchResultItem> Search(byte[] pdfBytes, string query)
    {
        var results = new List<SearchResultItem>();
        if (string.IsNullOrWhiteSpace(query)) return results;

        using var doc = PdfDocument.Open(pdfBytes);
        for (int i = 0; i < doc.NumberOfPages; i++)
        {
            var page = doc.GetPage(i + 1);
            double rawW = page.Width;
            double rawH = page.Height;
            int rot = ((page.Rotation.Value % 360) + 360) % 360;
            var words = page.GetWords().ToList();
            if (words.Count == 0) continue;

            // Single-word and multi-word sliding match
            var queryTokens = query.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (queryTokens.Length == 1)
            {
                string target = queryTokens[0];
                for (int w = 0; w < words.Count; w++)
                {
                    if (!words[w].Text.Contains(target, StringComparison.OrdinalIgnoreCase)) continue;
                    var rect = ToVisualTopLeftRect(words[w].BoundingBox, rawW, rawH, rot);
                    string snippet = BuildSnippet(words, w, 1);
                    results.Add(new SearchResultItem
                    {
                        PageIndex = i,
                        MatchText = words[w].Text,
                        Snippet = snippet,
                        Boxes = [new SearchMatchBox { PageIndex = i, X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height }]
                    });
                }
            }
            else
            {
                for (int w = 0; w <= words.Count - queryTokens.Length; w++)
                {
                    bool matched = true;
                    for (int k = 0; k < queryTokens.Length; k++)
                    {
                        if (!words[w + k].Text.Contains(queryTokens[k], StringComparison.OrdinalIgnoreCase))
                        {
                            matched = false;
                            break;
                        }
                    }
                    if (!matched) continue;

                    var boxes = new List<SearchMatchBox>();
                    for (int k = 0; k < queryTokens.Length; k++)
                    {
                        var r = ToVisualTopLeftRect(words[w + k].BoundingBox, rawW, rawH, rot);
                        boxes.Add(new SearchMatchBox { PageIndex = i, X = r.X, Y = r.Y, Width = r.Width, Height = r.Height });
                    }
                    results.Add(new SearchResultItem
                    {
                        PageIndex = i,
                        MatchText = string.Join(" ", words.Skip(w).Take(queryTokens.Length).Select(x => x.Text)),
                        Snippet = BuildSnippet(words, w, queryTokens.Length),
                        Boxes = boxes
                    });
                }
            }
        }

        return results;
    }

    private static string BuildSnippet(List<Word> words, int startIdx, int matchLen)
    {
        int from = Math.Max(0, startIdx - 4);
        int to = Math.Min(words.Count, startIdx + matchLen + 5);
        return string.Join(" ", words.Skip(from).Take(to - from).Select(w => w.Text));
    }

    public static RectPt ToVisualTopLeftRect(PdfRectangle pdfRect, double rawW, double rawH, int rotation)
    {
        double l = pdfRect.Left;
        double r = pdfRect.Right;
        double b = pdfRect.Bottom;
        double t = pdfRect.Top;

        return rotation switch
        {
            90 => new RectPt(rawH - t, l, Math.Max(1, t - b), Math.Max(1, r - l)),
            180 => new RectPt(rawW - r, b, Math.Max(1, r - l), Math.Max(1, t - b)),
            270 => new RectPt(b, rawW - r, Math.Max(1, t - b), Math.Max(1, r - l)),
            _ => new RectPt(l, rawH - t, Math.Max(1, r - l), Math.Max(1, t - b))
        };
    }

    private static string ExtractColorHex(Letter? letter)
    {
        try
        {
            if (letter?.Color is null) return "#111827";
            var (r, g, b) = letter.Color.ToRGBValues();
            byte rb = (byte)Math.Clamp(Math.Round(r * 255), 0, 255);
            byte gb = (byte)Math.Clamp(Math.Round(g * 255), 0, 255);
            byte bb = (byte)Math.Clamp(Math.Round(b * 255), 0, 255);
            return $"#{rb:X2}{gb:X2}{bb:X2}";
        }
        catch
        {
            return "#111827";
        }
    }

    private static string CleanFontName(string? pdfFontName)
    {
        if (string.IsNullOrWhiteSpace(pdfFontName)) return "Segoe UI";
        int plus = pdfFontName.IndexOf('+');
        string clean = plus >= 0 ? pdfFontName[(plus + 1)..] : pdfFontName;
        if (clean.Contains("Times", StringComparison.OrdinalIgnoreCase)) return "Times New Roman";
        if (clean.Contains("Courier", StringComparison.OrdinalIgnoreCase) || clean.Contains("Mono", StringComparison.OrdinalIgnoreCase)) return "Consolas";
        if (clean.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) || clean.Contains("Arial", StringComparison.OrdinalIgnoreCase)) return "Arial";
        if (clean.Contains("Calibri", StringComparison.OrdinalIgnoreCase)) return "Calibri";
        if (clean.Contains("Georgia", StringComparison.OrdinalIgnoreCase)) return "Georgia";
        return "Segoe UI";
    }
}
