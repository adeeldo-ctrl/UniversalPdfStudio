using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UniversalPdfStudio.Models;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace UniversalPdfStudio.Services;

public static class OfficeConversionService
{
    public static void PdfToWord(
        byte[] pdfBytes,
        string outputDocxPath,
        IReadOnlyList<int>? pageIndices = null,
        IProgress<(int Current, int Total)>? progress = null)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pdf.NumberOfPages)
            : Enumerable.Range(0, pdf.NumberOfPages)).ToList();

        using var wordDoc = WordprocessingDocument.Create(outputDocxPath, WordprocessingDocumentType.Document);
        var mainPart = wordDoc.AddMainDocumentPart();
        mainPart.Document = new W.Document(new W.Body());
        var body = mainPart.Document.Body!;

        uint imgIdCounter = 1;

        for (int idx = 0; idx < targets.Count; idx++)
        {
            int pageNum = targets[idx] + 1;
            progress?.Report((idx + 1, targets.Count));

            var page = pdf.GetPage(pageNum);
            var words = page.GetWords().ToList();
            bool wroteContentOnPage = false;

            // Group words into visual lines
            var lines = GroupWordsIntoLines(words);
            foreach (var line in lines)
            {
                string text = string.Join(" ", line.Select(w => w.Text));
                if (string.IsNullOrWhiteSpace(text)) continue;

                wroteContentOnPage = true;
                var firstLetter = line.SelectMany(w => w.Letters).FirstOrDefault();
                double ptSize = firstLetter is not null && firstLetter.PointSize > 1 ? firstLetter.PointSize : 11;
                bool isHeading = ptSize >= 15;
                string halfPoints = Math.Clamp((int)Math.Round(ptSize * 2), 14, 96).ToString();

                var runProps = new W.RunProperties(
                    new W.FontSize { Val = halfPoints },
                    new W.FontSizeComplexScript { Val = halfPoints });
                if (isHeading)
                    runProps.Append(new W.Bold());

                var para = new W.Paragraph(
                    new W.ParagraphProperties(new W.SpacingBetweenLines { After = isHeading ? "160" : "80" }),
                    new W.Run(runProps, new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));
                body.Append(para);
            }

            // Include embedded page images (PNG + JPEG/RawMemory fallback via SkiaSharp)
            foreach (var img in page.GetImages())
            {
                byte[]? pngBytes = null;
                if (img.TryGetPng(out var directPng) && directPng.Length > 0)
                    pngBytes = directPng;
                else if (img.RawMemory.Length > 0)
                    pngBytes = NormalizeImageForXImage(img.RawMemory.ToArray());

                if (pngBytes is not { Length: > 0 }) continue;
                wroteContentOnPage = true;

                var imgPart = mainPart.AddImagePart(ImagePartType.Png);
                using (var ms = new MemoryStream(pngBytes))
                    imgPart.FeedData(ms);

                string relId = mainPart.GetIdOfPart(imgPart);
                long emuW = (long)Math.Clamp(img.Bounds.Width * 12700, 91440, 5486400);
                long emuH = (long)Math.Clamp(img.Bounds.Height * 12700, 91440, 6858000);
                body.Append(CreateWordImageParagraph(relId, imgIdCounter++, emuW, emuH));
            }

            // Fallback for scanned/vector-only pages so no page is ever dropped
            if (!wroteContentOnPage)
            {
                byte[] snapshotPng = PdfRenderService.RenderPagePngBytes(pdfBytes, pageNum - 1, 140);
                var imgPart = mainPart.AddImagePart(ImagePartType.Png);
                using (var ms = new MemoryStream(snapshotPng))
                    imgPart.FeedData(ms);
                string relId = mainPart.GetIdOfPart(imgPart);
                long emuW = (long)Math.Clamp(page.Width * 12700, 91440, 5486400);
                long emuH = (long)Math.Clamp(page.Height * 12700, 91440, 6858000);
                body.Append(CreateWordImageParagraph(relId, imgIdCounter++, emuW, emuH));
            }

            if (idx < targets.Count - 1)
                body.Append(new W.Paragraph(new W.Run(new W.Break { Type = BreakValues.Page })));
        }

        mainPart.Document.Save();
    }

    public static Task<byte[]> WordToPdfAsync(string docxPath)
    {
        if (OfficeNativePdfExport.IsWordAvailable)
            return Task.Run(() => OfficeNativePdfExport.TryExportWordToPdf(docxPath)
                ?? throw new InvalidOperationException("Microsoft Word was detected but native PDF export returned no document."));
        return Task.FromResult(WordToPdf(docxPath));
    }

    public static Task<byte[]> PowerPointToPdfAsync(string pptxPath)
    {
        if (!OfficeNativePdfExport.IsPowerPointAvailable)
            return Task.FromException<byte[]>(new InvalidOperationException("PowerPoint-to-PDF requires Microsoft PowerPoint to be installed."));
        return Task.Run(() => OfficeNativePdfExport.TryExportPowerPointToPdf(pptxPath)
            ?? throw new InvalidOperationException("Microsoft PowerPoint was detected but native PDF export returned no document."));
    }

    public static byte[] WordToPdf(string docxPath)
    {
        PdfFontHelper.EnsureInitialized();
        using var wordDoc = WordprocessingDocument.Open(docxPath, false);
        var mainPart = wordDoc.MainDocumentPart ?? throw new InvalidOperationException("Invalid Word document.");
        var body = mainPart.Document.Body ?? throw new InvalidOperationException("Word document has no body.");

        using var pdf = new PdfSharp.Pdf.PdfDocument();
        const double pageW = 595; // A4 pt
        const double pageH = 842;
        const double margin = 48;
        double contentW = pageW - margin * 2;

        PdfPage currentPage = pdf.AddPage();
        currentPage.Width = XUnit.FromPoint(pageW);
        currentPage.Height = XUnit.FromPoint(pageH);
        XGraphics gfx = XGraphics.FromPdfPage(currentPage);
        double y = margin;

        void EnsureSpace(double neededHeight)
        {
            if (y + neededHeight > pageH - margin)
            {
                gfx.Dispose();
                currentPage = pdf.AddPage();
                currentPage.Width = XUnit.FromPoint(pageW);
                currentPage.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(currentPage);
                y = margin;
            }
        }

        try
        {
            foreach (var elem in body.ChildElements)
            {
                if (elem is W.Paragraph para)
                {
                    // Page break check
                    if (para.Descendants<W.Break>().Any(b => b.Type?.Value == BreakValues.Page))
                    {
                        EnsureSpace(pageH);
                    }

                    // Embedded images inside paragraph
                    foreach (var blip in para.Descendants<A.Blip>())
                    {
                        string? relId = blip.Embed?.Value;
                        if (string.IsNullOrEmpty(relId)) continue;
                        if (mainPart.GetPartById(relId) is ImagePart imgPart)
                        {
                            using var imgStream = imgPart.GetStream();
                            using var ms = new MemoryStream();
                            imgStream.CopyTo(ms);
                            var safePng = NormalizeImageForXImage(ms.ToArray());
                            if (safePng is not null)
                            {
                                using var xms = new MemoryStream(safePng);
                                using var ximg = XImage.FromStream(xms);
                                double ratio = ximg.PixelWidth > 0 ? (double)ximg.PixelHeight / ximg.PixelWidth : 0.75;
                                double drawW = Math.Min(contentW, ximg.PointWidth > 0 ? ximg.PointWidth : 300);
                                double drawH = drawW * ratio;
                                if (drawH > pageH - margin * 2)
                                {
                                    drawH = pageH - margin * 2;
                                    drawW = drawH / Math.Max(0.1, ratio);
                                }
                                EnsureSpace(drawH + 8);
                                gfx.DrawImage(ximg, margin, y, drawW, drawH);
                                y += drawH + 8;
                            }
                        }
                    }

                    var styleId = para.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
                    double defaultSize = styleId switch
                    {
                        "Title" => 22,
                        "Heading1" => 18,
                        "Heading2" => 15,
                        "Heading3" => 13,
                        _ => 11
                    };
                    bool defaultBold = styleId is not null && (styleId.StartsWith("Heading") || styleId == "Title");

                    var runs = para.Elements<W.Run>().ToList();
                    if (runs.Count == 0)
                    {
                        y += 8;
                        continue;
                    }

                    var fullText = string.Concat(runs.Select(r => string.Concat(r.Elements<W.Text>().Select(t => t.Text))));
                    if (string.IsNullOrWhiteSpace(fullText))
                    {
                        y += 8;
                        continue;
                    }

                    var firstProps = runs[0].RunProperties;
                    double fontSize = defaultSize;
                    if (double.TryParse(firstProps?.FontSize?.Val?.Value, out double halfPts) && halfPts > 0)
                        fontSize = halfPts / 2.0;

                    bool bold = defaultBold || firstProps?.Bold is not null;
                    bool italic = firstProps?.Italic is not null;
                    string colorHex = firstProps?.Color?.Val?.Value is { Length: 6 } hex && hex != "auto" ? $"#{hex}" : "#111827";

                    var font = PdfFontHelper.CreateXFont("Segoe UI", Math.Clamp(fontSize, 8, 36), bold, italic);
                    var brush = new XSolidBrush(PdfEditorService.ParseXColor(colorHex));
                    double lineHeight = fontSize * 1.38;

                    foreach (var wrapped in WrapText(gfx, fullText, font, contentW))
                    {
                        EnsureSpace(lineHeight);
                        gfx.DrawString(wrapped, font, brush, new XPoint(margin, y + fontSize));
                        y += lineHeight;
                    }
                    y += defaultBold ? 8 : 5;
                }
                else if (elem is W.Table table)
                {
                    var rows = table.Elements<W.TableRow>().ToList();
                    if (rows.Count == 0) continue;
                    int maxCols = Math.Max(1, rows.Max(r => r.Elements<W.TableCell>().Count()));
                    double colW = contentW / maxCols;
                    var cellFont = PdfFontHelper.CreateXFont("Segoe UI", 9.5, false, false);
                    var headerFont = PdfFontHelper.CreateXFont("Segoe UI", 9.5, true, false);
                    var pen = new XPen(XColors.Gray, 0.6);

                    for (int rIdx = 0; rIdx < rows.Count; rIdx++)
                    {
                        var cells = rows[rIdx].Elements<W.TableCell>().ToList();
                        var font = rIdx == 0 ? headerFont : cellFont;

                        var cellLines = cells.Select(c =>
                            WrapText(gfx, c.InnerText.Trim(), font, Math.Max(20, colW - 8))).ToList();
                        int maxLines = Math.Max(1, cellLines.DefaultIfEmpty([]).Max(l => l.Count));
                        double rowH = maxLines * 13 + 8;

                        EnsureSpace(rowH);

                        for (int cIdx = 0; cIdx < maxCols; cIdx++)
                        {
                            double cx = margin + cIdx * colW;
                            if (rIdx == 0)
                                gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(240, 244, 250)), cx, y, colW, rowH);
                            gfx.DrawRectangle(pen, cx, y, colW, rowH);

                            if (cIdx < cellLines.Count)
                            {
                                double ly = y + 12;
                                foreach (var ln in cellLines[cIdx])
                                {
                                    gfx.DrawString(ln, font, XBrushes.Black, new XPoint(cx + 4, ly));
                                    ly += 13;
                                }
                            }
                        }
                        y += rowH;
                    }
                    y += 8;
                }
            }
        }
        finally
        {
            gfx.Dispose();
        }

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static void PdfToExcel(
        byte[] pdfBytes,
        string outputXlsxPath,
        IReadOnlyList<int>? pageIndices = null,
        IProgress<(int Current, int Total)>? progress = null,
        bool separateWorksheets = true)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pdf.NumberOfPages)
            : Enumerable.Range(0, pdf.NumberOfPages)).ToList();

        using var spreadsheet = SpreadsheetDocument.Create(outputXlsxPath, SpreadsheetDocumentType.Workbook);
        var workbookPart = spreadsheet.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        WorksheetPart? combinedPart = null;
        S.SheetData? combinedData = null;
        uint combinedRow = 1;
        if (!separateWorksheets)
        {
            combinedPart = workbookPart.AddNewPart<WorksheetPart>();
            combinedData = new S.SheetData();
            combinedPart.Worksheet = new S.Worksheet(combinedData);
            sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(combinedPart), SheetId = 1, Name = "All Pages" });
        }

        for (int idx = 0; idx < targets.Count; idx++)
        {
            int p = targets[idx] + 1;
            progress?.Report((idx + 1, targets.Count));

            var page = pdf.GetPage(p);
            var words = page.GetWords().ToList();
            var lines = GroupWordsIntoLines(words);

            // Infer column start X positions across the page
            var cellChunksPerRow = new List<List<(double X, string Text)>>();
            foreach (var line in lines)
            {
                var ordered = line.OrderBy(w => w.BoundingBox.Left).ToList();
                var chunks = new List<(double X, string Text)>();
                if (ordered.Count == 0) continue;

                var sb = new StringBuilder(ordered[0].Text);
                double chunkX = ordered[0].BoundingBox.Left;
                for (int i = 1; i < ordered.Count; i++)
                {
                    double gap = ordered[i].BoundingBox.Left - ordered[i - 1].BoundingBox.Right;
                    double splitThreshold = Math.Max(12.0, ordered[i - 1].BoundingBox.Height * 1.4);
                    if (gap > splitThreshold)
                    {
                        chunks.Add((chunkX, sb.ToString()));
                        sb.Clear();
                        sb.Append(ordered[i].Text);
                        chunkX = ordered[i].BoundingBox.Left;
                    }
                    else
                    {
                        sb.Append(' ').Append(ordered[i].Text);
                    }
                }
                chunks.Add((chunkX, sb.ToString()));
                cellChunksPerRow.Add(chunks);
            }

            // Cluster chunk X coordinates into column anchors
            var colAnchors = new List<double>();
            foreach (var x in cellChunksPerRow.SelectMany(r => r.Select(c => c.X)).OrderBy(x => x))
            {
                if (colAnchors.Count == 0 || x - colAnchors[^1] > 28)
                    colAnchors.Add(x);
            }
            if (colAnchors.Count == 0) colAnchors.Add(0);

            WorksheetPart wsPart;
            S.SheetData sheetData;
            uint rowIndex;
            if (separateWorksheets)
            {
                wsPart = workbookPart.AddNewPart<WorksheetPart>();
                sheetData = new S.SheetData();
                wsPart.Worksheet = new S.Worksheet(sheetData);
                sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(wsPart), SheetId = (uint)(idx + 1), Name = $"Page {p}" });
                rowIndex = 1;
            }
            else
            {
                wsPart = combinedPart!; sheetData = combinedData!; rowIndex = combinedRow;
                if (idx > 0) rowIndex++;
                sheetData.Append(new S.Row { RowIndex = rowIndex, Height = 8, CustomHeight = true });
                rowIndex++;
                combinedRow = rowIndex;
            }
            foreach (var rowChunks in cellChunksPerRow)
            {
                var row = new S.Row { RowIndex = rowIndex };
                var colValues = new Dictionary<int, string>();

                foreach (var (x, text) in rowChunks)
                {
                    int nearestCol = 0;
                    double bestDist = double.MaxValue;
                    for (int c = 0; c < colAnchors.Count; c++)
                    {
                        double d = Math.Abs(x - colAnchors[c]);
                        if (d < bestDist) { bestDist = d; nearestCol = c; }
                    }
                    colValues[nearestCol] = colValues.TryGetValue(nearestCol, out var existing)
                        ? $"{existing} {text}"
                        : text;
                }

                foreach (var kv in colValues.OrderBy(k => k.Key))
                {
                    string cellRef = $"{GetExcelColumnName(kv.Key + 1)}{rowIndex}";
                    bool isNumeric = double.TryParse(kv.Value, out _);
                    row.Append(new S.Cell
                    {
                        CellReference = cellRef,
                        DataType = isNumeric ? S.CellValues.Number : S.CellValues.InlineString,
                        InlineString = isNumeric ? null : new S.InlineString(new S.Text(kv.Value)),
                        CellValue = isNumeric ? new S.CellValue(kv.Value) : null
                    });
                }

                sheetData.Append(row);
                rowIndex++;
            }
            if (!separateWorksheets) combinedRow = rowIndex;
            wsPart.Worksheet.Save();
        }

        workbookPart.Workbook.Save();
    }

    public static Task<byte[]> ExcelToPdfAsync(string xlsxPath)
    {
        // Native Excel automation runs away from the WPF dispatcher on its own
        // STA thread. The Open XML/PdfSharp fallback remains on the caller's
        // dispatcher because its Windows font backend can touch WPF-owned fonts.
        if (ExcelNativePdfExport.IsAvailable)
            return Task.Run(() => ExcelNativePdfExport.TryExportWithInstalledExcel(xlsxPath)
                ?? throw new InvalidOperationException("Microsoft Excel was detected but its native PDF export could not be started."));

        return Task.FromResult(ExcelToPdfFallback(xlsxPath));
    }

    public static byte[] ExcelToPdf(string xlsxPath)
    {
        // Synchronous compatibility entry point. Call ExcelToPdfAsync from UI code.
        var nativePdf = ExcelNativePdfExport.TryExportWithInstalledExcel(xlsxPath);
        return nativePdf ?? ExcelToPdfFallback(xlsxPath);
    }

    private static byte[] ExcelToPdfFallback(string xlsxPath)
    {
        PdfFontHelper.EnsureInitialized();
        using var spreadsheet = SpreadsheetDocument.Open(xlsxPath, false);
        var wbPart = spreadsheet.WorkbookPart ?? throw new InvalidOperationException("Invalid Excel workbook.");
        var sharedStrings = wbPart.SharedStringTablePart?.SharedStringTable?
            .Elements<S.SharedStringItem>()
            .Select(s => s.InnerText)
            .ToList() ?? [];

        using var pdf = new PdfSharp.Pdf.PdfDocument();

        foreach (var sheet in wbPart.Workbook.Descendants<S.Sheet>())
        {
            if (sheet.Id?.Value is null) continue;
            if (wbPart.GetPartById(sheet.Id.Value) is not WorksheetPart wsPart) continue;

            var rows = wsPart.Worksheet.Descendants<S.Row>().ToList();
            if (rows.Count == 0) continue;

            var tableData = new List<List<string>>();
            int maxCols = 1;

            foreach (var r in rows)
            {
                var rowVals = new Dictionary<int, string>();
                foreach (var cell in r.Elements<S.Cell>())
                {
                    int colIdx = GetColumnIndexFromRef(cell.CellReference?.Value);
                    maxCols = Math.Max(maxCols, colIdx + 1);
                    rowVals[colIdx] = ReadCellText(cell, sharedStrings);
                }
                var list = new List<string>(maxCols);
                for (int c = 0; c < maxCols; c++)
                    list.Add(rowVals.GetValueOrDefault(c, string.Empty));
                tableData.Add(list);
            }

            // Normalize row lengths
            foreach (var row in tableData)
                while (row.Count < maxCols) row.Add(string.Empty);

            bool landscape = maxCols > 5;
            double pageW = landscape ? 842 : 595;
            double pageH = landscape ? 595 : 842;
            const double margin = 36;
            double availW = pageW - margin * 2;
            double colW = Math.Max(48, availW / maxCols);

            // Split wide tables across column bands if needed, or shrink to fit cleanly up to 12 cols
            double effectiveColW = availW / maxCols;
            double fontSize = maxCols > 8 ? 7.5 : 9.0;
            var headerFont = PdfFontHelper.CreateXFont("Segoe UI", fontSize + 0.5, true, false);
            var cellFont = PdfFontHelper.CreateXFont("Segoe UI", fontSize, false, false);
            var titleFont = PdfFontHelper.CreateXFont("Segoe UI", 13, true, false);
            var gridPen = new XPen(XColor.FromArgb(200, 208, 220), 0.6);

            PdfPage page = pdf.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            XGraphics gfx = XGraphics.FromPdfPage(page);
            double y = margin;

            gfx.DrawString(sheet.Name?.Value ?? "Sheet", titleFont, XBrushes.Black, new XPoint(margin, y + 12));
            y += 26;

            try
            {
                for (int r = 0; r < tableData.Count; r++)
                {
                    var font = r == 0 ? headerFont : cellFont;
                    double rowH = fontSize * 1.9 + 4;

                    if (y + rowH > pageH - margin)
                    {
                        gfx.Dispose();
                        page = pdf.AddPage();
                        page.Width = XUnit.FromPoint(pageW);
                        page.Height = XUnit.FromPoint(pageH);
                        gfx = XGraphics.FromPdfPage(page);
                        y = margin;
                    }

                    for (int c = 0; c < maxCols; c++)
                    {
                        double cx = margin + c * effectiveColW;
                        if (r == 0)
                            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(232, 238, 248)), cx, y, effectiveColW, rowH);
                        else if (r % 2 == 1)
                            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(250, 251, 253)), cx, y, effectiveColW, rowH);

                        gfx.DrawRectangle(gridPen, cx, y, effectiveColW, rowH);

                        string val = tableData[r][c];
                        if (!string.IsNullOrEmpty(val))
                        {
                            string clipped = ClipToWidth(gfx, val, font, effectiveColW - 6);
                            gfx.DrawString(clipped, font, XBrushes.Black, new XPoint(cx + 3, y + fontSize + 4));
                        }
                    }

                    y += rowH;
                }
            }
            finally
            {
                gfx.Dispose();
            }
        }

        if (pdf.PageCount == 0)
            pdf.AddPage();

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static byte[] ImagesToPdf(IReadOnlyList<string> imagePaths)
    {
        PdfFontHelper.EnsureInitialized();
        using var pdf = new PdfSharp.Pdf.PdfDocument();
        const double margin = 24;

        foreach (var path in imagePaths)
        {
            if (!File.Exists(path)) continue;
            byte[] raw = File.ReadAllBytes(path);
            byte[]? pngBytes = NormalizeImageForXImage(raw);
            if (pngBytes is null) continue;

            using var ms = new MemoryStream(pngBytes);
            using var ximg = XImage.FromStream(ms);

            bool landscape = ximg.PixelWidth > ximg.PixelHeight;
            double pageW = landscape ? 792 : 612;
            double pageH = landscape ? 612 : 792;

            var page = pdf.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);

            double availW = pageW - margin * 2;
            double availH = pageH - margin * 2;
            double scale = Math.Min(availW / Math.Max(1, ximg.PointWidth), availH / Math.Max(1, ximg.PointHeight));
            double drawW = ximg.PointWidth * scale;
            double drawH = ximg.PointHeight * scale;
            double x = (pageW - drawW) / 2.0;
            double y = (pageH - drawH) / 2.0;

            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(ximg, x, y, drawW, drawH);
        }

        if (pdf.PageCount == 0)
            throw new InvalidOperationException("No valid images were provided.");

        using var outMs = new MemoryStream();
        pdf.Save(outMs, false);
        return outMs.ToArray();
    }

    public static List<string> PdfToImages(
        byte[] pdfBytes,
        string outputDir,
        string baseName,
        ExportImageFormat format,
        IReadOnlyList<int>? pageIndices = null,
        int dpi = 200,
        IProgress<(int Current, int Total)>? progress = null)
    {
        Directory.CreateDirectory(outputDir);
        int count = PdfRenderService.GetPageMetas(pdfBytes).Count;
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < count)
            : Enumerable.Range(0, count)).ToList();

        string ext = format switch
        {
            ExportImageFormat.Jpg => "jpg",
            ExportImageFormat.Bmp => "bmp",
            ExportImageFormat.Webp => "webp",
            _ => "png"
        };

        var paths = new List<string>(targets.Count);
        for (int idx = 0; idx < targets.Count; idx++)
        {
            int pageIndex = targets[idx];
            progress?.Report((idx + 1, targets.Count));
            string outPath = Path.Combine(outputDir, $"{baseName}_page_{pageIndex + 1}.{ext}");
            PdfRenderService.ExportPageAsImage(pdfBytes, pageIndex, outPath, format, dpi);
            paths.Add(outPath);
        }
        return paths;
    }

    public static void PdfToPowerPoint(
        byte[] pdfBytes,
        string outputPptxPath,
        IReadOnlyList<int>? pageIndices = null,
        int dpi = 200,
        IProgress<(int Current, int Total)>? progress = null)
    {
        var pageMetas = PdfRenderService.GetPageMetas(pdfBytes);
        var targets = (pageIndices is { Count: > 0 }
            ? pageIndices.Where(i => i >= 0 && i < pageMetas.Count).Distinct().ToList()
            : Enumerable.Range(0, pageMetas.Count).ToList());
        if (targets.Count == 0) throw new InvalidOperationException("The selected page range contains no pages.");

        // Use a custom presentation size based on the widest and tallest selected page.
        // Each slide image is fitted inside that canvas without changing its aspect ratio.
        long slideW = (long)Math.Ceiling(targets.Max(i => pageMetas[i].WidthPt) * 12700d);
        long slideH = (long)Math.Ceiling(targets.Max(i => pageMetas[i].HeightPt) * 12700d);
        slideW = Math.Clamp(slideW, 914400L, 51206400L);
        slideH = Math.Clamp(slideH, 914400L, 51206400L);

        XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";

        string outputFullPath = Path.GetFullPath(outputPptxPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputFullPath)!);
        using var file = new FileStream(outputFullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);

        var contentTypes = new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/presentation.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/slideMasters/slideMaster1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/slideLayouts/slideLayout1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/ppt/theme/theme1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.theme+xml")));
        for (int i = 0; i < targets.Count; i++)
            contentTypes.Add(new XElement(ct + "Override", new XAttribute("PartName", $"/ppt/slides/slide{i + 1}.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.slide+xml")));
        AddOpenXmlPart(archive, "[Content_Types].xml", contentTypes);

        AddOpenXmlPart(archive, "_rels/.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "ppt/presentation.xml"))));

        var slideIds = new XElement(p + "sldIdLst");
        for (int i = 0; i < targets.Count; i++)
            slideIds.Add(new XElement(p + "sldId", new XAttribute("id", 256 + i), new XAttribute(r + "id", $"rId{i + 2}")));

        AddOpenXmlPart(archive, "ppt/presentation.xml",
            new XElement(p + "presentation",
                new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
                new XElement(p + "sldMasterIdLst", new XElement(p + "sldMasterId", new XAttribute("id", 2147483648U), new XAttribute(r + "id", "rId1"))),
                slideIds,
                new XElement(p + "sldSz", new XAttribute("cx", slideW), new XAttribute("cy", slideH), new XAttribute("type", "custom")),
                new XElement(p + "notesSz", new XAttribute("cx", 6858000), new XAttribute("cy", 9144000)),
                new XElement(p + "defaultTextStyle")));

        var presentationRels = new XElement(rel + "Relationships",
            new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"), new XAttribute("Target", "slideMasters/slideMaster1.xml")));
        for (int i = 0; i < targets.Count; i++)
            presentationRels.Add(new XElement(rel + "Relationship", new XAttribute("Id", $"rId{i + 2}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide"), new XAttribute("Target", $"slides/slide{i + 1}.xml")));
        AddOpenXmlPart(archive, "ppt/_rels/presentation.xml.rels", presentationRels);

        AddOpenXmlPart(archive, "ppt/slideMasters/slideMaster1.xml", CreateImageDeckSlideMaster(p, a, r));
        AddOpenXmlPart(archive, "ppt/slideMasters/_rels/slideMaster1.xml.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout"), new XAttribute("Target", "../slideLayouts/slideLayout1.xml")),
                new XElement(rel + "Relationship", new XAttribute("Id", "rId2"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme"), new XAttribute("Target", "../theme/theme1.xml"))));
        AddOpenXmlPart(archive, "ppt/slideLayouts/slideLayout1.xml", CreateImageDeckSlideLayout(p, a, r));
        AddOpenXmlPart(archive, "ppt/slideLayouts/_rels/slideLayout1.xml.rels",
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"), new XAttribute("Target", "../slideMasters/slideMaster1.xml"))));
        AddOpenXmlPart(archive, "ppt/theme/theme1.xml", CreateImageDeckTheme(a));

        for (int i = 0; i < targets.Count; i++)
        {
            int pageIndex = targets[i];
            progress?.Report((i + 1, targets.Count));
            var meta = pageMetas[pageIndex];
            var pagePng = PdfRenderService.RenderPagePngBytes(pdfBytes, pageIndex, Math.Clamp(dpi, 72, 600));
            double scale = Math.Min(slideW / (meta.WidthPt * 12700d), slideH / (meta.HeightPt * 12700d));
            long pictureW = (long)Math.Round(meta.WidthPt * 12700d * scale);
            long pictureH = (long)Math.Round(meta.HeightPt * 12700d * scale);
            long offsetX = Math.Max(0, (slideW - pictureW) / 2);
            long offsetY = Math.Max(0, (slideH - pictureH) / 2);

            AddOpenXmlPart(archive, $"ppt/slides/slide{i + 1}.xml", CreateImageDeckSlide(p, a, r, i + 1, offsetX, offsetY, pictureW, pictureH));
            AddOpenXmlPart(archive, $"ppt/slides/_rels/slide{i + 1}.xml.rels",
                new XElement(rel + "Relationships",
                    new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"), new XAttribute("Target", $"../media/page{i + 1}.png"))));
            var imageEntry = archive.CreateEntry($"ppt/media/page{i + 1}.png", System.IO.Compression.CompressionLevel.Optimal);
            using var imageStream = imageEntry.Open();
            imageStream.Write(pagePng);
        }
    }

    private static void AddOpenXmlPart(ZipArchive archive, string path, XElement xml)
    {
        var entry = archive.CreateEntry(path, System.IO.Compression.CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false });
        new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), xml).Save(writer);
    }

    private static XElement CreateImageDeckSlideMaster(XNamespace p, XNamespace a, XNamespace r) =>
        new(p + "sldMaster",
            new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XElement(p + "cSld", CreateImageDeckShapeTreeGroup(p, a)),
            new XElement(p + "clrMap", new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"),
                new XAttribute("accent1", "accent1"), new XAttribute("accent2", "accent2"), new XAttribute("accent3", "accent3"), new XAttribute("accent4", "accent4"),
                new XAttribute("accent5", "accent5"), new XAttribute("accent6", "accent6"), new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink")),
            new XElement(p + "sldLayoutIdLst", new XElement(p + "sldLayoutId", new XAttribute("id", 2147483649U), new XAttribute(r + "id", "rId1"))),
            new XElement(p + "txStyles", new XElement(p + "titleStyle"), new XElement(p + "bodyStyle"), new XElement(p + "otherStyle")));

    private static XElement CreateImageDeckSlideLayout(XNamespace p, XNamespace a, XNamespace r) =>
        new(p + "sldLayout", new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XAttribute("type", "blank"), new XAttribute("preserve", "1"),
            new XElement(p + "cSld", new XAttribute("name", "Blank"), CreateImageDeckShapeTreeGroup(p, a)),
            new XElement(p + "clrMapOvr", new XElement(a + "masterClrMapping")));

    private static XElement CreateImageDeckShapeTreeGroup(XNamespace p, XNamespace a) =>
        new XElement(p + "spTree",
            new XElement(p + "nvGrpSpPr", new XElement(p + "cNvPr", new XAttribute("id", "1"), new XAttribute("name", "")), new XElement(p + "cNvGrpSpPr"), new XElement(p + "nvPr")),
            new XElement(p + "grpSpPr", new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(a + "ext", new XAttribute("cx", "0"), new XAttribute("cy", "0")), new XElement(a + "chOff", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(a + "chExt", new XAttribute("cx", "0"), new XAttribute("cy", "0")))));

    private static XElement CreateImageDeckSlide(XNamespace p, XNamespace a, XNamespace r, int pageNumber, long x, long y, long width, long height) =>
        CreateImageDeckSlideCore(p, a, r, pageNumber, x, y, width, height);

    private static XElement CreateImageDeckSlideCore(XNamespace p, XNamespace a, XNamespace r, int pageNumber, long x, long y, long width, long height)
    {
        var shapeTree = CreateImageDeckShapeTreeGroup(p, a);
        shapeTree.Add(new XElement(p + "pic",
            new XElement(p + "nvPicPr", new XElement(p + "cNvPr", new XAttribute("id", "2"), new XAttribute("name", $"PDF page {pageNumber}")),
                new XElement(p + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(p + "nvPr")),
            new XElement(p + "blipFill", new XElement(a + "blip", new XAttribute(r + "embed", "rId1")), new XElement(a + "stretch", new XElement(a + "fillRect"))),
            new XElement(p + "spPr", new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(a + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst")))));
        return new XElement(p + "sld", new XAttribute(XNamespace.Xmlns + "p", p), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", r),
            new XElement(p + "cSld", shapeTree), new XElement(p + "clrMapOvr", new XElement(a + "masterClrMapping")));
    }

    private static XElement CreateImageDeckTheme(XNamespace a)
    {
        var colors = new XElement(a + "clrScheme", new XAttribute("name", "PDF EDITOR"),
            new XElement(a + "dk1", new XElement(a + "srgbClr", new XAttribute("val", "000000"))),
            new XElement(a + "lt1", new XElement(a + "srgbClr", new XAttribute("val", "FFFFFF"))),
            new XElement(a + "dk2", new XElement(a + "srgbClr", new XAttribute("val", "1F1F1F"))),
            new XElement(a + "lt2", new XElement(a + "srgbClr", new XAttribute("val", "F2F2F2"))));
        string[] accents = ["146C43", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5"];
        for (int i = 0; i < accents.Length; i++) colors.Add(new XElement(a + $"accent{i + 1}", new XElement(a + "srgbClr", new XAttribute("val", accents[i]))));
        colors.Add(new XElement(a + "hlink", new XElement(a + "srgbClr", new XAttribute("val", "0563C1"))));
        colors.Add(new XElement(a + "folHlink", new XElement(a + "srgbClr", new XAttribute("val", "954F72"))));

        var fmt = new XElement(a + "fmtScheme", new XAttribute("name", "PDF EDITOR"),
            new XElement(a + "fillStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))))),
            new XElement(a + "lnStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "ln", new XAttribute("w", "6350"), new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))), new XElement(a + "prstDash", new XAttribute("val", "solid"))))),
            new XElement(a + "effectStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "effectStyle", new XElement(a + "effectLst")))),
            new XElement(a + "bgFillStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(a + "solidFill", new XElement(a + "schemeClr", new XAttribute("val", "phClr"))))));
        return new XElement(a + "theme", new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute("name", "PDF EDITOR Page Images"),
            new XElement(a + "themeElements", colors,
                new XElement(a + "fontScheme", new XAttribute("name", "PDF EDITOR"),
                    new XElement(a + "majorFont", new XElement(a + "latin", new XAttribute("typeface", "Arial")), new XElement(a + "ea", new XAttribute("typeface", "")), new XElement(a + "cs", new XAttribute("typeface", ""))),
                    new XElement(a + "minorFont", new XElement(a + "latin", new XAttribute("typeface", "Arial")), new XElement(a + "ea", new XAttribute("typeface", "")), new XElement(a + "cs", new XAttribute("typeface", "")))), fmt));
    }

    public static byte[]? NormalizeImageForXImage(byte[] rawBytes)
    {
        using var bmp = SKBitmap.Decode(rawBytes);
        if (bmp is null) return null;
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static List<List<Word>> GroupWordsIntoLines(List<Word> words)
    {
        var lines = new List<List<Word>>();
        foreach (var w in words.OrderByDescending(w => w.BoundingBox.Bottom).ThenBy(w => w.BoundingBox.Left))
        {
            var matched = lines.FirstOrDefault(g =>
                Math.Abs(g[0].BoundingBox.Bottom - w.BoundingBox.Bottom) <= Math.Max(3.0, g[0].BoundingBox.Height * 0.45));
            if (matched is not null)
                matched.Add(w);
            else
                lines.Add([w]);
        }

        foreach (var line in lines)
            line.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));

        return lines;
    }

    private static List<string> WrapText(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        var result = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Split('\n');
        foreach (var para in paragraphs)
        {
            if (string.IsNullOrEmpty(para)) { result.Add(string.Empty); continue; }
            var words = para.Split(' ');
            var line = new StringBuilder();
            foreach (var word in words)
            {
                string candidate = line.Length == 0 ? word : $"{line} {word}";
                if (gfx.MeasureString(candidate, font).Width <= maxWidth || line.Length == 0)
                {
                    if (line.Length > 0) line.Append(' ');
                    line.Append(word);
                }
                else
                {
                    result.Add(line.ToString());
                    line.Clear();
                    line.Append(word);
                }
            }
            if (line.Length > 0) result.Add(line.ToString());
        }
        return result;
    }

    private static string ClipToWidth(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        if (maxWidth <= 8) return string.Empty;
        if (gfx.MeasureString(text, font).Width <= maxWidth) return text;
        int len = text.Length;
        while (len > 1 && gfx.MeasureString(text[..len] + "…", font).Width > maxWidth)
            len--;
        return len <= 1 ? text[..1] : text[..len] + "…";
    }

    private static string ReadCellText(S.Cell cell, List<string> sharedStrings)
    {
        if (cell.DataType is not null && cell.DataType.Value == S.CellValues.InlineString)
            return cell.InlineString?.InnerText ?? cell.InnerText;

        string raw = cell.CellValue?.Text ?? cell.InnerText;
        if (cell.DataType is null) return raw;

        if (cell.DataType.Value == S.CellValues.SharedString &&
            int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count)
            return sharedStrings[idx];

        if (cell.DataType.Value == S.CellValues.Boolean)
            return raw == "1" ? "TRUE" : "FALSE";

        return raw;
    }

    private static int GetColumnIndexFromRef(string? cellRef)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return 0;
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (!char.IsLetter(ch)) break;
            col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return Math.Max(0, col - 1);
    }

    private static string GetExcelColumnName(int colNumber)
    {
        var sb = new StringBuilder();
        while (colNumber > 0)
        {
            int mod = (colNumber - 1) % 26;
            sb.Insert(0, (char)('A' + mod));
            colNumber = (colNumber - mod) / 26;
        }
        return sb.ToString();
    }

    private static W.Paragraph CreateWordImageParagraph(string relId, uint id, long emuWidth, long emuHeight)
    {
        var element = new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = emuWidth, Cy = emuHeight },
                new DW.DocProperties { Id = id, Name = $"Image {id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = id, Name = $"Image_{id}.png" },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = emuWidth, Cy = emuHeight }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }))
                    )
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });

        return new W.Paragraph(new W.Run(element));
    }
}
