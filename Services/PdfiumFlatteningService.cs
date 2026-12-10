using System.IO;
using System.Runtime.InteropServices;
using PDFiumCore;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Flattens native PDF annotations and AcroForm widgets into page content using PDFium.
/// The input byte array is never modified; a new PDF byte array is returned.
/// </summary>
public static class PdfiumFlatteningService
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static (byte[] PdfBytes, int FlattenedPageCount) Flatten(byte[] pdfBytes)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The PDF is empty.");

        lock (Gate)
        {
            if (!_initialized)
            {
                fpdfview.FPDF_InitLibrary();
                _initialized = true;
            }

            using var memory = new PinnedBytes(pdfBytes);
            var document = fpdfview.FPDF_LoadMemDocument64(memory.Pointer, (ulong)pdfBytes.Length, null);
            if (document is null || document.__Instance == IntPtr.Zero)
                throw new InvalidDataException($"PDFium could not open this PDF for flattening (error {fpdfview.FPDF_GetLastError()}). The source PDF has not been changed.");

            try
            {
                int pageCount = fpdfview.FPDF_GetPageCount(document);
                int flattenedPages = 0;

                for (int index = 0; index < pageCount; index++)
                {
                    var page = fpdfview.FPDF_LoadPage(document, index);
                    if (page.__Instance == IntPtr.Zero)
                        throw new InvalidDataException($"PDFium could not load page {index + 1}. No output was saved.");

                    try
                    {
                        // PDFium result values: 0 = failure, 1 = flattened, 2 = nothing to flatten.
                        int result = fpdf_flatten.FPDFPageFlatten(page, 0);
                        if (result == 0)
                            throw new InvalidOperationException($"PDFium could not flatten annotations or form fields on page {index + 1}. Dynamic XFA forms and some unsupported documents may not be flattenable. No output was saved.");
                        if (result == 1)
                            flattenedPages++;
                        else if (result != 2)
                            throw new InvalidOperationException($"PDFium returned an unknown flattening result on page {index + 1}. No output was saved.");
                    }
                    finally
                    {
                        fpdfview.FPDF_ClosePage(page);
                    }
                }

                if (flattenedPages == 0)
                    return (pdfBytes.ToArray(), 0);

                using var output = new MemoryStream();
                var writer = new FPDF_FILEWRITE_ { Version = 1 };
                writer.WriteBlock = (_, data, size) =>
                {
                    if (size > int.MaxValue) return 0;
                    var chunk = new byte[(int)size];
                    Marshal.Copy(data, chunk, 0, chunk.Length);
                    output.Write(chunk, 0, chunk.Length);
                    return 1;
                };

                try
                {
                    if (fpdf_save.FPDF_SaveAsCopy(document, writer, 0) == 0)
                        throw new InvalidOperationException("PDFium could not write the flattened PDF copy. The source PDF has not been changed.");
                    return (output.ToArray(), flattenedPages);
                }
                finally
                {
                    writer.Dispose();
                }
            }
            finally
            {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    private sealed class PinnedBytes : IDisposable
    {
        private readonly GCHandle _handle;
        public IntPtr Pointer => _handle.AddrOfPinnedObject();
        public PinnedBytes(byte[] bytes) => _handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        public void Dispose()
        {
            if (_handle.IsAllocated)
                _handle.Free();
        }
    }
}
