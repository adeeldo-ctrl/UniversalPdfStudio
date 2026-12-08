using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Fonts;

namespace UniversalPdfStudio.Services;

public static class PdfFontHelper
{
    private static bool _initialized;
    private static readonly object LockObj = new();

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
