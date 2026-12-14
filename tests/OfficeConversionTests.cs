using System.IO;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using DocumentFormat.OpenXml.Spreadsheet;
using PdfSharp;
using PdfSharp.Drawing;
using WordTable = DocumentFormat.OpenXml.Wordprocessing.Table;
using WordText = DocumentFormat.OpenXml.Wordprocessing.Text;
using WordPageSize = DocumentFormat.OpenXml.Wordprocessing.PageSize;
using PdfSharp.Pdf;
using SkiaSharp;
using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Tests;

public sealed class OfficeConversionTests
{
    public OfficeConversionTests() => PdfFontHelper.EnsureInitialized();

    [Fact]
    public void PdfOfficeExports_PreserveExistingDestinationWhenConversionFailsMidWrite()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawString("Atomic export check", new XFont("Arial", 12), XBrushes.Black, new XPoint(40, 50));
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        byte[] sourceBytes = pdfStream.ToArray();

        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_AtomicOffice_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var failProgress = new ThrowOnProgress<(int Current, int Total)>();
        try
        {
            AssertDestinationPreserved("docx", path =>
                OfficeConversionService.PdfToWord(sourceBytes, path, progress: failProgress));
            AssertDestinationPreserved("xlsx", path =>
                OfficeConversionService.PdfToExcel(sourceBytes, path, progress: failProgress));
            AssertDestinationPreserved("visual.xlsx", path =>
                OfficeConversionService.PdfToExcelVisual(sourceBytes, path, dpi: 72, progress: failProgress));
            AssertDestinationPreserved("pptx", path =>
                OfficeConversionService.PdfToPowerPoint(sourceBytes, path, dpi: 72, progress: failProgress));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }

        void AssertDestinationPreserved(string extension, Action<string> export)
        {
            string outputPath = Path.Combine(folder, $"existing.{extension}");
            byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("keep-existing-output");
            File.WriteAllBytes(outputPath, sentinel);

            Assert.Throws<InvalidOperationException>(() => export(outputPath));

            Assert.Equal(sentinel, File.ReadAllBytes(outputPath));
            string temporaryPattern = $".{Path.GetFileNameWithoutExtension(outputPath)}.*.tmp{Path.GetExtension(outputPath)}";
            Assert.Empty(Directory.GetFiles(folder, temporaryPattern));
        }
    }

    private sealed class ThrowOnProgress<T> : IProgress<T>
    {
        public void Report(T value) => throw new InvalidOperationException("Injected conversion failure.");
    }

    [Fact]
    public void PdfToWordPreservesMixedPageSizesAsSeparateSections()
    {
        using var sourcePdf = new PdfDocument();
        var portrait = sourcePdf.AddPage();
        portrait.Width = XUnit.FromPoint(595);
        portrait.Height = XUnit.FromPoint(842);
        var landscape = sourcePdf.AddPage();
        landscape.Width = XUnit.FromPoint(842);
        landscape.Height = XUnit.FromPoint(595);

        using (var graphics = XGraphics.FromPdfPage(portrait))
            graphics.DrawString("Portrait page", new XFont("Arial", 14), XBrushes.Black, new XPoint(40, 50));
        using (var graphics = XGraphics.FromPdfPage(landscape))
            graphics.DrawString("Landscape page", new XFont("Arial", 14), XBrushes.Black, new XPoint(40, 50));

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_WordSections_{Guid.NewGuid():N}.docx");
        try
        {
            OfficeConversionService.PdfToWord(pdfStream.ToArray(), outputPath);
            using var word = WordprocessingDocument.Open(outputPath, false);
            var sections = word.MainDocumentPart!.Document!.Body!.Descendants<SectionProperties>().ToList();
            Assert.Equal(2, sections.Count);
            Assert.NotEqual(sections[0].GetFirstChild<WordPageSize>()!.Width?.Value,
                sections[1].GetFirstChild<WordPageSize>()!.Width?.Value);
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToExcelVisualCreatesOneValidWorksheetPerSelectedPage()
    {
        using var sourcePdf = new PdfDocument();
        sourcePdf.AddPage();
        sourcePdf.AddPage();
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_ExcelVisual_{Guid.NewGuid():N}.xlsx");

        try
        {
            OfficeConversionService.PdfToExcelVisual(pdfStream.ToArray(), outputPath, dpi: 72);
            using var workbook = SpreadsheetDocument.Open(outputPath, false);
            Assert.Equal(2, workbook.WorkbookPart!.WorksheetParts.Count());
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToPowerPointCreatesOneSlidePerSelectedPage()
    {
        using var sourcePdf = new PdfDocument();
        sourcePdf.AddPage();
        sourcePdf.AddPage();
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_PowerPointPages_{Guid.NewGuid():N}.pptx");

        try
        {
            OfficeConversionService.PdfToPowerPoint(pdfStream.ToArray(), outputPath, dpi: 72);
            using var presentation = PresentationDocument.Open(outputPath, false);
            Assert.Equal(2, presentation.PresentationPart!.SlideParts.Count());
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToExcelExportsHeadingRowsWithHeadingStyleAndEditableCells()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            var headingFont = new XFont("Arial", 20, XFontStyleEx.Bold);
            var bodyFont = new XFont("Arial", 12, XFontStyleEx.Regular);
            graphics.DrawString("INVOICE", headingFont, XBrushes.Black, new XPoint(50, 60));
            graphics.DrawString("Item", bodyFont, XBrushes.Black, new XPoint(50, 120));
            graphics.DrawString("Amount", bodyFont, XBrushes.Black, new XPoint(220, 120));
            graphics.DrawString("Paper", bodyFont, XBrushes.Black, new XPoint(50, 150));
            graphics.DrawString("100", bodyFont, XBrushes.Black, new XPoint(220, 150));
        }

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_ExcelHeading_{Guid.NewGuid():N}.xlsx");

        try
        {
            OfficeConversionService.PdfToExcel(pdfStream.ToArray(), outputPath, new[] { 0 });

            using var workbook = SpreadsheetDocument.Open(outputPath, false);
            var worksheet = workbook.WorkbookPart!.WorksheetParts.First().Worksheet;
            var rows = worksheet.GetFirstChild<SheetData>()!.Elements<Row>().ToList();
            Assert.NotEmpty(rows);
            var headingCell = Assert.Single(rows[0].Elements<Cell>());
            Assert.Equal(2U, headingCell.StyleIndex?.Value);
            var styles = workbook.WorkbookPart!.WorkbookStylesPart!.Stylesheet!;
            var headingStyle = styles.CellFormats!.Elements<CellFormat>().ElementAt(2);
            Assert.Equal(1U, headingStyle.FontId?.Value);
            Assert.Equal(0U, headingStyle.FillId?.Value);
            var headingFont = styles.Fonts!.Elements<DocumentFormat.OpenXml.Spreadsheet.Font>().ElementAt(1);
            Assert.NotNull(headingFont.Bold);
            Assert.Equal("FF000000", headingFont.Color?.Rgb?.Value);
            Assert.Equal(PatternValues.None, styles.Fills!.Elements<Fill>().First()
                .GetFirstChild<PatternFill>()?.PatternType?.Value);
            Assert.Equal(CellValues.InlineString, headingCell.DataType?.Value);
            Assert.Equal("INVOICE", headingCell.InlineString?.InnerText);

            var headerCells = rows[1].Elements<Cell>().ToList();
            Assert.Equal(2, headerCells.Count);
            Assert.Equal("Item", headerCells[0].InlineString?.InnerText);
            Assert.Equal("Amount", headerCells[1].InlineString?.InnerText);

            var dataCells = rows[2].Elements<Cell>().ToList();
            Assert.Equal(2, dataCells.Count);
            Assert.Equal("Paper", dataCells[0].InlineString?.InnerText);
            Assert.Equal("100", dataCells[1].CellValue?.Text);
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToWordKeepsEmbeddedImagesAsSeparateWordPictureParts()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);

        byte[] imageBytes;
        using (var bitmap = new SKBitmap(12, 12))
        {
            bitmap.Erase(new SKColor(25, 120, 180));
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            imageBytes = encoded.ToArray();
        }

        using (var graphics = XGraphics.FromPdfPage(page))
        using (var imageStream = new MemoryStream(imageBytes))
        using (var image = XImage.FromStream(imageStream))
        {
            graphics.DrawString("Picture report", new XFont("Arial", 16, XFontStyleEx.Bold),
                XBrushes.Black, new XPoint(50, 60));
            graphics.DrawImage(image, 50, 120, 90, 90);
        }

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_WordImage_{Guid.NewGuid():N}.docx");

        try
        {
            OfficeConversionService.PdfToWord(pdfStream.ToArray(), outputPath);

            using var wordDocument = WordprocessingDocument.Open(outputPath, false);
            var mainPart = wordDocument.MainDocumentPart;
            Assert.NotNull(mainPart);
            var body = mainPart!.Document!.Body!;
            Assert.NotEmpty(mainPart.ImageParts);
            Assert.Contains(body.Descendants<WordText>(), text => text.Text == "Picture");
            Assert.Contains(body.Descendants<Paragraph>(),
                paragraph => paragraph.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>().Any());
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToPowerPointCreatesEditableTextShapesAlongsidePageArtwork()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            var headingFont = new XFont("Arial", 20, XFontStyleEx.Bold);
            var bodyFont = new XFont("Arial", 12, XFontStyleEx.Regular);
            graphics.DrawString("INVOICE", headingFont, XBrushes.Black, new XPoint(50, 60));
            graphics.DrawString("Total Due", bodyFont, XBrushes.Black, new XPoint(50, 120));
            graphics.DrawString("100", bodyFont, XBrushes.Black, new XPoint(220, 120));
        }

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_PowerPointText_{Guid.NewGuid():N}.pptx");

        try
        {
            OfficeConversionService.PdfToPowerPoint(pdfStream.ToArray(), outputPath, new[] { 0 }, dpi: 72);

            using var archive = System.IO.Compression.ZipFile.OpenRead(outputPath);
            var slideEntry = archive.GetEntry("ppt/slides/slide1.xml");
            Assert.NotNull(slideEntry);
            using var slideStream = slideEntry!.Open();
            var slide = System.Xml.Linq.XDocument.Load(slideStream);
            XNamespace presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
            XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

            var editableText = slide.Descendants(presentation + "sp")
                .SelectMany(shape => shape.Descendants(drawing + "t"))
                .Select(text => text.Value)
                .ToList();
            Assert.Contains("INVOICE", editableText);
            Assert.Contains(editableText, value => value.Contains("Total Due", StringComparison.Ordinal));
            Assert.Contains(editableText, value => value.Contains("100", StringComparison.Ordinal));
            Assert.NotEmpty(slide.Descendants(presentation + "pic"));
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToWordCreatesDefinedHeadingStylesAndEditableTableStructure()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            var headingFont = new XFont("Arial", 20, XFontStyleEx.Bold);
            var bodyFont = new XFont("Arial", 12, XFontStyleEx.Regular);
            graphics.DrawString("INVOICE", headingFont, XBrushes.Black, new XPoint(50, 60));
            graphics.DrawString("Item", bodyFont, XBrushes.Black, new XPoint(50, 120));
            graphics.DrawString("Amount", bodyFont, XBrushes.Black, new XPoint(220, 120));
            graphics.DrawString("Paper", bodyFont, XBrushes.Black, new XPoint(50, 150));
            graphics.DrawString("100", bodyFont, XBrushes.Black, new XPoint(220, 150));
        }

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_WordTable_{Guid.NewGuid():N}.docx");

        try
        {
            OfficeConversionService.PdfToWord(pdfStream.ToArray(), outputPath);

            using var wordDocument = WordprocessingDocument.Open(outputPath, false);
            var mainPart = wordDocument.MainDocumentPart;
            Assert.NotNull(mainPart);
            Assert.NotNull(mainPart!.StyleDefinitionsPart);

            var styles = mainPart.StyleDefinitionsPart!.Styles!;
            Assert.Contains(styles.Elements<Style>(), style => style.StyleId?.Value == "Title");
            Assert.Contains(styles.Elements<Style>(), style => style.StyleId?.Value == "Heading1");

            var body = mainPart.Document!.Body!;
            var table = Assert.Single(body.Descendants<WordTable>());
            Assert.Equal(2, table.Elements<TableRow>().Count());
            Assert.Equal(2, table.Elements<TableRow>().First().Elements<TableCell>().Count());
            Assert.Contains(body.Descendants<Paragraph>()
                .SelectMany(paragraph => paragraph.Descendants<WordText>())
                .Select(text => text.Text),
                text => text == "INVOICE");
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }
    [Fact]
    public void PdfToPowerPointFlattensTransparentPagePixelsWithoutBlackBackgroundSpecks()
    {
        using var sourcePdf = new PdfDocument();
        var page = sourcePdf.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);
        var pageBackground = XColor.FromArgb(232, 240, 247);

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            graphics.DrawRectangle(new XSolidBrush(pageBackground), 0, 0, page.Width, page.Height);
            graphics.DrawString("BLACK SPECK REGRESSION", new XFont("Arial", 20, XFontStyleEx.Bold),
                XBrushes.Black, new XPoint(48, 90));
            graphics.DrawString("Editable text over a colored page", new XFont("Arial", 12),
                XBrushes.Black, new XPoint(48, 130));
        }

        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_PowerPointBackground_{Guid.NewGuid():N}.pptx");

        try
        {
            OfficeConversionService.PdfToPowerPoint(pdfStream.ToArray(), outputPath, new[] { 0 }, dpi: 96);

            using var archive = System.IO.Compression.ZipFile.OpenRead(outputPath);
            var pageEntry = archive.GetEntry("ppt/media/page1.png");
            Assert.NotNull(pageEntry);
            using var pageStream = pageEntry!.Open();
            using var bitmap = SKBitmap.Decode(pageStream);
            Assert.NotNull(bitmap);

            // The slide artwork must be fully opaque; transparent black RGB values
            // from PDFium must never leak through to PowerPoint as black specks.
            for (int y = 0; y < bitmap!.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                Assert.Equal(255, bitmap.GetPixel(x, y).Alpha);

            var untouchedBackground = bitmap.GetPixel(8, 8);
            Assert.InRange(Math.Abs(untouchedBackground.Red - 232), 0, 3);
            Assert.InRange(Math.Abs(untouchedBackground.Green - 240), 0, 3);
            Assert.InRange(Math.Abs(untouchedBackground.Blue - 247), 0, 3);
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }


    [Fact]
    public void PdfToExcelDeduplicatesRepeatedPageSelections()
    {
        using var sourcePdf = new PdfDocument();
        sourcePdf.AddPage();
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_ExcelDuplicatePages_{Guid.NewGuid():N}.xlsx");

        try
        {
            OfficeConversionService.PdfToExcel(pdfStream.ToArray(), outputPath, new[] { 0, 0, 0 });
            using var workbook = SpreadsheetDocument.Open(outputPath, false);
            var sheets = workbook.WorkbookPart!.Workbook.Sheets!.Elements<Sheet>().ToList();
            Assert.Single(sheets);
            Assert.Equal("Page 1", sheets[0].Name?.Value);
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToExcelRejectsSelectionWithoutValidPages()
    {
        using var sourcePdf = new PdfDocument();
        sourcePdf.AddPage();
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);
        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_ExcelInvalidPages_{Guid.NewGuid():N}.xlsx");

        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                OfficeConversionService.PdfToExcel(pdfStream.ToArray(), outputPath, new[] { 4, -1 }));
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void PdfToWord_DeduplicatesRepeatedPageSelections()
    {
        using var sourcePdf = new PdfDocument();
        sourcePdf.AddPage();
        using var pdfStream = new MemoryStream();
        sourcePdf.Save(pdfStream, false);

        string outputPath = Path.Combine(Path.GetTempPath(), $"PdfEditor_WordDuplicatePages_{Guid.NewGuid():N}.docx");
        try
        {
            OfficeConversionService.PdfToWord(pdfStream.ToArray(), outputPath, new[] { 0, 0 });

            using var word = WordprocessingDocument.Open(outputPath, false);
            var sections = word.MainDocumentPart!.Document!.Body!.Descendants<SectionProperties>().ToList();
            Assert.Single(sections);
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

}
