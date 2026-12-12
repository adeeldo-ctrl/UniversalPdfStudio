using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using System.Windows.Media;

namespace UniversalPdfStudio.Services;

public static class PdfFontHelper
{
    private static bool _initialized;
    private static readonly object LockObj = new();
    // Windows font enumeration is relatively expensive. Cache the installed family
    // names for this app session so OCR on multi-page scans does not repeat it for
    // every visual style band. Restarting the app naturally refreshes the cache.
    private static readonly Lazy<string[]> InstalledFontFamilies = new(() =>
    {
        try
        {
            return Fonts.SystemFontFamilies
                .Select(family => family.Source)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return [];
        }
    });

    public static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (LockObj)
        {
            if (_initialized) return;
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
            GlobalFontSettings.FallbackFontResolver ??= new WindowsFallbackFontResolver();
            _initialized = true;
        }
    }

    public static XFont CreateXFont(string familyName, double sizePt, bool bold, bool italic)
    {
        EnsureInitialized();
        var style = (bold, italic) switch
        {
            (true, true) => XFontStyleEx.BoldItalic,
            (true, false) => XFontStyleEx.Bold,
            (false, true) => XFontStyleEx.Italic,
            _ => XFontStyleEx.Regular
        };

        try
        {
            return new XFont(string.IsNullOrWhiteSpace(familyName) ? "Segoe UI" : familyName, sizePt, style);
        }
        catch
        {
            return new XFont("Arial", sizePt, style);
        }
    }

    public static string FindClosestInstalledFamily(
        XGraphics graphics,
        IEnumerable<(string Text, double WidthPt, double HeightPt)> samples,
        string preferredFamily,
        bool bold = false,
        bool italic = false) =>
        FindClosestInstalledFamily(graphics, samples, preferredFamily, bold, italic, out _);

    public static string FindClosestInstalledFamily(
        XGraphics graphics,
        IEnumerable<(string Text, double WidthPt, double HeightPt)> samples,
        string preferredFamily,
        bool bold,
        bool italic,
        out bool usedPreferredFallback)
    {
        usedPreferredFallback = false;
        ArgumentNullException.ThrowIfNull(graphics);
        var sampleSet = samples
            .Where(sample => !string.IsNullOrWhiteSpace(sample.Text) && sample.WidthPt > 0 && sample.HeightPt > 0)
            .Take(16)
            .ToList();
        if (sampleSet.Count == 0) { usedPreferredFallback = true; return preferredFamily; }

        string[] candidates = InstalledFontFamilies.Value
            .Prepend(preferredFamily)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => string.Equals(name, preferredFamily, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(160)
            .ToArray();
        if (candidates.Length == 0)
        {
            usedPreferredFallback = true;
            return preferredFamily;
        }

        string bestFamily = preferredFamily;
        double bestScore = double.PositiveInfinity;
        foreach (string family in candidates)
        {
            double totalScore = 0;
            int measured = 0;
            foreach (var sample in sampleSet)
            {
                double size = Math.Clamp(sample.HeightPt * 0.82, 5, 72);
                try
                {
                    // Do not use CreateXFont here: that helper intentionally falls
                    // back to Arial when a family cannot be loaded. In a matcher that
                    // would make an unavailable candidate look like Arial and could
                    // produce a false "best match". Skip candidates that cannot be
                    // measured instead, while preserving the user's preferred fallback.
                    var style = (bold, italic) switch
                    {
                        (true, true) => XFontStyleEx.BoldItalic,
                        (true, false) => XFontStyleEx.Bold,
                        (false, true) => XFontStyleEx.Italic,
                        _ => XFontStyleEx.Regular
                    };
                    var font = new XFont(family, size, style);
                    XSize measuredSize = graphics.MeasureString(sample.Text, font);
                    if (measuredSize.Width <= 0 || measuredSize.Height <= 0) continue;

                    double widthError = Math.Abs(Math.Log(Math.Max(0.01, measuredSize.Width) /
                                                          Math.Max(0.01, sample.WidthPt)));
                    double heightError = Math.Abs(Math.Log(Math.Max(0.01, measuredSize.Height) /
                                                           Math.Max(0.01, sample.HeightPt)));
                    totalScore += widthError * 0.8 + heightError * 0.2;
                    measured++;
                }
                catch
                {
                    // Unsupported font families are skipped; the user's preferred family
                    // remains the fallback if no installed family can be measured.
                }
            }

            if (measured == 0) continue;
            double score = totalScore / measured;
            if (string.Equals(family, preferredFamily, StringComparison.OrdinalIgnoreCase))
                score *= 0.98;
            if (score < bestScore)
            {
                bestScore = score;
                bestFamily = family;
            }
        }

        // If every installed candidate is a poor metric match, prefer the
        // user's chosen fallback instead of silently substituting an unrelated face.
        usedPreferredFallback = bestScore > 0.45 || double.IsPositiveInfinity(bestScore);
        return usedPreferredFallback ? preferredFamily : bestFamily;
    }

    private sealed class WindowsFallbackFontResolver : IFontResolver
    {
        private static readonly string FontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var tag = (isBold, isItalic) switch
            {
                (true, true) => "bi",
                (true, false) => "b",
                (false, true) => "i",
                _ => "r"
            };
            return new FontResolverInfo($"fallback_{tag}");
        }

        public byte[]? GetFont(string faceName)
        {
            string[] candidates = faceName switch
            {
                "fallback_bi" => ["arialbi.ttf", "segoeuiz.ttf", "calibriz.ttf"],
                "fallback_b" => ["arialbd.ttf", "segoeuib.ttf", "calibrib.ttf"],
                "fallback_i" => ["ariali.ttf", "segoeuii.ttf", "calibrii.ttf"],
                _ => ["segoeui.ttf", "arial.ttf", "calibri.ttf", "tahoma.ttf"]
            };

            foreach (var file in candidates)
            {
                var path = Path.Combine(FontsDir, file);
                if (File.Exists(path))
                    return File.ReadAllBytes(path);
            }

            var anyTtf = Directory.EnumerateFiles(FontsDir, "*.ttf").FirstOrDefault();
            return anyTtf is not null ? File.ReadAllBytes(anyTtf) : null;
        }
    }
}
