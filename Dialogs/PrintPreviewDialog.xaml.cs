using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public partial class PrintPreviewDialog : Window
{
    private readonly byte[] _pdfBytes;
    private readonly List<PdfPageViewModel> _pages;
    private readonly int _currentPageIndex;
    private readonly string _jobTitle;
    private readonly Dictionary<int, BitmapSource> _previewCache = [];
    private List<int> _sequence = [];
    private int _previewSlot;
    private bool _ready;

    public PrintPreviewDialog(byte[] pdfBytes, IReadOnlyList<PdfPageViewModel> pages, int currentPageIndex, string jobTitle)
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
        _pdfBytes = pdfBytes;
        _pages = pages.ToList();
        _currentPageIndex = currentPageIndex;
        _jobTitle = jobTitle;

        var printers = PdfPrintService.GetInstalledPrinters(out var defaultPrinter);
        foreach (var p in printers)
            PrinterCombo.Items.Add(p);
        if (!string.IsNullOrEmpty(defaultPrinter) && printers.Contains(defaultPrinter))
            PrinterCombo.SelectedItem = defaultPrinter;
        else if (PrinterCombo.Items.Count > 0)
            PrinterCombo.SelectedIndex = 0;

        CustomRangeBox.Text = $"1-{Math.Max(1, _pages.Count)}";
        _ready = true;
        RefreshSequenceAndPreview();
    }

    private PrintJobSettings BuildSettings()
    {
        var subset = SubsetCombo.SelectedItem is ComboBoxItem si &&
                     Enum.TryParse<PrintPageSubset>(si.Tag?.ToString(), out var sub)
            ? sub : PrintPageSubset.All;

        var paper = PaperSizeCombo.SelectedItem is ComboBoxItem pi &&
                    Enum.TryParse<PrintPaperSize>(pi.Tag?.ToString(), out var pap)
            ? pap : PrintPaperSize.A4;

        var orient = OrientationCombo.SelectedItem is ComboBoxItem oi &&
                     Enum.TryParse<PrintOrientationMode>(oi.Tag?.ToString(), out var or)
            ? or : PrintOrientationMode.Auto;

        var selMode = CurrentPageRadio.IsChecked == true ? PrintPageSelectionMode.CurrentPage :
                      CustomRangeRadio.IsChecked == true ? PrintPageSelectionMode.CustomRange :
                      PrintPageSelectionMode.AllPages;

        var scaleMode = ActualScaleRadio.IsChecked == true ? PrintScaleMode.ActualSize :
                        CustomScaleRadio.IsChecked == true ? PrintScaleMode.CustomScale :
                        PrintScaleMode.FitToPage;

        return new PrintJobSettings
        {
            PrinterName = PrinterCombo.SelectedItem?.ToString() ?? string.Empty,
            Copies = int.TryParse(CopiesBox.Text, out int c) ? Math.Clamp(c, 1, 999) : 1,
            PageSelectionMode = selMode,
            CustomRangeText = CustomRangeBox.Text,
            CurrentPageIndex = _currentPageIndex,
            Subset = subset,
            ReverseOrder = ReverseOrderCheck.IsChecked == true,
            PaperSize = paper,
            Orientation = orient,
            Grayscale = GrayscaleRadio.IsChecked == true,
            ScaleMode = scaleMode,
            CustomScalePercent = CustomScaleSlider.Value,
            MarginTopMm = ParseMm(MarginTopBox.Text, 10),
            MarginBottomMm = ParseMm(MarginBottomBox.Text, 10),
            MarginLeftMm = ParseMm(MarginLeftBox.Text, 10),
            MarginRightMm = ParseMm(MarginRightBox.Text, 10)
        };
    }

    private void SettingsChanged(object sender, EventArgs e)
    {
        if (!_ready) return;
        if (ScaleLabel is not null && CustomScaleSlider is not null)
            ScaleLabel.Text = $"{(int)CustomScaleSlider.Value}%";
        RefreshSequenceAndPreview();
    }

    private void MarginPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mm }) return;
        _ready = false;
        MarginTopBox.Text = mm;
        MarginBottomBox.Text = mm;
        MarginLeftBox.Text = mm;
        MarginRightBox.Text = mm;
        _ready = true;
        RefreshSequenceAndPreview();
    }

    private void RefreshSequenceAndPreview()
    {
        var settings = BuildSettings();
        _sequence = PdfPrintService.ResolvePrintSequence(settings, _pages.Count);

        if (_sequence.Count == 0)
        {
            SequenceSummaryText.Text = "No pages match the selected range and Odd/Even filter.";
            PreviewHost.Children.Clear();
            PreviewPagerText.Text = "Sheet 0 of 0";
            return;
        }

        _previewSlot = Math.Clamp(_previewSlot, 0, _sequence.Count - 1);
        var humanSeq = string.Join(", ", _sequence.Take(20).Select(i => (i + 1).ToString()));
        if (_sequence.Count > 20) humanSeq += ", ...";
        SequenceSummaryText.Text = $"Printing {_sequence.Count} page(s) in order: [{humanSeq}]";

        int pdfPageIdx = _sequence[_previewSlot];
        var pvm = _pages[pdfPageIdx];
        if (!_previewCache.TryGetValue(pdfPageIdx, out var bmp))
        {
            bmp = pvm.PageImage ?? PdfRenderService.RenderPageToBitmapSource(_pdfBytes, pdfPageIdx, 130);
            _previewCache[pdfPageIdx] = bmp;
        }

        PreviewHost.Children.Clear();
        var sheet = (Grid)PdfPrintService.BuildPreviewSheetVisual(bmp, pvm.WidthPt, pvm.HeightPt, settings);

        if (ShowMarginsCheck.IsChecked == true)
        {
            const double dipPerMm = 96.0 / 25.4;
            sheet.Children.Add(new Rectangle
            {
                Margin = new Thickness(
                    settings.MarginLeftMm * dipPerMm,
                    settings.MarginTopMm * dipPerMm,
                    settings.MarginRightMm * dipPerMm,
                    settings.MarginBottomMm * dipPerMm),
                Stroke = new SolidColorBrush(Color.FromArgb(170, 59, 130, 246)),
                StrokeThickness = 1,
                StrokeDashArray = [5, 3],
                IsHitTestVisible = false
            });
        }

        PreviewHost.Children.Add(sheet);
        PreviewPagerText.Text = $"Sheet {_previewSlot + 1} of {_sequence.Count} (PDF Page {pdfPageIdx + 1})";
    }

    private void PrevSheet_Click(object sender, RoutedEventArgs e)
    {
        if (_previewSlot <= 0) return;
        _previewSlot--;
        RefreshSequenceAndPreview();
    }

    private void NextSheet_Click(object sender, RoutedEventArgs e)
    {
        if (_previewSlot >= _sequence.Count - 1) return;
        _previewSlot++;
        RefreshSequenceAndPreview();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        var settings = BuildSettings();
        if (PdfPrintService.ResolvePrintSequence(settings, _pages.Count).Count == 0)
        {
            MessageBox.Show("No pages match your print selection.", "Print", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var sizes = _pages.Select(p => (p.WidthPt, p.HeightPt)).ToList();
            PdfPrintService.PrintDocument(_pdfBytes, sizes, settings, _jobTitle);
            MessageBox.Show("Print job sent to Windows printer successfully.", "Print Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Printing failed:\n{ex.Message}", "Print Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static double ParseMm(string text, double fallback) =>
        double.TryParse(text, out double v) ? Math.Clamp(v, 0, 80) : fallback;
}
