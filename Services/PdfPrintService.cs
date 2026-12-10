using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public enum PrintPageSelectionMode
{
    AllPages,
    CurrentPage,
    CustomRange
}

public enum PrintPageSubset
{
    All,
    OddOnly,
    EvenOnly
}

public enum PrintPaperSize
{
    A4,
    A3,
    Letter,
    Legal
}

public enum PrintOrientationMode
{
    Auto,
    Portrait,
    Landscape
}

public enum PrintScaleMode
{
    FitToPage,
    ActualSize,
    CustomScale
}

public sealed class PrintJobSettings
{
    public string PrinterName { get; set; } = string.Empty;
    public int Copies { get; set; } = 1;
    public PrintPageSelectionMode PageSelectionMode { get; set; } = PrintPageSelectionMode.AllPages;
    public string CustomRangeText { get; set; } = "1";
    public int CurrentPageIndex { get; set; }
    public PrintPageSubset Subset { get; set; } = PrintPageSubset.All;
    public bool ReverseOrder { get; set; }
    public PrintPaperSize PaperSize { get; set; } = PrintPaperSize.A4;
    public PrintOrientationMode Orientation { get; set; } = PrintOrientationMode.Portrait;
    public bool Grayscale { get; set; }
    public PrintScaleMode ScaleMode { get; set; } = PrintScaleMode.FitToPage;
    public double CustomScalePercent { get; set; } = 100.0;
    public double MarginTopMm { get; set; } = 10.0;
    public double MarginBottomMm { get; set; } = 10.0;
    public double MarginLeftMm { get; set; } = 10.0;
    public double MarginRightMm { get; set; } = 10.0;
}

public static class PdfPrintService
{
    private const double DipPerMm = 96.0 / 25.4;
    private const double DipPerPt = 96.0 / 72.0;

    public static List<string> GetInstalledPrinters(out string? defaultPrinterName)
    {
        var printers = new List<string>();
        defaultPrinterName = null;
        try
        {
            using var server = new LocalPrintServer();
            defaultPrinterName = LocalPrintServer.GetDefaultPrintQueue()?.FullName;
            foreach (var q in server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]))
            {
                printers.Add(q.FullName);
                q.Dispose();
            }
        }
        catch
        {
            // Fallback empty list if spooler unavailable
        }
        return printers.Distinct().OrderBy(n => n).ToList();
    }

    public static List<int> ResolvePrintSequence(PrintJobSettings settings, int pageCount)
    {
        if (pageCount <= 0) return [];

        List<int> basePages = settings.PageSelectionMode switch
        {
            PrintPageSelectionMode.CurrentPage => [Math.Clamp(settings.CurrentPageIndex, 0, pageCount - 1)],
            PrintPageSelectionMode.CustomRange => PageRangeParser.Parse(settings.CustomRangeText, pageCount),
            _ => Enumerable.Range(0, pageCount).ToList()
        };

        // Filter Odd / Even using 1-based page numbers
        IEnumerable<int> filtered = settings.Subset switch
        {
            PrintPageSubset.OddOnly => basePages.Where(idx => (idx + 1) % 2 == 1),
            PrintPageSubset.EvenOnly => basePages.Where(idx => (idx + 1) % 2 == 0),
            _ => basePages
        };

        var list = filtered.ToList();
        if (settings.ReverseOrder)
            list.Reverse();

        return list;
    }

    public static (double WidthDip, double HeightDip) GetPaperSizeDip(PrintPaperSize paperSize, bool landscape)
    {
        // Exact ISO / ANSI sizes in WPF DIPs (96 DPI)
        (double w, double h) = paperSize switch
        {
            PrintPaperSize.A3 => (297.0 * DipPerMm, 420.0 * DipPerMm),
            PrintPaperSize.Letter => (8.5 * 96.0, 11.0 * 96.0),
            PrintPaperSize.Legal => (8.5 * 96.0, 14.0 * 96.0),
            _ => (210.0 * DipPerMm, 297.0 * DipPerMm) // A4
        };
        return landscape ? (h, w) : (w, h);
    }

    public static UIElement BuildPreviewSheetVisual(
        BitmapSource pageBitmap,
        double pageWidthPt,
        double pageHeightPt,
        PrintJobSettings settings)
    {
        bool isLandscape = settings.Orientation switch
        {
            PrintOrientationMode.Landscape => true,
            PrintOrientationMode.Portrait => false,
            _ => pageWidthPt > pageHeightPt
        };

        var (sheetW, sheetH) = GetPaperSizeDip(settings.PaperSize, isLandscape);
        double mL = Math.Max(0, settings.MarginLeftMm) * DipPerMm;
        double mT = Math.Max(0, settings.MarginTopMm) * DipPerMm;
        double mR = Math.Max(0, settings.MarginRightMm) * DipPerMm;
        double mB = Math.Max(0, settings.MarginBottomMm) * DipPerMm;

        double contentW = Math.Max(10, sheetW - mL - mR);
        double contentH = Math.Max(10, sheetH - mT - mB);

        double naturalW = pageWidthPt * DipPerPt;
        double naturalH = pageHeightPt * DipPerPt;

        double drawW, drawH;
        switch (settings.ScaleMode)
        {
            case PrintScaleMode.ActualSize:
                drawW = naturalW;
                drawH = naturalH;
                break;
            case PrintScaleMode.CustomScale:
                double factor = Math.Clamp(settings.CustomScalePercent, 10, 300) / 100.0;
                drawW = naturalW * factor;
                drawH = naturalH * factor;
                break;
            default: // FitToPage
                double scale = Math.Min(contentW / Math.Max(1, naturalW), contentH / Math.Max(1, naturalH));
                drawW = naturalW * scale;
                drawH = naturalH * scale;
                break;
        }

        BitmapSource displayBmp = settings.Grayscale ? ConvertToGrayscale(pageBitmap) : pageBitmap;

        var root = new Grid
        {
            Width = sheetW,
            Height = sheetH,
            Background = Brushes.White,
            ClipToBounds = true
        };

        var clipHost = new Grid
        {
            Margin = new Thickness(mL, mT, mR, mB),
            ClipToBounds = true
        };

        var img = new Image
        {
            Source = displayBmp,
            Width = drawW,
            Height = drawH,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        clipHost.Children.Add(img);
        root.Children.Add(clipHost);
        return root;
    }

    public static void PrintDocument(
        byte[] pdfBytes,
        IReadOnlyList<(double WidthPt, double HeightPt)> pageSizes,
        PrintJobSettings settings,
        string jobTitle)
    {
        var sequence = ResolvePrintSequence(settings, pageSizes.Count);
        if (sequence.Count == 0)
            throw new InvalidOperationException("No pages matched the selected print range and Odd/Even filter.");

        using var server = new LocalPrintServer();
        PrintQueue? queue = null;
        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            queue = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
                .FirstOrDefault(q => string.Equals(q.FullName, settings.PrinterName, StringComparison.OrdinalIgnoreCase));
        }
        queue ??= LocalPrintServer.GetDefaultPrintQueue();
        if (queue is null)
            throw new InvalidOperationException("No Windows printer is installed or available.");

        using (queue)
        {
            var ticket = queue.DefaultPrintTicket?.Clone() ?? new PrintTicket();
            ticket.CopyCount = Math.Clamp(settings.Copies, 1, 999);
            ticket.PageMediaSize = settings.PaperSize switch
            {
                PrintPaperSize.A3 => new PageMediaSize(PageMediaSizeName.ISOA3),
                PrintPaperSize.Letter => new PageMediaSize(PageMediaSizeName.NorthAmericaLetter),
                PrintPaperSize.Legal => new PageMediaSize(PageMediaSizeName.NorthAmericaLegal),
                _ => new PageMediaSize(PageMediaSizeName.ISOA4)
            };

            if (settings.Orientation == PrintOrientationMode.Landscape)
                ticket.PageOrientation = PageOrientation.Landscape;
            else if (settings.Orientation == PrintOrientationMode.Portrait)
                ticket.PageOrientation = PageOrientation.Portrait;

            ticket.OutputColor = settings.Grayscale ? OutputColor.Monochrome : OutputColor.Color;

            var paginator = new PdfPrintPaginator(pdfBytes, pageSizes, sequence, settings);
            var writer = PrintQueue.CreateXpsDocumentWriter(queue);
            writer.Write(paginator, ticket);
        }
    }

    private static BitmapSource ConvertToGrayscale(BitmapSource source)
    {
        var gray = new FormatConvertedBitmap();
        gray.BeginInit();
        gray.Source = source;
        gray.DestinationFormat = PixelFormats.Gray8;
        gray.EndInit();
        gray.Freeze();
        return gray;
    }

    private sealed class PdfPrintPaginator : DocumentPaginator
    {
        private readonly byte[] _pdfBytes;
        private readonly IReadOnlyList<(double WidthPt, double HeightPt)> _pageSizes;
        private readonly List<int> _sequence;
        private readonly PrintJobSettings _settings;

        public PdfPrintPaginator(
            byte[] pdfBytes,
            IReadOnlyList<(double WidthPt, double HeightPt)> pageSizes,
            List<int> sequence,
            PrintJobSettings settings)
        {
            _pdfBytes = pdfBytes;
            _pageSizes = pageSizes;
            _sequence = sequence;
            _settings = settings;
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => _sequence.Count;
        public override IDocumentPaginatorSource? Source => null;

        public override Size PageSize
        {
            get
            {
                bool landscape = _settings.Orientation == PrintOrientationMode.Landscape;
                var (w, h) = GetPaperSizeDip(_settings.PaperSize, landscape);
                return new Size(w, h);
            }
            set { }
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            int pdfPageIndex = _sequence[pageNumber];
            var (wPt, hPt) = _pageSizes[pdfPageIndex];
            var bmp = PdfRenderService.RenderPageToBitmapSource(_pdfBytes, pdfPageIndex, 300);

            var visual = BuildPreviewSheetVisual(bmp, wPt, hPt, _settings);
            var framework = (FrameworkElement)visual;
            var size = new Size(framework.Width, framework.Height);
            framework.Measure(size);
            framework.Arrange(new Rect(size));
            framework.UpdateLayout();

            return new DocumentPage(framework, size, new Rect(size), new Rect(size));
        }
    }
}
