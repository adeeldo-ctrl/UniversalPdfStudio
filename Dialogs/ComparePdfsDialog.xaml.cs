using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public partial class ComparePdfsDialog : Window
{
    private string? _originalPath;
    private string? _revisedPath;
    private PdfComparisonResult? _comparison;
    private byte[]? _originalBytes;
    private byte[]? _revisedBytes;
    private int _pageSelectionVersion;
    private DispatcherTimer? _blinkTimer;
    private bool _blinkRevisedVisible;
    private CancellationTokenSource? _comparisonCancellation;

    public ComparePdfsDialog()
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
        _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _blinkTimer.Tick += BlinkTimer_Tick;
        Closed += (_, _) =>
        {
            _comparisonCancellation?.Cancel();
            _blinkTimer?.Stop();
        };
        ApplyPreviewZoom(PreviewZoomSlider.Value);
    }

    private void ChooseOriginal_Click(object sender, RoutedEventArgs e)
    {
        string? path = PickPdf("Select original PDF");
        if (path is null) return;
        _originalPath = path;
        OriginalPathText.Text = path;
        UpdateCompareAvailability();
    }

    private void ChooseRevised_Click(object sender, RoutedEventArgs e)
    {
        string? path = PickPdf("Select revised PDF");
        if (path is null) return;
        _revisedPath = path;
        RevisedPathText.Text = path;
        UpdateCompareAvailability();
    }

    private static string? PickPdf(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "PDF files (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void UpdateCompareAvailability()
    {
        CompareButton.IsEnabled = !string.IsNullOrWhiteSpace(_originalPath) &&
                                  !string.IsNullOrWhiteSpace(_revisedPath) &&
                                  !string.Equals(_originalPath, _revisedPath, StringComparison.OrdinalIgnoreCase);
    }

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_originalPath is null || _revisedPath is null) return;

        CompareButton.IsEnabled = false;
        CancelCompareButton.IsEnabled = true;
        CancelCompareButton.Content = "Cancel";
        _comparisonCancellation?.Dispose();
        _comparisonCancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = _comparisonCancellation.Token;
        _pageSelectionVersion++;
        ExportReportButton.IsEnabled = false;
        PageResultsList.ItemsSource = null;
        DifferenceImage.Source = null;
        OriginalPageImage.Source = null;
        RevisedPageImage.Source = null;
        OverlayOriginalImage.Source = null;
        OverlayRevisedImage.Source = null;
        TextChanges.Text = string.Empty;
        SummaryText.Text = "Comparing pages…";
        StatusText.Text = "Rendering pages and comparing text locally.";

        try
        {
            byte[] originalBytes = await File.ReadAllBytesAsync(_originalPath, cancellationToken);
            byte[] revisedBytes = await File.ReadAllBytesAsync(_revisedPath, cancellationToken);
            _originalBytes = originalBytes;
            _revisedBytes = revisedBytes;
            _comparison = await PdfComparisonService.CompareAsync(originalBytes, revisedBytes,
                pixelThreshold: (byte)Math.Clamp(Math.Round(SensitivitySlider.Value), 1, 255),
                cancellationToken: cancellationToken);

            var items = _comparison.Pages.Select(page => new PageResultItem(
                page,
                page.Difference switch
                {
                    PdfPageDifferenceKind.Added => $"Page {page.RevisedPageNumber} — Added",
                    PdfPageDifferenceKind.Removed => $"Page {page.OriginalPageNumber} — Removed",
                    PdfPageDifferenceKind.Reordered => $"Page {page.OriginalPageNumber} → {page.RevisedPageNumber} — Moved",
                    _ => $"Page {page.OriginalPageNumber} — {page.Difference}"
                },
                page.Difference switch
                {
                    PdfPageDifferenceKind.Changed => $"{page.VisualDifferencePercent:0.##}% visual difference · +{page.AddedText.Count} / −{page.RemovedText.Count} words",
                    PdfPageDifferenceKind.Added => "Page exists only in revised PDF",
                    PdfPageDifferenceKind.Removed => "Page exists only in original PDF",
                    PdfPageDifferenceKind.Reordered => "Matching page found at a different position",
                    _ => "No material difference detected"
                })).ToList();

            PageResultsList.ItemsSource = items;
            if (items.Count > 0) PageResultsList.SelectedIndex = 0;

            SummaryText.Text = $"{_comparison.ChangedPageCount} changed / moved · {_comparison.AddedPageCount} added · {_comparison.RemovedPageCount} removed";
            StatusText.Text = $"Compared {_comparison.OriginalPageCount} original pages with {_comparison.RevisedPageCount} revised pages. Files were not modified.";
            ExportReportButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SummaryText.Text = "Comparison cancelled.";
            StatusText.Text = "The comparison was cancelled. Source PDFs were not modified.";
        }
        catch (Exception ex)
        {
            SummaryText.Text = "Comparison could not be completed.";
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "PDF Comparison Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CancelCompareButton.IsEnabled = false;
            CancelCompareButton.Content = "Cancel";
            _comparisonCancellation?.Dispose();
            _comparisonCancellation = null;
            UpdateCompareAvailability();
        }
    }

    private void CancelCompare_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonCancellation is null)
        {
            Close();
            return;
        }
        CancelCompareButton.IsEnabled = false;
        CancelCompareButton.Content = "Cancelling…";
        StatusText.Text = "Stopping comparison safely…";
        _comparisonCancellation.Cancel();
    }

    private async void PageResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageResultsList.SelectedItem is not PageResultItem item) return;
        int selectionVersion = ++_pageSelectionVersion;
        var page = item.Page;
        SelectedPageTitle.Text = item.Title;
        DifferenceImage.Source = page.DifferenceImagePng is { Length: > 0 } png
            ? LoadImage(png)
            : null;

        byte[]? oldPng = null;
        byte[]? newPng = null;
        byte[]? originalSource = _originalBytes;
        byte[]? revisedSource = _revisedBytes;
        try
        {
            var renderTasks = new List<Task>();
            if (page.OriginalPageNumber.HasValue && originalSource is not null)
                renderTasks.Add(Task.Run(() => oldPng = PdfRenderService.RenderPagePngBytes(
                    originalSource, page.OriginalPageNumber.Value - 1, 110)));
            if (page.RevisedPageNumber.HasValue && revisedSource is not null)
                renderTasks.Add(Task.Run(() => newPng = PdfRenderService.RenderPagePngBytes(
                    revisedSource, page.RevisedPageNumber.Value - 1, 110)));
            await Task.WhenAll(renderTasks);
        }
        catch (Exception ex)
        {
            if (selectionVersion == _pageSelectionVersion)
                StatusText.Text = "Could not render selected source page: " + ex.Message;
            return;
        }

        if (selectionVersion != _pageSelectionVersion) return;
        OriginalPageImage.Source = oldPng is not null ? LoadImage(oldPng) : null;
        RevisedPageImage.Source = newPng is not null ? LoadImage(newPng) : null;
        OverlayOriginalImage.Source = OriginalPageImage.Source;
        OverlayRevisedImage.Source = RevisedPageImage.Source;
        OverlayRevisedImage.Opacity = OverlayOpacitySlider.Value;
        UpdatePreviewMode();

        var changes = new StringBuilder();
        if (page.AddedText.Count > 0)
            changes.AppendLine("Added: " + string.Join(", ", page.AddedText));
        if (page.RemovedText.Count > 0)
            changes.AppendLine("Removed: " + string.Join(", ", page.RemovedText));
        if (page.PageSizeChanged)
            changes.AppendLine("Page size or rotation changed.");
        if (page.DifferenceImagePng is null && page.Difference is PdfPageDifferenceKind.Added or PdfPageDifferenceKind.Removed)
            changes.AppendLine("No visual difference map is generated for pages without a matched page.");
        if (page.Difference == PdfPageDifferenceKind.Reordered)
            changes.AppendLine("This page was matched to a different page position in the revised PDF.");
        TextChanges.Text = changes.Length == 0 ? "No text changes detected." : changes.ToString();
    }

    private void PreviewMode_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdatePreviewMode();

    private void UpdatePreviewMode()
    {
        if (PreviewModeCombo is null || DifferencePreview is null || SideBySidePreview is null ||
            OverlayPreview is null || OverlayControls is null || ZoomControls is null || BlinkHint is null) return;
        int mode = PreviewModeCombo.SelectedIndex;
        DifferencePreview.Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
        SideBySidePreview.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        OverlayPreview.Visibility = mode >= 2 ? Visibility.Visible : Visibility.Collapsed;
        OverlayControls.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        ZoomControls.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
        BlinkHint.Visibility = mode == 3 ? Visibility.Visible : Visibility.Collapsed;

        _blinkTimer?.Stop();
        if (mode == 3)
        {
            _blinkRevisedVisible = false;
            if (OverlayRevisedImage is not null) OverlayRevisedImage.Opacity = 0;
            _blinkTimer?.Start();
        }
        else if (OverlayRevisedImage is not null)
        {
            OverlayRevisedImage.Opacity = mode == 2 ? OverlayOpacitySlider.Value : 1;
        }
        ApplyPreviewZoom(PreviewZoomSlider.Value);
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayRevisedImage is not null)
            if (PreviewModeCombo.SelectedIndex == 2)
            OverlayRevisedImage.Opacity = e.NewValue;
    }

    private void PreviewZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        ApplyPreviewZoom(e.NewValue);

    private void ApplyPreviewZoom(double zoom)
    {
        if (DifferenceImage is null || OriginalPageImage is null || RevisedPageImage is null ||
            OverlayOriginalImage is null || OverlayRevisedImage is null) return;
        DifferenceImage.LayoutTransform = new ScaleTransform(zoom, zoom);
        OriginalPageImage.LayoutTransform = new ScaleTransform(zoom, zoom);
        RevisedPageImage.LayoutTransform = new ScaleTransform(zoom, zoom);
        OverlayOriginalImage.LayoutTransform = new ScaleTransform(zoom, zoom);
        OverlayRevisedImage.LayoutTransform = new ScaleTransform(zoom, zoom);
    }

    private void BlinkTimer_Tick(object? sender, EventArgs e)
    {
        if (PreviewModeCombo.SelectedIndex != 3 || OverlayRevisedImage is null) return;
        _blinkRevisedVisible = !_blinkRevisedVisible;
        OverlayRevisedImage.Opacity = _blinkRevisedVisible ? 1 : 0;
    }

    private static BitmapImage LoadImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (_comparison is null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save PDF comparison report",
            Filter = "Text report (*.txt)|*.txt|CSV spreadsheet (*.csv)|*.csv",
            FilterIndex = 1,
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = "PDF-Comparison-Report"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            string report = dialog.FilterIndex == 2
                ? BuildCsvReport(_comparison)
                : BuildTextReport(_comparison);
            File.WriteAllText(dialog.FileName, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusText.Text = dialog.FilterIndex == 2
                ? "CSV comparison report exported. Open it in Excel to sort and filter changes."
                : "Text comparison report exported.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not export the comparison report: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Export comparison report",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string BuildTextReport(PdfComparisonResult comparison)
    {
        var report = new StringBuilder();
        report.AppendLine("PDF EDITOR — COMPARISON REPORT");
        report.AppendLine($"Original: {_originalPath}");
        report.AppendLine($"Revised: {_revisedPath}");
        report.AppendLine($"Original pages: {comparison.OriginalPageCount}");
        report.AppendLine($"Revised pages: {comparison.RevisedPageCount}");
        report.AppendLine($"Changed / moved: {comparison.ChangedPageCount}; Added: {comparison.AddedPageCount}; Removed: {comparison.RemovedPageCount}");
        report.AppendLine();
        foreach (var page in comparison.Pages)
        {
            report.AppendLine($"Original page: {page.OriginalPageNumber?.ToString() ?? "—"} | Revised page: {page.RevisedPageNumber?.ToString() ?? "—"} | {page.Difference} | Visual difference: {page.VisualDifferencePercent:0.##}%");
            if (page.AddedText.Count > 0) report.AppendLine("  Added: " + string.Join(", ", page.AddedText));
            if (page.RemovedText.Count > 0) report.AppendLine("  Removed: " + string.Join(", ", page.RemovedText));
            if (page.PageSizeChanged) report.AppendLine("  Page size or rotation changed.");
        }
        return report.ToString();
    }

    private static string BuildCsvReport(PdfComparisonResult comparison)
    {
        static string Cell(string? value)
        {
            string safe = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            // PDF text is untrusted input. Prevent spreadsheet formula execution when
            // a report is opened in Excel or another CSV-aware spreadsheet application.
            if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@' or '\\t')
                safe = "'" + safe;
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }

        var report = new StringBuilder();
        report.AppendLine("Original Page,Revised Page,Change,Visual Difference %,Page Size or Rotation Changed,Added Text,Removed Text");
        foreach (var page in comparison.Pages)
        {
            report.AppendLine(string.Join(",",
                Cell(page.OriginalPageNumber?.ToString()),
                Cell(page.RevisedPageNumber?.ToString()),
                Cell(page.Difference.ToString()),
                Cell(page.VisualDifferencePercent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)),
                Cell(page.PageSizeChanged ? "Yes" : "No"),
                Cell(string.Join("; ", page.AddedText)),
                Cell(string.Join("; ", page.RemovedText))));
        }
        return report.ToString();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed record PageResultItem(PdfPageComparisonResult Page, string Title, string Detail);
}