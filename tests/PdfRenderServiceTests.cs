using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Drawing;
using SkiaSharp;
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

    [Fact]
    public void PdfToImages_DeduplicatesRepeatedPageSelections()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_DuplicateImagePage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var outputs = OfficeConversionService.PdfToImages(
                pdfStream.ToArray(), folder, "document", ExportImageFormat.Png, new[] { 0, 0 }, dpi: 72);

            string output = Assert.Single(outputs);
            Assert.True(File.Exists(output));
            Assert.True(new FileInfo(output).Length > 0);
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PdfToImages_ReturnsNoFilesWhenEveryRequestedPageIsInvalid()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_InvalidImagePages_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var outputs = OfficeConversionService.PdfToImages(
                pdfStream.ToArray(), folder, "document", ExportImageFormat.Png, new[] { -1, 5 }, dpi: 72);

            Assert.Empty(outputs);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PdfToImages_DoesNotOverwriteExistingUserFiles()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_ImageCollision_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string existingPath = Path.Combine(folder, "document_page_1.png");
        byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("existing-user-file");
        try
        {
            File.WriteAllBytes(existingPath, sentinel);

            var outputs = OfficeConversionService.PdfToImages(
                pdfStream.ToArray(), folder, "document", ExportImageFormat.Png, new[] { 0 }, dpi: 72);

            string output = Assert.Single(outputs);
            Assert.NotEqual(existingPath, output);
            Assert.Equal("document_page_1 (2).png", Path.GetFileName(output));
            Assert.Equal(sentinel, File.ReadAllBytes(existingPath));
            Assert.True(new FileInfo(output).Length > 0);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PdfToImages_RemovesNewlyCreatedPagesWhenBatchFailsMidway()
    {
        using var document = new PdfDocument();
        document.AddPage();
        document.AddPage();
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_ImageBatchFailure_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string existingPath = Path.Combine(folder, "keep.txt");
        byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("do-not-delete");
        try
        {
            File.WriteAllBytes(existingPath, sentinel);

            Assert.Throws<InvalidOperationException>(() =>
                OfficeConversionService.PdfToImages(
                    pdfStream.ToArray(), folder, "document", ExportImageFormat.Png,
                    new[] { 0, 1 }, dpi: 72, progress: new ThrowOnSecondProgress()));

            Assert.Equal(sentinel, File.ReadAllBytes(existingPath));
            Assert.Equal(new[] { existingPath }, Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class ThrowOnSecondProgress : IProgress<(int Current, int Total)>
    {
        public void Report((int Current, int Total) value)
        {
            if (value.Current == 2)
                throw new InvalidOperationException("Injected image batch failure.");
        }
    }

    [Fact]
    public void ExtractImages_DoesNotOverwriteImagesFromPreviousExtraction()
    {
        byte[] pngBytes;
        using (var bitmap = new SKBitmap(8, 8))
        using (var image = SKImage.FromBitmap(bitmap))
        using (var encoded = image.Encode(SKEncodedImageFormat.Png, 100))
            pngBytes = encoded.ToArray();

        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var imageStream = new MemoryStream(pngBytes))
        using (var image = XImage.FromStream(imageStream))
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawImage(image, 20, 20, 40, 40);
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_ExtractImageCollision_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var first = PdfEditorService.ExtractImages(pdfStream.ToArray(), folder);
            var second = PdfEditorService.ExtractImages(pdfStream.ToArray(), folder);

            string firstPath = Assert.Single(first).FilePath;
            string secondPath = Assert.Single(second).FilePath;
            Assert.NotEqual(firstPath, secondPath);
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.True(new FileInfo(firstPath).Length > 0);
            Assert.True(new FileInfo(secondPath).Length > 0);
            Assert.Equal("page_001_image_001.png", Path.GetFileName(firstPath));
            Assert.Equal("page_001_image_001 (2).png", Path.GetFileName(secondPath));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

}
