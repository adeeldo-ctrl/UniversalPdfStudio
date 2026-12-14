using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UniversalPdfStudio.Dialogs;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private PdfDocumentTab? _activeTab;
    private ToolMode _activeTool = ToolMode.Select;
    private string _activeColorHex = "#EF4444";
    private string _activeStampText = "APPROVED";
    private string _statusMessage = "Ready — Open a PDF, Word, Excel, or image file to begin.";
    private bool _isBusy;
    private int _sidebarTabIndex; // 0 = Thumbnails, 1 = Search
    private bool _isDarkTheme;
    private byte[]? _cachedSignatureBytes;
    private bool _isDefaultPdfApp;
    private readonly Dictionary<string, DateTimeOffset> _lastOpenedUtc = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim PdfRenderGate = new(2, 2);
    private readonly Dictionary<string, CancellationTokenSource> _renderCancellation = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int[]> _lastVisiblePageIndices = new(StringComparer.Ordinal);
    private readonly HashSet<string> _renderingPageKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _renderingThumbnailKeys = new(StringComparer.Ordinal);
    private readonly HashSet<PdfPageViewModel> _inspectingPages = [];
    private readonly object _renderStateLock = new();

    public ObservableCollection<PdfDocumentTab> Tabs { get; } = [];

    public ObservableCollection<string> RecentFiles { get; } = [];
    public ObservableCollection<string> PinnedFiles { get; } = [];
    public ObservableCollection<RecentActivityEntry> RecentActivity { get; } = [];
    public bool HasRecentActivity => RecentActivity.Count > 0;
    public bool HasNoRecentActivity => RecentActivity.Count == 0;
    public ObservableCollection<PdfFormFieldViewModel> FormFields { get; } = [];
    public ObservableCollection<CombineFileItem> CombineQueue { get; } = [];
    public bool HasCombineQueueItems => CombineQueue.Count > 0;
    public bool HasNoCombineQueueItems => CombineQueue.Count == 0;

    private CombineFileItem? _selectedCombineFile;
    public CombineFileItem? SelectedCombineFile
    {
        get => _selectedCombineFile;
        set => SetProperty(ref _selectedCombineFile, value);
    }
    public ObservableCollection<PdfFormFieldViewModel> VisibleFormFields { get; } = [];
    public bool HasVisibleFormFields => VisibleFormFields.Count > 0;
    public bool HasNoVisibleFormFields => VisibleFormFields.Count == 0;
    public string FormFieldSummary => FormFields.Count == 0
        ? "No interactive fields loaded"
        : $"{FormFields.Count} field(s) detected · {VisibleFormFields.Count} shown";
    public string FormEmptyMessage => FormFields.Count == 0
        ? "No fields loaded yet. Open an interactive PDF and select Detect / Reload fields."
        : "No fields match this search. Clear the search text to see all detected fields.";

    private string _formFieldSearchText = string.Empty;
    public string FormFieldSearchText
    {
        get => _formFieldSearchText;
        set
        {
            if (SetProperty(ref _formFieldSearchText, value))
                RefreshVisibleFormFields();
        }
    }


    public PdfDocumentTab? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (!ReferenceEquals(_activeTab, value) && _activeTab is { } previousTab)
                CancelTabRendering(previousTab);

            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(HasActiveDocument));
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                if (value is not null)
                {
                    _ = EnsurePagesRenderedAsync(value, [value.CurrentPageIndex]);
                    if (ActiveTool == ToolMode.EditContent)
                        _ = EnsurePageInspectedAsync(value, value.CurrentPageIndex);
                }
            }
        }
    }

    public bool HasActiveDocument => ActiveTab is not null;

    public ToolMode ActiveTool
    {
        get => _activeTool;
        set
        {
            if (SetProperty(ref _activeTool, value))
            {
                if (value == ToolMode.EditContent && ActiveTab is not null)
                    _ = EnsurePageInspectedAsync(ActiveTab, ActiveTab.CurrentPageIndex);
                StatusMessage = $"Tool: {value}";
            }
        }
    }

    public string ActiveColorHex
    {
        get => _activeColorHex;
        set => SetProperty(ref _activeColorHex, value);
    }

    public string ActiveStampText
    {
        get => _activeStampText;
        set => SetProperty(ref _activeStampText, string.IsNullOrWhiteSpace(value) ? "APPROVED" : value.Trim().ToUpperInvariant());
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public int SidebarTabIndex
    {
        get => _sidebarTabIndex;
        set => SetProperty(ref _sidebarTabIndex, value);
    }

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                ThemeManager.ApplyTheme(value);
                var settings = AppSettingsService.Load();
                settings.IsDarkTheme = value;
                AppSettingsService.Save(settings);
                OnPropertyChanged(nameof(ThemeButtonLabel));
            }
        }
    }

    public string ThemeButtonLabel => IsDarkTheme ? "☀ Hybrid Mode" : "🌙 Dark Mode";
    public string DefaultPdfAppLabel => _isDefaultPdfApp ? "✓ Default PDF App" : "⚙ Set Default PDF App";
    public bool CanUndo => ActiveTab?.History.CanUndo ?? false;
    public bool CanRedo => ActiveTab?.History.CanRedo ?? false;

    public MainViewModel()
    {
        var settings = AppSettingsService.Load();
        _isDarkTheme = settings.IsDarkTheme;
        // Keep unavailable paths in the Home lists so users can see what moved
        // or was deleted and remove stale entries themselves instead of losing them silently.
        foreach (var path in settings.RecentFiles.Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
            RecentFiles.Add(path);
        foreach (var path in settings.PinnedFiles.Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
            PinnedFiles.Add(path);
        foreach (var entry in settings.LastOpenedUtc ?? new Dictionary<string, DateTimeOffset>())
        {
            if (!string.IsNullOrWhiteSpace(entry.Key))
                _lastOpenedUtc[entry.Key] = entry.Value;
        }
        foreach (var activity in settings.RecentActivity ?? [])
            RecentActivity.Add(activity);
        ThemeManager.ApplyTheme(_isDarkTheme);
        OnPropertyChanged(nameof(ThemeButtonLabel));
        RefreshDefaultAppStatus();
        // Create an initial blank document tab so user can start immediately or open files
        CreateNewBlankTab();
    }

    public Task LoadFormFieldsAsync()
    {
        if (ActiveTab is null)
        {
            StatusMessage = "Open a PDF before loading form fields.";
            MessageBox.Show("Open a PDF document first.", "PDF Forms", MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.CompletedTask;
        }

        var tab = ActiveTab;
        return RunBusyAsync("Detecting interactive PDF form fields...", async () =>
        {
            var fields = PdfFormService.ReadFields(tab.WorkingPdfBytes);
            FormFields.Clear();
            foreach (var field in fields)
                FormFields.Add(field);
            RefreshVisibleFormFields();

            int supported = fields.Count(field => !field.IsUnsupported);
            int unsupported = fields.Count - supported;
            StatusMessage = fields.Count == 0
                ? "No AcroForm fields were found. XFA-only forms are not supported yet."
                : $"Found {fields.Count} form field(s): {supported} supported, {unsupported} unsupported.";

            if (fields.Count == 0)
                MessageBox.Show(
                    "This PDF has no standard interactive AcroForm fields. Scanned paper forms and XFA-only forms need a different workflow.",
                    "No Supported Form Fields", MessageBoxButton.OK, MessageBoxImage.Information);

            await Task.CompletedTask;
        });
    }

    public Task ApplyFormFieldsAsync()
    {
        if (ActiveTab is null)
        {
            StatusMessage = "Open a PDF before applying form values.";
            return Task.CompletedTask;
        }

        var validationErrors = PdfFormService.ValidateFields(FormFields);
        if (validationErrors.Count > 0)
        {
            string details = string.Join(Environment.NewLine, validationErrors.Take(8).Select(error => "• " + error));
            string remaining = validationErrors.Count > 8
                ? Environment.NewLine + $"And {validationErrors.Count - 8} more issue(s)."
                : string.Empty;
            MessageBox.Show(
                "Review the PDF form values before applying changes:" + Environment.NewLine + details + remaining,
                "PDF Form Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusMessage = $"Form validation found {validationErrors.Count} issue(s).";
            return Task.CompletedTask;
        }

        var changed = FormFields.Where(field => field.IsModified && field.IsEnabled && !field.IsUnsupported).ToList();
        if (changed.Count == 0)
        {
            StatusMessage = "No form field changes to apply.";
            return Task.CompletedTask;
        }

        var tab = ActiveTab;
        return RunBusyAsync("Applying form values to the PDF...", async () =>
        {
            PushUndoSnapshot();
            tab.WorkingPdfBytes = PdfFormService.FillFields(tab.WorkingPdfBytes, changed);
            tab.IsDirty = true;
            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            foreach (var field in changed)
                field.AcceptChanges();

            StatusMessage = $"Applied {changed.Count} form field change(s). Use Save to write the updated PDF to disk.";
            AddActivityEntry("Filled PDF form", tab.DisplayName);
        });
    }

    public void ClearFormFields()
    {
        FormFields.Clear();
        VisibleFormFields.Clear();
        FormFieldSearchText = string.Empty;
        RefreshVisibleFormFields();
        StatusMessage = "Form field list cleared.";
    }

    private void RefreshVisibleFormFields()
    {
        VisibleFormFields.Clear();
        string query = FormFieldSearchText.Trim();
        foreach (var field in FormFields.Where(field =>
                     query.Length == 0 ||
                     field.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     field.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     field.FieldType.Contains(query, StringComparison.OrdinalIgnoreCase)))
            VisibleFormFields.Add(field);

        OnPropertyChanged(nameof(HasVisibleFormFields));
        OnPropertyChanged(nameof(HasNoVisibleFormFields));
        OnPropertyChanged(nameof(FormFieldSummary));
        OnPropertyChanged(nameof(FormEmptyMessage));
    }

    public void RecordRecentFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        for (int i = RecentFiles.Count - 1; i >= 0; i--)
        {
            if (string.Equals(RecentFiles[i], path, StringComparison.OrdinalIgnoreCase))
                RecentFiles.RemoveAt(i);
        }

        RecentFiles.Insert(0, path);
        while (RecentFiles.Count > 12) RecentFiles.RemoveAt(RecentFiles.Count - 1);

        _lastOpenedUtc[path] = DateTimeOffset.UtcNow;
        foreach (string stalePath in _lastOpenedUtc.Keys
                     .Where(key => !RecentFiles.Contains(key, StringComparer.OrdinalIgnoreCase))
                     .ToList())
            _lastOpenedUtc.Remove(stalePath);

        var settings = AppSettingsService.Load();
        settings.IsDarkTheme = IsDarkTheme;
        settings.RecentFiles = RecentFiles.ToList();
        settings.PinnedFiles = PinnedFiles.ToList();
        settings.LastOpenedUtc = new Dictionary<string, DateTimeOffset>(_lastOpenedUtc, StringComparer.OrdinalIgnoreCase);
        AppSettingsService.Save(settings);
        AddActivityEntry("Opened", Path.GetFileName(path));
    }

    private void AddActivityEntry(string action, string fileName)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool duplicate = RecentActivity.Any(entry =>
            entry.Action == action &&
            string.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase) &&
            now - entry.TimestampUtc < TimeSpan.FromMinutes(1));
        if (duplicate) return;

        RecentActivity.Insert(0, new RecentActivityEntry(action, fileName, now));
        OnPropertyChanged(nameof(HasRecentActivity));
        OnPropertyChanged(nameof(HasNoRecentActivity));
        while (RecentActivity.Count > 12)
            RecentActivity.RemoveAt(RecentActivity.Count - 1);

        var settings = AppSettingsService.Load();
        settings.IsDarkTheme = IsDarkTheme;
        settings.RecentFiles = RecentFiles.ToList();
        settings.PinnedFiles = PinnedFiles.ToList();
        settings.LastOpenedUtc = new Dictionary<string, DateTimeOffset>(_lastOpenedUtc, StringComparer.OrdinalIgnoreCase);
        settings.RecentActivity = RecentActivity.ToList();
        AppSettingsService.Save(settings);
    }

    public bool IsPinnedFile(string path) =>
        PinnedFiles.Contains(path, StringComparer.OrdinalIgnoreCase);

    public void RemoveRecentFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        for (int i = RecentFiles.Count - 1; i >= 0; i--)
        {
            if (string.Equals(RecentFiles[i], path, StringComparison.OrdinalIgnoreCase))
                RecentFiles.RemoveAt(i);
        }

        if (!IsPinnedFile(path))
            _lastOpenedUtc.Remove(path);

        var settings = AppSettingsService.Load();
        settings.IsDarkTheme = IsDarkTheme;
        settings.RecentFiles = RecentFiles.ToList();
        settings.PinnedFiles = PinnedFiles.ToList();
        settings.LastOpenedUtc = new Dictionary<string, DateTimeOffset>(_lastOpenedUtc, StringComparer.OrdinalIgnoreCase);
        AppSettingsService.Save(settings);
        OnPropertyChanged(nameof(RecentFiles));
        StatusMessage = $"Removed {Path.GetFileName(path)} from recent files. The original file was not deleted.";
    }


    public string GetLastOpenedLabel(string path)
    {
        if (!_lastOpenedUtc.TryGetValue(path, out var openedUtc))
            return "Opened time unavailable";

        TimeSpan age = DateTimeOffset.UtcNow - openedUtc;
        if (age < TimeSpan.FromMinutes(1)) return "Opened just now";
        if (age < TimeSpan.FromHours(1)) return $"Opened {(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"Opened {(int)age.TotalHours} hr ago";
        if (age < TimeSpan.FromDays(30)) return $"Opened {(int)age.TotalDays} days ago";
        return $"Last opened {openedUtc.ToLocalTime():dd MMM yyyy}";
    }

    public void TogglePinnedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        int existingIndex = -1;
        for (int i = 0; i < PinnedFiles.Count; i++)
        {
            if (string.Equals(PinnedFiles[i], path, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
            PinnedFiles.RemoveAt(existingIndex);
        else
        {
            PinnedFiles.Insert(0, path);
            while (PinnedFiles.Count > 12)
                PinnedFiles.RemoveAt(PinnedFiles.Count - 1);
        }

        var settings = AppSettingsService.Load();
        settings.IsDarkTheme = IsDarkTheme;
        settings.RecentFiles = RecentFiles.ToList();
        settings.PinnedFiles = PinnedFiles.ToList();
        settings.LastOpenedUtc = new Dictionary<string, DateTimeOffset>(_lastOpenedUtc, StringComparer.OrdinalIgnoreCase);
        AppSettingsService.Save(settings);
        AddActivityEntry(existingIndex >= 0 ? "Unpinned" : "Pinned", Path.GetFileName(path));
        OnPropertyChanged(nameof(PinnedFiles));
        StatusMessage = existingIndex >= 0
            ? $"Unpinned {Path.GetFileName(path)}."
            : $"Pinned {Path.GetFileName(path)} for quick access.";
    }

    public void RefreshDefaultAppStatus()
    {
        _isDefaultPdfApp = FileAssociationService.IsDefaultPdfHandler();
        OnPropertyChanged(nameof(DefaultPdfAppLabel));
    }

    public void OpenDefaultPdfAppSettings()
    {
        FileAssociationService.OpenWindowsDefaultAppsSettings();
        RefreshDefaultAppStatus();
        StatusMessage = "Windows Default Apps opened — choose PDF EDITOR for .pdf files.";
    }

    public void CreateNewBlankTab()
    {
        var bytes = PdfEditorService.CreateBlankPdf();
        OpenPdfBytesInNewTab(bytes, null, "Untitled.pdf", isDirty: false);
    }

    public async void OpenFilesDialog()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Supported Files|*.pdf;*.docx;*.xlsx;*.pptx;*.png;*.jpg;*.jpeg;*.bmp;*.webp|PDF Documents|*.pdf|Word Documents|*.docx|Excel Workbooks|*.xlsx|PowerPoint Presentations|*.pptx|Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp"
        };
        if (dlg.ShowDialog() != true) return;
        await OpenExternalFilesAsync(dlg.FileNames);
    }

    public async Task OpenExternalFilesAsync(IEnumerable<string> paths)
    {
        var pathList = paths.Where(File.Exists).ToList();
        if (pathList.Count == 0) return;

        var imagePaths = pathList.Where(p => IsImageExtension(Path.GetExtension(p))).ToList();
        var otherPaths = pathList.Where(p => !IsImageExtension(Path.GetExtension(p))).ToList();
        bool hasExcel = otherPaths.Any(p => Path.GetExtension(p).Equals(".xlsx", StringComparison.OrdinalIgnoreCase));
        bool hasWord = otherPaths.Any(p => Path.GetExtension(p).Equals(".docx", StringComparison.OrdinalIgnoreCase));
        bool hasPowerPoint = otherPaths.Any(p => Path.GetExtension(p).Equals(".pptx", StringComparison.OrdinalIgnoreCase));
        bool libreOfficeAvailable = LibreOfficePdfExport.IsAvailable;
        bool hasBuiltInFallbackOnly =
            (hasExcel && !ExcelNativePdfExport.IsAvailable && !libreOfficeAvailable) ||
            (hasWord && !OfficeNativePdfExport.IsWordAvailable && !libreOfficeAvailable);
        if (hasBuiltInFallbackOnly)
        {
            if (MessageBox.Show(
                "Neither Microsoft Office nor LibreOffice was detected for at least one selected document. PDF EDITOR will use its built-in fallback, which may not preserve every original layout detail. Continue?",
                "Office Conversion Limits", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                return;
        }
        if (hasPowerPoint && !OfficeNativePdfExport.IsPowerPointAvailable && !libreOfficeAvailable)
        {
            MessageBox.Show("PowerPoint-to-PDF requires Microsoft PowerPoint or the free LibreOffice desktop application.",
                "Conversion Application Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (imagePaths.Count > 0)
        {
            await RunBusyAsync("Converting image(s) to PDF...", async () =>
            {
                var pdfBytes = await Task.Run(() => OfficeConversionService.ImagesToPdf(imagePaths));
                string title = imagePaths.Count == 1
                    ? Path.ChangeExtension(Path.GetFileName(imagePaths[0]), ".pdf")
                    : "Images_Combined.pdf";
                OpenPdfBytesInNewTab(pdfBytes, null, title, isDirty: true);
                foreach (var imagePath in imagePaths) RecordRecentFile(imagePath);
            });
        }

        foreach (var path in otherPaths)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".pdf")
            {
                var existing = Tabs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    RecordRecentFile(path);
                    ActiveTab = existing;
                    continue;
                }
                await RunBusyAsync($"Opening {Path.GetFileName(path)}...", async () =>
                {
                    byte[] bytes = await File.ReadAllBytesAsync(path);
                    OpenPdfBytesInNewTab(bytes, path, Path.GetFileName(path), isDirty: false);
                });
            }
            else if (ext == ".docx")
            {
                await RunBusyAsync($"Converting {Path.GetFileName(path)} to PDF...", async () =>
                {
                    byte[] pdfBytes = await OfficeConversionService.WordToPdfAsync(path);
                    OpenPdfBytesInNewTab(pdfBytes, null, Path.ChangeExtension(Path.GetFileName(path), ".pdf"), isDirty: true);
                    RecordRecentFile(path);
                });
            }
            else if (ext == ".xlsx")
            {
                await RunBusyAsync($"Converting {Path.GetFileName(path)} to PDF...", async () =>
                {
                    // Native Excel PDF rendering runs on a dedicated STA worker.
                    // If Excel is unavailable, the Open XML/PdfSharp fallback stays
                    // on the WPF dispatcher to avoid cross-thread font access.
                    byte[] pdfBytes = await OfficeConversionService.ExcelToPdfAsync(path);
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                        OpenPdfBytesInNewTab(pdfBytes, null, Path.ChangeExtension(Path.GetFileName(path), ".pdf"), isDirty: true));
                    RecordRecentFile(path);
                });
            }
            else if (ext == ".pptx")
            {
                await RunBusyAsync($"Converting {Path.GetFileName(path)} to PDF...", async () =>
                {
                    byte[] pdfBytes = await OfficeConversionService.PowerPointToPdfAsync(path);
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                        OpenPdfBytesInNewTab(pdfBytes, null, Path.ChangeExtension(Path.GetFileName(path), ".pdf"), isDirty: true));
                    RecordRecentFile(path);
                });
            }
        }
    }

    private void OpenPdfBytesInNewTab(byte[] pdfBytes, string? filePath, string displayName, bool isDirty)
    {
        if (!string.IsNullOrWhiteSpace(filePath)) RecordRecentFile(filePath);
        var tab = new PdfDocumentTab
        {
            WorkingPdfBytes = pdfBytes,
            FilePath = filePath,
            DisplayName = displayName,
            IsDirty = isDirty
        };
        foreach (var wm in WatermarkService.ReadWatermarks(pdfBytes))
            tab.Watermarks.Add(wm);
        tab.CaptureDiscardBaseline(isDirty);

        // Replace untouched initial empty tab if it has no path, no edits, and 1 blank page
        if (Tabs.Count == 1 && Tabs[0].FilePath is null && !Tabs[0].IsDirty && Tabs[0].Pages.Count == 1 &&
            Tabs[0].Pages[0].Annotations.Count == 0 && filePath is not null)
        {
            Tabs.RemoveAt(0);
        }

        Tabs.Add(tab);
        ActiveTab = tab;
        _ = ReloadTabPagesAsync(tab, preserveAnnotations: false);
    }

    public async Task ReloadTabPagesAsync(PdfDocumentTab tab, bool preserveAnnotations)
    {
        CancelTabRendering(tab);
        var renderCts = new CancellationTokenSource();
        _renderCancellation[tab.Id] = renderCts;
        var token = renderCts.Token;

        var savedAnnotations = preserveAnnotations
            ? tab.Pages.SelectMany(p => p.Annotations).ToList()
            : [];

        List<(double WidthPt, double HeightPt, int Rotation)> metas;
        try
        {
            var bytesSnapshot = tab.WorkingPdfBytes;
            metas = await Task.Run(() => PdfRenderService.GetPageMetas(bytesSnapshot), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes)) return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        void RebuildPageModels()
        {
            tab.Pages.Clear();
            for (int i = 0; i < metas.Count; i++)
            {
                var page = new PdfPageViewModel
                {
                    PageIndex = i,
                    WidthPt = metas[i].WidthPt,
                    HeightPt = metas[i].HeightPt
                };
                foreach (var annotation in savedAnnotations.Where(a => a.PageIndex == i))
                    page.Annotations.Add(annotation);
                tab.Pages.Add(page);
            }

            tab.CurrentPageIndex = Math.Clamp(tab.CurrentPageIndex, 0, Math.Max(0, tab.Pages.Count - 1));
            tab.NotifyPageCountChanged();
        }

        if (dispatcher is null || dispatcher.CheckAccess())
            RebuildPageModels();
        else
            await dispatcher.InvokeAsync(RebuildPageModels);

        // Render only the current page and its immediate neighbours. Scrolling
        // asks for additional pages through EnsurePagesRenderedAsync.
        await EnsurePagesRenderedAsync(tab, [tab.CurrentPageIndex]);
        if (ActiveTool == ToolMode.EditContent && ReferenceEquals(ActiveTab, tab))
            await EnsurePageInspectedAsync(tab, tab.CurrentPageIndex);
    }

    public async Task EnsurePagesRenderedAsync(PdfDocumentTab tab, IEnumerable<int> visiblePageIndices)
    {
        if (!ReferenceEquals(ActiveTab, tab) || tab.Pages.Count == 0) return;
        if (!_renderCancellation.TryGetValue(tab.Id, out var cts) || cts.IsCancellationRequested)
        {
            cts?.Dispose();
            cts = new CancellationTokenSource();
            _renderCancellation[tab.Id] = cts;
        }

        var visible = visiblePageIndices
            .Where(index => index >= 0 && index < tab.Pages.Count)
            .Distinct()
            .ToArray();
        if (visible.Length == 0) visible = [Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1)];
        _lastVisiblePageIndices[tab.Id] = visible;

        int first = Math.Max(0, visible.Min() - 1);
        int last = Math.Min(tab.Pages.Count - 1, visible.Max() + 1);
        var pageTasks = new List<Task>();
        for (int index = first; index <= last; index++)
            pageTasks.Add(RenderPageImageAsync(tab, index, cts.Token));

        if (ActiveTool == ToolMode.EditContent)
            foreach (int index in visible)
                pageTasks.Add(EnsurePageInspectedAsync(tab, index));

        // Keep a modest thumbnail window around the current page. Other
        // thumbnails are generated on demand as the user navigates.
        int thumbFirst = Math.Max(0, tab.CurrentPageIndex - 8);
        int thumbLast = Math.Min(tab.Pages.Count - 1, tab.CurrentPageIndex + 8);
        var thumbnailTasks = new List<Task>();
        for (int index = thumbFirst; index <= thumbLast; index++)
            thumbnailTasks.Add(RenderThumbnailAsync(tab, index, cts.Token));

        // Release full-resolution images that are no longer near the viewport.
        var keep = Enumerable.Range(first, last - first + 1).ToHashSet();
        var dispatcher = Application.Current?.Dispatcher;
        void TrimImages()
        {
            for (int index = 0; index < tab.Pages.Count; index++)
                if (!keep.Contains(index))
                    tab.Pages[index].PageImage = null;

            for (int index = 0; index < tab.Pages.Count; index++)
                if (index < thumbFirst || index > thumbLast)
                    tab.Pages[index].ThumbnailImage = null;
        }
        if (dispatcher is null || dispatcher.CheckAccess())
            TrimImages();
        else
            await dispatcher.InvokeAsync(TrimImages);

        await Task.WhenAll(pageTasks.Concat(thumbnailTasks));
    }

    private async Task RefreshEditedPageAsync(PdfDocumentTab tab, int pageIndex)
    {
        // A native text edit changes PDF bytes but not page count or page geometry.
        // Keep every page view-model and its bitmap in place; replace only the edited
        // page image after the new render is ready so the whole document never blanks.
        if (pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        int[] visiblePages = _lastVisiblePageIndices.TryGetValue(tab.Id, out var lastVisible)
            ? lastVisible.Where(index => index >= 0 && index < tab.Pages.Count).Distinct().ToArray()
            : [pageIndex];
        if (visiblePages.Length == 0) visiblePages = [pageIndex];

        CancelTabRendering(tab);
        var cts = new CancellationTokenSource();
        _renderCancellation[tab.Id] = cts;
        var token = cts.Token;
        var page = tab.Pages[pageIndex];
        // Keep the old thumbnail visible while its replacement is rendered. The full-size
        // page bitmap is also retained until RenderPageImageAsync atomically assigns the new
        // BitmapSource, avoiding a blank/flash frame during edit completion.

        await RenderPageImageAsync(tab, pageIndex, token, forceRefresh: true);
        if (token.IsCancellationRequested) return;

        // The PDF edit has already been baked into WorkingPdfBytes. A text/image
        // inspection failure must not be reported as if the edit itself failed.
        try
        {
            await RefreshPageInspectionAsync(tab, page, pageIndex);
        }
        catch
        {
            page.IsInspected = false;
            if (ReferenceEquals(ActiveTab, tab))
                StatusMessage = $"Page {pageIndex + 1} was updated; editable-content detection will retry when this page is revisited.";
        }
        if (token.IsCancellationRequested) return;

        // Refresh only this page's thumbnail too. Do not call EnsurePagesRenderedAsync
        // with a single index here: its viewport-trimming policy could evict another
        // page that is simultaneously visible at the current zoom level.
        await RenderThumbnailAsync(tab, pageIndex, token);

        // The edit refresh cancelled any in-flight viewport work because those jobs
        // may have captured the previous PDF bytes. Re-queue the last complete visible
        // range now that the edited page has its new bitmap, preserving multi-page views.
        if (!token.IsCancellationRequested)
            await EnsurePagesRenderedAsync(tab, visiblePages);
    }

    private async Task RefreshPageInspectionAsync(PdfDocumentTab tab, PdfPageViewModel page, int pageIndex)
    {
        var bytesSnapshot = tab.WorkingPdfBytes;
        var (blocks, images) = await Task.Run(() =>
            PdfInspectService.InspectPage(bytesSnapshot, pageIndex));

        if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
            pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
            return;

        var dispatcher = Application.Current?.Dispatcher;
        void ApplyInspection()
        {
            if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
                pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
                return;

            page.DetectedTextBlocks.Clear();
            foreach (var block in blocks) page.DetectedTextBlocks.Add(block);
            page.DetectedImages.Clear();
            foreach (var image in images) page.DetectedImages.Add(image);
            page.IsInspected = true;
        }

        if (dispatcher is null || dispatcher.CheckAccess())
            ApplyInspection();
        else
            await dispatcher.InvokeAsync(ApplyInspection);
    }

    private async Task RenderPageImageAsync(PdfDocumentTab tab, int pageIndex, CancellationToken token, bool forceRefresh = false)
    {
        var page = tab.Pages[pageIndex];
        if (!forceRefresh && page.PageImage is not null) return;
        string key = $"{tab.Id}:{pageIndex}:{token.GetHashCode()}";
        lock (_renderStateLock)
            if (!_renderingPageKeys.Add(key)) return;

        try
        {
            await PdfRenderGate.WaitAsync(token);
            try
            {
                var bytesSnapshot = tab.WorkingPdfBytes;
                byte[] png = await Task.Run(() => PdfRenderService.RenderPagePngBytes(bytesSnapshot, pageIndex, 150), token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
                    pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
                    return;

                var dispatcher = Application.Current?.Dispatcher;
                void Apply()
                {
                    if (!token.IsCancellationRequested &&
                        ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) &&
                        pageIndex < tab.Pages.Count && ReferenceEquals(page, tab.Pages[pageIndex]))
                        page.PageImage = PdfRenderService.BitmapSourceFromPng(png);
                }
                if (dispatcher is null || dispatcher.CheckAccess()) Apply();
                else await dispatcher.InvokeAsync(Apply);
            }
            finally
            {
                PdfRenderGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!token.IsCancellationRequested && ReferenceEquals(ActiveTab, tab))
                StatusMessage = $"Page {pageIndex + 1} could not be rendered. Try navigating away and back.";
        }
        finally
        {
            lock (_renderStateLock) _renderingPageKeys.Remove(key);
        }
    }

    private async Task RenderThumbnailAsync(PdfDocumentTab tab, int pageIndex, CancellationToken token)
    {
        var page = tab.Pages[pageIndex];
        if (page.ThumbnailImage is not null) return;
        string key = $"{tab.Id}:{pageIndex}:{token.GetHashCode()}";
        lock (_renderStateLock)
            if (!_renderingThumbnailKeys.Add(key)) return;

        try
        {
            await PdfRenderGate.WaitAsync(token);
            try
            {
                var bytesSnapshot = tab.WorkingPdfBytes;
                byte[] png = await Task.Run(() => PdfRenderService.RenderThumbnailPngBytes(bytesSnapshot, pageIndex, 160), token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
                    pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
                    return;

                var dispatcher = Application.Current?.Dispatcher;
                void Apply()
                {
                    if (!token.IsCancellationRequested &&
                        ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) &&
                        pageIndex < tab.Pages.Count && ReferenceEquals(page, tab.Pages[pageIndex]))
                        page.ThumbnailImage = PdfRenderService.BitmapSourceFromPng(png);
                }
                if (dispatcher is null || dispatcher.CheckAccess()) Apply();
                else await dispatcher.InvokeAsync(Apply);
            }
            finally
            {
                PdfRenderGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!token.IsCancellationRequested && ReferenceEquals(ActiveTab, tab))
                StatusMessage = $"Thumbnail for page {pageIndex + 1} could not be generated.";
        }
        finally
        {
            lock (_renderStateLock) _renderingThumbnailKeys.Remove(key);
        }
    }

    private void CancelTabRendering(PdfDocumentTab tab)
    {
        _lastVisiblePageIndices.Remove(tab.Id);
        if (_renderCancellation.Remove(tab.Id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task EnsurePageInspectedAsync(PdfDocumentTab tab, int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= tab.Pages.Count) return;
        var page = tab.Pages[pageIndex];
        if (page.IsInspected) return;

        lock (_renderStateLock)
            if (!_inspectingPages.Add(page)) return;

        try
        {
            await PdfRenderGate.WaitAsync();
            try
            {
                var bytesSnapshot = tab.WorkingPdfBytes;
                var (blocks, images) = await Task.Run(() =>
                    PdfInspectService.InspectPage(bytesSnapshot, pageIndex));

                if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
                    pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
                    return;

                void ApplyInspection()
                {
                    if (!ReferenceEquals(bytesSnapshot, tab.WorkingPdfBytes) ||
                        pageIndex >= tab.Pages.Count || !ReferenceEquals(page, tab.Pages[pageIndex]))
                        return;

                    page.DetectedTextBlocks.Clear();
                    foreach (var block in blocks) page.DetectedTextBlocks.Add(block);
                    page.DetectedImages.Clear();
                    foreach (var image in images) page.DetectedImages.Add(image);
                    page.IsInspected = true;
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.CheckAccess())
                    ApplyInspection();
                else
                    await dispatcher.InvokeAsync(ApplyInspection);
            }
            finally
            {
                PdfRenderGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (ReferenceEquals(ActiveTab, tab))
                StatusMessage = $"Page {pageIndex + 1} could not be inspected. Try selecting it again.";
        }
        finally
        {
            lock (_renderStateLock) _inspectingPages.Remove(page);
        }
    }

    public bool SaveActiveDocument(bool forceSaveAs = false)
    {
        if (ActiveTab is null) return false;
        string? targetPath = ActiveTab.FilePath;

        if (forceSaveAs || string.IsNullOrWhiteSpace(targetPath))
        {
            var dlg = new SaveFileDialog
            {
                Filter = "PDF Document (*.pdf)|*.pdf",
                FileName = ActiveTab.DisplayName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                    ? ActiveTab.DisplayName
                    : ActiveTab.DisplayName + ".pdf"
            };
            if (dlg.ShowDialog() != true) return false;
            targetPath = dlg.FileName;
        }

        string? temporaryPath = null;
        try
        {
            var tab = ActiveTab;
            var allAnns = tab.Pages.SelectMany(p => p.Annotations).ToList();
            byte[] outputBytes = allAnns.Count > 0
                ? PdfEditorService.BakeAnnotations(tab.WorkingPdfBytes, allAnns)
                : tab.WorkingPdfBytes;

            // Write beside the destination and replace it only after the complete PDF
            // has been written. If encoding or disk I/O fails, the existing file and
            // the in-memory annotation overlays remain available for another save.
            temporaryPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporaryPath, outputBytes);
            File.Move(temporaryPath, targetPath, overwrite: true);
            temporaryPath = null;

            if (allAnns.Count > 0)
            {
                foreach (var page in tab.Pages)
                    page.Annotations.Clear();
                tab.SelectedAnnotation = null;
                tab.WorkingPdfBytes = outputBytes;
            }

            tab.FilePath = targetPath;
            tab.IsDirty = false;
            tab.CaptureDiscardBaseline(isDirty: false);
            _ = ReloadTabPagesAsync(tab, preserveAnnotations: false);
            StatusMessage = $"Saved: {targetPath}";
            AddActivityEntry("Saved PDF", Path.GetFileName(targetPath));
            return true;
        }
        catch (Exception ex)
        {
            if (temporaryPath is not null)
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch { /* Preserve the original save error; a leftover temp file is recoverable. */ }
            }
            MessageBox.Show($"Failed to save PDF:\n{ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    public void CloseTab(PdfDocumentTab tab)
    {
        if (tab.IsDirty)
        {
            var res = MessageBox.Show(
                $"Save changes to \"{tab.DisplayName}\" before closing?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Cancel) return;
            if (res == MessageBoxResult.Yes)
            {
                ActiveTab = tab;
                if (!SaveActiveDocument()) return;
            }
        }

        CancelTabRendering(tab);
        int idx = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (Tabs.Count > 0)
            ActiveTab = Tabs[Math.Clamp(idx, 0, Tabs.Count - 1)];
        else
            ActiveTab = null;
    }

    public async Task ApplyBookmarkChangesAsync(byte[] updatedPdfBytes)
    {
        ArgumentNullException.ThrowIfNull(updatedPdfBytes);
        if (ActiveTab is null || updatedPdfBytes.Length == 0) return;
        var tab = ActiveTab;
        PushUndoSnapshot();
        tab.WorkingPdfBytes = updatedPdfBytes;
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = "PDF bookmarks updated. Save the document to keep the changes.";
        AddActivityEntry("Updated PDF bookmarks", tab.DisplayName);
    }

    public void PushUndoSnapshot()
    {
        if (ActiveTab is null) return;
        ActiveTab.History.PushUndo(ActiveTab.CaptureSnapshot());
        ActiveTab.IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public async void Undo()
    {
        if (ActiveTab is null || !ActiveTab.History.CanUndo) return;
        var prev = ActiveTab.History.Undo(ActiveTab.CaptureSnapshot());
        if (prev is null) return;
        await RestoreSnapshotAsync(ActiveTab, prev);
    }

    public async void Redo()
    {
        if (ActiveTab is null || !ActiveTab.History.CanRedo) return;
        var next = ActiveTab.History.Redo(ActiveTab.CaptureSnapshot());
        if (next is null) return;
        await RestoreSnapshotAsync(ActiveTab, next);
    }

    private async Task RestoreSnapshotAsync(PdfDocumentTab tab, DocumentSnapshot snap, bool isDirty = true)
    {
        bool pdfBytesChanged = !tab.WorkingPdfBytes.AsSpan().SequenceEqual(snap.PdfBytes);
        tab.WorkingPdfBytes = snap.PdfBytes;
        tab.SelectedAnnotation = null;
        tab.Watermarks.Clear();
        foreach (var wm in snap.Watermarks) tab.Watermarks.Add(wm);

        if (pdfBytesChanged)
        {
            foreach (var p in tab.Pages) p.Annotations.Clear();
            await ReloadTabPagesAsync(tab, preserveAnnotations: false);
        }

        foreach (var p in tab.Pages) p.Annotations.Clear();
        foreach (var ann in snap.Annotations)
        {
            if (ann.PageIndex >= 0 && ann.PageIndex < tab.Pages.Count)
                tab.Pages[ann.PageIndex].Annotations.Add(ann);
        }

        tab.CurrentPageIndex = snap.CurrentPageIndex;
        tab.IsDirty = isDirty;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        StatusMessage = "Action restored.";
    }

    public async Task DiscardUnsavedChangesAsync(PdfDocumentTab tab)
    {
        if (tab.DiscardBaseline is not { } baseline) return;
        await RestoreSnapshotAsync(tab, baseline, tab.DiscardBaselineIsDirty);
        tab.SelectedAnnotation = null;
        StatusMessage = "Unsaved changes discarded.";
    }

    // Annotation lifecycle callbacks from PdfPageCanvas
    public void AddAnnotationWithUndo(PdfPageViewModel page, PageAnnotation ann)
    {
        if (ActiveTab is null) return;
        // Native text annotations are temporary edit-session hosts. Do not dirty the document
        // or add an undo item until the user actually changes the text/formatting.
        if (!ann.IsNativePdfTextEdit) PushUndoSnapshot();
        // Set selection first: its canvas refresh must not detach the newly queued inline editor host.
        ActiveTab.SelectedAnnotation = ann;
        page.Annotations.Add(ann);
        ActiveTab.CurrentPageIndex = page.PageIndex;
        if (ActiveTool is ToolMode.AddText or ToolMode.AddImage or ToolMode.Signature)
            ActiveTool = ToolMode.Select;
    }

    public void RecordAnnotationChange()
    {
        if (ActiveTab is null) return;
        ActiveTab.IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public async Task RecordAnnotationChangeAsync(PdfDocumentTab tab, PageAnnotation ann)
    {
        if (!ann.IsNativePdfTextEdit)
        {
            if (!ReferenceEquals(ActiveTab, tab))
            {
                tab.IsDirty = true;
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
            }
            else
            {
                RecordAnnotationChange();
            }
            return;
        }

        try
        {
            byte[] editedBytes = await Task.Run(() => PdfEditorService.BakeAnnotations(tab.WorkingPdfBytes, [ann]));
            tab.WorkingPdfBytes = editedBytes;
            int editedPageIndex = ann.PageIndex;
            if (editedPageIndex >= 0 && editedPageIndex < tab.Pages.Count)
                tab.Pages[editedPageIndex].Annotations.Remove(ann);
            if (ReferenceEquals(tab.SelectedAnnotation, ann)) tab.SelectedAnnotation = null;
            tab.IsDirty = true;
            await RefreshEditedPageAsync(tab, editedPageIndex);
            StatusMessage = "Updated the selected PDF text object.";
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The PDF text could not be updated with its original font encoding:\n{ex.Message}\n\nThe edit remains pending and the original PDF content has not been replaced.",
                "Text Edit Not Applied", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void PushNativeTextEditUndoSnapshot(PdfDocumentTab tab, PageAnnotation ann) =>
        PushNativeTextEditUndoSnapshot(tab, new[] { ann.Id });

    public void PushNativeTextEditUndoSnapshot(PdfDocumentTab tab, IEnumerable<string> temporaryAnnotationIds)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(temporaryAnnotationIds);
        var ids = temporaryAnnotationIds.ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return;

        // Native text annotations are temporary editor hosts, not persistent overlays.
        // Exclude every host participating in this gesture while preserving all other
        // page annotations in the undo snapshot.
        var snapshot = tab.CaptureSnapshot();
        snapshot.Annotations.RemoveAll(item => ids.Contains(item.Id));
        tab.History.PushUndo(snapshot);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void DeleteSelectedAnnotation()
    {
        if (ActiveTab?.SelectedAnnotation is not { } sel) return;

        var page = sel.PageIndex >= 0 && sel.PageIndex < ActiveTab.Pages.Count
            ? ActiveTab.Pages[sel.PageIndex]
            : null;
        if (page is null) return;

        // A Ctrl+click group is deleted as one undoable operation. If no group is
        // active, preserve the normal single-object delete behavior.
        var targets = page.Annotations.Where(item => item.IsSelected).ToList();
        if (targets.Count == 0)
            targets.Add(sel);

        PushUndoSnapshot();
        foreach (var target in targets)
        {
            target.IsSelected = false;
            if (target.Type is AnnotationType.EditedText or AnnotationType.EditedImage &&
                target.OriginalBounds is not null)
            {
                // Keep the original PDF item covered while removing its replacement.
                target.IsDeletedReplacement = true;
                target.Text = string.Empty;
                target.ImageBytes = null;
            }
            else
            {
                page.Annotations.Remove(target);
            }
        }

        ActiveTab.SelectedAnnotation = null;
    }

    public void PlaceImageAt(PdfPageViewModel page, Point pos)
    {
        var dlg = new OpenFileDialog { Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog() != true) return;
        var pngBytes = OfficeConversionService.NormalizeImageForXImage(File.ReadAllBytes(dlg.FileName));
        if (pngBytes is null) return;

        var ann = new PageAnnotation
        {
            PageIndex = page.PageIndex,
            Type = AnnotationType.AddedImage,
            X = pos.X,
            Y = pos.Y,
            Width = 180,
            Height = 130,
            ImageBytes = pngBytes
        };
        AddAnnotationWithUndo(page, ann);
    }

    public void PlaceSignatureAt(PdfPageViewModel page, Point pos)
    {
        byte[]? sigBytes = _cachedSignatureBytes;
        if (sigBytes is null)
        {
            var dlg = new SignatureDialog { Owner = Application.Current.MainWindow };
            if (dlg.ShowDialog() != true || dlg.ResultPngBytes is null) return;
            sigBytes = dlg.ResultPngBytes;
            _cachedSignatureBytes = sigBytes;
        }

        var ann = new PageAnnotation
        {
            PageIndex = page.PageIndex,
            Type = AnnotationType.Signature,
            X = pos.X,
            Y = pos.Y,
            Width = 170,
            Height = 68,
            ImageBytes = sigBytes
        };
        AddAnnotationWithUndo(page, ann);
    }

    public void OpenNewSignatureCreator()
    {
        var dlg = new SignatureDialog { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true || dlg.ResultPngBytes is null) return;
        _cachedSignatureBytes = dlg.ResultPngBytes;
        ActiveTool = ToolMode.Signature;
        StatusMessage = "Signature ready — click anywhere on a page to place it.";
    }

    public void ReplaceSelectedAnnotationImage()
    {
        if (ActiveTab?.SelectedAnnotation is not { IsImageType: true } sel) return;
        var dlg = new OpenFileDialog { Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog() != true) return;
        var png = OfficeConversionService.NormalizeImageForXImage(File.ReadAllBytes(dlg.FileName));
        if (png is null) return;
        PushUndoSnapshot();
        sel.ImageBytes = png;
        sel.IsDeletedReplacement = false;
    }

    // Page Manipulation
    public async Task RotateCurrentPageAsync(int deltaDeg)
    {
        if (ActiveTab is null) return;
        int idx = ActiveTab.CurrentPageIndex;
        PushUndoSnapshot();
        ActiveTab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.RotatePage(ActiveTab.WorkingPdfBytes, idx, deltaDeg));
        ActiveTab.IsDirty = true;
        await ReloadTabPagesAsync(ActiveTab, preserveAnnotations: true);
        StatusMessage = $"Rotated page {idx + 1} by {deltaDeg}°.";
    }

    public async Task ResizePagesPreserveContentAsync(IReadOnlyCollection<int> pageIndices,
        double widthPoints, double heightPoints, string sizeName)
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToArray();
        if (indices.Length == 0) indices = new[] { tab.CurrentPageIndex };
        byte[] source = tab.WorkingPdfBytes;
        byte[] resized = await Task.Run(() =>
            PdfEditorService.ResizePagesPreserveContent(source, indices, widthPoints, heightPoints));

        PushUndoSnapshot();
        tab.WorkingPdfBytes = resized;
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"Resized {indices.Length} page(s) to {sizeName} without scaling existing content.";
    }

    public async Task ResizePagesFitFillAsync(IReadOnlyCollection<int> pageIndices,
        double widthPoints, double heightPoints, string sizeName, bool fill)
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToArray();
        if (indices.Length == 0) indices = new[] { tab.CurrentPageIndex };
        byte[] source = tab.WorkingPdfBytes;
        byte[] resized = await Task.Run(() =>
            PdfEditorService.ResizePagesWithContentTransform(source, indices, widthPoints, heightPoints, fill));

        PushUndoSnapshot();
        tab.WorkingPdfBytes = resized;
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"{(fill ? "Filled" : "Fit")} {indices.Length} page(s) to {sizeName}.";
    }

    public Task CropCurrentPageAsync() =>
        CropPagesAsync(new[] { ActiveTab?.CurrentPageIndex ?? -1 });

    public async Task CropPagesAsync(IReadOnlyCollection<int> pageIndices)
    {
        var tab = ActiveTab;
        if (tab is null)
        {
            MessageBox.Show("Open a PDF before cropping pages.", "Crop Pages",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToArray();
        if (indices.Length == 0) indices = new[] { tab.CurrentPageIndex };
        string pageDescription = indices.Length == 1 ? $"page {indices[0] + 1}" : $"{indices.Length} selected pages";
        var dialog = new CropPageDialog(pageDescription)
        {
            Owner = Application.Current.MainWindow
        };
        if (dialog.ShowDialog() != true) return;

        byte[] source = tab.WorkingPdfBytes;
        byte[] cropped = await Task.Run(() => PdfEditorService.CropPages(
            source, indices, dialog.Left, dialog.Top, dialog.Right, dialog.Bottom));

        PushUndoSnapshot();
        tab.WorkingPdfBytes = cropped;
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"Applied a reversible CropBox to {pageDescription}. Save to keep the change.";
    }

    public Task ResetCropCurrentPageAsync() =>
        ResetCropPagesAsync(new[] { ActiveTab?.CurrentPageIndex ?? -1 });

    public async Task ResetCropPagesAsync(IReadOnlyCollection<int> pageIndices)
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToArray();
        if (indices.Length == 0) indices = new[] { tab.CurrentPageIndex };
        byte[] source = tab.WorkingPdfBytes;
        byte[] restored = await Task.Run(() => PdfEditorService.ResetCropPages(source, indices));
        PushUndoSnapshot();
        tab.WorkingPdfBytes = restored;
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"Restored the full MediaBox view on {indices.Length} page(s).";
    }

    public async Task RotatePagesAsync(IReadOnlyCollection<int> pageIndices, int deltaDegrees)
    {
        if (ActiveTab is null) return;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < ActiveTab.PageCount).Order().ToList();
        if (indices.Count == 0) return;

        var tab = ActiveTab;
        PushUndoSnapshot();
        byte[] source = tab.WorkingPdfBytes;
        tab.WorkingPdfBytes = await Task.Run(() =>
            PdfEditorService.RotatePages(source, indices, deltaDegrees));
        tab.IsDirty = true;
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"Rotated {indices.Count} selected page(s) by {deltaDegrees}°.";
    }

    public async Task MoveCurrentPageAsync(int offset)
    {
        if (ActiveTab is null) return;
        int from = ActiveTab.CurrentPageIndex;
        int to = from + offset;
        if (to < 0 || to >= ActiveTab.PageCount) return;

        PushUndoSnapshot();
        ActiveTab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.ReorderPage(ActiveTab.WorkingPdfBytes, from, to));
        ActiveTab.IsDirty = true;
        foreach (var p in ActiveTab.Pages)
        {
            foreach (var a in p.Annotations)
            {
                if (a.PageIndex == from) a.PageIndex = to;
                else if (a.PageIndex == to) a.PageIndex = from;
            }
        }
        ActiveTab.CurrentPageIndex = to;
        await ReloadTabPagesAsync(ActiveTab, preserveAnnotations: true);
        StatusMessage = $"Moved page {from + 1} to position {to + 1}.";
    }

    public async Task ReorderPageAsync(int fromIndex, int toIndex)
    {
        if (ActiveTab is null || fromIndex == toIndex) return;
        if (fromIndex < 0 || toIndex < 0 || fromIndex >= ActiveTab.PageCount || toIndex >= ActiveTab.PageCount) return;

        PushUndoSnapshot();
        ActiveTab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.ReorderPage(ActiveTab.WorkingPdfBytes, fromIndex, toIndex));
        ActiveTab.IsDirty = true;
        foreach (var ann in ActiveTab.Pages.SelectMany(p => p.Annotations))
        {
            if (ann.PageIndex == fromIndex) ann.PageIndex = toIndex;
            else if (fromIndex < toIndex && ann.PageIndex > fromIndex && ann.PageIndex <= toIndex) ann.PageIndex--;
            else if (fromIndex > toIndex && ann.PageIndex >= toIndex && ann.PageIndex < fromIndex) ann.PageIndex++;
        }
        ActiveTab.CurrentPageIndex = toIndex;
        await ReloadTabPagesAsync(ActiveTab, preserveAnnotations: true);
        StatusMessage = $"Reordered page {fromIndex + 1} → {toIndex + 1}.";
    }

    public async Task<bool> ReorderPagesAsync(IReadOnlyCollection<int> pageIndices, int targetIndex)
    {
        if (ActiveTab is null) return false;
        var tab = ActiveTab;
        var selected = pageIndices.Distinct()
            .Where(index => index >= 0 && index < tab.PageCount)
            .Order().ToList();
        // targetIndex == PageCount means append after the final page.
        if (selected.Count == 0 || targetIndex < 0 || targetIndex > tab.PageCount ||
            (targetIndex < tab.PageCount && selected.Contains(targetIndex)))
            return false;

        var pageOrder = Enumerable.Range(0, tab.PageCount)
            .Where(index => !selected.Contains(index)).ToList();
        int insertionIndex = targetIndex - selected.Count(index => index < targetIndex);
        pageOrder.InsertRange(Math.Clamp(insertionIndex, 0, pageOrder.Count), selected);
        if (pageOrder.SequenceEqual(Enumerable.Range(0, tab.PageCount))) return false;

        bool completed = false;
        await RunBusyAsync("Reordering selected pages...", async () =>
        {
            byte[] reorderedBytes = await Task.Run(() =>
                PdfEditorService.ReorderPages(tab.WorkingPdfBytes, pageOrder));
            // Only add an undo entry after the PDF rewrite has succeeded.
            PushUndoSnapshot();
            tab.WorkingPdfBytes = reorderedBytes;
            tab.IsDirty = true;

            var newIndexByOldIndex = pageOrder
                .Select((oldIndex, newIndex) => (oldIndex, newIndex))
                .ToDictionary(pair => pair.oldIndex, pair => pair.newIndex);
            foreach (var annotation in tab.Pages.SelectMany(page => page.Annotations))
                if (newIndexByOldIndex.TryGetValue(annotation.PageIndex, out int newIndex))
                    annotation.PageIndex = newIndex;

            int oldCurrentPage = Math.Clamp(tab.CurrentPageIndex, 0, tab.PageCount - 1);
            tab.CurrentPageIndex = newIndexByOldIndex[oldCurrentPage];
            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            StatusMessage = $"Moved {selected.Count} selected page(s) to position {insertionIndex + 1}.";
            completed = true;
        });

        // RunBusyAsync handles and displays exceptions internally. Report
        // success only after the PDF bytes, page state, and reload all finish.
        return completed;
    }

    public async Task InsertBlankPageAfterCurrentAsync()
    {
        if (ActiveTab is null) return;
        await InsertBlankPageAtIndexAsync(ActiveTab.CurrentPageIndex + 1);
    }

    public async Task InsertBlankPageAtIndexAsync(int insertAtIndex)
    {
        if (ActiveTab is null) return;
        var tab = ActiveTab;
        int insertAt = Math.Clamp(insertAtIndex, 0, tab.PageCount);
        await RunBusyAsync("Inserting blank page...", async () =>
        {
            PushUndoSnapshot();
            tab.WorkingPdfBytes = await Task.Run(() =>
                PdfEditorService.InsertBlankPage(tab.WorkingPdfBytes, insertAt));
            tab.IsDirty = true;
            foreach (var annotation in tab.Pages.SelectMany(page => page.Annotations)
                         .Where(annotation => annotation.PageIndex >= insertAt))
                annotation.PageIndex++;

            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            tab.CurrentPageIndex = Math.Clamp(insertAt, 0, tab.PageCount - 1);
            StatusMessage = $"Inserted blank page at {insertAt + 1}.";
        });
    }

    public async Task DuplicateCurrentPageAsync()
    {
        if (ActiveTab is null) return;
        var tab = ActiveTab;
        int sourceIndex = tab.CurrentPageIndex;
        int insertAt = sourceIndex + 1;
        await RunBusyAsync("Duplicating page...", async () =>
        {
            byte[] baked = BakeForExport(tab);
            PushUndoSnapshot();
            tab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.DuplicatePage(baked, sourceIndex));
            tab.IsDirty = true;
            foreach (var page in tab.Pages) page.Annotations.Clear();
            await ReloadTabPagesAsync(tab, preserveAnnotations: false);
            tab.CurrentPageIndex = insertAt;
            StatusMessage = $"Duplicated page {sourceIndex + 1}.";
        });
    }

    public async Task InsertFirstPageFromPdfAsync()
    {
        if (ActiveTab is null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "PDF Documents (*.pdf)|*.pdf",
            Title = "Select a PDF — its first page will be inserted"
        };
        if (dialog.ShowDialog() != true) return;

        var tab = ActiveTab;
        int insertAt = tab.CurrentPageIndex + 1;
        await RunBusyAsync("Inserting page from PDF...", async () =>
        {
            byte[] destination = BakeForExport(tab);
            byte[] source = await File.ReadAllBytesAsync(dialog.FileName);
            PushUndoSnapshot();
            tab.WorkingPdfBytes = await Task.Run(() =>
                PdfEditorService.InsertPageFromPdf(destination, source, 0, insertAt));
            tab.IsDirty = true;
            foreach (var page in tab.Pages) page.Annotations.Clear();
            await ReloadTabPagesAsync(tab, preserveAnnotations: false);
            tab.CurrentPageIndex = insertAt;
            StatusMessage = $"Inserted the first page from {Path.GetFileName(dialog.FileName)}.";
        });
    }

    public async Task InsertPdfAtIndexAsync(int insertAtIndex)
    {
        if (ActiveTab is null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "PDF Documents (*.pdf)|*.pdf",
            Title = "Select a PDF to insert at this position"
        };
        if (dialog.ShowDialog() != true) return;

        var tab = ActiveTab;
        int insertAt = Math.Clamp(insertAtIndex, 0, tab.PageCount);
        await RunBusyAsync("Inserting PDF pages...", async () =>
        {
            byte[] destination = BakeForExport(tab);
            byte[] source = await File.ReadAllBytesAsync(dialog.FileName);
            int insertedPageCount = await Task.Run(() => PdfRenderService.GetPageMetas(source).Count);
            if (insertedPageCount == 0)
                throw new InvalidDataException("The selected PDF does not contain any pages.");

            PushUndoSnapshot();
            tab.WorkingPdfBytes = await Task.Run(() =>
                PdfEditorService.InsertPdfPages(destination, source, insertAt));
            tab.IsDirty = true;

            // Keep annotations attached to their original pages after inserting
            // another document in the middle of the page sequence.
            foreach (var annotation in tab.Pages.SelectMany(page => page.Annotations)
                         .Where(annotation => annotation.PageIndex >= insertAt))
                annotation.PageIndex += insertedPageCount;

            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            tab.CurrentPageIndex = Math.Min(insertAt, tab.PageCount - 1);
            StatusMessage = $"Inserted {insertedPageCount} page(s) from {Path.GetFileName(dialog.FileName)} at position {insertAt + 1}.";
        });
    }

    public async Task InsertPdfFilesAtIndexAsync(int insertAtIndex, IReadOnlyList<string> filePaths)
    {
        if (ActiveTab is null) return;
        var validPaths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path) &&
                           File.Exists(path) &&
                           string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validPaths.Count == 0) return;

        var tab = ActiveTab;
        int insertAt = Math.Clamp(insertAtIndex, 0, tab.PageCount);
        await RunBusyAsync("Inserting dropped PDF files...", async () =>
        {
            byte[] destination = BakeForExport(tab);
            int insertedPageCount = 0;
            foreach (string path in validPaths)
            {
                byte[] source = await File.ReadAllBytesAsync(path);
                int sourceCount = await Task.Run(() => PdfRenderService.GetPageMetas(source).Count);
                if (sourceCount == 0) continue;

                destination = await Task.Run(() =>
                    PdfEditorService.InsertPdfPages(destination, source, insertAt + insertedPageCount));
                insertedPageCount += sourceCount;
            }

            if (insertedPageCount == 0)
                throw new InvalidDataException("None of the dropped files contained readable PDF pages.");

            PushUndoSnapshot();
            tab.WorkingPdfBytes = destination;
            tab.IsDirty = true;
            foreach (var annotation in tab.Pages.SelectMany(page => page.Annotations)
                         .Where(annotation => annotation.PageIndex >= insertAt))
                annotation.PageIndex += insertedPageCount;

            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            tab.CurrentPageIndex = Math.Min(insertAt, tab.PageCount - 1);
            StatusMessage = $"Inserted {insertedPageCount} page(s) from {validPaths.Count} dropped PDF file(s).";
        });
    }

    public async Task ReplaceCurrentPageFromPdfAsync()
    {
        if (ActiveTab is null) return;
        var tab = ActiveTab;
        var options = new ToolOptionsDialog(
            ToolDialogKind.ReplacePages,
            tab.PageCount,
            initialPageIndex: tab.CurrentPageIndex)
        {
            Owner = Application.Current.MainWindow
        };
        if (options.ShowDialog() != true) return;

        var targetIndices = PageRangeParser.Parse(options.ReplaceTargetRangeResult, tab.PageCount);
        if (targetIndices.Count == 0)
        {
            MessageBox.Show("No valid target pages matched that range.", "Replace PDF Pages", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Filter = "PDF Documents (*.pdf)|*.pdf",
            Title = "Select a PDF containing the replacement pages"
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync("Replacing selected pages...", async () =>
        {
            byte[] destination = BakeForExport(tab);
            byte[] source = await File.ReadAllBytesAsync(dialog.FileName);
            int sourcePageCount = await Task.Run(() => PdfRenderService.GetPageMetas(source).Count);
            var sourceIndices = PageRangeParser.Parse(options.ReplaceSourceRangeResult, sourcePageCount);
            if (sourceIndices.Count == 0)
                throw new InvalidDataException("No valid replacement pages matched the source range.");
            if (targetIndices.Count != sourceIndices.Count)
                throw new InvalidOperationException($"The target range contains {targetIndices.Count} page(s), but the replacement range contains {sourceIndices.Count}. Choose equal-length ranges.");

            PushUndoSnapshot();
            tab.WorkingPdfBytes = await Task.Run(() =>
                PdfEditorService.ReplacePagesFromPdf(destination, source, targetIndices, sourceIndices));
            tab.IsDirty = true;
            foreach (int targetIndex in targetIndices)
                if (targetIndex >= 0 && targetIndex < tab.Pages.Count)
                    tab.Pages[targetIndex].Annotations.Clear();

            tab.CurrentPageIndex = targetIndices[0];
            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            StatusMessage = $"Replaced {targetIndices.Count} page(s) from {Path.GetFileName(dialog.FileName)}.";
        });
    }

    public async Task DeleteCurrentPageAsync()
    {
        if (ActiveTab is null) return;
        if (ActiveTab.PageCount <= 1)
        {
            MessageBox.Show("A PDF must contain at least 1 page.", "Delete Page", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        int delIdx = ActiveTab.CurrentPageIndex;
        PushUndoSnapshot();
        ActiveTab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.DeletePages(ActiveTab.WorkingPdfBytes, [delIdx]));
        ActiveTab.IsDirty = true;
        ActiveTab.Pages[delIdx].Annotations.Clear();
        foreach (var ann in ActiveTab.Pages.SelectMany(p => p.Annotations).Where(a => a.PageIndex > delIdx))
            ann.PageIndex--;
        await ReloadTabPagesAsync(ActiveTab, preserveAnnotations: true);
        StatusMessage = $"Deleted page {delIdx + 1}.";
    }

    public async Task DeletePagesAsync(IReadOnlyCollection<int> pageIndices)
    {
        if (ActiveTab is null) return;
        var tab = ActiveTab;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToList();
        if (indices.Count == 0) return;
        if (indices.Count >= tab.PageCount)
        {
            MessageBox.Show("A PDF must contain at least one page. Select fewer pages to delete.",
                "Delete Pages", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int oldCurrent = tab.CurrentPageIndex;
        PushUndoSnapshot();
        tab.WorkingPdfBytes = await Task.Run(() => PdfEditorService.DeletePages(tab.WorkingPdfBytes, indices));
        tab.IsDirty = true;

        foreach (var page in tab.Pages.Where(p => indices.Contains(p.PageIndex)))
            page.Annotations.Clear();
        foreach (var annotation in tab.Pages.SelectMany(p => p.Annotations))
            annotation.PageIndex -= indices.Count(index => index < annotation.PageIndex);

        int removedBeforeCurrent = indices.Count(index => index < oldCurrent);
        int newPageCount = tab.PageCount - indices.Count;
        int nextCurrent = indices.Contains(oldCurrent)
            ? Math.Min(indices[0], newPageCount - 1)
            : oldCurrent - removedBeforeCurrent;
        tab.CurrentPageIndex = Math.Clamp(nextCurrent, 0, tab.PageCount - indices.Count - 1);

        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        StatusMessage = $"Deleted {indices.Count} selected page(s).";
    }

    public async Task ExtractPagesByIndicesAsync(IReadOnlyList<int> pageIndices)
    {
        if (ActiveTab is null) return;
        var tab = ActiveTab;
        var indices = pageIndices.Distinct().Where(i => i >= 0 && i < tab.PageCount).Order().ToList();
        if (indices.Count == 0) return;

        await RunBusyAsync("Extracting selected pages...", async () =>
        {
            byte[] baked = BakeForExport(tab);
            byte[] extracted = await Task.Run(() => PdfEditorService.ExtractPages(baked, indices));
            OpenPdfBytesInNewTab(extracted, null,
                $"{Path.GetFileNameWithoutExtension(tab.DisplayName)}_SelectedPages.pdf", isDirty: true);
        });
    }

    public async Task ExtractPagesAsync()
    {
        if (ActiveTab is null) return;
        var dlg = new ToolOptionsDialog(ToolDialogKind.ExtractPages, ActiveTab.PageCount) { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        var indices = PageRangeParser.Parse(dlg.PageRangeResult, ActiveTab.PageCount);
        if (indices.Count == 0)
        {
            MessageBox.Show("No valid pages matched that range.", "Extract Pages", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunBusyAsync("Extracting pages...", async () =>
        {
            byte[] baked = BakeForExport(ActiveTab);
            byte[] extracted = await Task.Run(() => PdfEditorService.ExtractPages(baked, indices));
            OpenPdfBytesInNewTab(extracted, null, $"{Path.GetFileNameWithoutExtension(ActiveTab.DisplayName)}_Extracted.pdf", isDirty: true);
        });
    }

    public void AddPdfsToCombine()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Add PDF files to the combine queue",
            Filter = "PDF Documents (*.pdf)|*.pdf"
        };
        if (dialog.ShowDialog() == true)
            AddPdfsToCombine(dialog.FileNames);
    }

    public void AddPdfsToCombine(IEnumerable<string> filePaths)
    {
        foreach (string path in filePaths.Where(path => !string.IsNullOrWhiteSpace(path) &&
                     File.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            if (CombineQueue.Any(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            CombineQueue.Add(new CombineFileItem(path));
        }

        if (SelectedCombineFile is null && CombineQueue.Count > 0)
            SelectedCombineFile = CombineQueue[0];

        OnPropertyChanged(nameof(HasCombineQueueItems));
        OnPropertyChanged(nameof(HasNoCombineQueueItems));
        StatusMessage = $"Combine queue: {CombineQueue.Count} PDF file(s).";
    }

    public void RemoveSelectedCombineFile()
    {
        if (SelectedCombineFile is null) return;
        int index = CombineQueue.IndexOf(SelectedCombineFile);
        CombineQueue.Remove(SelectedCombineFile);
        SelectedCombineFile = CombineQueue.Count == 0
            ? null
            : CombineQueue[Math.Clamp(index, 0, CombineQueue.Count - 1)];
        OnPropertyChanged(nameof(HasCombineQueueItems));
        OnPropertyChanged(nameof(HasNoCombineQueueItems));
        StatusMessage = $"Combine queue: {CombineQueue.Count} PDF file(s).";
    }

    public void ReorderCombineFile(CombineFileItem source, CombineFileItem target)
    {
        int sourceIndex = CombineQueue.IndexOf(source);
        int targetIndex = CombineQueue.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;

        CombineQueue.RemoveAt(sourceIndex);
        int insertIndex = sourceIndex < targetIndex ? targetIndex - 1 : targetIndex;
        CombineQueue.Insert(insertIndex, source);
        SelectedCombineFile = source;
        StatusMessage = $"Moved {source.DisplayName} to position {insertIndex + 1}.";
    }

    public void MoveSelectedCombineFile(int direction)
    {
        if (SelectedCombineFile is null || direction == 0) return;
        int index = CombineQueue.IndexOf(SelectedCombineFile);
        int target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= CombineQueue.Count) return;

        var item = CombineQueue[index];
        CombineQueue.RemoveAt(index);
        CombineQueue.Insert(target, item);
        SelectedCombineFile = item;
        StatusMessage = $"Moved {item.DisplayName} to position {target + 1}.";
    }

    public void ClearCombineQueue()
    {
        CombineQueue.Clear();
        SelectedCombineFile = null;
        OnPropertyChanged(nameof(HasCombineQueueItems));
        OnPropertyChanged(nameof(HasNoCombineQueueItems));
        StatusMessage = "Combine queue cleared.";
    }

    public async Task MergeQueuedPdfsAsync(bool appendToCurrent)
    {
        if (CombineQueue.Count == 0)
        {
            MessageBox.Show("Add at least one PDF file to the queue first.",
                "Combine Files", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var queuedFiles = CombineQueue.Select(item => item.FilePath).ToList();
        var targetTab = ActiveTab;
        await RunBusyAsync("Combining queued PDF files...", async () =>
        {
            var pdfBytes = new List<byte[]>();
            if (appendToCurrent)
            {
                if (targetTab is null)
                    throw new InvalidOperationException("Open a PDF before appending the combine queue.");
                pdfBytes.Add(BakeForExport(targetTab));
            }

            foreach (string path in queuedFiles)
                pdfBytes.Add(await File.ReadAllBytesAsync(path));

            byte[] merged = await Task.Run(() => PdfEditorService.MergePdfs(pdfBytes));
            if (appendToCurrent && targetTab is not null)
            {
                PushUndoSnapshot();
                targetTab.WorkingPdfBytes = merged;
                targetTab.IsDirty = true;
                foreach (var page in targetTab.Pages)
                    page.Annotations.Clear();
                await ReloadTabPagesAsync(targetTab, preserveAnnotations: false);
                StatusMessage = $"Appended {queuedFiles.Count} queued PDF file(s) to {targetTab.DisplayName}.";
            }
            else
            {
                OpenPdfBytesInNewTab(merged, null, "Combined_Document.pdf", isDirty: true);
                StatusMessage = $"Combined {queuedFiles.Count} PDF file(s) into a new document.";
            }

            ClearCombineQueue();
            StatusMessage = appendToCurrent
                ? $"Appended {queuedFiles.Count} PDF file(s) to the active document."
                : $"Combined {queuedFiles.Count} PDF file(s) into a new document.";
            AddActivityEntry(appendToCurrent ? "Appended PDFs" : "Combined PDFs", $"{queuedFiles.Count} file(s)");
        });
    }

    public async Task MergePdfsAsync()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Select PDF Files to Merge",
            Filter = "PDF Documents (*.pdf)|*.pdf"
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

        bool appendToCurrent = ActiveTab is not null &&
            MessageBox.Show("Append selected PDF(s) to the current document?\n(Click 'No' to merge selected files into a brand-new tab.)",
                "Merge PDFs", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        await RunBusyAsync("Merging PDFs...", async () =>
        {
            var list = new List<byte[]>();
            if (appendToCurrent && ActiveTab is not null)
                list.Add(BakeForExport(ActiveTab));
            foreach (var f in dlg.FileNames)
                list.Add(await File.ReadAllBytesAsync(f));

            byte[] merged = await Task.Run(() => PdfEditorService.MergePdfs(list));
            if (appendToCurrent && ActiveTab is not null)
            {
                PushUndoSnapshot();
                ActiveTab.WorkingPdfBytes = merged;
                ActiveTab.IsDirty = true;
                foreach (var p in ActiveTab.Pages) p.Annotations.Clear();
                await ReloadTabPagesAsync(ActiveTab, preserveAnnotations: false);
            }
            else
            {
                OpenPdfBytesInNewTab(merged, null, "Merged_Document.pdf", isDirty: true);
            }
        });
    }

    public void EditDocumentMetadata()
    {
        if (ActiveTab is null) return;

        try
        {
            var current = PdfDocumentInfoService.Inspect(ActiveTab.WorkingPdfBytes);
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock
            {
                Text = "Edit standard PDF information. The original document will remain unchanged.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            TextBox AddField(string label, string value)
            {
                panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 3) });
                var input = new TextBox { Text = value, MinWidth = 420, Height = 30, VerticalContentAlignment = VerticalAlignment.Center };
                panel.Children.Add(input);
                return input;
            }

            var title = AddField("Title", current.Title);
            var author = AddField("Author", current.Author);
            var subject = AddField("Subject", current.Subject);
            var keywords = AddField("Keywords (comma-separated)", current.Keywords);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var save = new Button { Content = "Save Copy...", MinWidth = 110, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new Button { Content = "Cancel", MinWidth = 85, Height = 32, IsCancel = true };
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            var dialog = new Window
            {
                Title = "Edit PDF Metadata",
                Content = panel,
                Width = 500,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Application.Current?.MainWindow
            };
            save.Click += (_, _) => dialog.DialogResult = true;
            if (dialog.ShowDialog() != true) return;

            var outputDialog = new SaveFileDialog
            {
                Filter = "PDF Document (*.pdf)|*.pdf",
                FileName = Path.GetFileNameWithoutExtension(ActiveTab.DisplayName) + "_metadata.pdf",
                Title = "Save PDF with Updated Metadata"
            };
            if (outputDialog.ShowDialog() != true) return;

            var activeTab = ActiveTab;
            if (activeTab is null) return;
            var pendingAnnotations = activeTab.Pages.SelectMany(page => page.Annotations).ToList();
            byte[] source = pendingAnnotations.Count > 0
                ? PdfEditorService.BakeAnnotations(activeTab.WorkingPdfBytes, pendingAnnotations)
                : activeTab.WorkingPdfBytes.ToArray();
            byte[] updated = PdfDocumentInfoService.UpdateMetadata(source, title.Text, author.Text, subject.Text, keywords.Text);
            string tempPath = outputDialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, updated);
                File.Move(tempPath, outputDialog.FileName, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }

            OpenPdfBytesInNewTab(updated, outputDialog.FileName, Path.GetFileName(outputDialog.FileName), isDirty: false);
            StatusMessage = "Updated PDF metadata saved as a separate copy.";
        }
        catch (Exception ex)
        {
            StatusMessage = "Could not update PDF metadata.";
            MessageBox.Show($"Metadata could not be updated. The original PDF was not overwritten.\n\n{ex.Message}",
                "Edit PDF Metadata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public async Task FlattenAnnotationsAndFormsAsync()
    {
        var tab = ActiveTab;
        if (tab is null) return;

        if (FormFields.Any(field => field.IsModified))
        {
            MessageBox.Show("Apply or discard the pending form-field changes before flattening. This prevents unsaved form values from being lost.",
                "Pending Form Changes", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save Flattened PDF Copy",
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(tab.DisplayName) + "_flattened.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true) return;

        if (!string.IsNullOrWhiteSpace(tab.FilePath) &&
            string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(tab.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Choose a different output filename. Flattening always creates a separate copy and never overwrites the source PDF.",
                "Choose a New File", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunBusyAsync("Flattening PDF annotations and form fields...", async () =>
        {
            var pendingAnnotations = tab.Pages.SelectMany(page => page.Annotations).ToList();
            byte[] source = pendingAnnotations.Count > 0
                ? await Task.Run(() => PdfEditorService.BakeAnnotations(tab.WorkingPdfBytes, pendingAnnotations))
                : tab.WorkingPdfBytes.ToArray();

            var result = await Task.Run(() => PdfiumFlatteningService.Flatten(source));
            if (result.FlattenedPageCount == 0 && pendingAnnotations.Count == 0)
            {
                StatusMessage = "No native annotations or form fields were found to flatten. No output file was created.";
                MessageBox.Show("This PDF has no supported native annotations or form fields to flatten. No output file was created.",
                    "Nothing to Flatten", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string temporaryPath = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporaryPath, result.PdfBytes);
                File.Move(temporaryPath, dialog.FileName, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }

            OpenPdfBytesInNewTab(result.PdfBytes, dialog.FileName, Path.GetFileName(dialog.FileName), isDirty: false);
            StatusMessage = $"Flattened PDF copy saved. Native annotation/form content was flattened on {result.FlattenedPageCount} page(s).";
            AddActivityEntry("Flattened PDF annotations and forms", Path.GetFileName(dialog.FileName));
        });
    }

    public void ManageDocumentAttachments()
    {
        var tab = ActiveTab;
        if (tab is null) return;

        var documentAttachments = PdfAttachmentService.List(tab.WorkingPdfBytes);
        var pageAttachments = PdfAttachmentService.ListPageLevel(tab.WorkingPdfBytes);
        var attachments = new ObservableCollection<PdfAttachmentInfo>(documentAttachments.Concat(pageAttachments));
        int documentLevelAttachmentCount = documentAttachments.Count;
        int pageLevelAttachmentCount = pageAttachments.Count;
        var list = new ListBox
        {
            ItemsSource = attachments,
            DisplayMemberPath = nameof(PdfAttachmentInfo.DisplayName),
            SelectionMode = SelectionMode.Single,
            MinHeight = 220,
            Margin = new Thickness(0, 8, 0, 12)
        };
        var status = new TextBlock
        {
            Text = BuildAttachmentStatus(documentLevelAttachmentCount, pageLevelAttachmentCount),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var add = new Button { Content = "Add Files...", MinWidth = 100, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        var extract = new Button { Content = "Extract Selected...", MinWidth = 120, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6), IsEnabled = false };
        var remove = new Button { Content = "Remove Selected", MinWidth = 120, Padding = new Thickness(12, 6, 12, 6), IsEnabled = false };
        var close = new Button { Content = "Close", MinWidth = 80, Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        list.SelectionChanged += (_, _) =>
        {
            extract.IsEnabled = list.SelectedItem is PdfAttachmentInfo selected && selected.IsDecoded;
            remove.IsEnabled = list.SelectedItem is PdfAttachmentInfo;
        };

        var window = new Window
        {
            Title = "PDF Attachments",
            Owner = Application.Current.MainWindow,
            Width = 620,
            Height = 430,
            MinWidth = 480,
            MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            Content = new DockPanel { LastChildFill = true, Margin = new Thickness(16) }
        };
        var root = (DockPanel)window.Content;
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttonRow.Children.Add(add);
        buttonRow.Children.Add(extract);
        buttonRow.Children.Add(remove);
        buttonRow.Children.Add(close);
        DockPanel.SetDock(buttonRow, Dock.Bottom);
        root.Children.Add(buttonRow);
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(status);
        root.Children.Add(list);

        void RefreshAttachments()
        {
            attachments.Clear();
            var currentDocumentAttachments = PdfAttachmentService.List(tab.WorkingPdfBytes);
            var currentPageAttachments = PdfAttachmentService.ListPageLevel(tab.WorkingPdfBytes);
            foreach (var item in currentDocumentAttachments.Concat(currentPageAttachments))
                attachments.Add(item);
            documentLevelAttachmentCount = currentDocumentAttachments.Count;
            pageLevelAttachmentCount = currentPageAttachments.Count;
            status.Text = BuildAttachmentStatus(documentLevelAttachmentCount, pageLevelAttachmentCount);
            list.SelectedItem = null;
        }

        add.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Multiselect = true,
                Title = "Select files to embed in the PDF",
                Filter = "All Files (*.*)|*.*"
            };
            if (dialog.ShowDialog(window) != true) return;

            await RunBusyAsync("Adding PDF attachments...", async () =>
            {
                byte[] updated = await Task.Run(() =>
                    PdfAttachmentService.Add(tab.WorkingPdfBytes, dialog.FileNames));
                PushUndoSnapshot();
                tab.WorkingPdfBytes = updated;
                tab.IsDirty = true;
                await ReloadTabPagesAsync(tab, preserveAnnotations: true);
                RefreshAttachments();
                StatusMessage = $"Added {dialog.FileNames.Length} embedded file(s). Save the PDF to keep these changes.";
            });
        };

        extract.Click += (_, _) =>
        {
            if (list.SelectedItem is not PdfAttachmentInfo selected) return;
            var dialog = new SaveFileDialog
            {
                Title = "Extract embedded file",
                FileName = Path.GetFileName(selected.Name),
                Filter = "All Files (*.*)|*.*",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(window) != true) return;
            try
            {
                string path = PdfAttachmentService.Extract(selected, dialog.FileName);
                status.Text = $"Extracted to: {path}";
            }
            catch (Exception ex)
            {
                status.Text = "Attachment extraction failed.";
                MessageBox.Show($"The selected attachment could not be extracted safely.\n\n{ex.Message}",
                    "Extract Attachment", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        remove.Click += async (_, _) =>
        {
            if (list.SelectedItem is not PdfAttachmentInfo selected) return;
            string attachmentLocation = selected.IsPageLevel ? $"page {selected.PageNumber}" : "the document";
            if (MessageBox.Show($"Remove '{selected.Name}' from {attachmentLocation}?\nThe attachment will be removed when you save the PDF.",
                    "Remove Attachment", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            await RunBusyAsync("Removing PDF attachment...", async () =>
            {
                byte[] updated = await Task.Run(() => selected.IsPageLevel
                    ? PdfAttachmentService.RemovePageLevel(tab.WorkingPdfBytes, selected.PageNumber, selected.AnnotationIndex)
                    : PdfAttachmentService.Remove(tab.WorkingPdfBytes, selected.TreeKey));
                PushUndoSnapshot();
                tab.WorkingPdfBytes = updated;
                tab.IsDirty = true;
                await ReloadTabPagesAsync(tab, preserveAnnotations: true);
                RefreshAttachments();
                StatusMessage = $"Removed attachment '{selected.Name}'. Save the PDF to keep this change.";
            });
        };

        window.ShowDialog();
    }

    private static string BuildAttachmentStatus(int documentLevelCount, int pageLevelCount)
    {
        string documentSummary = documentLevelCount == 0
            ? "No document-level embedded files found."
            : $"{documentLevelCount} document-level embedded file(s).";
        string pageSummary = pageLevelCount == 0
            ? "No page-level FileAttachment annotations found."
            : $"{pageLevelCount} page-level FileAttachment annotation(s) listed below; select one to extract or remove it.";
        return $"{documentSummary} {pageSummary} Embedded files are data; review them before opening outside this app.";
    }

    public void ShowDocumentInfo()
    {
        if (ActiveTab is null) return;

        try
        {
            var info = PdfDocumentInfoService.Inspect(ActiveTab.WorkingPdfBytes);
            var lines = new List<string>
            {
                $"File: {ActiveTab.DisplayName}",
                $"Title: {DisplayMetadata(info.Title)}",
                $"Author: {DisplayMetadata(info.Author)}",
                $"Subject: {DisplayMetadata(info.Subject)}",
                $"Keywords: {DisplayMetadata(info.Keywords)}",
                $"Creator: {DisplayMetadata(info.Creator)}",
                $"Producer: {DisplayMetadata(info.Producer)}",
                $"Pages: {info.PageCount}",
                string.Empty,
                "Page geometry (PDF points):"
            };

            const int pagePreviewLimit = 30;
            foreach (var page in info.Pages.Take(pagePreviewLimit))
                lines.Add($"Page {page.PageNumber}: {page.WidthPoints:0.##} × {page.HeightPoints:0.##} pt · rotation {page.RotationDegrees}°");

            if (info.PageCount > pagePreviewLimit)
                lines.Add($"...and {info.PageCount - pagePreviewLimit} more page(s).");

            MessageBox.Show(string.Join(Environment.NewLine, lines),
                "Document Properties", MessageBoxButton.OK, MessageBoxImage.Information);
            StatusMessage = $"Inspected metadata and page geometry for {info.PageCount} page(s).";
        }
        catch (Exception ex)
        {
            StatusMessage = "Could not inspect document properties.";
            MessageBox.Show($"Document properties could not be read.\n\n{ex.Message}",
                "Document Properties", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string DisplayMetadata(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(not set)" : value;

    public async Task ExtractImagesAsync()
    {
        if (ActiveTab is null) return;
        var folderDlg = new OpenFolderDialog { Title = "Select Folder for Extracted PDF Images" };
        if (folderDlg.ShowDialog() != true) return;

        await RunBusyAsync("Extracting embedded images...", async () =>
        {
            byte[] source = BakeForExport(ActiveTab);
            var images = await Task.Run(() => PdfEditorService.ExtractImages(source, folderDlg.FolderName));
            StatusMessage = $"Extracted {images.Count} image(s) to {folderDlg.FolderName}.";
            MessageBox.Show(images.Count == 0
                ? "No supported embedded PNG or JPEG images were found. Unsupported image encodings were skipped; the PDF was not changed."
                : $"Extracted {images.Count} image(s) to:\n{folderDlg.FolderName}\n\nPNG and JPEG images are exported in their original image dimensions.",
                "Extract PDF Images", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    public async Task SplitPdfAsync()
    {
        if (ActiveTab is null) return;
        var optDlg = new ToolOptionsDialog(ToolDialogKind.SplitPdf, ActiveTab.PageCount) { Owner = Application.Current.MainWindow };
        if (optDlg.ShowDialog() != true) return;

        double requestedSize = optDlg.SplitMaxSizeMbResult;
        if (optDlg.SplitBySizeResult && !optDlg.IsSplitMaxSizeValid)
        {
            MessageBox.Show("Enter a target file size greater than 0 and no more than 2048 MB.",
                "Invalid split size", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var folderDlg = new OpenFolderDialog { Title = "Select Output Folder for Split PDFs" };
        if (folderDlg.ShowDialog() != true) return;

        await RunBusyAsync("Splitting PDF...", async () =>
        {
            byte[] baked = BakeForExport(ActiveTab);
            string baseName = Path.GetFileNameWithoutExtension(ActiveTab.DisplayName);
            var files = await Task.Run(() => PdfEditorService.SplitPdfAdvanced(
                baked,
                folderDlg.FolderName,
                baseName,
                optDlg.SplitStepResult,
                optDlg.SplitBySizeResult ? requestedSize : 0,
                optDlg.SplitByBookmarksResult));
            MessageBox.Show($"Created {files.Count} PDF file(s) in:\n{folderDlg.FolderName}",
                "Split Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    // Watermark Management System
    public async Task OpenWatermarkManagerAsync()
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var selectedPages = tab.Pages.Where(p => p.IsSelectedThumbnail).Select(p => p.PageIndex).ToList();
        var dlg = new WatermarkDialog(
            tab.WorkingPdfBytes,
            tab.Pages,
            tab.Watermarks,
            tab.CurrentPageIndex,
            selectedPages)
        {
            Owner = Application.Current.MainWindow
        };

        if (dlg.ShowDialog() != true) return;

        await RunBusyAsync("Applying non-destructive watermarks...", async () =>
        {
            PushUndoSnapshot();
            var newList = dlg.Watermarks.Select(w => w.Clone()).ToList();
            byte[] updated = await Task.Run(() =>
                WatermarkService.SyncWatermarksToPdf(
                    tab.WorkingPdfBytes,
                    newList,
                    tab.CurrentPageIndex,
                    selectedPages));

            tab.WorkingPdfBytes = updated;
            tab.IsDirty = true;
            tab.Watermarks.Clear();
            foreach (var wm in newList) tab.Watermarks.Add(wm);
            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
            StatusMessage = $"Watermarks updated ({newList.Count(w => w.IsEnabled)} active).";
        });
    }

    // Conversions
    public async Task ConvertPdfToWordAsync()
    {
        var exportTab = ActiveTab;
        if (exportTab is null) return;
        var optDlg = new ToolOptionsDialog(ToolDialogKind.ExportDocument, exportTab.PageCount) { Owner = Application.Current.MainWindow };
        if (optDlg.ShowDialog() != true) return;

        var targets = optDlg.ExportAllPages
            ? Enumerable.Range(0, exportTab.PageCount).ToList()
            : PageRangeParser.Parse(optDlg.ExportPageRangeText, exportTab.PageCount);
        if (targets.Count == 0)
        {
            MessageBox.Show("No valid pages matched the selected range.", "PDF to Word", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "Word Document (*.docx)|*.docx",
            FileName = Path.ChangeExtension(exportTab.DisplayName, ".docx")
        };
        if (dlg.ShowDialog() != true) return;

        var exportTargets = targets.ToArray();
        string outputPath = dlg.FileName;
        await RunBusyAsync($"Exporting {targets.Count} page(s) to Word (.docx)...", async () =>
        {
            // Snapshot all WPF-bound state before leaving the dispatcher. The
            // conversion service works with byte arrays, PdfPig, and Open XML only.
            byte[] baked = BakeForExport(exportTab);
            var progress = new Progress<(int Current, int Total)>(p =>
                StatusMessage = $"Exporting PDF to Word: page {p.Current} of {p.Total}...");

            await Task.Run(() =>
                OfficeConversionService.PdfToWord(baked, outputPath, exportTargets, progress));

            StatusMessage = $"Exported {exportTargets.Length} page(s) to {Path.GetFileName(outputPath)}.";
            AddActivityEntry("Exported PDF to Word", Path.GetFileName(outputPath));
            MessageBox.Show(
                $"Exported {exportTargets.Length} page(s) to Word:\n{outputPath}",
                "PDF to Word", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

        public async Task ConvertPdfToPowerPointAsync()
    {
        var exportTab = ActiveTab;
        if (exportTab is null) return;
        var optDlg = new ToolOptionsDialog(ToolDialogKind.ExportPowerPoint, exportTab.PageCount)
        {
            Owner = Application.Current.MainWindow
        };
        if (optDlg.ShowDialog() != true) return;

        var targets = optDlg.ExportAllPages
            ? Enumerable.Range(0, exportTab.PageCount).ToList()
            : PageRangeParser.Parse(optDlg.ExportPageRangeText, exportTab.PageCount);
        targets = targets.Distinct().ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("No valid pages matched the selected range.", "PDF to PowerPoint", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "PowerPoint Presentation (*.pptx)|*.pptx",
            FileName = Path.ChangeExtension(exportTab.DisplayName, ".pptx")
        };
        if (dlg.ShowDialog() != true) return;

        var exportTargets = targets.ToArray();
        string outputPath = dlg.FileName;
        int imageDpi = optDlg.SelectedImageDpi;
        await RunBusyAsync($"Exporting {targets.Count} page(s) to PowerPoint...", async () =>
        {
            byte[] baked = BakeForExport(exportTab);
            var progress = new Progress<(int Current, int Total)>(p =>
                StatusMessage = $"Exporting PowerPoint slide {p.Current} of {p.Total}...");

            await Task.Run(() =>
                OfficeConversionService.PdfToPowerPoint(baked, outputPath, exportTargets, imageDpi, progress));

            StatusMessage = $"Exported {exportTargets.Length} editable slide(s) to {Path.GetFileName(outputPath)}.";
            AddActivityEntry("Exported PDF to PowerPoint", Path.GetFileName(outputPath));
            MessageBox.Show(
                $"Exported {exportTargets.Length} PDF page(s) to PowerPoint:\n{outputPath}\n\nDetected text is placed in editable text boxes and extracted pictures are separate editable image objects. Remaining page artwork and graphics may stay as a masked raster background.",
                "PDF to PowerPoint", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

        public async Task ConvertPdfToExcelAsync()
    {
        var exportTab = ActiveTab;
        if (exportTab is null) return;
        var optDlg = new ToolOptionsDialog(ToolDialogKind.ExportExcel, exportTab.PageCount) { Owner = Application.Current.MainWindow };
        if (optDlg.ShowDialog() != true) return;

        var targets = optDlg.ExportAllPages
            ? Enumerable.Range(0, exportTab.PageCount).ToList()
            : PageRangeParser.Parse(optDlg.ExportPageRangeText, exportTab.PageCount);
        targets = targets.Distinct().ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("No valid pages matched the selected range.", "PDF to Excel", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            FileName = Path.ChangeExtension(exportTab.DisplayName, ".xlsx")
        };
        if (dlg.ShowDialog() != true) return;

        var exportTargets = targets.ToArray();
        string outputPath = dlg.FileName;
        bool separateSheets = optDlg.ExcelSeparateSheets;
        bool visualExport = optDlg.ExcelVisualExport;
        await RunBusyAsync($"Exporting {targets.Count} page(s) to Excel (.xlsx)...", async () =>
        {
            // Bake the active document on the UI thread, then run the conversion
            // service away from the dispatcher. The service uses PdfPig, PDFium/
            // Skia byte rendering, and Open XML; it does not create WPF UI objects.
            byte[] baked = BakeForExport(exportTab);
            var progress = new Progress<(int Current, int Total)>(p =>
                StatusMessage = $"Exporting PDF to Excel: page {p.Current} of {p.Total}...");

            if (visualExport)
            {
                await Task.Run(() =>
                    OfficeConversionService.PdfToExcelVisual(baked, outputPath, exportTargets, 200, progress));
            }
            else
            {
                await Task.Run(() =>
                    OfficeConversionService.PdfToExcel(baked, outputPath, exportTargets, progress, separateSheets));
            }

            StatusMessage = visualExport
                ? $"Created a visual Excel workbook with {exportTargets.Length} page-image worksheet(s)."
                : separateSheets
                    ? $"Exported {exportTargets.Length} worksheet(s) to {Path.GetFileName(outputPath)}."
                    : $"Exported {exportTargets.Length} page(s) to one worksheet in {Path.GetFileName(outputPath)}.";
            string modeNote = visualExport
                ? "Each worksheet contains a high-resolution page image. The original page appearance is preserved, but the page content is not editable as spreadsheet cells."
                : "Detected text is exported as editable cells; complex page layout may need adjustment.";
            AddActivityEntry("Exported PDF to Excel", Path.GetFileName(outputPath));
            MessageBox.Show(
                $"Exported {exportTargets.Length} page(s) to Excel:\n{outputPath}\n\n{modeNote}",
                "PDF to Excel", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

        public async Task ConvertPdfToImagesAsync(ExportImageFormat defaultFormat)
    {
        if (ActiveTab is null) return;
        var optDlg = new ToolOptionsDialog(ToolDialogKind.ExportImages, ActiveTab.PageCount, defaultImgFmt: defaultFormat)
        {
            Owner = Application.Current.MainWindow
        };
        if (optDlg.ShowDialog() != true) return;

        var targets = optDlg.ExportAllPages
            ? Enumerable.Range(0, ActiveTab.PageCount).ToList()
            : PageRangeParser.Parse(optDlg.ExportPageRangeText, ActiveTab.PageCount);
        if (targets.Count == 0)
        {
            MessageBox.Show("No valid pages matched the selected range.", "Export Images", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var fmt = optDlg.SelectedImageFormat;
        int dpi = optDlg.SelectedImageDpi;
        var folderDlg = new OpenFolderDialog { Title = $"Select Folder for {fmt.ToString().ToUpperInvariant()} Export" };
        if (folderDlg.ShowDialog() != true) return;

        await RunBusyAsync($"Exporting {targets.Count} page(s) to {fmt.ToString().ToUpperInvariant()}...", async () =>
        {
            byte[] baked = BakeForExport(ActiveTab);
            string baseName = Path.GetFileNameWithoutExtension(ActiveTab.DisplayName);
            var progress = new Progress<(int Current, int Total)>(p =>
                StatusMessage = $"Exporting image {p.Current} of {p.Total}...");
            var files = await Task.Run(() => OfficeConversionService.PdfToImages(baked, folderDlg.FolderName, baseName, fmt, targets, dpi, progress));
            StatusMessage = $"Exported {files.Count} {fmt.ToString().ToUpperInvariant()} image(s).";
            AddActivityEntry($"Exported PDF to {fmt.ToString().ToUpperInvariant()}", $"{files.Count} image(s)");
            MessageBox.Show($"Exported {files.Count} image(s) to:\n{folderDlg.FolderName}", "Export Images", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    public async Task ConvertWordToPdfAsync()
    {
        var dlg = new OpenFileDialog { Filter = "Word Documents (*.docx)|*.docx" };
        if (dlg.ShowDialog() != true) return;
        await OpenExternalFilesAsync([dlg.FileName]);
    }

    public async Task ConvertExcelToPdfAsync()
    {
        var dlg = new OpenFileDialog { Filter = "Excel Workbooks (*.xlsx)|*.xlsx" };
        if (dlg.ShowDialog() != true) return;
        await OpenExternalFilesAsync([dlg.FileName]);
    }

    public async Task ConvertPowerPointToPdfAsync()
    {
        var dlg = new OpenFileDialog { Filter = "PowerPoint Presentations (*.pptx)|*.pptx" };
        if (dlg.ShowDialog() != true) return;
        await OpenExternalFilesAsync([dlg.FileName]);
    }

    public async Task ConvertImagesToPdfAsync()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp"
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;
        await OpenExternalFilesAsync(dlg.FileNames);
    }

    // Automatic scan detection when the user enters Edit PDF.
    public Task<IReadOnlyList<int>> DetectScannedPagesForEditingAsync()
    {
        if (ActiveTab is null)
            return Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());

        byte[] snapshot = ActiveTab.WorkingPdfBytes;
        return OcrService.DetectScannedPagesAsync(snapshot);
    }

    public async Task<(int RecognizedWords, bool UsedFallbackFont)> RunAutomaticEditableOcrAsync(
        IReadOnlyList<int> scannedPageIndices,
        IProgress<OcrProgressUpdate> progress,
        CancellationToken cancellationToken = default)
    {
        var tab = ActiveTab ?? throw new InvalidOperationException("No active PDF is open.");
        if (scannedPageIndices.Count == 0) return (0, false);

        var languages = OcrService.GetAvailableLanguages();
        if (languages.Count == 0)
            throw new InvalidOperationException("Windows OCR language packs are not installed. Install a language pack to make scanned text editable.");

        cancellationToken.ThrowIfCancellationRequested();
        byte[] originalBytes = tab.WorkingPdfBytes;
        var result = await OcrService.RunOcrAsync(
            originalBytes,
            scannedPageIndices,
            languageTag: null,
            fontFamily: "Arial",
            visibleEditableText: true,
            progress: progress,
            totalDocumentPages: tab.PageCount,
            cancellationToken: cancellationToken,
            reviewLowConfidenceWords: ReviewLowConfidenceOcrWords);

        cancellationToken.ThrowIfCancellationRequested();
        if (ActiveTab != tab)
            throw new OperationCanceledException("The active document changed before OCR could be applied.", cancellationToken);

        PushUndoSnapshot();
        tab.WorkingPdfBytes = result.SearchablePdfBytes;
        tab.IsDirty = true;
        foreach (var page in tab.Pages)
        {
            page.DetectedTextBlocks.Clear();
            page.DetectedImages.Clear();
        }
        await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        bool containsRightToLeftText = OcrService.ContainsRightToLeftScript(result.ExtractedText);
        StatusMessage = result.RecognizedWordCount > 0
            ? containsRightToLeftText
                ? $"Automatic OCR complete — recognized {result.RecognizedWordCount} words. Right-to-left script was kept as searchable text over the original scan because visible shaping is not yet supported; review OCR accuracy before saving."
                : $"Automatic OCR complete — rebuilt {result.RecognizedWordCount} words on {scannedPageIndices.Count} scanned page(s). Review the reconstructed text before saving."
            : "The selected pages were scanned, but no readable text was recognized. The original page content is retained.";
        return (result.RecognizedWordCount, result.UsedFallbackFont);
    }

    private IReadOnlyDictionary<int, string>? ReviewLowConfidenceOcrWords(
        int pageNumber,
        IReadOnlyList<OcrWordReview> words)
    {
        if (words.Count == 0) return new Dictionary<int, string>();

        var reviewDialog = new ToolOptionsDialog(
            ToolDialogKind.ReviewOcrWords,
            ActiveTab?.PageCount ?? pageNumber,
            initialPageIndex: pageNumber - 1,
            ocrReviewWords: words)
        {
            Owner = Application.Current.MainWindow
        };

        // Automatic OCR runs behind a separate scanning window while the main
        // window is disabled. Temporarily hide that progress window and enable its
        // owner so the modal correction dialog is accessible, then restore both.
        var mainWindow = Application.Current.MainWindow;
        bool mainWindowWasEnabled = mainWindow?.IsEnabled ?? true;
        var scanningWindows = Application.Current.Windows
            .OfType<OcrScanningWindow>()
            .Where(window => window.IsVisible)
            .ToList();
        foreach (var window in scanningWindows)
            window.Hide();
        if (mainWindow is not null)
            mainWindow.IsEnabled = true;

        bool accepted;
        string[] correctedLines;
        try
        {
            accepted = reviewDialog.ShowDialog() == true;
            correctedLines = reviewDialog.OcrReviewWordLinesResult;
        }
        finally
        {
            foreach (var window in scanningWindows)
                window.Show();
            if (mainWindow is not null)
                mainWindow.IsEnabled = mainWindowWasEnabled;
        }

        // “Use Original Words” continues with the recognizer's original result.
        if (!accepted || correctedLines.Length != words.Count)
            return null;

        var corrections = new Dictionary<int, string>();
        for (int i = 0; i < words.Count; i++)
        {
            string corrected = correctedLines[i].Trim();
            if (corrected.Length == 0 ||
                string.Equals(corrected, words[i].Text, StringComparison.Ordinal))
                continue;

            corrections[words[i].WordIndex] = corrected;
        }

        return corrections;
    }

    // OCR & Compression
    public async Task RunOcrAsync()
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var langs = OcrService.GetAvailableLanguages();
        if (langs.Count == 0)
        {
            MessageBox.Show("No Windows OCR language packs were detected on this system.", "OCR Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new ToolOptionsDialog(ToolDialogKind.OcrPdf, tab.PageCount, langs) { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        var rangeInput = dlg.OcrRangeResult.Trim();
        var pageIndices = string.IsNullOrEmpty(rangeInput) || rangeInput.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? Enumerable.Range(0, tab.PageCount).ToList()
            : PageRangeParser.Parse(rangeInput, tab.PageCount);
        if (pageIndices.Count == 0) return;

        string? extracted = null;
        int wordCount = 0;
        double averageConfidence = 0;
        int lowConfidenceWords = 0;
        string lowConfidenceReview = string.Empty;
        using var cancellation = new CancellationTokenSource();
        var owner = Application.Current.MainWindow;
        bool ownerWasEnabled = owner?.IsEnabled ?? true;
        var scanWindow = new OcrScanningWindow(pageIndices.Count, tab.PageCount) { Owner = owner };
        scanWindow.CancelRequested += (_, _) => cancellation.Cancel();

        try
        {
            if (owner is not null) owner.IsEnabled = false;
            scanWindow.Show();
            var progress = new Progress<OcrProgressUpdate>(scanWindow.Report);
            var result = await OcrService.RunOcrAsync(
                tab.WorkingPdfBytes,
                pageIndices,
                dlg.SelectedOcrLanguage,
                fontFamily: dlg.SelectedOcrFontFamily,
                visibleEditableText: dlg.OcrVisibleEditableResult,
                progress: progress,
                totalDocumentPages: tab.PageCount,
                cancellationToken: cancellation.Token,
                reviewLowConfidenceWords: ReviewLowConfidenceOcrWords);

            cancellation.Token.ThrowIfCancellationRequested();
            if (ActiveTab != tab)
                throw new OperationCanceledException("The active document changed before OCR could be applied.", cancellation.Token);

            // Recognition and PDF reconstruction have finished; close the cancellable
            // scan phase before applying the completed result to the active tab.
            scanWindow.Complete(result.RecognizedWordCount);
            PushUndoSnapshot();
            tab.WorkingPdfBytes = result.SearchablePdfBytes;
            tab.IsDirty = true;
            extracted = result.ExtractedText;
            wordCount = result.RecognizedWordCount;
            averageConfidence = result.AverageConfidence;
            lowConfidenceWords = result.LowConfidenceWordCount;
            lowConfidenceReview = result.LowConfidenceReview;
            foreach (var page in tab.Pages)
            {
                page.DetectedTextBlocks.Clear();
                page.DetectedImages.Clear();
            }
            await ReloadTabPagesAsync(tab, preserveAnnotations: true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (scanWindow.IsVisible) scanWindow.CloseAfterFailure();
            StatusMessage = "OCR cancelled. The active PDF was not changed.";
            return;
        }
        catch (Exception ex)
        {
            if (scanWindow.IsVisible) scanWindow.CloseAfterFailure();
            StatusMessage = "OCR could not be completed.";
            MessageBox.Show(
                "OCR could not finish cleanly. Review the active document; if the OCR result was applied, use Undo to restore the previous version.\n\n" + ex.Message,
                "OCR Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            if (owner is not null)
            {
                owner.IsEnabled = ownerWasEnabled;
                if (ownerWasEnabled) owner.Activate();
            }
        }

        if (extracted is not null)
        {
            StatusMessage = dlg.OcrVisibleEditableResult
                ? $"Editable OCR complete — rebuilt {wordCount} recognized words as visible PDF text. Review the page carefully, then use Edit PDF to adjust text."
                : $"OCR complete — recognized {wordCount} words and embedded a selectable/searchable text layer. Use Edit PDF to work with recognized text where supported.";
            string confidenceSummary = wordCount == 0
                ? "No words were recognized, so confidence could not be calculated."
                : $"Average recognition confidence: {averageConfidence:P0}. Words flagged for review (below 50% confidence): {lowConfidenceWords:N0} of {wordCount:N0}. Low-confidence words were offered for correction before PDF reconstruction; inspect the source scan before relying on the text." +
                  (string.IsNullOrWhiteSpace(lowConfidenceReview) ? string.Empty : Environment.NewLine + Environment.NewLine + "LOW-CONFIDENCE WORDS (first 50):" + Environment.NewLine + lowConfidenceReview) +
                  (lowConfidenceWords > 50 ? Environment.NewLine + $"...and {lowConfidenceWords - 50:N0} more flagged words." : string.Empty);
            var resultDialog = new ToolOptionsDialog(ToolDialogKind.ShowOcrText, tab.PageCount, ocrText: extracted, ocrQualitySummary: confidenceSummary)
            {
                Owner = owner
            };
            resultDialog.ShowDialog();
        }
    }

    public async Task AddPageNumbersAsync()
    {
        var tab = ActiveTab;
        if (tab is null) return;

        var dialog = new PageNumberDialog { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Save numbered PDF as a new file",
            Filter = "PDF files (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(tab.DisplayName) + "-numbered.pdf"
        };
        if (saveDialog.ShowDialog() != true) return;

        if (!string.IsNullOrWhiteSpace(tab.FilePath) &&
            string.Equals(Path.GetFullPath(saveDialog.FileName), Path.GetFullPath(tab.FilePath),
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Choose a new output filename so the original PDF remains unchanged.",
                "Choose a New File", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunBusyAsync("Creating numbered PDF copy...", async () =>
        {
            byte[] sourceSnapshot = tab.WorkingPdfBytes;
            byte[] numberedPdf = await Task.Run(() => PdfEditorService.AddPageNumbers(
                sourceSnapshot,
                dialog.Prefix,
                dialog.Suffix,
                dialog.HeaderText,
                dialog.FooterText,
                dialog.StartingNumber,
                dialog.DigitWidth,
                dialog.IncludeTotalPages,
                dialog.PageNumberFontSize,
                dialog.Position));
            await AtomicFileWriter.WriteAllBytesAsync(saveDialog.FileName, numberedPdf);
        });

        StatusMessage = $"Numbered PDF copy saved: {Path.GetFileName(saveDialog.FileName)}. The open source document was not changed.";
    }

    public async Task CompressPdfAsync()
    {
        if (ActiveTab is null) return;
        var dlg = new ToolOptionsDialog(ToolDialogKind.CompressPdf, ActiveTab.PageCount) { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        long beforeBytes = ActiveTab.WorkingPdfBytes.LongLength;
        long afterBytes = beforeBytes;

        await RunBusyAsync("Compressing PDF...", async () =>
        {
            var tab = ActiveTab;
            byte[] baked = BakeForExport(tab);
            beforeBytes = baked.LongLength;
            byte[] compressed = await Task.Run(() => PdfEditorService.CompressPdf(baked, dlg.CompressionResult));
            afterBytes = compressed.LongLength;

            if (afterBytes < beforeBytes)
            {
                PushUndoSnapshot();
                tab.WorkingPdfBytes = compressed;
                tab.IsDirty = true;
                foreach (var page in tab.Pages) page.Annotations.Clear();
                await ReloadTabPagesAsync(tab, preserveAnnotations: false);
                StatusMessage = $"Compression reduced the PDF by {(1.0 - (double)afterBytes / beforeBytes) * 100.0:N1}%.";
            }
            else
            {
                afterBytes = beforeBytes;
                StatusMessage = "The selected compression level did not reduce this PDF. The original document was kept unchanged.";
            }
        });

        double pct = beforeBytes > 0 ? Math.Max(0, (1.0 - (double)afterBytes / beforeBytes) * 100.0) : 0;
        MessageBox.Show(
            $"Original size: {beforeBytes / 1024.0:N1} KB\nCompressed size: {afterBytes / 1024.0:N1} KB\nReduction: {pct:N1}%",
            "Compress PDF", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // Search
    public async Task ExecuteSearchAsync()
    {
        if (ActiveTab is null) return;
        string q = ActiveTab.SearchQuery;
        foreach (var p in ActiveTab.Pages) p.SearchHighlights.Clear();
        ActiveTab.SearchResults.Clear();

        if (string.IsNullOrWhiteSpace(q))
        {
            StatusMessage = "Search cleared.";
            return;
        }

        SidebarTabIndex = 1;
        var results = await Task.Run(() => PdfInspectService.Search(ActiveTab.WorkingPdfBytes, q));
        foreach (var res in results)
        {
            ActiveTab.SearchResults.Add(res);
            if (res.PageIndex >= 0 && res.PageIndex < ActiveTab.Pages.Count)
            {
                foreach (var b in res.Boxes)
                    ActiveTab.Pages[res.PageIndex].SearchHighlights.Add(b);
            }
        }
        StatusMessage = $"Found {results.Count} match(es) for \"{q}\".";
    }

    public void OpenPrintDialog()
    {
        if (ActiveTab is null || ActiveTab.Pages.Count == 0) return;
        byte[] printableBytes = BakeForExport(ActiveTab);
        var dlg = new PrintPreviewDialog(printableBytes, ActiveTab.Pages, ActiveTab.CurrentPageIndex, ActiveTab.DisplayName)
        {
            Owner = Application.Current.MainWindow
        };
        dlg.ShowDialog();
    }

    public void ClearSearch()
    {
        if (ActiveTab is null) return;
        ActiveTab.SearchQuery = string.Empty;
        ActiveTab.SearchResults.Clear();
        foreach (var p in ActiveTab.Pages) p.SearchHighlights.Clear();
    }

    private static byte[] BakeForExport(PdfDocumentTab tab)
    {
        var anns = tab.Pages.SelectMany(p => p.Annotations).ToList();
        return anns.Count == 0 ? tab.WorkingPdfBytes : PdfEditorService.BakeAnnotations(tab.WorkingPdfBytes, anns);
    }

    private static bool IsImageExtension(string ext) =>
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);

    private async Task RunBusyAsync(string message, Func<Task> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => RunBusyAsync(message, action)).Task.Unwrap();
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = message;
            await action();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Operation Error", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
