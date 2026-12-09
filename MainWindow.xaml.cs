using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;
using UniversalPdfStudio.ViewModels;

namespace UniversalPdfStudio;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();

    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand FocusSearchCommand { get; }
    public ICommand DeleteSelectedAnnotationCommand { get; }

    private Point _thumbDragStart;
    private PdfPageViewModel? _draggedPage;
    private Point _combineQueueDragStart;
    private CombineFileItem? _draggedCombineFile;
    private Task _pendingCanvasChange = Task.CompletedTask;
    private CancellationTokenSource? _aiRequestCts;
    private bool _isPdfEditMode;
    private bool _isPreparingPdfEdit;
    private bool _isLeftSidebarVisible = true;
    private bool _isInspectorVisible = true;
    private readonly HashSet<string> _autoFitDocumentIds = new(StringComparer.Ordinal);
    private const double LeftSidebarRestoreWidth = 245;
    private const double InspectorRestoreWidth = 260;

    public MainWindow()
    {
        OpenCommand = new RelayCommand(() => ViewModel.OpenFilesDialog());
        SaveCommand = new RelayCommand(() => _ = SaveAfterInlineCommitAsync());
        SaveAsCommand = new RelayCommand(() => _ = SaveAfterInlineCommitAsync(forceSaveAs: true));
        PrintCommand = new RelayCommand(() => ViewModel.OpenPrintDialog());
        UndoCommand = new RelayCommand(() => ViewModel.Undo());
        RedoCommand = new RelayCommand(() => ViewModel.Redo());
        FocusSearchCommand = new RelayCommand(() =>
        {
            ViewModel.SidebarTabIndex = 1;
            SearchBox.Focus();
            SearchBox.SelectAll();
        });
        DeleteSelectedAnnotationCommand = new RelayCommand(() =>
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
            ViewModel.DeleteSelectedAnnotation();
        });

        InitializeComponent();
        var aiSettings = AppSettingsService.Load();
        AiEndpointBox.Text = aiSettings.AiEndpoint;
        AiModelBox.Text = aiSettings.AiModel;
        DataContext = ViewModel;
        UpdatePanelToggleButtons();
        NavViewPdf.IsChecked = true;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveTab))
            {
                ReturnToViewMode();
                if (ViewModel.ActiveTab is not null)
                {
                    NavViewPdf.IsChecked = true;
                    ShowDocumentWorkspace();
                }
                if (ViewModel.ActiveTab?.FilePath is string activePath)
                    ViewModel.RecordRecentFile(activePath);
                if (FormsWorkspacePanel.Visibility == Visibility.Visible)
                    _ = ViewModel.LoadFormFieldsAsync();
            }
        };
        Activated += (_, _) => ViewModel.RefreshDefaultAppStatus();
    }

    // Top bar
    private void Open_Click(object sender, RoutedEventArgs e) => ViewModel.OpenFilesDialog();
    private void NewBlank_Click(object sender, RoutedEventArgs e) => ViewModel.CreateNewBlankTab();
    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAfterInlineCommitAsync();
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveAfterInlineCommitAsync(forceSaveAs: true);
    private void Print_Click(object sender, RoutedEventArgs e) => ViewModel.OpenPrintDialog();
    private void About_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UniversalPdfStudio.Dialogs.AboutDialog { Owner = this };
        dialog.ShowDialog();
    }
    private void Undo_Click(object sender, RoutedEventArgs e) => ViewModel.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => ViewModel.Redo();
    private void ToggleTheme_Click(object sender, RoutedEventArgs e) => ViewModel.IsDarkTheme = !ViewModel.IsDarkTheme;
    private void DefaultPdfApp_Click(object sender, RoutedEventArgs e) => ViewModel.OpenDefaultPdfAppSettings();

    private void ComparePdfs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UniversalPdfStudio.Dialogs.ComparePdfsDialog { Owner = this };
        dialog.ShowDialog();
    }

    private bool _isAppNavigationCollapsed;

    private async void WorkspaceNavigation_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton item || item.Tag is not string workspace) return;

        if (FormsWorkspacePanel.Visibility == Visibility.Visible &&
            workspace != "Forms" && ViewModel.FormFields.Any(field => field.IsModified))
        {
            var choice = MessageBox.Show(
                "There are unapplied form changes. Choose Yes to apply them to the open PDF, No to discard them, or Cancel to stay in Forms.",
                "Unapplied Form Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (choice == MessageBoxResult.Cancel)
            {
                NavForms.IsChecked = true;
                return;
            }

            if (choice == MessageBoxResult.Yes)
            {
                await ViewModel.ApplyFormFieldsAsync();
                if (ViewModel.FormFields.Any(field => field.IsModified))
                {
                    NavForms.IsChecked = true;
                    return;
                }
            }
            else
            {
                await ViewModel.LoadFormFieldsAsync();
            }
        }

        if (_isPdfEditMode && workspace != "Edit PDF")
        {
            await RequestExitPdfEditingAsync();
            if (_isPdfEditMode)
            {
                NavEditPdf.IsChecked = true;
                return;
            }
        }

        ShowWorkspace(workspace);
        if (workspace == "Forms") await ViewModel.LoadFormFieldsAsync();
    }

    private void ShowWorkspace(string workspace)
    {
        if (workspace == "View PDF")
        {
            ReturnToViewMode();
            ShowDocumentWorkspace();
            ViewModel.StatusMessage = "View PDF — document workspace ready.";
            return;
        }

        if (workspace == "Edit PDF")
        {
            ShowDocumentWorkspace();
            RequestEnterPdfEditing();
            return;
        }

        if (workspace == "Organize Pages")
        {
            ReturnToViewMode();
            ShowDocumentWorkspace();
            if (ViewModel.ActiveTab is null)
                ViewModel.StatusMessage = "Open a PDF to organize its pages.";
            else
                ViewModel.StatusMessage = $"Organize Pages — {ViewModel.ActiveTab.PageCount} pages. Use the page thumbnails and sidebar actions to reorder, rotate, insert, or delete pages.";
            return;
        }

        if (workspace == "Combine Files")
        {
            DocumentWorkspaceGrid.Visibility = Visibility.Collapsed;
            WorkspaceLandingPanel.Visibility = Visibility.Collapsed;
            OrganizePagesPanel.Visibility = Visibility.Collapsed;
            FormsWorkspacePanel.Visibility = Visibility.Collapsed;
            CombineFilesPanel.Visibility = Visibility.Visible;
            NormalActionRibbon.Visibility = Visibility.Collapsed;
            EditPdfRibbon.Visibility = Visibility.Collapsed;
            ViewModel.StatusMessage = $"Combine Files — {ViewModel.CombineQueue.Count} PDF file(s) in the queue.";
            return;
        }

        if (workspace == "Forms")
        {
            DocumentWorkspaceGrid.Visibility = Visibility.Collapsed;
            WorkspaceLandingPanel.Visibility = Visibility.Collapsed;
            OrganizePagesPanel.Visibility = Visibility.Collapsed;
            FormsWorkspacePanel.Visibility = Visibility.Visible;
            NormalActionRibbon.Visibility = Visibility.Collapsed;
            EditPdfRibbon.Visibility = Visibility.Collapsed;
            ViewModel.StatusMessage = "PDF Forms — detect and fill supported interactive fields.";
            return;
        }

        ShowLandingWorkspace(workspace);
    }

    private void ShowDocumentWorkspace()
    {
        WorkspaceLandingPanel.Visibility = Visibility.Collapsed;
        OrganizePagesPanel.Visibility = Visibility.Collapsed;
        FormsWorkspacePanel.Visibility = Visibility.Collapsed;
        CombineFilesPanel.Visibility = Visibility.Collapsed;
        DocumentWorkspaceGrid.Visibility = Visibility.Visible;
        // All standard PDF tools are exposed from the navigation sidebar; do not restore the old category ribbon.
        NormalActionRibbon.Visibility = Visibility.Collapsed;
        EditPdfRibbon.Visibility = _isPdfEditMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowLandingWorkspace(string workspace)
    {
        DocumentWorkspaceGrid.Visibility = Visibility.Collapsed;
        OrganizePagesPanel.Visibility = Visibility.Collapsed;
        FormsWorkspacePanel.Visibility = Visibility.Collapsed;
        CombineFilesPanel.Visibility = Visibility.Collapsed;
        WorkspaceLandingPanel.Visibility = Visibility.Visible;
        NormalActionRibbon.Visibility = Visibility.Collapsed;
        EditPdfRibbon.Visibility = Visibility.Collapsed;
        WorkspaceCardsPanel.Children.Clear();

        WorkspaceTitleText.Text = workspace;
        HomeDashboardFilterPanel.Visibility = workspace == "Home" ? Visibility.Visible : Visibility.Collapsed;
        HomeActivityPanel.Visibility = workspace == "Home" ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceSubtitleText.Text = workspace switch
        {
            "Home" => "Open a document or jump straight into a PDF task.",
            "Export PDF" => "Choose an output format. Original layout is preserved where the source and export engine support it.",
            "Create PDF" => "Create a PDF from a blank page, Office document, or image files.",
            "Combine Files" => "Bring multiple PDF documents together in the order you choose.",
            "Scan & OCR" => "Recognize text in scanned documents and make pages searchable.",
            "Sign PDF" => "Create a signature and place it on the active PDF.",
            "Protect PDF" => "Document security and permission controls.",
            "Forms" => "Work with interactive PDF form fields.",
            "Settings" => "Application appearance and Windows integration.",
            _ => "Choose a task to continue."
        };

        switch (workspace)
        {
            case "Home":
                AddWorkspaceCard("↗", "Open a document", "Open PDF, Word, Excel, PowerPoint, or image files.", "Open files", Open_Click);
                AddWorkspaceCard("＋", "Create a PDF", "Start with a clean blank PDF document.", "New blank PDF", NewBlank_Click);
                AddWorkspaceCard("▦", "Organize pages", "Reorder, rotate, insert, extract, or remove pages.", "Organize pages", (_, _) => NavOrganizePages.IsChecked = true);
                AddWorkspaceCard("▧", "Combine PDFs", "Choose multiple PDF files, then arrange and merge them into one document.", "Combine files", (_, _) => NavCombineFiles.IsChecked = true);
                AddWorkspaceCard("⌕", "Scan & OCR", "Make scanned PDF documents searchable.", "Open OCR tools", (_, _) => NavScanOcr.IsChecked = true);

                bool hasMatchingDocuments = false;
                if (ViewModel.ActiveTab?.FilePath is string activePath &&
                    File.Exists(activePath) && IsHomeFileVisible(activePath) && !ViewModel.IsPinnedFile(activePath))
                {
                    hasMatchingDocuments = true;
                    string capturedActivePath = activePath;
                    bool activeIsPinned = ViewModel.IsPinnedFile(capturedActivePath);
                    AddWorkspaceCard("★", "Active document", GetFileMetadata(capturedActivePath),
                        activeIsPinned ? "Unpin active" : "Pin active",
                        (_, _) => { ViewModel.TogglePinnedFile(capturedActivePath); ShowLandingWorkspace("Home"); });
                }

                foreach (var pinnedPath in ViewModel.PinnedFiles.Where(IsHomeFileVisible).ToList())
                {
                    hasMatchingDocuments = true;
                    string capturedPath = pinnedPath;
                    AddWorkspaceCard("★", System.IO.Path.GetFileName(capturedPath), GetFileMetadata(capturedPath),
                        "Open pinned", (_, _) =>
                        {
                            NavViewPdf.IsChecked = true;
                            _ = ViewModel.OpenExternalFilesAsync(new[] { capturedPath });
                        },
                        "Unpin", (_, _) =>
                        {
                            ViewModel.TogglePinnedFile(capturedPath);
                            ShowLandingWorkspace("Home");
                        });
                }

                foreach (var recentPath in ViewModel.RecentFiles.Where(path => !ViewModel.IsPinnedFile(path) && IsHomeFileVisible(path)).ToList())
                {
                    hasMatchingDocuments = true;
                    string capturedPath = recentPath;
                    AddWorkspaceCard("PDF", System.IO.Path.GetFileName(capturedPath), GetFileMetadata(capturedPath),
                        "Open recent", (_, _) =>
                        {
                            NavViewPdf.IsChecked = true;
                            _ = ViewModel.OpenExternalFilesAsync(new[] { capturedPath });
                        },
                        "Pin", (_, _) =>
                        {
                            ViewModel.TogglePinnedFile(capturedPath);
                            ShowLandingWorkspace("Home");
                        });
                }
                if (!hasMatchingDocuments)
                    AddWorkspaceCard("⌕", "No matching documents", "No pinned or recent files match this filter. Open a document to add it to Home.", "Open a document", Open_Click);
                break;

            case "Export PDF":
                AddWorkspaceCard("W", "PDF to Word — editable content", "Editable paragraphs and headings with matched font families, sizes, colors, reconstructed spacing, and separate positioned pictures.", "Export Word document", PdfToWord_Click);
                AddWorkspaceCard("X", "PDF to Excel — editable / visual", "Choose editable cell extraction or high-resolution page-image worksheets to preserve the original appearance.", "Export to Excel", PdfToExcel_Click);
                AddWorkspaceCard("P", "PDF to PowerPoint — editable content", "Slides contain editable text boxes and separately extracted picture objects with reconstructed page layout.", "Export editable slides", PdfToPowerPoint_Click);
                AddWorkspaceCard("▧", "PDF to JPEG", "Render pages as high-quality JPEG images.", "Export JPEG", PdfToJpg_Click);
                AddWorkspaceCard("▧", "PDF to PNG", "Render pages as lossless PNG images.", "Export PNG", PdfToPng_Click);
                AddWorkspaceCard("DOC", "Word to PDF", "Convert a Word document to PDF using native Office export when available.", "Convert Word", WordToPdf_Click);
                AddWorkspaceCard("XLS", "Excel to PDF", "Convert an Excel workbook while respecting print settings when native Excel is available.", "Convert Excel", ExcelToPdf_Click);
                AddWorkspaceCard("PPT", "PowerPoint to PDF", "Convert presentation slides using native PowerPoint export.", "Convert PowerPoint", PowerPointToPdf_Click);
                AddWorkspaceCard("IMG", "Images to PDF", "Combine selected image files into a PDF document.", "Convert images", ImagesToPdf_Click);
                break;

            case "Create PDF":
                AddWorkspaceCard("＋", "Blank PDF", "Create a new blank PDF document.", "Create document", NewBlank_Click);
                AddWorkspaceCard("DOC", "From Word", "Convert a Word document into a new PDF.", "Choose Word file", WordToPdf_Click);
                AddWorkspaceCard("XLS", "From Excel", "Convert an Excel workbook into a new PDF.", "Choose Excel file", ExcelToPdf_Click);
                AddWorkspaceCard("PPT", "From PowerPoint", "Convert presentation slides into a new PDF.", "Choose presentation", PowerPointToPdf_Click);
                AddWorkspaceCard("IMG", "From images", "Create a PDF from one or more image files.", "Choose images", ImagesToPdf_Click);
                break;

            case "Combine Files":
                AddWorkspaceCard("▧", "Combine PDF documents", "Select multiple PDF files, then arrange and merge them into one document.", "Choose PDFs", MergePdfs_Click);
                break;

            case "Scan & OCR":
                AddWorkspaceCard("⌕", "Recognize text (OCR)", "Run text recognition on the active PDF and make scanned pages searchable.", "Run OCR", Ocr_Click);
                break;

            case "Sign PDF":
                AddWorkspaceCard("✍", "Create a signature", "Draw, type, or import a signature, then place it on a PDF page.", "Create signature", SignatureTool_Click);
                break;

            case "Protect PDF":
                AddWorkspaceCard("◇", "Password protection", "Encrypt the active PDF with separate open and owner passwords, and choose document permissions.", "Protect active PDF", ProtectPdf_Click);
                break;

            case "Settings":
                AddWorkspaceCard("◐", "Appearance", "Switch between the approved Hybrid workspace and the optional dark theme.", "Toggle theme", ToggleTheme_Click);
                AddWorkspaceCard("PDF", "Default PDF app", "Open Windows settings to choose PDF EDITOR as the default PDF handler.", "Default app settings", DefaultPdfApp_Click);
                AddWorkspaceCard("ⓘ", "About PDF EDITOR", "Application information and branding.", "About", About_Click);
                break;
        }
    }

    private bool IsHomeFileVisible(string path)
    {
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        string filter = (HomeFileFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        return filter switch
        {
            "PDF" => extension == ".pdf",
            "Office" => extension is ".docx" or ".xlsx" or ".pptx",
            "Images" => extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp",
            _ => true
        };
    }

    private void HomeFileFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WorkspaceLandingPanel?.Visibility == Visibility.Visible &&
            WorkspaceTitleText?.Text == "Home" &&
            HomeFileFilterCombo?.SelectedItem is not null)
            ShowLandingWorkspace("Home");
    }

    private string GetFileMetadata(string path)
    {
        try
        {
            var info = new FileInfo(path);
            string fileType = info.Extension.TrimStart('.').ToUpperInvariant();
            double sizeKb = info.Length / 1024d;
            return $"{fileType} · {sizeKb:N0} KB · Modified {info.LastWriteTime:dd MMM yyyy}\n{ViewModel.GetLastOpenedLabel(path)}";
        }
        catch
        {
            return path;
        }
    }

    private void AddWorkspaceCard(
        string glyph,
        string title,
        string description,
        string actionText,
        RoutedEventHandler? action,
        string? secondaryActionText = null,
        RoutedEventHandler? secondaryAction = null)
    {
        var card = new Border
        {
            Width = 264,
            MinHeight = 224,
            Margin = new Thickness(0, 0, 16, 16),
            Padding = new Thickness(16),
            Background = (Brush)FindResource("BgSecondaryBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            SnapsToDevicePixels = true
        };

        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontSize = 27,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(0, 0, 0, 9)
        });
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 232,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 5)
        });
        content.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            MinHeight = 44,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var actionRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        var actionButton = new Button
        {
            Content = new TextBlock { Text = actionText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
            Style = (Style)FindResource(action is null ? "SecondaryButtonStyle" : "AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinWidth = 100,
            MaxWidth = 210,
            MinHeight = 34,
            IsEnabled = action is not null,
            Padding = new Thickness(12, 6, 12, 6)
        };
        if (action is not null) actionButton.Click += action;
        actionRow.Children.Add(actionButton);

        if (secondaryAction is not null)
        {
            var secondaryButton = new Button
            {
                Content = new TextBlock { Text = secondaryActionText ?? "More", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                Style = (Style)FindResource("SecondaryButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                MinWidth = 88,
                MaxWidth = 160,
                MinHeight = 34,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 6, 12, 6)
            };
            secondaryButton.Click += secondaryAction;
            actionRow.Children.Add(secondaryButton);
        }

        content.Children.Add(actionRow);
        card.Child = content;
        WorkspaceCardsPanel.Children.Add(card);
    }


    private async void ProtectPdf_Click(object sender, RoutedEventArgs e) => await ProtectPdfAsync();

    private async Task ProtectPdfAsync()
    {
        if (ViewModel.ActiveTab is null)
        {
            MessageBox.Show(this, "Open a PDF before using Protect PDF.", "No active document", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new UniversalPdfStudio.Dialogs.ProtectPdfDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Protected PDF (*.pdf)|*.pdf",
            FileName = System.IO.Path.GetFileNameWithoutExtension(ViewModel.ActiveTab.DisplayName) + "_protected.pdf",
            AddExtension = true,
            DefaultExt = ".pdf"
        };
        if (saveDialog.ShowDialog(this) != true) return;

        try
        {
            var activeTab = ViewModel.ActiveTab;
            foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
                canvas.CommitInlineTextEdit();
            await _pendingCanvasChange;

            byte[] sourceBytes = activeTab.WorkingPdfBytes;
            var pendingAnnotations = activeTab.Pages.SelectMany(page => page.Annotations).ToList();
            if (pendingAnnotations.Count > 0)
                sourceBytes = UniversalPdfStudio.Services.PdfEditorService.BakeAnnotations(sourceBytes, pendingAnnotations);

            var protectedBytes = await Task.Run(() =>
                UniversalPdfStudio.Services.PdfSecurityService.Protect(sourceBytes, dialog.Options));
            await System.IO.File.WriteAllBytesAsync(saveDialog.FileName, protectedBytes);

            ViewModel.StatusMessage = "Password-protected PDF saved.";
            MessageBox.Show(this, "Your protected PDF was saved successfully.\n\n" + saveDialog.FileName,
                "PDF protected", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "The PDF could not be protected. It may already require an owner password, use unsupported encryption, or contain features that cannot be rewritten safely.\n\n" + ex.Message,
                "Protect PDF failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ToggleAppNavigation_Click(object sender, RoutedEventArgs e)
    {
        _isAppNavigationCollapsed = !_isAppNavigationCollapsed;
        AppNavigationSidebar.Width = _isAppNavigationCollapsed ? 76 : 214;
        foreach (var item in new[]
        {
            NavHome, NavViewPdf, NavEditPdf, NavOrganizePages, NavCreatePdf,
            NavCombineFiles, NavScanOcr, NavSignPdf, NavProtectPdf, NavForms, NavSettings,
            SideToolSelect, SideToolEditText, SideToolMove, SideToolText, SideToolImage,
            SideToolHighlight, SideToolRectangle, SideToolCircle, SideToolLine, SideToolArrow
        })
        {
            if (item.Content is StackPanel panel && panel.Children.Count > 1 && panel.Children[1] is TextBlock label)
                label.Visibility = _isAppNavigationCollapsed ? Visibility.Collapsed : Visibility.Visible;
            item.Padding = _isAppNavigationCollapsed ? new Thickness(12, 10, 8, 10) : new Thickness(12, 10, 12, 10);
            item.ToolTip = item.Tag?.ToString();
        }
        foreach (var heading in FindVisualChildren<TextBlock>(AppNavigationSidebar)
                     .Where(t => t.Text is "WORKSPACE" or "CONVERT & CREATE" or "ADVANCED TOOLS" or
                                        "PDF TOOLS" or "Edit & Annotate" or "PAGE ORGANIZATION" or
                                        "REVIEW & OPTIMIZE" or "CONVERT" or "EXPORT PDF" or "CREATE PDF"))
            heading.Visibility = _isAppNavigationCollapsed ? Visibility.Collapsed : Visibility.Visible;

        foreach (var button in FindVisualChildren<Button>(AppNavigationSidebar))
        {
            if (button.Content is not string label || label == "☰  Collapse menu") continue;
            if (button.Tag is not string originalLabel)
            {
                originalLabel = label;
                button.Tag = originalLabel;
            }
            button.Content = _isAppNavigationCollapsed
                ? originalLabel.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? originalLabel
                : originalLabel;
            button.HorizontalContentAlignment = _isAppNavigationCollapsed
                ? HorizontalAlignment.Center
                : HorizontalAlignment.Left;
            button.ToolTip = _isAppNavigationCollapsed ? originalLabel : null;
        }

        if (sender is Button toggleButton)
        {
            toggleButton.Content = _isAppNavigationCollapsed ? "☰" : "☰  Collapse menu";
            toggleButton.HorizontalContentAlignment = _isAppNavigationCollapsed
                ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
    }


    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool hasTextFocus = IsTextEntryFocused(e);

        if (key == Key.Escape)
        {
            if (DismissOpenPopup())
            {
                e.Handled = true;
                return;
            }
            if (_isPdfEditMode)
            {
                e.Handled = true;
                await RequestExitPdfEditingAsync();
            }
            return;
        }

        if ((modifiers & ModifierKeys.Control) != 0)
        {
            // Save is intentionally available while an inline editor or formatting field has
            // focus. Its commit path runs before the document is written.
            if (key == Key.S)
            {
                e.Handled = true;
                await SaveAfterInlineCommitAsync((modifiers & ModifierKeys.Shift) != 0);
                return;
            }
            if (hasTextFocus) return;

            switch (key)
            {
                case Key.O: ViewModel.OpenFilesDialog(); break;
                case Key.N: ViewModel.CreateNewBlankTab(); break;
                case Key.P: ViewModel.OpenPrintDialog(); break;
                case Key.Z: ViewModel.Undo(); break;
                case Key.Y: ViewModel.Redo(); break;
                case Key.F: FocusSearchCommand.Execute(null); break;
                case Key.E: RequestEnterPdfEditing(); break;
                case Key.Delete: ViewModel.DeleteSelectedAnnotation(); break;
                default: return;
            }
            e.Handled = true;
            return;
        }

        if (modifiers != ModifierKeys.None || hasTextFocus) return;

        switch (key)
        {
            case Key.S:
                if (!_isPdfEditMode) RequestEnterPdfEditing();
                ToolSelectText.IsChecked = true;
                break;
            case Key.V:
                if (_isPdfEditMode) ToolMoveObject.IsChecked = true;
                else ToolMoveContent.IsChecked = true;
                break;
            case Key.T:
                if (_isPdfEditMode) ToolEditAddText.IsChecked = true;
                else ToolAddText.IsChecked = true;
                break;
            case Key.I:
                if (_isPdfEditMode) ToolEditAddImage.IsChecked = true;
                else ToolAddImage.IsChecked = true;
                break;
            case Key.H:
                if (_isPdfEditMode) ReturnToViewMode();
                ToolHighlight.IsChecked = true;
                break;
            case Key.R:
                if (_isPdfEditMode) ReturnToViewMode();
                ToolRect.IsChecked = true;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private bool IsTextEntryFocused(KeyEventArgs e)
    {
        var starts = new DependencyObject?[]
        {
            e.OriginalSource as DependencyObject,
            Keyboard.FocusedElement as DependencyObject,
            FocusManager.GetFocusedElement(this) as DependencyObject
        };
        foreach (var start in starts)
        {
            for (DependencyObject? current = start; current is not null; current = GetKeyboardFocusParent(current))
            {
                if (current is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
                    return true;
                if (current is ComboBox { IsEditable: true })
                    return true;
            }
        }
        return false;
    }

    private bool DismissOpenPopup()
    {
        bool dismissed = false;
        foreach (var combo in FindVisualChildren<ComboBox>(this).Where(c => c.IsDropDownOpen))
        {
            combo.IsDropDownOpen = false;
            dismissed = true;
        }
        foreach (var element in FindVisualChildren<FrameworkElement>(this))
        {
            if (element.ContextMenu is { IsOpen: true } menu)
            {
                menu.IsOpen = false;
                dismissed = true;
            }
        }
        return dismissed;
    }

    private static DependencyObject? GetKeyboardFocusParent(DependencyObject node) => node switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(node),
        FrameworkContentElement content => content.Parent,
        _ => LogicalTreeHelper.GetParent(node)
    };

    private void RequestEnterPdfEditing()
    {
        if (_isPdfEditMode) return;
        EditPdfEntry_Click(this, new RoutedEventArgs());
    }

    private void ToggleLeftSidebar_Click(object sender, RoutedEventArgs e)
    {
        _isLeftSidebarVisible = !_isLeftSidebarVisible;
        AnimateSidePanel(LeftSidebarPanel, _isLeftSidebarVisible, LeftSidebarRestoreWidth);
        UpdatePanelToggleButtons();
    }

    private void ToggleInspector_Click(object sender, RoutedEventArgs e)
    {
        _isInspectorVisible = !_isInspectorVisible;
        AnimateSidePanel(InspectorPanel, _isInspectorVisible, InspectorRestoreWidth);
        UpdatePanelToggleButtons();
    }

    private void UpdatePanelToggleButtons()
    {
        if (ToggleLeftSidebarNormalButton is null) return;
        string sidebarContent = _isLeftSidebarVisible ? "◧ Hide Sidebar" : "◨ Show Sidebar";
        string sidebarTip = _isLeftSidebarVisible
            ? "Hide the Thumbnails and Search panel"
            : "Show the Thumbnails and Search panel";
        foreach (var button in new[] { ToggleLeftSidebarNormalButton, ToggleLeftSidebarEditButton })
        {
            button.Content = sidebarContent;
            button.ToolTip = sidebarTip;
        }

        string inspectorContent = _isInspectorVisible ? "▤ Hide Inspector" : "▥ Show Inspector";
        string inspectorTip = _isInspectorVisible ? "Hide the Inspector panel" : "Show the Inspector panel";
        foreach (var button in new[] { ToggleInspectorNormalButton, ToggleInspectorEditButton })
        {
            button.Content = inspectorContent;
            button.ToolTip = inspectorTip;
        }
    }

    private static void AnimateSidePanel(Border panel, bool show, double restoreWidth)
    {
        double currentWidth = panel.Visibility == Visibility.Visible ? panel.ActualWidth : 0;
        panel.BeginAnimation(FrameworkElement.WidthProperty, null);
        panel.Width = currentWidth;
        if (show)
            panel.Visibility = Visibility.Visible;

        var animation = new DoubleAnimation
        {
            From = currentWidth,
            To = show ? restoreWidth : 0,
            Duration = TimeSpan.FromMilliseconds(190),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            panel.BeginAnimation(FrameworkElement.WidthProperty, null);
            panel.Width = restoreWidth;
            panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        };
        panel.BeginAnimation(FrameworkElement.WidthProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    // Tabs
    private void TabHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PdfDocumentTab tab })
            ViewModel.ActiveTab = tab;
        UpdateTextContextToolbar();
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: PdfDocumentTab tab })
            ViewModel.CloseTab(tab);
    }

    // Tool selector
    private void ToolRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<ToolMode>(tag, out var mode))
            ViewModel.ActiveTool = mode;

        if (ViewModel.ActiveTab is not null && WorkspaceLandingPanel?.Visibility == Visibility.Visible)
        {
            NavViewPdf.IsChecked = true;
            ShowDocumentWorkspace();
        }
        UpdateTextContextToolbar();
    }

    private async void EditPdfEntry_Click(object sender, RoutedEventArgs e) => await EnterPdfEditingAsync();

    private async Task EnterPdfEditingAsync()
    {
        if (ViewModel.ActiveTab is null || _isPdfEditMode || _isPreparingPdfEdit) return;
        _isPreparingPdfEdit = true;
        var activeTab = ViewModel.ActiveTab;

        try
        {
            try
            {
                var scannedPages = await ViewModel.DetectScannedPagesForEditingAsync();
                if (ViewModel.ActiveTab != activeTab) return;

                if (scannedPages.Count > 0)
                {
                    string pageList = scannedPages.Count <= 12
                        ? string.Join(", ", scannedPages.Select(index => index + 1))
                        : string.Join(", ", scannedPages.Take(12).Select(index => index + 1)) + ", …";
                    var choice = MessageBox.Show(
                        $"PDF EDITOR detected {scannedPages.Count} page(s) that look scanned or have very little selectable text.\n\n" +
                        $"Detected pages: {pageList}\n\n" +
                        "Would you like PDF EDITOR to scan these pages, recognize the text, and rebuild it as editable PDF text before opening Edit PDF?\n\n" +
                        "The original page artwork is kept underneath the reconstruction where possible. Review the result before saving.\n\n" +
                        "Yes = Scan and make text editable   |   No = Open Edit PDF without OCR   |   Cancel = Stay in current mode",
                        "Scanned PDF Detected — Run OCR?",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (choice == MessageBoxResult.Cancel) return;

                    if (choice == MessageBoxResult.Yes)
                    {
                        if (OcrService.GetAvailableLanguages().Count == 0)
                        {
                            MessageBox.Show(
                                "Windows OCR language packs are not installed. Install a language pack, then open Edit PDF again. The document has not been changed.",
                                "OCR Language Pack Required",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                            return;
                        }

                        var scanWindow = new Dialogs.OcrScanningWindow(scannedPages.Count, activeTab.PageCount)
                        {
                            Owner = this
                        };
                        IsEnabled = false;
                        scanWindow.Show();
                        try
                        {
                            var progress = new Progress<OcrProgressUpdate>(scanWindow.Report);
                            var ocrResult = await ViewModel.RunAutomaticEditableOcrAsync(scannedPages, progress);
                            scanWindow.Complete(ocrResult.RecognizedWords);
                            if (ocrResult.UsedFallbackFont)
                                ViewModel.StatusMessage += " Some font styles had no close installed match; the selected fallback font was used.";
                        }
                        catch (Exception ex)
                        {
                            scanWindow.CloseAfterFailure();
                            MessageBox.Show(
                                "Automatic OCR could not finish. Your original PDF content is still available; you can try the Scan & OCR workspace manually.\n\n" + ex.Message,
                                "Automatic OCR Failed",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                            return;
                        }
                        finally
                        {
                            IsEnabled = true;
                            Activate();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                var continueWithoutOcr = MessageBox.Show(
                    "PDF EDITOR could not determine whether this document contains scanned pages.\n\n" +
                    ex.Message + "\n\nOpen Edit PDF without automatic OCR?",
                    "Scan Detection Unavailable",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (continueWithoutOcr != MessageBoxResult.Yes) return;
            }

            if (ViewModel.ActiveTab != activeTab) return;
            EnterPdfEditing();
        }
        finally
        {
            _isPreparingPdfEdit = false;
        }
    }

    private void EnterPdfEditing()
    {
        if (ViewModel.ActiveTab is null) return;
        _isPdfEditMode = true;
        NormalActionRibbon.Visibility = Visibility.Collapsed;
        EditPdfRibbon.Visibility = Visibility.Visible;
        ToolSelectText.IsChecked = true;
        ViewModel.ActiveTool = ToolMode.EditContent;
        UpdateTextContextToolbar();
        // Showing the contextual toolbar can otherwise restore keyboard focus to its Size
        // field. Start on the active editing tool so letter shortcuts route to the workspace;
        // clicking the PDF or formatting fields then gives those controls normal text focus.
        ToolSelectText.Focus();
    }

    private async void ExitPdfEditing_Click(object sender, RoutedEventArgs e) => await RequestExitPdfEditingAsync();

    private async Task RequestExitPdfEditingAsync()
    {
        if (!_isPdfEditMode) return;
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CommitInlineTextEdit();
        await _pendingCanvasChange;

        var tab = ViewModel.ActiveTab;
        if (tab?.IsDirty == true)
        {
            var decision = ShowEditExitConfirmation();
            if (decision == EditExitDecision.ContinueEditing) return;
            if (decision == EditExitDecision.Save)
            {
                if (!ViewModel.SaveActiveDocument()) return;
            }
            else
            {
                await ViewModel.DiscardUnsavedChangesAsync(tab);
            }
        }
        ReturnToViewMode();
    }

    private enum EditExitDecision { Save, Discard, ContinueEditing }

    private EditExitDecision ShowEditExitConfirmation()
    {
        var dialog = new Window
        {
            Title = "Unsaved PDF Changes",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            Width = 470,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.SingleBorderWindow,
            Background = (Brush)FindResource("BgPrimaryBrush"),
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        };
        var result = EditExitDecision.ContinueEditing;
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = "This PDF has unsaved changes. Choose what to do before leaving Edit PDF.",
            TextWrapping = TextWrapping.Wrap,
            Width = 400,
            Margin = new Thickness(0, 0, 0, 22),
            FontSize = 14
        });
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Button AddChoice(string label, EditExitDecision choice, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 112,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 7, 12, 7),
                IsDefault = isDefault,
                IsCancel = isCancel
            };
            button.Click += (_, _) => { result = choice; dialog.Close(); };
            buttons.Children.Add(button);
            return button;
        }
        AddChoice("Save", EditExitDecision.Save);
        AddChoice("Discard", EditExitDecision.Discard);
        AddChoice("Continue Editing", EditExitDecision.ContinueEditing, isDefault: true, isCancel: true);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.ShowDialog();
        return result;
    }

    private void ReturnToViewMode()
    {
        _isPdfEditMode = false;
        EditPdfRibbon.Visibility = Visibility.Collapsed;
        bool landingWorkspaceVisible =
            WorkspaceLandingPanel?.Visibility == Visibility.Visible ||
            OrganizePagesPanel?.Visibility == Visibility.Visible ||
            FormsWorkspacePanel?.Visibility == Visibility.Visible ||
            CombineFilesPanel?.Visibility == Visibility.Visible;
        NormalActionRibbon.Visibility = landingWorkspaceVisible ? Visibility.Collapsed : Visibility.Visible;
        ToolSelect.IsChecked = true;
        ToolSelectText.IsChecked = false;
        ViewModel.ActiveTool = ToolMode.Select;
        UpdateTextContextToolbar();
    }

    private void CancelTextEdit_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Cancel before the button takes focus, since LostFocus otherwise commits the inline edit.
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CancelInlineTextEdit();
    }

    private void CancelTextEdit_Click(object sender, RoutedEventArgs e)
    {
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CancelInlineTextEdit();
        UpdateTextContextToolbar();
    }

    private async Task SaveAfterInlineCommitAsync(bool forceSaveAs = false)
    {
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CommitInlineTextEdit();
        await _pendingCanvasChange;
        ViewModel.SaveActiveDocument(forceSaveAs);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private void UpdateTextContextToolbar()
    {
        if (TextContextToolbar is null) return;
        // Activate the contextual toolbar on entry to Edit PDF, before a text click starts
        // creating/focusing the inline editor. Changing its hit-test/visibility state from
        // InlineTextEditorFocused runs inside caret placement; WPF then restores focus to the
        // toolbar's remembered Size TextBox. Keep its focus state stable for the whole mode.
        bool isActive = _isPdfEditMode;
        TextContextToolbar.Visibility = Visibility.Visible;
        TextContextToolbar.Opacity = isActive ? 1 : 0;
        TextContextToolbar.IsHitTestVisible = isActive;
    }

    private void SignatureTool_Click(object sender, RoutedEventArgs e) => ViewModel.OpenNewSignatureCreator();

    private void ToolColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
        {
            ViewModel.ActiveColorHex = hex;
            if (ViewModel.ActiveTab?.SelectedAnnotation is { } sel)
            {
                ViewModel.PushUndoSnapshot();
                sel.ColorHex = hex;
            }
        }
    }

    // Pages
    private async void RotateLeft_Click(object sender, RoutedEventArgs e) => await ViewModel.RotateCurrentPageAsync(-90);
    private async void RotateRight_Click(object sender, RoutedEventArgs e) => await ViewModel.RotateCurrentPageAsync(90);
    private async void MoveUp_Click(object sender, RoutedEventArgs e) => await ViewModel.MoveCurrentPageAsync(-1);
    private async void MoveDown_Click(object sender, RoutedEventArgs e) => await ViewModel.MoveCurrentPageAsync(1);
    private async void InsertPage_Click(object sender, RoutedEventArgs e) => await ViewModel.InsertBlankPageAfterCurrentAsync();
    private async void DeletePage_Click(object sender, RoutedEventArgs e) => await ViewModel.DeleteCurrentPageAsync();
    private async void ExtractPages_Click(object sender, RoutedEventArgs e) => await ViewModel.ExtractPagesAsync();
    private async void MergePdfs_Click(object sender, RoutedEventArgs e) => await ViewModel.MergePdfsAsync();
    private async void SplitPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.SplitPdfAsync();

    // Watermark, OCR, Compress, Conversions
    private async void Watermark_Click(object sender, RoutedEventArgs e) => await ViewModel.OpenWatermarkManagerAsync();
    private async void Ocr_Click(object sender, RoutedEventArgs e) => await ViewModel.RunOcrAsync();
    private async void Compress_Click(object sender, RoutedEventArgs e) => await ViewModel.CompressPdfAsync();
    private async void PageNumbers_Click(object sender, RoutedEventArgs e) => await ViewModel.AddPageNumbersAsync();
    private async void PdfToWord_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPdfToWordAsync();
    private async void PdfToPowerPoint_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPdfToPowerPointAsync();
    private async void PdfToExcel_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPdfToExcelAsync();
    private async void PdfToPng_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPdfToImagesAsync(ExportImageFormat.Png);
    private async void PdfToJpg_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPdfToImagesAsync(ExportImageFormat.Jpg);
    private async void WordToPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertWordToPdfAsync();
    private async void ExcelToPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertExcelToPdfAsync();
    private async void PowerPointToPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertPowerPointToPdfAsync();
    private async void ImagesToPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.ConvertImagesToPdfAsync();

    private async void AiTestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_aiRequestCts is not null) return;
        string endpoint = Environment.GetEnvironmentVariable("PDF_EDITOR_AI_ENDPOINT") ?? AiEndpointBox.Text.Trim();
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && !uri.IsLoopback)
        {
            if (MessageBox.Show("The test sends a short test prompt and app metadata to the remote AI provider. Continue?", "Allow Cloud AI Test", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        }
        var cts = new CancellationTokenSource();
        _aiRequestCts = cts;
        AiSendButton.IsEnabled = false;
        AiCancelButton.IsEnabled = true;
        try
        {
            string model = Environment.GetEnvironmentVariable("PDF_EDITOR_AI_MODEL") ?? AiModelBox.Text.Trim();
            string? key = !string.IsNullOrWhiteSpace(AiApiKeyBox.Password)
                ? AiApiKeyBox.Password
                : Environment.GetEnvironmentVariable("PDF_EDITOR_AI_API_KEY") ?? AiCredentialStore.Read();
            using var assistant = new AiExpertService(new AiExpertOptions(endpoint, model, key));
            var context = new AiDocumentContext(null, 0, 0, null, "Settings", "None", false, false);
            var result = await assistant.CreatePlanAsync("Connection test. Reply briefly that the AI provider is connected. Return an empty actions array; do not request any tool.", context, cts.Token);
            if (result.Actions.Count != 0) throw new InvalidOperationException("Provider test unexpectedly requested a PDF action; no action was executed.");
            AddAiChatMessage("Assistant", "AI connection successful: " + result.Message);
        }
        catch (Exception ex)
        {
            AddAiChatMessage("Assistant", "AI connection failed: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_aiRequestCts, cts)) _aiRequestCts = null;
            cts.Dispose();
            AiSendButton.IsEnabled = true;
            AiCancelButton.IsEnabled = false;
        }
    }

    private void AiApiKeyClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Remove the saved AI API key from this Windows user account?", "Clear AI API Key", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            AiCredentialStore.Save(null);
            AiApiKeyBox.Clear();
            AddAiChatMessage("Assistant", "Stored AI API key clear kar di gayi hai.");
        }
        catch (Exception ex)
        {
            MessageBox.Show("API key clear nahi ho saki: " + ex.Message, "AI Settings", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AiSettingsSave_Click(object sender, RoutedEventArgs e)
    {
        string endpoint = AiEndpointBox.Text.Trim().TrimEnd('/');
        string model = AiModelBox.Text.Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show("AI endpoint must be a valid HTTP or HTTPS URL.", "AI Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(model))
        {
            MessageBox.Show("Please enter a model name.", "AI Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var settings = AppSettingsService.Load();
            settings.AiEndpoint = endpoint;
            settings.AiModel = model;
            if (!AppSettingsService.TrySave(settings)) throw new IOException("Could not write settings to the user profile.");
            if (!string.IsNullOrWhiteSpace(AiApiKeyBox.Password)) AiCredentialStore.Save(AiApiKeyBox.Password);
            AiApiKeyBox.Clear();
            AddAiChatMessage("Assistant", "AI settings save ho gayi hain. Local Ollama ke liye Ollama install/run karke model pull karein. Cloud provider ke liye compatible endpoint aur API key enter karein.");
            MessageBox.Show("AI settings saved. Any API key entered is stored in Windows Credential Manager; leaving the field blank keeps the existing key.", "AI Settings", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("AI settings save nahi ho sakin: " + ex.Message, "AI Settings", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    private void AiPromptBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            AiSend_Click(sender, new RoutedEventArgs());
        }
    }

    private TextBlock AddAiChatMessage(string role, string message)
    {
        var item = new TextBlock
        {
            Text = $"{role}: {message}",
            TextWrapping = TextWrapping.Wrap,
            Foreground = role == "You" ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        AiChatHistory.Children.Add(item);
        AiChatHistory.UpdateLayout();
        AiChatScroll?.ScrollToEnd();
        return item;
    }

    private void AiCancel_Click(object sender, RoutedEventArgs e) => _aiRequestCts?.Cancel();

    private async void AiSend_Click(object sender, RoutedEventArgs e)
    {
        string prompt = AiPromptBox.Text.Trim();
        if (prompt.Length == 0 || _aiRequestCts is not null) return;
        AiPromptBox.Clear();
        AddAiChatMessage("You", prompt);
        var requestCts = new CancellationTokenSource();
        _aiRequestCts = requestCts;
        AiSendButton.IsEnabled = false;
        AiCancelButton.IsEnabled = true;
        TextBlock? pendingMessage = null;
        try
        {
            string configuredEndpoint = Environment.GetEnvironmentVariable("PDF_EDITOR_AI_ENDPOINT") ?? AppSettingsService.Load().AiEndpoint;
            if (Uri.TryCreate(configuredEndpoint, UriKind.Absolute, out var aiUri) && !aiUri.IsLoopback)
            {
                var cloudConsent = MessageBox.Show(
                    "This AI endpoint is outside this PC. Your prompt and PDF metadata (file name, page count, current page, workspace and selected-object status) will be sent to that provider. PDF page contents are not sent. Continue?",
                    "Allow Cloud AI Request", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (cloudConsent != MessageBoxResult.Yes) { AddAiChatMessage("Assistant", "Cloud AI request cancel kar di; koi data send nahi hua."); return; }
            }

            var tab = ViewModel.ActiveTab;
            var capturedPageNumber = tab?.CurrentPageNumber ?? 0;
            var capturedSelection = tab?.SelectedAnnotation;
            var context = new AiDocumentContext(
                tab?.FilePath is string path ? Path.GetFileName(path) : null,
                tab?.PageCount ?? 0,
                tab?.CurrentPageNumber ?? 0,
                tab?.SelectedAnnotation is { IsTextType: true } ? "Text object selected" : null,
                GetAiWorkspaceContext(),
                ViewModel.ActiveTool.ToString(),
                _isPdfEditMode,
                tab?.IsDirty ?? false);
            using var assistant = new AiExpertService();
            pendingMessage = AddAiChatMessage("Assistant", "Aapki request samajh raha hoon…");
            var plan = await assistant.CreatePlanAsync(prompt, context, requestCts.Token);
            if (pendingMessage is not null) { AiChatHistory.Children.Remove(pendingMessage); pendingMessage = null; }
            AiCancelButton.IsEnabled = false;
            if (!string.IsNullOrWhiteSpace(plan.Message)) AddAiChatMessage("Assistant", plan.Message);
            if (plan.Actions.Count == 0) return;
            if (!ReferenceEquals(tab, ViewModel.ActiveTab) || capturedPageNumber != (ViewModel.ActiveTab?.CurrentPageNumber ?? 0))
            {
                AddAiChatMessage("Assistant", "PDF ya selected page request ke dauran badal gaya. Safety ke liye action nahi chalaya; request dobara dein.");
                return;
            }
            if (plan.Actions.Any(action => action.Tool == "format_selected_text") && !ReferenceEquals(capturedSelection, ViewModel.ActiveTab?.SelectedAnnotation))
            {
                AddAiChatMessage("Assistant", "Selected text request ke dauran badal gaya. Safety ke liye formatting apply nahi hui.");
                return;
            }
            foreach (var action in plan.Actions)
            {
                if (!AiToolRegistry.Contains(action.Tool))
                {
                    AddAiChatMessage("Assistant", "Security check ne ek unregistered action rok diya; baqi actions bhi stop kar diye.");
                    return;
                }
                if (ViewModel.ActiveTab is null && AiToolRequiresDocument(action.Tool))
                {
                    AddAiChatMessage("Assistant", "Action '" + action.Tool + "' ke liye pehle PDF open karein.");
                    return;
                }
                bool mustConfirm = action.RequiresConfirmation || AiToolRegistry.Find(action.Tool)?.Destructive == true;
                if (mustConfirm && MessageBox.Show(
                        "AI assistant wants to run: " + action.Tool.Replace('_', ' ') + ". Continue?",
                        "Confirm AI action", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    AddAiChatMessage("Assistant", "Action cancel kar di. Baqi planned actions execute nahi kiye.");
                    return;
                }
                await ExecuteAiToolAsync(new AiExpertPlan(plan.Message, action.Tool, action.Arguments, action.RequiresConfirmation, new[] { action }));
            }
        }
        catch (TaskCanceledException)
        {
            AddAiChatMessage("Assistant", "AI request cancel ya timeout ho gayi. Local PDF ko change nahi kiya gaya.");
        }
        catch (Exception ex)
        {
            AddAiChatMessage("Assistant", $"AI service/action complete nahi ho saka: {ex.Message}");
            AddAiChatMessage("Assistant", "AI Provider Settings expand karke local Ollama ya OpenAI-compatible cloud endpoint, model aur optional API key configure karein. API key Windows Credential Manager mein store hoti hai.");
        }
        finally
        {
            if (pendingMessage is not null && AiChatHistory.Children.Contains(pendingMessage)) AiChatHistory.Children.Remove(pendingMessage);
            if (ReferenceEquals(_aiRequestCts, requestCts)) _aiRequestCts = null;
            requestCts.Dispose();
            AiSendButton.IsEnabled = true;
            AiCancelButton.IsEnabled = false;
        }
    }
    private async Task OpenFilesForAiAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = "Supported Files|*.pdf;*.docx;*.xlsx;*.pptx;*.png;*.jpg;*.jpeg;*.bmp;*.webp",
            Title = "Open documents in PDF EDITOR"
        };
        if (dialog.ShowDialog(this) == true)
            await ViewModel.OpenExternalFilesAsync(dialog.FileNames);
    }

    private string GetAiWorkspaceContext()
    {
        if (FormsWorkspacePanel.Visibility == Visibility.Visible) return "Forms";
        if (OrganizePagesPanel.Visibility == Visibility.Visible) return "Organize Pages";
        if (CombineFilesPanel.Visibility == Visibility.Visible) return "Combine Files";
        if (WorkspaceLandingPanel.Visibility == Visibility.Visible) return WorkspaceTitleText.Text;
        return _isPdfEditMode ? "Edit PDF" : "View PDF";
    }

    private static bool AiToolRequiresDocument(string tool) => tool is not (
        "create_blank_pdf" or "open_files" or "open_view_workspace" or "open_edit_workspace" or
        "open_scan_ocr_workspace" or "open_combine_workspace" or "open_sign_workspace" or
        "open_protect_workspace" or "open_forms_workspace" or "open_organize_workspace" or
        "open_export_workspace");

    private int ResolveAiPageIndex(AiExpertPlan plan)
    {
        var tab = ViewModel.ActiveTab ?? throw new InvalidOperationException("Open a PDF first.");
        if (!plan.Arguments.TryGetValue("pageNumber", out var pageValue)) return tab.CurrentPageIndex;
        if (!pageValue.TryGetInt32(out int pageNumber) || pageNumber < 1 || pageNumber > tab.PageCount)
            throw new InvalidOperationException("Page number must be between 1 and " + tab.PageCount + ".");
        return pageNumber - 1;
    }
    private async Task ExecuteAiToolAsync(AiExpertPlan plan)
    {
        switch (plan.Tool)
        {
            case "open_watermark":
                await ViewModel.OpenWatermarkManagerAsync();
                break;
            case "run_ocr":
                await ViewModel.RunOcrAsync();
                break;
            case "compress_pdf":
                await ViewModel.CompressPdfAsync();
                break;
            case "export_word":
                await ViewModel.ConvertPdfToWordAsync();
                break;
            case "export_powerpoint":
                await ViewModel.ConvertPdfToPowerPointAsync();
                break;
            case "export_excel":
                await ViewModel.ConvertPdfToExcelAsync();
                break;
            case "rotate_left":
                await ViewModel.RotatePagesAsync(new[] { ResolveAiPageIndex(plan) }, -90);
                break;
            case "rotate_right":
                await ViewModel.RotatePagesAsync(new[] { ResolveAiPageIndex(plan) }, 90);
                break;
            case "insert_blank_page":
                await ViewModel.InsertBlankPageAfterCurrentAsync();
                break;
            case "delete_current_page":
                await ViewModel.DeletePagesAsync(new[] { ResolveAiPageIndex(plan) });
                break;
            case "move_page_up":
                await ViewModel.MoveCurrentPageAsync(-1);
                break;
            case "move_page_down":
                await ViewModel.MoveCurrentPageAsync(1);
                break;
            case "select_highlight_tool":
                ViewModel.ActiveTool = ToolMode.Highlight;
                ShowDocumentWorkspace();
                break;
            case "select_edit_text_tool":
                ViewModel.ActiveTool = ToolMode.EditContent;
                ShowDocumentWorkspace();
                break;
            case "select_add_text_tool":
                ViewModel.ActiveTool = ToolMode.AddText;
                ShowDocumentWorkspace();
                break;
            case "save_pdf":
                await SaveAfterInlineCommitAsync();
                break;
            case "navigate_to_page": ViewModel.ActiveTab!.CurrentPageIndex = ResolveAiPageIndex(plan); break;
            case "duplicate_current_page": await ViewModel.DuplicateCurrentPageAsync(); break;
            case "insert_pdf_pages": await ViewModel.InsertPdfAtIndexAsync(ViewModel.ActiveTab!.CurrentPageIndex + 1); break;
            case "insert_pdf_pages_before": await ViewModel.InsertPdfAtIndexAsync(plan.Arguments.ContainsKey("pageNumber") ? ResolveAiPageIndex(plan) : ViewModel.ActiveTab!.CurrentPageIndex); break;
            case "replace_current_page": await ViewModel.ReplaceCurrentPageFromPdfAsync(); break;
            case "extract_pages": await ViewModel.ExtractPagesAsync(); break;
            case "merge_pdfs": await ViewModel.MergePdfsAsync(); break;
            case "split_pdf": await ViewModel.SplitPdfAsync(); break;
            case "add_page_numbers": await ViewModel.AddPageNumbersAsync(); break;
            case "print_pdf": ViewModel.OpenPrintDialog(); break;
            case "create_signature": ViewModel.OpenNewSignatureCreator(); break;
            case "compare_pdfs": ComparePdfs_Click(this, new RoutedEventArgs()); break;
            case "open_forms_workspace": ShowWorkspace("Forms"); await ViewModel.LoadFormFieldsAsync(); break;
            case "open_organize_workspace": ShowWorkspace("Organize Pages"); break;
            case "open_export_workspace": ShowWorkspace("Export PDF"); break;
            case "open_view_workspace": ShowWorkspace("View PDF"); break;
            case "open_edit_workspace": ShowDocumentWorkspace(); await EnterPdfEditingAsync(); break;
            case "open_scan_ocr_workspace": ShowWorkspace("Scan & OCR"); break;
            case "open_combine_workspace": ShowWorkspace("Combine Files"); break;
            case "open_sign_workspace": ShowWorkspace("Sign PDF"); break;
            case "open_protect_workspace": ShowWorkspace("Protect PDF"); break;
            case "save_as_pdf": await SaveAfterInlineCommitAsync(forceSaveAs: true); break;
            case "undo": ViewModel.Undo(); break;
            case "redo": ViewModel.Redo(); break;
            case "create_blank_pdf": ViewModel.CreateNewBlankTab(); break;
            case "open_files": await OpenFilesForAiAsync(); break;
            case "close_active_pdf": ViewModel.CloseTab(ViewModel.ActiveTab!); break;
            case "insert_first_page_from_pdf": await ViewModel.InsertFirstPageFromPdfAsync(); break;
            case "convert_word_to_pdf": await ViewModel.ConvertWordToPdfAsync(); break;
            case "convert_excel_to_pdf": await ViewModel.ConvertExcelToPdfAsync(); break;
            case "convert_powerpoint_to_pdf": await ViewModel.ConvertPowerPointToPdfAsync(); break;
            case "convert_images_to_pdf": await ViewModel.ConvertImagesToPdfAsync(); break;
            case "export_jpeg": await ViewModel.ConvertPdfToImagesAsync(ExportImageFormat.Jpg); break;
            case "export_png": await ViewModel.ConvertPdfToImagesAsync(ExportImageFormat.Png); break;
            case "protect_pdf": await ProtectPdfAsync(); break;
            case "replace_selected_image": ViewModel.ReplaceSelectedAnnotationImage(); break;
            case "reload_form_fields": ShowWorkspace("Forms"); await ViewModel.LoadFormFieldsAsync(); break;
            case "apply_form_changes": await ViewModel.ApplyFormFieldsAsync(); break;
            case "search_pdf":
                if (plan.Arguments.TryGetValue("query", out var searchValue) && searchValue.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    ViewModel.ActiveTab!.SearchQuery = searchValue.GetString() ?? string.Empty;
                    await ViewModel.ExecuteSearchAsync();
                }
                break;
            case "clear_search": ViewModel.ClearSearch(); break;
            case "format_selected_text":
                ApplyAiTextFormattingFromPlan(plan.Arguments);
                break;
            default:
                AddAiChatMessage("Assistant", "Yeh action is version ke registered tool set mein nahi hai; koi action perform nahi hua.");
                return;
        }
        AddAiChatMessage("Assistant", "Tool action dispatch ho gaya. PDF par result check karein; zaroorat par Undo use karein.");
    }

    private void ApplyAiTextFormattingFromPlan(Dictionary<string, System.Text.Json.JsonElement> args)
    {
        var selected = ViewModel.ActiveTab?.SelectedAnnotation;
        if (selected is null || !selected.IsTextType)
        {
            AddAiChatMessage("Assistant", "Pehle Edit Content tool mein PDF ka text select karein. Phir formatting request dobara dein.");
            return;
        }

        string? family = args.TryGetValue("fontFamily", out var familyValue) && familyValue.ValueKind == System.Text.Json.JsonValueKind.String
            ? familyValue.GetString() : null;
        if (!string.IsNullOrWhiteSpace(family))
        {
            var installed = Fonts.SystemFontFamilies.Select(font => font.Source)
                .FirstOrDefault(name => name.Equals(family, StringComparison.OrdinalIgnoreCase));
            if (installed is null)
            {
                AddAiChatMessage("Assistant", $"'{family}' font is not installed on this PC. No formatting was applied.");
                return;
            }
            family = installed;
        }

        double? size = null;
        if (args.TryGetValue("size", out var sizeValue) && sizeValue.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            size = sizeValue.GetDouble();
            if (size is < 6 or > 144)
            {
                AddAiChatMessage("Assistant", "Font size 6 se 144 points ke darmiyan honi chahiye.");
                return;
            }
        }

        string? color = args.TryGetValue("color", out var colorValue) && colorValue.ValueKind == System.Text.Json.JsonValueKind.String
            ? colorValue.GetString() : null;
        if (!string.IsNullOrWhiteSpace(color) && !Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$"))
        {
            AddAiChatMessage("Assistant", "Color valid #RRGGBB hex format mein nahi tha; formatting apply nahi hui.");
            return;
        }

        bool bold = args.TryGetValue("bold", out var boldValue) && boldValue.ValueKind == System.Text.Json.JsonValueKind.True;
        bool italic = args.TryGetValue("italic", out var italicValue) && italicValue.ValueKind == System.Text.Json.JsonValueKind.True;
        if (family is null && size is null && color is null &&
            !args.ContainsKey("bold") && !args.ContainsKey("italic"))
        {
            AddAiChatMessage("Assistant", "Formatting ke liye fontFamily, size, bold, italic ya color mein se koi property specify nahi hui.");
            return;
        }

        if (MessageBox.Show("Selected PDF text par AI ki suggested formatting apply karein?",
                "Confirm text formatting", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            AddAiChatMessage("Assistant", "Formatting cancel kar di.");
            return;
        }

        ViewModel.PushUndoSnapshot();
        if (family is not null) selected.FontFamily = family;
        if (size.HasValue) selected.FontSize = size.Value;
        if (args.ContainsKey("bold")) selected.IsBold = bold;
        if (args.ContainsKey("italic")) selected.IsItalic = italic;
        if (color is not null) selected.ColorHex = color.ToUpperInvariant();
        ViewModel.ActiveTab!.IsDirty = true;
    }

    private void ApplyAiTextFormatting(string command)
    {
        var selected = ViewModel.ActiveTab?.SelectedAnnotation;
        if (selected is null || !selected.IsTextType)
        {
            AddAiChatMessage("Assistant", "Pehle PDF mein Edit Content tool se text select karein. Phir font, size, bold, italic ya colour ka command dein.");
            return;
        }

        var sizeMatch = Regex.Match(command, @"(?:font\s*(?:size)?|size|فونٹ\s*سائز|سائز)\s*(\d{1,3})");
        bool wantsSize = command.Contains("font") || command.Contains("fount") || command.Contains("size") || command.Contains("فونٹ") || command.Contains("سائز");
        var familyMatch = Regex.Match(command, @"(?:font\s*(?:family|name)?|fount\s*(?:family|name)?)\s+([a-z][a-z0-9 ]{1,30})", RegexOptions.IgnoreCase);
        string requestedFamily = familyMatch.Success ? familyMatch.Groups[1].Value.Trim() : string.Empty;
        requestedFamily = Regex.Replace(requestedFamily, @"\s+(?:kar\s+do|set\s+it|change\s+it|please)$", string.Empty, RegexOptions.IgnoreCase).Trim();
        if (requestedFamily.Equals("size", StringComparison.OrdinalIgnoreCase) ||
            requestedFamily.Equals("bold", StringComparison.OrdinalIgnoreCase) ||
            requestedFamily.Equals("italic", StringComparison.OrdinalIgnoreCase))
            requestedFamily = string.Empty;
        bool wantsFamily = requestedFamily.Length > 0;
        if (wantsSize && !sizeMatch.Success)
        {
            AddAiChatMessage("Assistant", "Font size kitna rakhna hai? Misal: font size 18 kar do.");
            return;
        }

        if (MessageBox.Show(
                "Apply the requested formatting to the selected PDF text?",
                "Virtual AI — Confirm Formatting",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            AddAiChatMessage("Assistant", "Formatting cancel kar di.");
            return;
        }

        string? installedFamily = wantsFamily
            ? Fonts.SystemFontFamilies.Select(font => font.Source)
                .FirstOrDefault(name => name.Equals(requestedFamily, StringComparison.OrdinalIgnoreCase))
            : null;
        if (wantsFamily && installedFamily is null)
        {
            AddAiChatMessage("Assistant", $"'{requestedFamily}' font is not installed. Use a font installed on this Windows PC.");
            return;
        }

        ViewModel.PushUndoSnapshot();
        if (wantsFamily && installedFamily is not null) selected.FontFamily = installedFamily;
        if (wantsSize && double.TryParse(sizeMatch.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out double size))
            selected.FontSize = Math.Clamp(size, 6, 144);
        if (command.Contains("bold") || command.Contains("موٹا")) selected.IsBold = true;
        if (command.Contains("italic") || command.Contains("ترچھا")) selected.IsItalic = true;

        var colorMatch = Regex.Match(command, @"#([0-9a-f]{6})", RegexOptions.IgnoreCase);
        if (colorMatch.Success) selected.ColorHex = "#" + colorMatch.Groups[1].Value.ToUpperInvariant();
        else if (command.Contains("red") || command.Contains("laal") || command.Contains("لال")) selected.ColorHex = "#DC2626";
        else if (command.Contains("blue") || command.Contains("neela") || command.Contains("نیلا")) selected.ColorHex = "#2563EB";
        else if (command.Contains("black") || command.Contains("kala") || command.Contains("کالا")) selected.ColorHex = "#111827";
        else if (command.Contains("green") || command.Contains("hara") || command.Contains("سبز")) selected.ColorHex = "#059669";

        ViewModel.ActiveTab!.IsDirty = true;
        AddAiChatMessage("Assistant", "Selected text ki formatting update kar di. PDF par result check karein; zaroorat ho to Undo use karein.");
    }

    // Canvas events
    private void PageCanvas_AnnotationCreated(PdfPageViewModel page, PageAnnotation ann)
    {
        ViewModel.AddAnnotationWithUndo(page, ann);
        if (ViewModel.ActiveTool is not (ToolMode.EditContent or ToolMode.SelectImage))
        {
            if (_isPdfEditMode) ToolSelectText.IsChecked = true;
            else ToolSelect.IsChecked = true;
        }
        if (!ann.IsNativePdfTextEdit) UpdateTextContextToolbar();
    }

    private void AlignText_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string alignStr } &&
            Enum.TryParse<TextAlignMode>(alignStr, out var align) &&
            ViewModel.ActiveTab?.SelectedAnnotation is { IsTextType: true } sel)
        {
            ViewModel.PushUndoSnapshot();
            sel.TextAlign = align;
        }
    }

    private void NativeTextFormat_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab?.SelectedAnnotation is not { IsNativePdfTextEdit: true } ann) return;
        var canvas = FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl)
            .FirstOrDefault(candidate => candidate.DataContext is PdfPageViewModel page &&
                page.PageIndex == ann.PageIndex && ReferenceEquals(candidate.SelectedAnnotation, ann));
        // Formatting fields are part of the same temporary inline session. Commit that session
        // once here instead of independently baking the same native object on every LostFocus.
        canvas?.CommitInlineTextEdit();
    }

    private void NativeTextFormat_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    private void PageCanvas_AnnotationSelected(PageAnnotation ann)
    {
        if (ViewModel.ActiveTab is not null)
            ViewModel.ActiveTab.SelectedAnnotation = ann;
        if (ann is null || !ann.IsNativePdfTextEdit || ViewModel.ActiveTool != ToolMode.EditContent)
            UpdateTextContextToolbar();
    }

    private void PageCanvas_InlineTextEditorFocused(PageAnnotation ann)
    {
        if (ReferenceEquals(ViewModel.ActiveTab?.SelectedAnnotation, ann))
            UpdateTextContextToolbar();
    }

    private void PageCanvas_AnnotationChanged(PageAnnotation ann)
    {
        var canvas = FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl)
            .FirstOrDefault(candidate => candidate.DataContext is PdfPageViewModel page &&
                page.PageIndex == ann.PageIndex && ReferenceEquals(candidate.SelectedAnnotation, ann));
        var page = canvas?.DataContext as PdfPageViewModel;
        var ownerTab = page is null
            ? ViewModel.ActiveTab
            : ViewModel.Tabs.FirstOrDefault(tab => tab.Pages.Contains(page));
        if (ownerTab is not null && ann.IsNativePdfTextEdit)
            ViewModel.PushNativeTextEditUndoSnapshot(ownerTab, ann);
        _pendingCanvasChange = CommitCanvasChangeAsync(ownerTab, ann);
    }

    private async Task CommitCanvasChangeAsync(PdfDocumentTab? ownerTab, PageAnnotation ann)
    {
        if (ownerTab is null) return;
        await _pendingCanvasChange;
        await ViewModel.RecordAnnotationChangeAsync(ownerTab, ann);
    }
    private void PageCanvas_ImagePlacementRequested(PdfPageViewModel page, Point pos) => ViewModel.PlaceImageAt(page, pos);
    private void PageCanvas_SignaturePlacementRequested(PdfPageViewModel page, Point pos) => ViewModel.PlaceSignatureAt(page, pos);

    private void PageCanvas_PageFocused(PdfPageViewModel page)
    {
        if (ViewModel.ActiveTab is not null)
            ViewModel.ActiveTab.CurrentPageIndex = page.PageIndex;
    }

    private void ReplaceSelectedImage_Click(object sender, RoutedEventArgs e) => ViewModel.ReplaceSelectedAnnotationImage();
    private void DeleteSelectedAnnotation_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.DeleteSelectedAnnotation();
        UpdateTextContextToolbar();
    }

    // Search
    private async void Find_Click(object sender, RoutedEventArgs e) => await ViewModel.ExecuteSearchAsync();

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await ViewModel.ExecuteSearchAsync();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => ViewModel.ClearSearch();

    private void SearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: SearchResultItem item } && ViewModel.ActiveTab is not null)
        {
            ViewModel.ActiveTab.CurrentPageIndex = item.PageIndex;
            ScrollToPage(item.PageIndex);
        }
    }

    // Navigation & Zoom
    private void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThumbnailList.SelectedIndex >= 0)
            ScrollToPage(ThumbnailList.SelectedIndex);
    }

    private List<int> GetOrganizerSelectedPageIndices()
    {
        return OrganizerPageList.SelectedItems.Cast<PdfPageViewModel>()
            .Select(page => page.PageIndex).Distinct().Order().ToList();
    }

    private async void RotateSelectedPagesLeft_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RotatePagesAsync(GetOrganizerSelectedPageIndices(), -90);

    private async void RotateSelectedPagesRight_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RotatePagesAsync(GetOrganizerSelectedPageIndices(), 90);

    private async void DeleteSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.DeletePagesAsync(GetOrganizerSelectedPageIndices());

    private async void ExtractSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ExtractPagesByIndicesAsync(GetOrganizerSelectedPageIndices());

    private async void DuplicatePage_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.DuplicateCurrentPageAsync();

    private async void InsertPageFromPdf_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.InsertFirstPageFromPdfAsync();

    private async void InsertPdfBeforePage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int pageIndex })
            await ViewModel.InsertPdfAtIndexAsync(pageIndex);
    }

    private async void InsertPdfAfterPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int pageIndex })
            await ViewModel.InsertPdfAtIndexAsync(pageIndex + 1);
    }

    private async void ReplacePageFromPdf_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ReplaceCurrentPageFromPdfAsync();

    private void CombineQueue_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _combineQueueDragStart = e.GetPosition(null);
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        _draggedCombineFile = item?.DataContext as CombineFileItem;
    }

    private void CombineQueue_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedCombineFile is null)
            return;

        var difference = _combineQueueDragStart - e.GetPosition(null);
        if (Math.Abs(difference.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(CombineQueueList, _draggedCombineFile, DragDropEffects.Move);
            _draggedCombineFile = null;
        }
    }

    private void CombineQueue_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(CombineFileItem))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void CombineQueue_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(CombineFileItem)))
            return;

        var source = e.Data.GetData(typeof(CombineFileItem)) as CombineFileItem;
        var targetItem = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (source is not null && targetItem?.DataContext is CombineFileItem target)
            ViewModel.ReorderCombineFile(source, target);
    }

    private void AddPdfsToCombine_Click(object sender, RoutedEventArgs e) =>
        ViewModel.AddPdfsToCombine();

    private void RemoveCombineFile_Click(object sender, RoutedEventArgs e) =>
        ViewModel.RemoveSelectedCombineFile();

    private void MoveCombineFileUp_Click(object sender, RoutedEventArgs e) =>
        ViewModel.MoveSelectedCombineFile(-1);

    private void MoveCombineFileDown_Click(object sender, RoutedEventArgs e) =>
        ViewModel.MoveSelectedCombineFile(1);

    private void ClearCombineQueue_Click(object sender, RoutedEventArgs e) =>
        ViewModel.ClearCombineQueue();

    private async void MergeQueueToNew_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.MergeQueuedPdfsAsync(appendToCurrent: false);

    private async void AppendQueueToCurrent_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.MergeQueuedPdfsAsync(appendToCurrent: true);

    private async void ReloadFormFields_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.FormFields.Any(field => field.IsModified))
        {
            var choice = MessageBox.Show(
                "There are unapplied form changes. Choose Yes to apply them, No to discard them, or Cancel to keep editing.",
                "Reload Form Fields",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);
            if (choice == MessageBoxResult.Cancel) return;

            if (choice == MessageBoxResult.Yes)
            {
                await ViewModel.ApplyFormFieldsAsync();
                if (ViewModel.FormFields.Any(field => field.IsModified))
                    return;
            }
        }

        await ViewModel.LoadFormFieldsAsync();
    }

    private async void ApplyFormFields_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ApplyFormFieldsAsync();

    private async void SaveFormPdf_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.FormFields.Any(field => field.IsModified))
        {
            await ViewModel.ApplyFormFieldsAsync();
            if (ViewModel.FormFields.Any(field => field.IsModified))
                return;
        }

        await SaveAfterInlineCommitAsync();
    }

    private void OrganizerPageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OrganizerPageList.SelectedItem is PdfPageViewModel page && ViewModel.ActiveTab is not null)
        {
            ViewModel.ActiveTab.CurrentPageIndex = page.PageIndex;
            int selectedCount = OrganizerPageList.SelectedItems.Count;
            OrganizerSelectionText.Text = selectedCount > 1
                ? $"{selectedCount} pages selected — current page {page.PageIndex + 1} of {ViewModel.ActiveTab.PageCount}"
                : $"Selected Page {page.PageIndex + 1} of {ViewModel.ActiveTab.PageCount}";
        }
    }

    private void ScrollToPage(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= PagesItemsControl.Items.Count) return;
        if (PagesItemsControl.ItemContainerGenerator.ContainerFromIndex(pageIndex) is FrameworkElement container)
            container.BringIntoView();
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null || ViewModel.ActiveTab.CurrentPageIndex <= 0) return;
        ViewModel.ActiveTab.CurrentPageIndex--;
        ScrollToPage(ViewModel.ActiveTab.CurrentPageIndex);
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null || ViewModel.ActiveTab.CurrentPageIndex >= ViewModel.ActiveTab.PageCount - 1) return;
        ViewModel.ActiveTab.CurrentPageIndex++;
        ScrollToPage(ViewModel.ActiveTab.CurrentPageIndex);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not null) ViewModel.ActiveTab.Zoom += 0.15;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not null) ViewModel.ActiveTab.Zoom -= 0.15;
    }

    private void PdfPageCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not { Pages.Count: > 0 } tab || _autoFitDocumentIds.Contains(tab.Id))
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ViewModel.ActiveTab != tab || tab.Pages.Count == 0) return;
            var firstPage = tab.Pages[0];
            double availableWidth = PageScrollViewer.ViewportWidth - 64;
            double availableHeight = PageScrollViewer.ViewportHeight - 64;
            if (availableWidth <= 0 || availableHeight <= 0 ||
                firstPage.WidthPt <= 0 || firstPage.HeightPt <= 0)
                return;

            double fitScale = Math.Min(
                availableWidth / firstPage.WidthPt,
                availableHeight / firstPage.HeightPt);
            if (!double.IsFinite(fitScale) || fitScale <= 0) return;
            tab.Zoom = Math.Clamp(fitScale, 0.05, 3.0);
            _autoFitDocumentIds.Add(tab.Id);
        }));
    }

    private void FitPage_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not { Pages.Count: > 0 } tab) return;
        var page = tab.Pages[Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1)];
        double availableWidth = PageScrollViewer.ViewportWidth - 64;
        double availableHeight = PageScrollViewer.ViewportHeight - 64;
        if (availableWidth <= 0 || availableHeight <= 0 || page.WidthPt <= 0 || page.HeightPt <= 0)
            return;

        tab.Zoom = Math.Clamp(Math.Min(
            availableWidth / page.WidthPt,
            availableHeight / page.HeightPt), 0.05, 3.0);
    }

    private void FitWidth_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null || ViewModel.ActiveTab.Pages.Count == 0) return;
        double avail = Math.Max(300, PageScrollViewer.ViewportWidth - 64);
        double pageW = ViewModel.ActiveTab.Pages[ViewModel.ActiveTab.CurrentPageIndex].WidthPt;
        ViewModel.ActiveTab.Zoom = Math.Clamp(avail / Math.Max(100, pageW), 0.05, 3.0);
    }

    private void PageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && ViewModel.ActiveTab is not null)
        {
            ViewModel.ActiveTab.Zoom += e.Delta > 0 ? 0.10 : -0.10;
            e.Handled = true;
        }
    }

    // Drag-and-drop Thumbnail Page Reordering
    private void Thumb_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _thumbDragStart = e.GetPosition(null);
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        _draggedPage = item?.DataContext as PdfPageViewModel;
    }

    private void Thumb_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedPage is null) return;
        var diff = _thumbDragStart - e.GetPosition(null);
        if (Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var sourceList = sender as UIElement ?? ThumbnailList;
            DragDrop.DoDragDrop(sourceList, _draggedPage, DragDropEffects.Move);
            _draggedPage = null;
        }
    }

    private async void Thumb_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(PdfPageViewModel))) return;
        var sourcePage = (PdfPageViewModel)e.Data.GetData(typeof(PdfPageViewModel));
        var targetItem = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (targetItem?.DataContext is PdfPageViewModel targetPage && sourcePage.PageIndex != targetPage.PageIndex)
            await ViewModel.ReorderPageAsync(sourcePage.PageIndex, targetPage.PageIndex);
    }

    // File Drag-and-drop onto Window
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            await ViewModel.OpenExternalFilesAsync(files);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}

public sealed class TabActiveConverter : IMultiValueConverter
{
    public static TabActiveConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
