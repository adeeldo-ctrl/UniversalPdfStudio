using System.IO;
using PdfSharp.Pdf;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Tests;

public sealed class PdfRenderServiceTests
{
    [Fact]
    public void ImageExport_PreservesExistingDestinationWhenRenderingFails()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_AtomicImage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string outputPath = Path.Combine(folder, "existing.png");
        byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("keep-existing-image");

        try
        {
            File.WriteAllBytes(outputPath, sentinel);

            Assert.ThrowsAny<Exception>(() =>
                PdfRenderService.ExportPageAsImage(
                    pdfStream.ToArray(), pageIndex: 50, outputPath, ExportImageFormat.Png, dpi: 72));

            Assert.Equal(sentinel, File.ReadAllBytes(outputPath));
            Assert.Empty(Directory.GetFiles(folder, ".existing.*.tmp.png"));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
    [Theory]
    [InlineData(ExportImageFormat.Png, ".png")]
    [InlineData(ExportImageFormat.Jpg, ".jpg")]
    [InlineData(ExportImageFormat.Bmp, ".bmp")]
    [InlineData(ExportImageFormat.Webp, ".webp")]
    public void ImageExport_WritesNonEmptyOutputForEverySupportedFormat(ExportImageFormat format, string extension)
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_Image_{Guid.NewGuid():N}{extension}");
        try
        {
            PdfRenderService.ExportPageAsImage(pdfStream.ToArray(), 0, outputPath, format, dpi: 72);

            Assert.True(File.Exists(outputPath));
            Assert.True(new FileInfo(outputPath).Length > 0);
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

}
