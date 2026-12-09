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
    public void IncludesQueryRelevantPagesOutsideTheCurrentPageWindow()
    {
        using var sourcePdf = new PdfDocument();
        for (int pageNumber = 1; pageNumber <= 15; pageNumber++)
        {
            var page = sourcePdf.AddPage();
            using var graphics = XGraphics.FromPdfPage(page);
            string pageText = pageNumber == 2
                ? "Invoice total amount 500"
                : $"Document page {pageNumber}";
            graphics.DrawString(pageText, new XFont("Arial", 12, XFontStyleEx.Regular),
                XBrushes.Black, new XPoint(50, 80));
        }

        using var stream = new MemoryStream();
        sourcePdf.Save(stream, false);

        var result = AiPdfContextExtractor.Extract(
            stream.ToArray(),
            currentPageNumber: 15,
            query: "What is the invoice total amount?",
            maxPages: 5);

        Assert.Contains(2, result.IncludedPages);
        Assert.Contains("[PDF page 2]", result.Text);
        Assert.Contains("Invoice total amount 500", result.Text);
        Assert.Contains("Query-matched page(s): 2", result.Scope);
    }

    [Theory]
    [InlineData("page 7")]
    [InlineData("page number 7")]
    [InlineData("safha 7")]
    [InlineData("صفحہ 7")]
    [InlineData("صفحہ نمبر 7")]
    public void IncludesExplicitlyRequestedPage(string request)
    {
        using var sourcePdf = new PdfDocument();
        for (int pageNumber = 1; pageNumber <= 15; pageNumber++)
        {
            var page = sourcePdf.AddPage();
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawString($"Unique content for page {pageNumber}", new XFont("Arial", 12, XFontStyleEx.Regular),
                XBrushes.Black, new XPoint(50, 80));
        }

        using var stream = new MemoryStream();
        sourcePdf.Save(stream, false);

        var result = AiPdfContextExtractor.Extract(
            stream.ToArray(),
            currentPageNumber: 2,
            query: request,
            maxPages: 4);

        Assert.Contains(7, result.IncludedPages);
        Assert.Contains("[PDF page 7]", result.Text);
        Assert.Contains("Unique content for page 7", result.Text);
        Assert.Contains("Explicitly requested page(s): 7", result.Scope);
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
