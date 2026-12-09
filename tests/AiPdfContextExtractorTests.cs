using System.IO;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Ai.Tests;

public sealed class AiPdfContextExtractorTests
{
    public AiPdfContextExtractorTests() => PdfFontHelper.EnsureInitialized();

    [Fact]
    public void ExtractsTextWithPageLabelsFromShortPdf()
    {
        using var sourcePdf = new PdfDocument();
        for (int pageNumber = 1; pageNumber <= 3; pageNumber++)
        {
            var page = sourcePdf.AddPage();
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawString($"Document page {pageNumber}", new XFont("Arial", 12, XFontStyleEx.Regular),
                XBrushes.Black, new XPoint(50, 80));
        }

        using var stream = new MemoryStream();
        sourcePdf.Save(stream, false);

        var result = AiPdfContextExtractor.Extract(stream.ToArray(), currentPageNumber: 2);

        Assert.Equal(3, result.TotalPages);
        Assert.Equal(new[] { 1, 2, 3 }, result.IncludedPages);
        Assert.Contains("[PDF page 1]", result.Text);
        Assert.Contains("Document page 1", result.Text);
        Assert.Contains("[PDF page 2]", result.Text);
        Assert.Contains("Document page 2", result.Text);
        Assert.Contains("[PDF page 3]", result.Text);
        Assert.Contains("Document page 3", result.Text);
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void BoundsLongPdfToFirstPageAndCurrentPageWindow()
    {
        using var sourcePdf = new PdfDocument();
        for (int pageNumber = 1; pageNumber <= 15; pageNumber++)
        {
            var page = sourcePdf.AddPage();
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawString($"Document page {pageNumber}", new XFont("Arial", 12, XFontStyleEx.Regular),
                XBrushes.Black, new XPoint(50, 80));
        }

        using var stream = new MemoryStream();
        sourcePdf.Save(stream, false);

        var result = AiPdfContextExtractor.Extract(
            stream.ToArray(),
            currentPageNumber: 15,
            maxPages: 5);

        Assert.Equal(15, result.TotalPages);
        Assert.True(result.IsTruncated);
        Assert.Equal(5, result.IncludedPages.Count);
        Assert.Contains(1, result.IncludedPages);
        Assert.Contains(15, result.IncludedPages);
        Assert.Contains("[PDF page 15]", result.Text);
        Assert.DoesNotContain("[PDF page 2]", result.Text);
    }
}
