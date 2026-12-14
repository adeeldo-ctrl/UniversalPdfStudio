using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using PDFtoImage;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public static class PdfRenderService
{
    public static List<(double WidthPt, double HeightPt, int Rotation)> GetPageMetas(byte[] pdfBytes)
    {
        var metas = new List<(double, double, int)>();
        using var ms = new MemoryStream(pdfBytes);
        using var doc = PdfReader.Open(ms, PdfDocumentOpenMode.Import);
        for (int i = 0; i < doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            int rot = ((page.Rotate % 360) + 360) % 360;
            double w = page.Width.Point;
            double h = page.Height.Point;
            if (rot is 90 or 270)
                (w, h) = (h, w);
            metas.Add((w, h, rot));
        }
        return metas;
    }

    public static BitmapSource RenderPageToBitmapSource(byte[] pdfBytes, int pageIndex, int dpi = 150)
    {
        return BitmapSourceFromPng(RenderPagePngBytes(pdfBytes, pageIndex, dpi));
    }

    public static BitmapSource RenderThumbnailToBitmapSource(byte[] pdfBytes, int pageIndex, int maxWidth = 170)
    {
        return BitmapSourceFromPng(RenderThumbnailPngBytes(pdfBytes, pageIndex, maxWidth));
    }

    public static byte[] RenderThumbnailPngBytes(byte[] pdfBytes, int pageIndex, int maxWidth = 170)
    {
        var options = new RenderOptions
        {
            Width = maxWidth,
            WithAspectRatio = true,
            WithAnnotations = true,
            WithFormFill = true,
            AntiAliasing = PdfAntiAliasing.Text | PdfAntiAliasing.Images
        };

        using var skBitmap = Conversion.ToImage(pdfBytes, page: pageIndex, options: options);
        using var data = skBitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static void ExportPageAsImage(byte[] pdfBytes, int pageIndex, string outputPath, ExportImageFormat format, int dpi = 200)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));

        var options = new RenderOptions
        {
            Dpi = dpi,
            WithAnnotations = true,
            WithFormFill = true,
            AntiAliasing = PdfAntiAliasing.All
        };

        WriteImageOutputAtomically(outputPath, stream =>
        {
            switch (format)
            {
                case ExportImageFormat.Png:
                    Conversion.SavePng(stream, pdfBytes, page: pageIndex, options: options);
                    break;
                case ExportImageFormat.Jpg:
                    Conversion.SaveJpeg(stream, pdfBytes, page: pageIndex, options: options);
                    break;
                case ExportImageFormat.Webp:
                    Conversion.SaveWebp(stream, pdfBytes, page: pageIndex, options: options);
                    break;
                case ExportImageFormat.Bmp:
                {
                    using var skBitmap = Conversion.ToImage(pdfBytes, page: pageIndex, options: options);
                    WriteSkBitmapAsBmp(skBitmap, stream);
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported image export format.");
            }
        });
    }

    private static void WriteImageOutputAtomically(string outputPath, Action<Stream> writeImage)
    {
        string fullPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The output directory could not be resolved.");
        string extension = Path.GetExtension(fullPath);
        string name = Path.GetFileNameWithoutExtension(fullPath);
        string temporaryPath = Path.Combine(directory, $".{name}.{Guid.NewGuid():N}.tmp{extension}");

        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writeImage(stream);
                stream.Flush(flushToDisk: true);
            }

            var info = new FileInfo(temporaryPath);
            if (!info.Exists || info.Length == 0)
                throw new InvalidDataException("The image export did not produce a valid output file.");

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Preserve the original rendering or replacement exception.
            }
        }
    }

    private static void WriteSkBitmapAsBmp(SKBitmap bitmap, Stream output)
    {
        // SkiaSharp's bundled Windows encoder does not include BMP support.
        // Write a standard uncompressed 24-bit BITMAPINFOHEADER instead.
        int rowBytes = checked(bitmap.Width * 3);
        int paddedRowBytes = (rowBytes + 3) & ~3;
        int pixelBytes = checked(paddedRowBytes * bitmap.Height);
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0x4D42);
        writer.Write(checked(54 + pixelBytes));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(bitmap.Width);
        writer.Write(bitmap.Height);
        writer.Write((ushort)1);
        writer.Write((ushort)24);
        writer.Write(0);
        writer.Write(pixelBytes);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        byte[] row = new byte[paddedRowBytes];
        for (int y = bitmap.Height - 1; y >= 0; y--)
        {
            Array.Clear(row);
            for (int x = 0; x < bitmap.Width; x++)
            {
                var color = bitmap.GetPixel(x, y);
                int offset = x * 3;
                row[offset] = color.Blue;
                row[offset + 1] = color.Green;
                row[offset + 2] = color.Red;
            }
            writer.Write(row);
        }
    }

    public static byte[] RenderPagePngBytes(byte[] pdfBytes, int pageIndex, int dpi = 200)
    {
        var options = new RenderOptions
        {
            Dpi = dpi,
            WithAnnotations = true,
            WithFormFill = true,
            AntiAliasing = PdfAntiAliasing.All
        };

        using var ms = new MemoryStream();
        Conversion.SavePng(ms, pdfBytes, page: pageIndex, options: options);
        return ms.ToArray();
    }

    public static BitmapSource BitmapSourceFromPng(byte[] pngBytes)
    {
        // BitmapImage is a DispatcherObject-backed WPF type. Decode it on the
        // owning UI Dispatcher even when PDFium rasterization happened on a worker.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => BitmapSourceFromPng(pngBytes));

        using var ms = new MemoryStream(pngBytes, writable: false);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
