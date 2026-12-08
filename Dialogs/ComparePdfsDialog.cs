using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public sealed class ComparePdfsDialog : Window
{
    private readonly TextBlock _originalPath = new() { Text = "No original PDF selected", TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _revisedPath = new() { Text = "No revised PDF selected", TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _summary = new() { Text = "Choose two PDF files to compare.", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _pageDetails = new() { Text = "Select a page result to inspect differences.", TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _pages = new();
    private readonly Image _originalImage = CreatePreviewImage();
    private readonly Image _revisedImage = CreatePreviewImage();
    private readonly Image _differenceImage = CreatePreviewImage();
    private readonly Button _compareButton = new() { Content = "Compare PDFs", MinWidth = 130, Padding = new Thickness(14, 8, 14, 8), IsEnabled = false };
    private string? _originalFile;
    private string? _revisedFile;
    private byte[]? _originalBytes;
    private byte[]? _revisedBytes;
    private PdfComparisonResult? _comparison;

    public ComparePdfsDialog()
    {
        Title = "Compare Two PDFs — PDF EDITOR";
        Width = 1220;
        Height = 820;
        MinWidth = 900;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));
        Foreground = new SolidColorBrush(Color.FromRgb(25, 35, 52));

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = "Compare Two PDF Documents",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(heading);

        var filePanel = new Grid { Margin = new Thickness(0, 36, 0, 12) };
        filePanel.ColumnDefinitions.Add(new ColumnDefinition());
        filePanel.ColumnDefinitions.Add(new ColumnDefinition());
        filePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        filePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddFileSelector(filePanel, "ORIGINAL PDF", _originalPath, "Choose Original", ChooseOriginal_Click, 0);
        AddFileSelector(filePanel, "REVISED PDF", _revisedPath, "Choose Revised", ChooseRevised_Click, 1);
        Grid.SetColumn(filePanel, 0);
        Grid.SetRow(filePanel, 1);
        root.Children.Add(filePanel);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(content, 2);
        root.Children.Add(content);

        var leftPanel = new DockPanel { Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(_summary, Dock.Top);
        _summary.Margin = new Thickness(0, 0, 0, 10);
        leftPanel.Children.Add(_summary);
        _pages.SelectionChanged += PageSelectionChanged;
        leftPanel.Children.Add(_pages);
        Grid.SetColumn(leftPanel, 0);
        content.Children.Add(leftPanel);

        var previewGrid = new Grid();
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var previewColumns = new Grid();
        previewColumns.ColumnDefinitions.Add(new ColumnDefinition());
        previewColumns.ColumnDefinitions.Add(new ColumnDefinition());
        previewColumns.ColumnDefinitions.Add(new ColumnDefinition());
        AddPreview(previewColumns, "ORIGINAL", _originalImage, 0);
        AddPreview(previewColumns, "REVISED", _revisedImage, 1);
        AddPreview(previewColumns, "DIFFERENCES", _differenceImage, 2);
        Grid.SetRow(previewColumns, 1);
        previewGrid.Children.Add(previewColumns);
        _pageDetails.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_pageDetails, 2);
        previewGrid.Children.Add(_pageDetails);
        Grid.SetColumn(previewGrid, 1);
        content.Children.Add(previewGrid);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        _compareButton.Click += Compare_Click;
        footer.Children.Add(_compareButton);
        var exportButton = new Button { Content = "Export Report", MinWidth = 120, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
        exportButton.Click += ExportReport_Click;
        footer.Children.Add(exportButton);
        var closeButton = new Button { Content = "Close", MinWidth = 80, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
        closeButton.Click += (_, _) => Close();
        footer.Children.Add(closeButton);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        Content = root;
    }

    private static Image CreatePreviewImage() => new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };

    private static void AddFileSelector(Grid host, string label, TextBlock path, string buttonText, RoutedEventHandler handler, int column)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(76, 93, 116)) });
        path.Margin = new Thickness(0, 5, 0, 6);
        panel.Children.Add(path);
        var button = new Button { Content = buttonText, Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += handler;
        panel.Children.Add(button);
        Grid.SetColumn(panel, column);
        host.Children.Add(panel);
    }

    private static void AddPreview(Grid host, string title, Image image, int column)
    {
        var panel = new DockPanel { Margin = new Thickness(5) };
        var label = new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(label, Dock.Top);
        panel.Children.Add(label);
        var border = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(210, 218, 228)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = image }
        };
        panel.Children.Add(border);
        Grid.SetColumn(panel, column);
        host.Children.Add(panel);
    }

    private void ChooseOriginal_Click(object sender, RoutedEventArgs e) => ChoosePdf(isOriginal: true);
    private void ChooseRevised_Click(object sender, RoutedEventArgs e) => ChoosePdf(isOriginal: false);

    private void ChoosePdf(bool isOriginal)
    {
        var dialog = new OpenFileDialog { Filter = "PDF Documents (*.pdf)|*.pdf", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;

        if (isOriginal)
        {
            _originalFile = dialog.FileName;
            _originalPath.Text = _originalFile;
            _originalBytes = null;
        }
        else
        {
            _revisedFile = dialog.FileName;
            _revisedPath.Text = _revisedFile;
            _revisedBytes = null;
        }

        _comparison = null;
        _pages.Items.Clear();
        _summary.Text = "Files selected. Run Compare PDFs to inspect the differences.";
        _compareButton.IsEnabled = !string.IsNullOrWhiteSpace(_originalFile) && !string.IsNullOrWhiteSpace(_revisedFile);
        _originalImage.Source = null;
        _revisedImage.Source = null;
        _differenceImage.Source = null;
        _pageDetails.Text = "Select a page result to inspect differences.";
    }

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_originalFile is null || _revisedFile is null) return;
        try
        {
            _compareButton.IsEnabled = false;
            _compareButton.Content = "Comparing…";
            _summary.Text = "Rendering pages and comparing text. Large documents may take a little time.";
            _originalBytes = await File.ReadAllBytesAsync(_originalFile);
            _revisedBytes = await File.ReadAllBytesAsync(_revisedFile);
            _comparison = await PdfComparisonService.CompareAsync(_originalBytes, _revisedBytes);

            _pages.Items.Clear();
            foreach (var page in _comparison.Pages)
            {
                string pageLabel = page.OriginalPageNumber is int oldPage && page.RevisedPageNumber is int newPage
                    ? $"Page {oldPage} ↔ {newPage}"
                    : page.OriginalPageNumber is int removedPage ? $"Page {removedPage} — Removed" : $"Page {page.RevisedPageNumber} — Added";
                string status = page.Difference.ToString();
                _pages.Items.Add($"{pageLabel}  |  {status}  |  {page.VisualDifferencePercent:0.00}% visual");
            }

            _summary.Text = $"Original: {_comparison.OriginalPageCount} pages  •  Revised: {_comparison.RevisedPageCount} pages\n" +
                            $"Changed: {_comparison.ChangedPageCount}  •  Added: {_comparison.AddedPageCount}  •  Removed: {_comparison.RemovedPageCount}";
            if (_pages.Items.Count > 0) _pages.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "PDF Comparison Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            _summary.Text = "Comparison could not be completed.";
        }
        finally
        {
            _compareButton.IsEnabled = true;
            _compareButton.Content = "Compare PDFs";
        }
    }

    private async void PageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var comparison = _comparison;
        byte[]? originalBytes = _originalBytes;
        byte[]? revisedBytes = _revisedBytes;
        if (comparison is null || originalBytes is null || revisedBytes is null ||
            _pages.SelectedIndex < 0 || _pages.SelectedIndex >= comparison.Pages.Count) return;

        int index = _pages.SelectedIndex;
        var page = comparison.Pages[index];
        try
        {
            _originalImage.Source = page.OriginalPageNumber is int oldPage
                ? await Task.Run(() => PdfRenderService.RenderPageToBitmapSource(originalBytes, oldPage - 1, 100))
                : null;
            _revisedImage.Source = page.RevisedPageNumber is int newPage
                ? await Task.Run(() => PdfRenderService.RenderPageToBitmapSource(revisedBytes, newPage - 1, 100))
                : null;
            _differenceImage.Source = page.DifferenceImagePng is { Length: > 0 } diff
                ? PdfRenderService.BitmapSourceFromPng(diff)
                : null;

            var details = new StringBuilder();
            details.AppendLine($"Result: {page.Difference} · Visual difference: {page.VisualDifferencePercent:0.00}%");
            if (page.PageSizeChanged) details.AppendLine("Page raster dimensions differ.");
            if (page.AddedText.Count > 0) details.AppendLine("Added text: " + string.Join(", ", page.AddedText));
            if (page.RemovedText.Count > 0) details.AppendLine("Removed text: " + string.Join(", ", page.RemovedText));
            if (page.AddedText.Count == 0 && page.RemovedText.Count == 0) details.AppendLine("No extracted text token changes detected.");
            _pageDetails.Text = details.ToString();
        }
        catch (Exception ex)
        {
            _pageDetails.Text = "Could not render selected comparison page: " + ex.Message;
        }
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (_comparison is null) return;
        var dialog = new SaveFileDialog { Filter = "Text Report (*.txt)|*.txt", FileName = "PDF-Comparison-Report.txt" };
        if (dialog.ShowDialog(this) != true) return;

        var report = new StringBuilder();
        report.AppendLine("PDF EDITOR — PDF COMPARISON REPORT");
        report.AppendLine("Original: " + _originalFile);
        report.AppendLine("Revised: " + _revisedFile);
        report.AppendLine($"Original pages: {_comparison.OriginalPageCount}");
        report.AppendLine($"Revised pages: {_comparison.RevisedPageCount}");
        report.AppendLine($"Changed: {_comparison.ChangedPageCount}; Added: {_comparison.AddedPageCount}; Removed: {_comparison.RemovedPageCount}");
        report.AppendLine();
        foreach (var page in _comparison.Pages)
        {
            report.AppendLine($"Original page: {page.OriginalPageNumber?.ToString() ?? "—"} | Revised page: {page.RevisedPageNumber?.ToString() ?? "—"} | {page.Difference} | Visual difference: {page.VisualDifferencePercent:0.00}%");
            if (page.AddedText.Count > 0) report.AppendLine("  Added text: " + string.Join(", ", page.AddedText));
            if (page.RemovedText.Count > 0) report.AppendLine("  Removed text: " + string.Join(", ", page.RemovedText));
        }

        File.WriteAllText(dialog.FileName, report.ToString(), Encoding.UTF8);
        MessageBox.Show(this, "Comparison report saved.", "PDF EDITOR", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
