using System.Windows;
using System.Windows.Media;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public enum ToolDialogKind
{
    ExtractPages,
    SplitPdf,
    ReplacePages,
    CompressPdf,
    OcrPdf,
    ShowOcrText,
    ReviewOcrWords,
    ExportDocument,
    ExportExcel,
    ExportImages,
    ExportPowerPoint
}

public partial class ToolOptionsDialog : Window
{
    public string PageRangeResult => RangeTextBox.Text;
    public int SplitStepResult => int.TryParse(SplitStepBox.Text, out int v) && v > 0 ? v : 1;
    public bool SplitBySizeResult => SplitBySizeRadio.IsChecked == true;
    public bool SplitByBookmarksResult => SplitByBookmarksRadio.IsChecked == true;
    public bool IsSplitMaxSizeValid => double.TryParse(SplitMaxSizeMbBox.Text, out double value) && value > 0 && value <= 2048;
    public double SplitMaxSizeMbResult => double.TryParse(SplitMaxSizeMbBox.Text, out double value) && value > 0 ? value : 25;
    public string ReplaceTargetRangeResult => ReplaceTargetRangeBox.Text;
    public string ReplaceSourceRangeResult => ReplaceSourceRangeBox.Text;
    public CompressionLevel CompressionResult =>
        CompressLow.IsChecked == true ? CompressionLevel.Low :
        CompressHigh.IsChecked == true ? CompressionLevel.High : CompressionLevel.Medium;
    public string SelectedOcrLanguage => OcrLangCombo.SelectedItem?.ToString() ?? string.Empty;
    public string SelectedOcrFontFamily => OcrFontCombo.SelectedItem?.ToString() ?? "Arial";
    public bool OcrVisibleEditableResult => OcrEditableCheck.IsChecked == true;
    public string OcrRangeResult => OcrRangeBox.Text;
    public string[] OcrReviewWordLinesResult => OcrResultBox.Text.Replace("\r\n", "\n").Split('\n');
    private int _expectedReviewWordCount;
    private bool _copyOcrTextOnAccept;
    public bool ExportAllPages => ExportAllRadio.IsChecked == true;
    public string ExportPageRangeText => ExportRangeBox.Text;
    public bool ExcelSeparateSheets => ExcelSeparateSheetsRadio.IsChecked == true;
    public bool ExcelVisualExport => ExcelVisualRadio.IsChecked == true;
    public ExportImageFormat SelectedImageFormat =>
        ImageFormatCombo.SelectedItem is System.Windows.Controls.ComboBoxItem ci &&
        Enum.TryParse<ExportImageFormat>(ci.Tag?.ToString(), out var fmt)
            ? fmt : ExportImageFormat.Png;
    public int SelectedImageDpi =>
        ImageDpiCombo.SelectedItem is System.Windows.Controls.ComboBoxItem ci &&
        int.TryParse(ci.Tag?.ToString(), out int dpi)
            ? dpi : 200;

    public ToolOptionsDialog(ToolDialogKind kind, int pageCount, IReadOnlyList<string>? ocrLanguages = null, string? ocrText = null, ExportImageFormat defaultImgFmt = ExportImageFormat.Png, int initialPageIndex = 0, string? ocrQualitySummary = null, IReadOnlyList<OcrWordReview>? ocrReviewWords = null)
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);

        switch (kind)
        {
            case ToolDialogKind.ExtractPages:
                Title = "Extract Pages";
                HeaderTitle.Text = "Extract Pages to New PDF";
                SubTitle.Text = $"Enter pages or ranges to extract (1–{pageCount}).";
                RangePanel.Visibility = Visibility.Visible;
                RangeTextBox.Text = $"1-{Math.Min(1, pageCount)}";
                OkBtn.Content = "Extract";
                break;

            case ToolDialogKind.ReplacePages:
                Title = "Replace PDF Pages";
                HeaderTitle.Text = "Replace a Page Range";
                SubTitle.Text = $"Choose target pages from the open {pageCount}-page PDF and matching replacement pages from another PDF.";
                ReplacePagesPanel.Visibility = Visibility.Visible;
                ReplaceTargetRangeBox.Text = Math.Clamp(initialPageIndex + 1, 1, Math.Max(1, pageCount)).ToString();
                ReplaceSourceRangeBox.Text = "1";
                OkBtn.Content = "Choose replacement PDF";
                break;

            case ToolDialogKind.SplitPdf:
                Title = "Split PDF";
                HeaderTitle.Text = "Split PDF into Multiple Files";
                SubTitle.Text = $"Document has {pageCount} pages. Split by page count, target file size, or top-level bookmarks.";
                SplitPanel.Visibility = Visibility.Visible;
                OkBtn.Content = "Split PDF";
                break;

            case ToolDialogKind.CompressPdf:
                Title = "Compress PDF";
                HeaderTitle.Text = "Compress PDF Size";
                SubTitle.Text = "Reduce file size by optimizing PDF content streams and embedded images.";
                CompressPanel.Visibility = Visibility.Visible;
                OkBtn.Content = "Compress";
                break;

            case ToolDialogKind.OcrPdf:
                Title = "OCR Scanned PDF";
                HeaderTitle.Text = "Run Optical Character Recognition (OCR)";
                SubTitle.Text = "Enhances contrast on low-quality scans, then uses offline Windows OCR to place selectable/searchable text over the scanned page. Choose the closest installed font for later edits; exact font recovery from an image is not guaranteed.";
                OcrPanel.Visibility = Visibility.Visible;
                if (ocrLanguages is not null)
                {
                    foreach (var lang in ocrLanguages)
                        OcrLangCombo.Items.Add(lang);
                    if (OcrLangCombo.Items.Count > 0)
                        OcrLangCombo.SelectedIndex = 0;
                }

                foreach (var family in Fonts.SystemFontFamilies
                             .Select(font => font.Source)
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                    OcrFontCombo.Items.Add(family);

                int preferredFontIndex = OcrFontCombo.Items.IndexOf("Arial");
                OcrFontCombo.SelectedIndex = preferredFontIndex >= 0
                    ? preferredFontIndex
                    : OcrFontCombo.Items.Count > 0 ? 0 : -1;

                OkBtn.Content = "Run OCR";
                break;

            case ToolDialogKind.ShowOcrText:
                Title = "OCR Recognized Text";
                HeaderTitle.Text = "Recognized Text Output";
                SubTitle.Text = "Recognized text is embedded as a selectable/searchable layer. Use Edit PDF to work with recognized text where supported. The chosen font is a closest local match, not guaranteed to be the scan's original font.";
                OcrResultPanel.Visibility = Visibility.Visible;
                OcrResultLabel.Text = "Extracted OCR Text:";
                OcrResultBox.Text = ocrText ?? string.Empty;
                OcrQualityText.Text = ocrQualitySummary ?? "Recognition confidence is not available for this result.";
                CancelBtn.Content = "Close";
                OkBtn.Content = "Copy Text";
                _copyOcrTextOnAccept = true;
                break;

            case ToolDialogKind.ReviewOcrWords:
                Title = $"Review OCR — Page {initialPageIndex + 1}";
                HeaderTitle.Text = $"Correct Low-Confidence Words — Page {initialPageIndex + 1}";
                SubTitle.Text = "Edit any incorrect word below. Keep one word on each line and do not add or remove lines. Choose “Use Original Words” to continue without corrections.";
                OcrResultPanel.Visibility = Visibility.Visible;
                OcrResultLabel.Text = "Low-confidence words (one per line):";
                _expectedReviewWordCount = ocrReviewWords?.Count ?? 0;
                OcrResultBox.Text = string.Join(Environment.NewLine, ocrReviewWords?.Select(word => word.Text) ?? []);
                OcrQualityText.Text = $"{_expectedReviewWordCount} word(s) need review. Confidence values are listed in the same order as the words below.";
                OcrQualityText.Text += Environment.NewLine + string.Join(Environment.NewLine,
                    ocrReviewWords?.Select(word => $"{word.Confidence:P0} confidence") ?? []);
                CancelBtn.Content = "Use Original Words";
                OkBtn.Content = "Apply Corrections";
                break;

            case ToolDialogKind.ExportDocument:
                Title = "Export PDF Pages";
                HeaderTitle.Text = "Export Options";
                SubTitle.Text = $"Choose whether to export all {pageCount} page(s) or a custom page range.";
                ExportPanel.Visibility = Visibility.Visible;
                ExportRangeBox.Text = $"1-{Math.Max(1, pageCount)}";
                OkBtn.Content = "Export";
                break;

            case ToolDialogKind.ExportExcel:
                Title = "Export PDF to Excel";
                HeaderTitle.Text = "Excel Export Options";
                SubTitle.Text = $"Choose pages from the {pageCount}-page PDF. Export editable text and tables, or preserve each page as a high-resolution image.";
                ExportPanel.Visibility = Visibility.Visible;
                ExcelModePanel.Visibility = Visibility.Visible;
                ExcelLayoutPanel.Visibility = Visibility.Visible;
                ExportRangeBox.Text = $"1-{Math.Max(1, pageCount)}";
                OkBtn.Content = "Export Excel";
                break;

            case ToolDialogKind.ExportImages:
                Title = "Export PDF to Images";
                HeaderTitle.Text = "Export Pages as Images";
                SubTitle.Text = $"Export all {pageCount} page(s) or a custom range as individual image files.";
                ExportPanel.Visibility = Visibility.Visible;
                ImageExportOptions.Visibility = Visibility.Visible;
                ExportRangeBox.Text = $"1-{Math.Max(1, pageCount)}";
                foreach (System.Windows.Controls.ComboBoxItem item in ImageFormatCombo.Items)
                {
                    if (string.Equals(item.Tag?.ToString(), defaultImgFmt.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        ImageFormatCombo.SelectedItem = item;
                        break;
                    }
                }
                OkBtn.Content = "Export Images";
                break;

            case ToolDialogKind.ExportPowerPoint:
                Title = "Export PDF to PowerPoint";
                HeaderTitle.Text = "PowerPoint Export Options";
                SubTitle.Text = $"Choose pages from the {pageCount}-page PDF. Each exported page becomes one slide.";
                ExportPanel.Visibility = Visibility.Visible;
                ImageExportOptions.Visibility = Visibility.Visible;
                ImageFormatPanel.Visibility = Visibility.Collapsed;
                ImageExportNote.Text = "Slides preserve the selected PDF pages visually as images. Text and shapes on the slides are not editable PowerPoint objects.";
                ImageExportNote.Visibility = Visibility.Visible;
                ExportRangeBox.Text = $"1-{Math.Max(1, pageCount)}";
                OkBtn.Content = "Export PowerPoint";
                break;
        }
    }

    private void ExcelMode_Checked(object sender, RoutedEventArgs e)
    {
        if (ExcelLayoutPanel is null || ExcelEditableRadio is null)
            return;

        ExcelLayoutPanel.Visibility = ExcelEditableRadio.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_expectedReviewWordCount > 0 && OcrReviewWordLinesResult.Length != _expectedReviewWordCount)
        {
            MessageBox.Show(
                $"Keep exactly {_expectedReviewWordCount} lines so each correction stays linked to its recognized word.",
                "Review OCR Words",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (_copyOcrTextOnAccept)
            Clipboard.SetText(OcrResultBox.Text);
        DialogResult = true;
        Close();
    }
}
