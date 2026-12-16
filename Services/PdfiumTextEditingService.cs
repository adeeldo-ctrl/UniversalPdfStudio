using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using PDFiumCore;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

/// <summary>Reads and edits PDF text page objects using PDFium's page-object edit API.</summary>
internal static class PdfiumTextEditingService
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private const int TextPageObject = 1; // FPDF_PAGEOBJ_TEXT

    public static List<DetectedTextBlock> InspectPage(byte[] pdfBytes, int pageIndex)
    {
        lock (Gate)
        {
            EnsureInitialized();
            using var memory = new PinnedBytes(pdfBytes);
            var document = fpdfview.FPDF_LoadMemDocument64(memory.Pointer, (ulong)pdfBytes.Length, null);
            if (document.__Instance == IntPtr.Zero)
                throw new InvalidDataException($"PDFium could not inspect this PDF (error {fpdfview.FPDF_GetLastError()}).");

            try
            {
                if (pageIndex < 0 || pageIndex >= fpdfview.FPDF_GetPageCount(document)) return [];
                var page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page.__Instance == IntPtr.Zero) return [];
                try { return ReadTextObjects(page, pageIndex); }
                finally { fpdfview.FPDF_ClosePage(page); }
            }
            finally { fpdfview.FPDF_CloseDocument(document); }
        }
    }

    public static bool CanApplyGeometryOnlyEdit(byte[] pdfBytes, PageAnnotation edit)
    {
        if (!edit.IsNativePdfTextEdit || edit.OriginalBounds is null ||
            Math.Abs(edit.RotationDegrees) > 0.01 ||
            Math.Abs(edit.FontSize - edit.OriginalNativeFontSize) > 0.01 ||
            !string.Equals(edit.ColorHex, edit.OriginalNativeColorHex, StringComparison.OrdinalIgnoreCase) ||
            edit.IsBold || edit.IsItalic)
            return false;

        lock (Gate)
        {
            EnsureInitialized();
            using var memory = new PinnedBytes(pdfBytes);
            var document = fpdfview.FPDF_LoadMemDocument64(memory.Pointer, (ulong)pdfBytes.Length, null);
            if (document.__Instance == IntPtr.Zero) return false;

            try
            {
                if (edit.PageIndex < 0 || edit.PageIndex >= fpdfview.FPDF_GetPageCount(document))
                    return false;
                var page = fpdfview.FPDF_LoadPage(document, edit.PageIndex);
                if (page.__Instance == IntPtr.Zero) return false;
                try
                {
                    // Visual-to-PDF translation is direct only for unrotated pages.
                    if (fpdf_edit.FPDFPageGetRotation(page) != 0) return false;
                    var original = ReadTextObjects(page, edit.PageIndex)
                        .FirstOrDefault(block => block.PdfiumObjectIndex == edit.PdfiumObjectIndex);
                    return original is not null &&
                        string.Equals(original.Text, edit.Text, StringComparison.Ordinal);
                }
                finally { fpdfview.FPDF_ClosePage(page); }
            }
            finally { fpdfview.FPDF_CloseDocument(document); }
        }
    }

    public static byte[] ApplyEdits(byte[] pdfBytes, IReadOnlyList<PageAnnotation> edits)
    {
        var applicable = edits.Where(a => a.IsNativePdfTextEdit && a.PdfiumObjectIndex >= 0).ToList();
        if (applicable.Count == 0) return pdfBytes;

        lock (Gate)
        {
            EnsureInitialized();
            using var memory = new PinnedBytes(pdfBytes);
            var document = fpdfview.FPDF_LoadMemDocument64(memory.Pointer, (ulong)pdfBytes.Length, null);
            if (document.__Instance == IntPtr.Zero)
                throw new InvalidDataException($"PDFium could not edit this PDF (error {fpdfview.FPDF_GetLastError()}).");

            try
            {
                foreach (var group in applicable.GroupBy(a => a.PageIndex))
                {
                    if (group.Key < 0 || group.Key >= fpdfview.FPDF_GetPageCount(document)) continue;
                    var page = fpdfview.FPDF_LoadPage(document, group.Key);
                    if (page.__Instance == IntPtr.Zero)
                        throw new InvalidDataException($"PDFium could not load page {group.Key + 1} for editing.");
                    try
                    {
                        int objectCount = fpdf_edit.FPDFPageCountObjects(page);
                        foreach (var edit in group)
                        {
                            if (edit.PdfiumObjectIndex >= objectCount)
                                throw new InvalidOperationException("The PDF text object changed before the edit could be saved. Reopen the page and try again.");
                            var obj = fpdf_edit.FPDFPageGetObject(page, edit.PdfiumObjectIndex);
                            if (obj.__Instance == IntPtr.Zero || fpdf_edit.FPDFPageObjGetType(obj) != TextPageObject)
                                throw new InvalidOperationException("The selected PDF text object is not editable by PDFium.");

                            if (string.IsNullOrEmpty(edit.Text))
                            {
                                if (fpdf_edit.FPDFPageObjSetIsActive(obj, 0) == 0)
                                    throw new InvalidOperationException("PDFium could not delete the selected text object.");
                            }
                            else
                            {
                                // Restore the original invisible leading advances before the edited
                                // visible text so replacing characters cannot shift the text left.
                                string nativeText = edit.NativeTextPrefix + edit.Text;
                                SetUnicodeText(obj, nativeText);
                                double fontScale = GetTextObjectFontScale(obj);
                                if (Math.Abs(edit.FontSize - edit.OriginalNativeFontSize) > 0.01 &&
                                    fpdf_edit.FPDFTextObjSetFontSize(obj, (float)(edit.FontSize / fontScale)) == 0)
                                    throw new InvalidOperationException("PDFium could not apply the selected text size.");
                                if (!string.Equals(edit.ColorHex, edit.OriginalNativeColorHex, StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!TryParseColor(edit.ColorHex, out var red, out var green, out var blue))
                                        throw new InvalidOperationException("The selected text color is invalid; use #RRGGBB.");
                                    if (fpdf_edit.FPDFPageObjSetFillColor(obj, red, green, blue, 255) == 0)
                                        throw new InvalidOperationException("PDFium could not apply the selected text color.");
                                }
                                // Native text move: translate only the selected object.
                                // The resize handles change its editing box, not glyph scale.
                                // PDF coordinates use a bottom-left origin, while the editor
                                // stores visual Y from the top of an unrotated page.
                                if (edit.OriginalBounds is { } originalBounds)
                                {
                                    double deltaX = edit.X - originalBounds.X;
                                    double deltaY = edit.Y - originalBounds.Y;
                                    if (Math.Abs(deltaX) > 0.01 || Math.Abs(deltaY) > 0.01)
                                        fpdf_edit.FPDFPageObjTransform(obj, 1, 0, 0, 1, deltaX, -deltaY);
                                }

                                var textPage = fpdf_text.FPDFTextLoadPage(page);
                                if (textPage.__Instance == IntPtr.Zero)
                                    throw new InvalidOperationException("PDFium could not validate the edited text.");
                                try
                                {
                                    if (ReadObjectText(obj, textPage) != nativeText)
                                        throw new InvalidOperationException("The selected PDF font cannot represent the requested text exactly. The original PDF has not been saved with this edit.");
                                }
                                finally { fpdf_text.FPDFTextClosePage(textPage); }
                            }
                        }

                        if (fpdf_edit.FPDFPageGenerateContent(page) == 0)
                            throw new InvalidOperationException($"PDFium could not generate updated content for page {group.Key + 1}.");
                    }
                    finally { fpdfview.FPDF_ClosePage(page); }
                }

                // Geometry-only edits must not rewrite every untouched text
                // object in the document. PDFium's incremental save preserves the
                // original page content streams and appends only changed objects.
                // Text/font replacements still require a full regenerated copy.
                bool geometryOnlySave = applicable.All(edit => CanApplyGeometryOnlyEdit(pdfBytes, edit));
                using var output = new MemoryStream();
                var writer = new FPDF_FILEWRITE_ { Version = 1 };
                writer.WriteBlock = (thisPtr, data, size) =>
                {
                    if (size > int.MaxValue) return 0;
                    var chunk = new byte[(int)size];
                    Marshal.Copy(data, chunk, 0, chunk.Length);
                    output.Write(chunk, 0, chunk.Length);
                    return 1;
                };
                try
                {
                    if (fpdf_save.FPDF_SaveAsCopy(document, writer, geometryOnlySave ? 1UL : 0UL) == 0)
                        throw new InvalidOperationException("PDFium could not save the edited PDF.");
                    return output.ToArray();
                }
                finally { writer.Dispose(); }
            }
            finally { fpdfview.FPDF_CloseDocument(document); }
        }
    }

    private static List<DetectedTextBlock> ReadTextObjects(FpdfPageT page, int pageIndex)
    {
        var blocks = new List<DetectedTextBlock>();
        int count = fpdf_edit.FPDFPageCountObjects(page);
        double pageWidth = fpdfview.FPDF_GetPageWidth(page);
        double pageHeight = fpdfview.FPDF_GetPageHeight(page);
        int rotation = ((fpdf_edit.FPDFPageGetRotation(page) % 4) + 4) % 4;

        // Use one page text map so each extracted character can be associated with
        // its owning PDF text object. Object bounds include advances/leading spaces;
        // visible glyph bounds do not.
        var textPage = fpdf_text.FPDFTextLoadPage(page);
        if (textPage.__Instance == IntPtr.Zero)
            return blocks;

        try
        {
            for (int i = 0; i < count; i++)
            {
                var obj = fpdf_edit.FPDFPageGetObject(page, i);
                if (obj.__Instance == IntPtr.Zero || fpdf_edit.FPDFPageObjGetType(obj) != TextPageObject) continue;

                string text = ReadObjectText(obj, textPage);
                if (string.IsNullOrWhiteSpace(text)) continue;

                // Prefer the visible glyph bounds so the edit target begins at the
                // first printed character. Some valid PDFs (including text objects
                // whose character map is not exposed by PDFium) do not provide an
                // object-to-character mapping. Keep those objects editable by falling
                // back to their own PDFium object bounds instead of silently returning
                // zero text targets for the entire page.
                bool hasVisibleGlyphBounds = TryGetVisibleGlyphBounds(
                    textPage, obj, pageWidth, pageHeight, rotation, out var rect);
                string nativeTextPrefix = hasVisibleGlyphBounds
                    ? text[..(text.Length - text.TrimStart().Length)]
                    : string.Empty;
                if (!hasVisibleGlyphBounds)
                {
                    float left = 0, bottom = 0, right = 0, top = 0;
                    if (fpdf_edit.FPDFPageObjGetBounds(obj, ref left, ref bottom, ref right, ref top) == 0)
                        continue;
                    rect = ToVisualRect(left, bottom, right, top, pageWidth, pageHeight, rotation);
                    if (!double.IsFinite(rect.X) || !double.IsFinite(rect.Y) ||
                        !double.IsFinite(rect.Width) || !double.IsFinite(rect.Height) ||
                        rect.Width <= 0.01 || rect.Height <= 0.01)
                        continue;
                }

                float size = 12;
                fpdf_edit.FPDFTextObjGetFontSize(obj, ref size);
                // PDFium returns the raw Tf font size. For files that apply a page/object
                // CTM (for example cb.pdf's 0.05 scale), WPF must use the transformed size
                // or the live TextBox renders far larger than PDFium's page renderer.
                double effectiveFontSize = size * GetTextObjectFontScale(obj);
                var color = ReadFillColor(obj);
                string pdfFontName = ReadFontName(obj);
                blocks.Add(new DetectedTextBlock
                {
                    PageIndex = pageIndex,
                    PdfiumObjectIndex = i,
                    Text = text,
                    NativeTextPrefix = nativeTextPrefix,
                    X = rect.X,
                    Y = rect.Y,
                    Width = Math.Max(4, rect.Width),
                    Height = Math.Max(4, rect.Height),
                    FontSize = Math.Clamp(effectiveFontSize, 6, 144),
                    FontName = ResolveFontFamily(pdfFontName),
                    IsBold = pdfFontName.Contains("Bold", StringComparison.OrdinalIgnoreCase),
                    IsItalic = pdfFontName.Contains("Italic", StringComparison.OrdinalIgnoreCase),
                    ColorHex = color
                });
            }
        }
        finally
        {
            fpdf_text.FPDFTextClosePage(textPage);
        }

        return blocks;
    }

    private static bool TryGetVisibleGlyphBounds(
        FpdfTextpageT textPage,
        FpdfPageobjectT targetObject,
        double pageWidth,
        double pageHeight,
        int rotation,
        out (double X, double Y, double Width, double Height) bounds)
    {
        double left = double.PositiveInfinity;
        double bottom = double.PositiveInfinity;
        double right = double.NegativeInfinity;
        double top = double.NegativeInfinity;
        int charCount = fpdf_text.FPDFTextCountChars(textPage);

        for (int index = 0; index < charCount; index++)
        {
            var characterObject = fpdf_text.FPDFTextGetTextObject(textPage, index);
            if (characterObject.__Instance == IntPtr.Zero ||
                characterObject.__Instance != targetObject.__Instance)
                continue;

            uint unicode = fpdf_text.FPDFTextGetUnicode(textPage, index);
            if (unicode == 0 || (unicode <= char.MaxValue && char.IsWhiteSpace((char)unicode)))
                continue;

            double charLeft = 0, charRight = 0, charBottom = 0, charTop = 0;
            if (fpdf_text.FPDFTextGetCharBox(
                    textPage, index, ref charLeft, ref charRight, ref charBottom, ref charTop) == 0)
                continue;

            if (!double.IsFinite(charLeft) || !double.IsFinite(charRight) ||
                !double.IsFinite(charBottom) || !double.IsFinite(charTop) ||
                charRight - charLeft <= 0.01 || charTop - charBottom <= 0.01)
                continue;

            left = Math.Min(left, charLeft);
            right = Math.Max(right, charRight);
            bottom = Math.Min(bottom, charBottom);
            top = Math.Max(top, charTop);
        }

        if (!double.IsFinite(left) || !double.IsFinite(bottom) ||
            !double.IsFinite(right) || !double.IsFinite(top) ||
            right - left <= 0.01 || top - bottom <= 0.01)
        {
            bounds = default;
            return false;
        }

        bounds = ToVisualRect(left, bottom, right, top, pageWidth, pageHeight, rotation);
        return double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
               double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
               bounds.Width > 0.01 && bounds.Height > 0.01;
    }

    private static (double X, double Y, double Width, double Height) ToVisualRect(
        double left, double bottom, double right, double top, double pageWidth, double pageHeight, int rotation) => rotation switch
    {
        1 => (pageHeight - top, left, top - bottom, right - left),
        2 => (pageWidth - right, pageHeight - top, right - left, top - bottom),
        3 => (bottom, pageWidth - right, top - bottom, right - left),
        _ => (left, pageHeight - top, right - left, top - bottom)
    };

    private static string ReadObjectText(FpdfPageobjectT obj, FpdfTextpageT textPage)
    {
        ushort probe = 0;
        ulong bytes = fpdf_edit.FPDFTextObjGetText(obj, textPage, ref probe, 0);
        if (bytes < 2 || bytes > 16 * 1024 * 1024) return string.Empty;
        var utf16 = new ushort[(bytes + 1) / 2];
        fpdf_edit.FPDFTextObjGetText(obj, textPage, ref utf16[0], bytes);
        int length = Array.IndexOf(utf16, (ushort)0);
        if (length < 0) length = utf16.Length;
        return Encoding.Unicode.GetString(MemoryMarshal.AsBytes(utf16.AsSpan(0, length)));
    }

    private static void SetUnicodeText(FpdfPageobjectT obj, string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text + "\0");
        var chars = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, chars, 0, bytes.Length);
        if (fpdf_edit.FPDFTextSetText(obj, ref chars[0]) == 0)
            throw new InvalidOperationException("PDFium could not encode the requested text with the selected PDF font.");
    }

    private static string ReadFontName(FpdfPageobjectT obj)
    {
        var font = fpdf_edit.FPDFTextObjGetFont(obj);
        if (font.__Instance == IntPtr.Zero) return "Arial";
        unsafe
        {
            sbyte* buffer = stackalloc sbyte[256];
            ulong length = fpdf_edit.FPDFFontGetBaseFontName(font, buffer, 256);
            if (length < 2 || length > 256) return "Arial";
            var bytes = new byte[(int)length - 1];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)buffer[i];
            return Encoding.UTF8.GetString(bytes).Split('+').Last();
        }
    }

    private static double GetTextObjectFontScale(FpdfPageobjectT obj)
    {
        var matrix = new FS_MATRIX_();
        try
        {
            if (fpdf_edit.FPDFPageObjGetMatrix(obj, matrix) == 0) return 1;

            // A glyph's em height follows the text matrix's vertical axis. The matrix
            // also includes PDF-level cm transforms, unlike FPDFTextObjGetFontSize.
            double scale = Math.Sqrt((double)matrix.C * matrix.C + (double)matrix.D * matrix.D);
            return double.IsFinite(scale) && scale > 0.0001 ? scale : 1;
        }
        finally
        {
            if (matrix is IDisposable disposable) disposable.Dispose();
        }
    }

    private static string ResolveFontFamily(string pdfFontName)
    {
        // This PDF uses the unembedded PostScript family name "TimesNewRoman".
        // WPF's installed family is named "Times New Roman"; resolving it explicitly
        // avoids a fallback face changing glyph metrics in the inline editor.
        string compact = new(pdfFontName.Where(char.IsLetterOrDigit).ToArray());
        if (compact.StartsWith("TimesNewRoman", StringComparison.OrdinalIgnoreCase) ||
            compact.StartsWith("TimesRoman", StringComparison.OrdinalIgnoreCase))
            return "Times New Roman";

        return pdfFontName.Replace('-', ' ');
    }

    private static string ReadFillColor(FpdfPageobjectT obj)
    {
        uint r = 0, g = 0, b = 0, a = 255;
        if (fpdf_edit.FPDFPageObjGetFillColor(obj, ref r, ref g, ref b, ref a) == 0) return "#111827";
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static bool TryParseColor(string? hex, out uint red, out uint green, out uint blue)
    {
        red = green = blue = 0;
        if (hex is null || hex.Length != 7 || hex[0] != '#') return false;
        if (!uint.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out red) ||
            !uint.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out green) ||
            !uint.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out blue)) return false;
        return true;
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        fpdfview.FPDF_InitLibrary();
        _initialized = true;
    }

    private sealed class PinnedBytes : IDisposable
    {
        private readonly GCHandle _handle;
        public IntPtr Pointer => _handle.AddrOfPinnedObject();
        public PinnedBytes(byte[] bytes) => _handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        public void Dispose() { if (_handle.IsAllocated) _handle.Free(); }
    }
}
