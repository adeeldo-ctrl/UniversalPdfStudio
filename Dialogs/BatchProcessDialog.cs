using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

/// <summary>Simple batch runner for safe, source-preserving PDF operations.</summary>
public sealed class BatchProcessDialog : Window
{
    private readonly ListBox _files = new() { MinHeight = 180, SelectionMode = SelectionMode.Extended };
    private readonly ComboBox _operation = new() { Width = 230, SelectedIndex = 0 };
    private readonly TextBox _output = new() { Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PDF EDITOR Batch Output") };
    private readonly ListBox _results = new() { MinHeight = 90, MaxHeight = 130 };
    private readonly TextBox _watermark = new() { Text = "CONFIDENTIAL" };
    private readonly PasswordBox _openPassword = new();
    private readonly PasswordBox _ownerPassword = new();
    private readonly ComboBox _ocrLanguage = new() { Width = 230 };
    private readonly CheckBox _ocrEditable = new() { Content = "Reconstruct visible text for editing (may alter scan appearance)", IsChecked = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _pagePrefix = new() { Text = "" };
    private readonly TextBox _pageSuffix = new() { Text = "" };
    private readonly ComboBox _rotation = new() { Width = 110, SelectedIndex = 0 };
    private readonly ComboBox _compression = new() { Width = 150, SelectedIndex = 1 };
    private readonly ProgressBar _progress = new() { Height = 8, Minimum = 0, Maximum = 1 };
    private readonly TextBlock _status = new() { Text = "Add PDF files to begin.", TextWrapping = TextWrapping.Wrap };
    private readonly Button _run = new() { Content = "Run batch", MinWidth = 112, Padding = new Thickness(14, 8, 14, 8) };
    private readonly Button _cancel = new() { Content = "Cancel processing", IsEnabled = false, Padding = new Thickness(12, 8, 12, 8) };
    private CancellationTokenSource? _cts;
    private bool _running;
    private bool _closeWhenFinished;

    public BatchProcessDialog()
    {
        Title = "Batch PDF Processing";
        Width = 760;
        Height = 690;
        MinWidth = 620;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BgPrimaryBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        _operation.Items.Add(new ComboBoxItem { Content = "Rotate all pages", Tag = BatchPdfOperation.Rotate });
        _operation.Items.Add(new ComboBoxItem { Content = "Add page numbers", Tag = BatchPdfOperation.AddPageNumbers });
        _operation.Items.Add(new ComboBoxItem { Content = "Compress PDF", Tag = BatchPdfOperation.Compress });
        _operation.Items.Add(new ComboBoxItem { Content = "Add text watermark", Tag = BatchPdfOperation.Watermark });
        _operation.Items.Add(new ComboBoxItem { Content = "Password protect PDFs", Tag = BatchPdfOperation.Protect });
        _operation.Items.Add(new ComboBoxItem { Content = "OCR scanned PDFs", Tag = BatchPdfOperation.Ocr });
        _ocrLanguage.Items.Add(new ComboBoxItem { Content = "Automatic (Windows preferred languages)", Tag = null });
        try
        {
            foreach (string language in OcrService.GetAvailableLanguages().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value))
                _ocrLanguage.Items.Add(new ComboBoxItem { Content = language, Tag = language });
        }
        catch
        {
            // The OCR service will display a per-file error if Windows OCR is unavailable.
        }
        _ocrLanguage.SelectedIndex = 0;
        _rotation.Items.Add(new ComboBoxItem { Content = "90° right", Tag = 90 });
        _rotation.Items.Add(new ComboBoxItem { Content = "180°", Tag = 180 });
        _rotation.Items.Add(new ComboBoxItem { Content = "270° right", Tag = 270 });
        _compression.Items.Add(new ComboBoxItem { Content = "Low", Tag = CompressionLevel.Low });
        _compression.Items.Add(new ComboBoxItem { Content = "Balanced", Tag = CompressionLevel.Medium });
        _compression.Items.Add(new ComboBoxItem { Content = "High", Tag = CompressionLevel.High });

        var root = new StackPanel { Margin = new Thickness(22), Orientation = Orientation.Vertical };
        root.Children.Add(new TextBlock { Text = "Batch PDF Processing", FontSize = 25, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) });
        root.Children.Add(new TextBlock { Text = "Apply one operation to multiple PDFs. Originals are never changed; each result is saved as a new file.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });

        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var add = new Button { Content = "＋ Add PDFs", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) => AddFiles();
        var remove = new Button { Content = "Remove selected", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        remove.Click += (_, _) => { foreach (var item in _files.SelectedItems.Cast<object>().ToArray()) _files.Items.Remove(item); UpdateStatus(); };
        var clear = new Button { Content = "Clear list", Padding = new Thickness(12, 7, 12, 7) };
        clear.Click += (_, _) => { _files.Items.Clear(); UpdateStatus(); };
        fileButtons.Children.Add(add); fileButtons.Children.Add(remove); fileButtons.Children.Add(clear);
        root.Children.Add(fileButtons);
        root.Children.Add(_files);

        root.Children.Add(Label("Operation"));
        root.Children.Add(_operation);
        root.Children.Add(Label("Operation settings"));
        var settings = new StackPanel { Orientation = Orientation.Horizontal };
        settings.Children.Add(Label("Rotation"));
        settings.Children.Add(_rotation);
        settings.Children.Add(Label("Compression"));
        settings.Children.Add(_compression);
        root.Children.Add(settings);
        root.Children.Add(Label("Page-number prefix / suffix"));
        var pageLabels = new StackPanel { Orientation = Orientation.Horizontal };
        _pagePrefix.Width = 170; _pageSuffix.Width = 170;
        pageLabels.Children.Add(_pagePrefix); pageLabels.Children.Add(new TextBlock { Text = "   " }); pageLabels.Children.Add(_pageSuffix);
        root.Children.Add(pageLabels);
        root.Children.Add(Label("Watermark text"));
        root.Children.Add(_watermark);
        root.Children.Add(Label("Batch protection passwords (not saved by the app)"));
        root.Children.Add(new TextBlock { Text = "Open password", Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(_openPassword);
        root.Children.Add(new TextBlock { Text = "Owner password (must be different)", Margin = new Thickness(0, 8, 0, 4) });
        root.Children.Add(_ownerPassword);
        root.Children.Add(Label("OCR language (Windows language packs)"));
        root.Children.Add(_ocrLanguage);
        root.Children.Add(_ocrEditable);
        root.Children.Add(new TextBlock { Text = "Default: add searchable text while retaining original scan images. Optional reconstruction masks recognized word areas and places new visible PDF text; font matching is approximate and may change appearance. Urdu, Arabic, Hebrew, and other detected right-to-left script pages keep their original scan appearance and receive searchable text only until visible text shaping is supported. Originals are never modified.", TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });

        root.Children.Add(Label("Output folder"));
        var outputRow = new DockPanel();
        var browseOutput = new Button { Content = "Browse…", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(8, 0, 0, 0) };
        browseOutput.Click += (_, _) =>
        {
            var folderPicker = new OpenFolderDialog { Title = "Choose batch output folder", FolderName = _output.Text };
            if (folderPicker.ShowDialog(this) == true) _output.Text = folderPicker.FolderName;
        };
        DockPanel.SetDock(browseOutput, Dock.Right);
        outputRow.Children.Add(browseOutput);
        outputRow.Children.Add(_output);
        root.Children.Add(outputRow);
        root.Children.Add(Label("Output results"));
        root.Children.Add(_results);
        root.Children.Add(new TextBlock { Text = "Existing files are not overwritten. New names receive a numeric suffix when needed.", FontSize = 11, Margin = new Thickness(0, 5, 0, 10), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(_progress);
        root.Children.Add(_status);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        _cancel.Click += (_, _) => _cts?.Cancel();
        Closing += (_, e) =>
        {
            // Do not abandon a running batch behind a closed dialog. Request a safe
            // cancellation between files, then close after the worker has returned.
            if (!_running) return;
            e.Cancel = true;
            _closeWhenFinished = true;
            _cts?.Cancel();
            _status.Text = "Cancelling batch safely… completed output files are kept.";
        };
        _run.Click += async (_, _) => await RunBatchAsync();
        var close = new Button { Content = "Close", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
        close.Click += (_, _) =>
        {
            if (!_running) { Close(); return; }
            _closeWhenFinished = true;
            _cts?.Cancel();
            _status.Text = "Cancelling batch safely… completed output files are kept.";
        };
        actions.Children.Add(close); actions.Children.Add(_cancel); actions.Children.Add(_run);
        root.Children.Add(actions);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        _operation.SelectionChanged += (_, _) => UpdateSettingVisibility();
        UpdateSettingVisibility();
    }

    private static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) };

    private void AddFiles()
    {
        var picker = new OpenFileDialog { Filter = "PDF files (*.pdf)|*.pdf", Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        var existing = _files.Items.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in picker.FileNames)
            if (existing.Add(Path.GetFullPath(path))) _files.Items.Add(Path.GetFullPath(path));
        UpdateStatus();
    }

    private void UpdateStatus() => _status.Text = $"{_files.Items.Count} PDF file(s) queued. Originals remain untouched.";

    private void UpdateSettingVisibility()
    {
        var op = (_operation.SelectedItem as ComboBoxItem)?.Tag as BatchPdfOperation?;
        _rotation.IsEnabled = op == BatchPdfOperation.Rotate;
        _compression.IsEnabled = op == BatchPdfOperation.Compress;
        _pagePrefix.IsEnabled = _pageSuffix.IsEnabled = op == BatchPdfOperation.AddPageNumbers;
        _watermark.IsEnabled = op == BatchPdfOperation.Watermark;
        _openPassword.IsEnabled = _ownerPassword.IsEnabled = op == BatchPdfOperation.Protect;
        _ocrLanguage.IsEnabled = _ocrEditable.IsEnabled = op == BatchPdfOperation.Ocr;
    }

    private async Task RunBatchAsync()
    {
        if (_running) return;
        var paths = _files.Items.Cast<string>().ToArray();
        if (paths.Length == 0) { MessageBox.Show(this, "Add at least one PDF file first.", "Batch processing", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (string.IsNullOrWhiteSpace(_output.Text)) { MessageBox.Show(this, "Choose an output folder.", "Batch processing", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

        var op = (BatchPdfOperation)((ComboBoxItem)_operation.SelectedItem).Tag;
        var rotation = (int)((ComboBoxItem)_rotation.SelectedItem).Tag;
        var compression = (CompressionLevel)((ComboBoxItem)_compression.SelectedItem).Tag;
        var watermark = new WatermarkConfig { IsEnabled = true, Text = _watermark.Text.Trim(), IsImage = false, Opacity = 0.28, LayoutMode = WatermarkLayoutMode.Diagonal };
        if (op == BatchPdfOperation.Watermark && string.IsNullOrWhiteSpace(watermark.Text))
        { MessageBox.Show(this, "Enter watermark text.", "Batch processing", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

        PdfProtectionOptions? protection = null;
        if (op == BatchPdfOperation.Protect)
        {
            if (string.IsNullOrWhiteSpace(_openPassword.Password) || string.IsNullOrWhiteSpace(_ownerPassword.Password))
            { MessageBox.Show(this, "Enter both an open password and an owner password.", "Batch protection", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            if (string.Equals(_openPassword.Password, _ownerPassword.Password, StringComparison.Ordinal))
            { MessageBox.Show(this, "The open and owner passwords must be different.", "Batch protection", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            protection = new PdfProtectionOptions(_openPassword.Password, _ownerPassword.Password,
                AllowPrinting: true, AllowFullQualityPrinting: true, AllowCopying: false,
                AllowEditing: false, AllowAnnotations: false, AllowFormFilling: false, AllowPageAssembly: false);
        }

        string? ocrLanguage = op == BatchPdfOperation.Ocr
            ? (_ocrLanguage.SelectedItem as ComboBoxItem)?.Tag as string
            : null;
        var options = new BatchPdfOptions(op, RotationDegrees: rotation, PageNumberPrefix: _pagePrefix.Text,
            PageNumberSuffix: _pageSuffix.Text, CompressionLevel: compression, Watermark: watermark,
            Protection: protection, OcrLanguageTag: ocrLanguage,
            OcrVisibleEditableText: op == BatchPdfOperation.Ocr && _ocrEditable.IsChecked == true);
        _running = true; _cts = new CancellationTokenSource();
        _run.IsEnabled = false; _cancel.IsEnabled = true; _progress.Value = 0; _progress.Maximum = paths.Length;
        _status.Text = "Preparing batch…";
        try
        {
            var progress = new Progress<BatchPdfProgress>(p =>
            {
                _progress.Value = p.Completed;
                _status.Text = $"Processing {p.Completed} of {p.Total}: {p.CurrentFile}" +
                    (string.IsNullOrWhiteSpace(p.Detail) ? string.Empty : Environment.NewLine + p.Detail);
            });
            string outputDirectory = _output.Text;
            var results = await BatchPdfService.ProcessFilesAsync(paths, outputDirectory, options, progress, _cts.Token);
            _results.Items.Clear();
            foreach (var item in results)
                _results.Items.Add(item.Succeeded
                    ? "✓  " + item.OutputPath
                    : "✕  " + Path.GetFileName(item.SourcePath) + " — " + item.Error);
            int ok = results.Count(r => r.Succeeded), failed = results.Count - ok;
            _status.Text = $"Finished: {ok} succeeded, {failed} failed. Output: {Path.GetFullPath(_output.Text)}";
            var details = string.Join(Environment.NewLine, results.Where(r => !r.Succeeded).Select(r => $"{Path.GetFileName(r.SourcePath)}: {r.Error}"));
            MessageBox.Show(this, $"Batch complete.\nSucceeded: {ok}\nFailed: {failed}" + (details.Length > 0 ? $"\n\nErrors:\n{details}" : ""), "Batch results", MessageBoxButton.OK, failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) { _status.Text = "Batch cancelled. Completed output files were kept; originals were not changed."; }
        catch (Exception ex) { _status.Text = "Batch failed: " + ex.Message; MessageBox.Show(this, ex.Message, "Batch processing error", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _running = false;
            _run.IsEnabled = true;
            _cancel.IsEnabled = false;
            _cts?.Dispose();
            _cts = null;
            _openPassword.Clear();
            _ownerPassword.Clear();
            if (_closeWhenFinished)
            {
                _closeWhenFinished = false;
                Close();
            }
        }
    }
}
