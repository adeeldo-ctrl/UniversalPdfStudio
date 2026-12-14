using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using UniversalPdfStudio.Dialogs;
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

    private bool _isSpacePanKeyDown;
    private bool _isSpacePanning;
    private Point _spacePanStart;
    private double _spacePanHorizontalOffset;
    private double _spacePanVerticalOffset;

    private Point _thumbDragStart;
    private List<int> _draggedPageIndices = [];
    private Border? _thumbDragSourceCard;
    private ListBox? _organizerDragHost;
    private AdornerLayer? _organizerAdornerLayer;
    private OrganizerPageDragAdorner? _organizerDragAdorner;
    private ListBoxItem? _organizerDropTarget;
    private Point _combineQueueDragStart;
    private CombineFileItem? _draggedCombineFile;
    private Task _pendingCanvasChange = Task.CompletedTask;
    private readonly HashSet<string> _nativeGestureUndoSnapshotIds = new(StringComparer.Ordinal);
    private bool _isPdfEditMode;
    private bool _allowWindowClose;
    private bool _isHandlingWindowClose;
    private bool _isPreparingPdfEdit;
    private bool _isLeftSidebarVisible = false;
    private bool _isInspectorVisible = false;
    private readonly Dictionary<Expander, bool> _sidebarExpanderStatesBeforeSearch = new();
    private bool _isSidebarSearchExpansionApplied;
    private readonly HashSet<string> _autoFitDocumentIds = new(StringComparer.Ordinal);
    private bool _pageRenderRefreshPending;
    private ScrollViewer? _pageScrollViewer;
    private ScrollViewer? PageScrollViewer => _pageScrollViewer;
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
        DataContext = ViewModel;
        // Start with document navigation and properties collapsed so the PDF canvas gets maximum space.
        LeftSidebarPanel.Visibility = Visibility.Collapsed;
        LeftSidebarPanel.Width = 0;
        LeftSidebarSplitter.Visibility = Visibility.Collapsed;
        InspectorPanel.Visibility = Visibility.Collapsed;
        InspectorPanel.Width = 0;
        InspectorSplitter.Visibility = Visibility.Collapsed;
        UpdatePanelToggleButtons();
        NavViewPdf.IsChecked = true;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveTool))
            {
                // Keep all page canvases alive throughout the dedicated Edit PDF
                // session; restore recycling only after inline edits are committed.
                if (_isPdfEditMode)
                {
                    VirtualizingPanel.SetIsVirtualizing(PagesItemsControl, false);
                    PagesItemsControl.UpdateLayout();
                }
                else
                {
                    _ = RestorePageVirtualizationAfterEditAsync();
                }
                QueueVisiblePageRenderRefresh();
            }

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

    private async Task<bool> ResolvePendingFormChangesAsync()
    {
        if (FormsWorkspacePanel?.Visibility != Visibility.Visible ||
            !ViewModel.FormFields.Any(field => field.IsModified))
            return true;

        var choice = MessageBox.Show(
            "There are unapplied form changes. Choose Yes to apply them to the active PDF, No to discard them, or Cancel to keep working.",
            "Unapplied Form Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (choice == MessageBoxResult.Cancel)
            return false;

        if (choice == MessageBoxResult.No)
        {
            await ViewModel.LoadFormFieldsAsync();
            return !ViewModel.FormFields.Any(field => field.IsModified);
        }

        await ViewModel.ApplyFormFieldsAsync();
        return !ViewModel.FormFields.Any(field => field.IsModified);
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowWindowClose) return;

        // Pause the native close until every open document has passed the same
        // Save / Don't Save / Cancel decision.
        e.Cancel = true;
        if (_isHandlingWindowClose) return;
        _isHandlingWindowClose = true;

        try
        {
            if (!await ResolvePendingFormChangesAsync())
            {
                ViewModel.StatusMessage = "Close cancelled because there are unapplied form changes.";
                return;
            }

            // Leaving Edit PDF through the window's native X must use the same
            // Save / Discard / Continue Editing decision as Escape and the Exit
            // button. Otherwise the generic dirty-tab prompt could bypass the
            // edit-session-specific discard/commit lifecycle.
            if (_isPdfEditMode)
            {
                await RequestExitPdfEditingAsync();
                if (_isPdfEditMode)
                {
                    ViewModel.StatusMessage = "Close cancelled. Finish the Edit PDF save/discard decision first.";
                    return;
                }
            }

            foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
                canvas.CommitInlineTextEdit();
            await _pendingCanvasChange;

            foreach (var tab in ViewModel.Tabs.ToList())
            {
                if (!tab.IsDirty) continue;

                var choice = MessageBox.Show(
                    $"Save changes to \"{tab.DisplayName}\" before closing PDF EDITOR?",
                    "Unsaved Changes",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Cancel)
                {
                    ViewModel.ActiveTab = tab;
                    ViewModel.StatusMessage = "Close cancelled. Your open PDFs are still available.";
                    return;
                }

                if (choice == MessageBoxResult.Yes)
                {
                    ViewModel.ActiveTab = tab;
                    if (!ViewModel.SaveActiveDocument())
                    {
                        ViewModel.StatusMessage = "Close cancelled because the PDF could not be saved.";
                        return;
                    }
                }
            }

            _allowWindowClose = true;
            Close();
        }
        finally
        {
            _isHandlingWindowClose = false;
        }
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

    private void BatchProcess_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UniversalPdfStudio.Dialogs.BatchProcessDialog { Owner = this };
        dialog.ShowDialog();
    }

    private bool _isAppNavigationCollapsed;
    private bool _reduceMotion;

    private async void WorkspaceNavigation_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton item || item.Tag is not string workspace) return;

        // A previous sidebar search must not leave the rest of navigation hidden
        // after the user opens a result. Restore the complete navigation immediately.
        if (SidebarSearchBox is not null && !string.IsNullOrWhiteSpace(SidebarSearchBox.Text))
            SidebarSearchBox.Clear();

        if (workspace != "Forms" && !await ResolvePendingFormChangesAsync())
        {
            NavForms.IsChecked = true;
            return;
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
        if (workspace == "Compare")
        {
            ShowLandingWorkspace(workspace);
            return;
        }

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

            // Keep Organize Pages as its dedicated thumbnail-grid workspace.
            // Showing the normal document viewer here was an accidental regression.
            DocumentWorkspaceGrid.Visibility = Visibility.Collapsed;
            WorkspaceLandingPanel.Visibility = Visibility.Collapsed;
            FormsWorkspacePanel.Visibility = Visibility.Collapsed;
            CombineFilesPanel.Visibility = Visibility.Collapsed;
            OrganizePagesPanel.Visibility = Visibility.Visible;
            NormalActionRibbon.Visibility = Visibility.Collapsed;
            EditPdfRibbon.Visibility = Visibility.Collapsed;

            if (ViewModel.ActiveTab is null)
            {
                ViewModel.StatusMessage = "Open a PDF to organize its pages.";
                OrganizerSelectionText.Text = "Open a PDF to display its page thumbnails.";
            }
            else
            {
                ViewModel.StatusMessage = $"Organize Pages — {ViewModel.ActiveTab.PageCount} pages. Drag thumbnails to reorder; use + before/after to insert another PDF at that position.";
                OrganizerSelectionText.Text = $"Select a page — {ViewModel.ActiveTab.PageCount} pages";
            }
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
        SetEditPdfCommandRowVisibility(Visibility.Collapsed);
        SetExitEditSidebarButtonVisibility(_isPdfEditMode ? Visibility.Visible : Visibility.Collapsed);
    }

    private void ShowLandingWorkspace(string workspace)
    {
        DocumentWorkspaceGrid.Visibility = Visibility.Collapsed;
        OrganizePagesPanel.Visibility = Visibility.Collapsed;
        FormsWorkspacePanel.Visibility = Visibility.Collapsed;
        CombineFilesPanel.Visibility = Visibility.Collapsed;
        WorkspaceLandingPanel.Visibility = Visibility.Visible;
        WorkspaceLandingPanel.BeginAnimation(OpacityProperty, null);
        if (_reduceMotion)
        {
            WorkspaceLandingPanel.Opacity = 1;
        }
        else
        {
            WorkspaceLandingPanel.Opacity = 0;
            WorkspaceLandingPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        NormalActionRibbon.Visibility = Visibility.Collapsed;
        EditPdfRibbon.Visibility = Visibility.Collapsed;
        WorkspaceCardsPanel.Children.Clear();

        WorkspaceTitleText.Text = workspace;
        HomeDashboardFilterPanel.Visibility = workspace == "Home" ? Visibility.Visible : Visibility.Collapsed;
        HomeActivityPanel.Visibility = workspace == "Home" ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceSubtitleText.Text = workspace switch
        {
            "Home" => "Open a document or jump straight into a PDF task.",
            "Export & Convert" or "Export PDF" => "Convert PDF pages to editable Office files or high-quality images, and create PDFs from supported files.",
            "Compare" => "Select two PDF files and review their differences side by side.",
            "Comment & Review" => "Add review markups and move between annotated PDF content.",
            "Accessibility" => "Keyboard-first navigation, readable viewing controls, and practical shortcuts.",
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
            case "All Tools":
                AddWorkspaceCard("✎", "Edit PDF", "Change existing text and objects or add new content.", "Edit PDF", (_, _) => NavEditPdf.IsChecked = true);
                AddWorkspaceCard("⇄", "Export & Convert", "Move between PDF, Office, and image formats.", "Browse formats", (_, _) => NavExportConvert.IsChecked = true);
                AddWorkspaceCard("▦", "Organize Pages", "Reorder, rotate, crop, insert, extract, and split pages.", "Organize pages", (_, _) => NavOrganizePages.IsChecked = true);
                AddWorkspaceCard("▧", "Create / Combine PDF", "Create a blank PDF, convert files, or merge documents.", "Create PDF", (_, _) => NavCreatePdf.IsChecked = true);
                AddWorkspaceCard("⌕", "Scan & OCR", "Recognize scanned text and make documents searchable.", "Open OCR", (_, _) => NavScanOcr.IsChecked = true);
                AddWorkspaceCard("⇆", "Compare PDFs", "Review differences between two PDF versions.", "Compare", (_, _) => NavCompare.IsChecked = true);
                AddWorkspaceCard("▤", "Comment & Review", "Highlight content and find text for document review.", "Review tools", (_, _) => NavReview.IsChecked = true);
                AddWorkspaceCard("✍", "Sign PDF", "Create and place a visual signature.", "Sign PDF", (_, _) => NavSignPdf.IsChecked = true);
                AddWorkspaceCard("◇", "Protect PDF", "Apply password protection and document permissions.", "Protect PDF", (_, _) => NavProtectPdf.IsChecked = true);
                AddWorkspaceCard("☷", "Forms", "Detect, fill, and apply supported interactive form fields.", "Open forms", (_, _) => NavForms.IsChecked = true);
                AddWorkspaceCard("◌", "Compress PDF", "Reduce file size with the available optimization settings.", "Compress PDF", Compress_Click);
                AddWorkspaceCard("▨", "Watermarks", "Add or manage a text or image watermark.", "Watermark tools", Watermark_Click);
                AddWorkspaceCard("#", "Page Numbers", "Add page numbers and Bates-style labels.", "Page numbering", PageNumbers_Click);
                AddWorkspaceCard("ⓘ", "Document Metadata", "Review and update title, author, subject, and document properties.", "Edit metadata", EditMetadata_Click);
                AddWorkspaceCard("▤", "Bookmarks", "Inspect and manage document bookmarks.", "Manage bookmarks", Bookmarks_Click);
                AddWorkspaceCard("📎", "Attachments", "View and manage embedded document attachments.", "Manage attachments", Attachments_Click);
                AddWorkspaceCard("▧", "Extract Images", "Save embedded images from the active PDF.", "Extract images", ExtractImages_Click);
                AddWorkspaceCard("▣", "Flatten PDF", "Create a flattened copy of annotations and form content.", "Flatten copy", FlattenAnnotations_Click);
                AddWorkspaceCard("▤", "Batch PDF Processing", "Rotate, number, watermark, or compress several PDFs in one run.", "Open batch tools", BatchProcess_Click);
                AddWorkspaceCard("◎", "Accessibility", "Keyboard shortcuts and comfortable viewing controls.", "Accessibility", (_, _) => NavAccessibility.IsChecked = true);
                break;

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
                            _ = OpenHomeFileAsync(capturedPath);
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
                    var recentCard = AddWorkspaceCard("PDF", System.IO.Path.GetFileName(capturedPath), GetFileMetadata(capturedPath),
                        "Open recent", (_, _) =>
                        {
                            _ = OpenHomeFileAsync(capturedPath);
                        },
                        "Pin", (_, _) =>
                        {
                            ViewModel.TogglePinnedFile(capturedPath);
                            ShowLandingWorkspace("Home");
                        });
                    var recentMenu = new ContextMenu();
                    recentCard.ContextMenu = recentMenu;
                    var revealRecent = new MenuItem { Header = "Show in folder" };
                    revealRecent.Click += (_, _) =>
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                                "explorer.exe", $"/select,\"{capturedPath}\"") { UseShellExecute = true });
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(this, "Could not open the file location.\n\n" + ex.Message,
                                "Show in folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    };
                    var removeRecent = new MenuItem { Header = "Remove from recent" };
                    removeRecent.Click += (_, _) =>
                    {
                        ViewModel.RemoveRecentFile(capturedPath);
                        ShowLandingWorkspace("Home");
                    };
                    recentMenu.Items.Add(revealRecent);
                    recentMenu.Items.Add(removeRecent);
                }
                if (!hasMatchingDocuments)
                {
                    bool hasSavedEntries = ViewModel.PinnedFiles.Any() || ViewModel.RecentFiles.Any();
                    AddWorkspaceCard(
                        "⌕",
                        hasSavedEntries ? "No matching documents" : "Your Home is ready",
                        hasSavedEntries
                            ? "No pinned or recent files match this filter. Change the file-type filter or browse for a document."
                            : "Open a PDF or supported Office/image file. Your recent documents will appear here for quick access.",
                        "Browse files",
                        Open_Click);
                }
                break;

            case "Export & Convert":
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

            case "Compare":
                AddWorkspaceCard("⇆", "Compare two PDFs", "Choose an original and a revised PDF to inspect differences using the comparison view.", "Choose PDFs", ComparePdfs_Click);
                break;

            case "Comment & Review":
                AddWorkspaceCard("▨", "Highlight content", "Mark important text or page areas for review.", "Start highlighting", StartHighlightReview_Click);
                AddWorkspaceCard("▤", "Sticky note", "Place a review note on the current page.", "Add a note", (_, _) => StartReviewTool(ToolStickyNote));
                AddWorkspaceCard("✎", "Freehand drawing", "Add a freehand review mark or sketch.", "Draw on page", (_, _) => StartReviewTool(ToolInk));
                AddWorkspaceCard("★", "Stamp", "Place a review stamp on the active page.", "Add stamp", (_, _) => StartReviewTool(ToolStamp));
                AddWorkspaceCard("⇆", "Compare revisions", "Review changes between two versions of a PDF.", "Compare PDFs", ComparePdfs_Click);
                AddWorkspaceCard("⌕", "Find review text", "Search for words or phrases in the open document.", "Find in PDF", FocusSearch_Click);
                break;

            case "Accessibility":
                AddWorkspaceCard("⌨", "Keyboard shortcuts", "View the main shortcuts for opening, saving, editing, finding, and navigating PDFs.", "View shortcuts", ShowKeyboardShortcuts_Click);
                AddWorkspaceCard("◉", "Fit page to window", "Use a comfortable page scale without changing the PDF content.", "Fit page", FitPage_Click);
                AddWorkspaceCard("◐", "Display theme", "Switch between the available light/hybrid and dark display themes.", "Toggle theme", ToggleTheme_Click);
                AddWorkspaceCard("◌", "Reduce motion", _reduceMotion ? "Reduced motion is enabled for navigation and workspace transitions." : "Turn off decorative workspace and sidebar transitions.", _reduceMotion ? "Enable motion" : "Reduce motion", ToggleReducedMotion_Click);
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
            if (!info.Exists)
                return $"File unavailable · {path}\nIt may have been moved or deleted. Remove it from Home if no longer needed.";

            string fileType = info.Extension.TrimStart('.').ToUpperInvariant();
            double sizeKb = info.Length / 1024d;
            return $"{fileType} · {sizeKb:N0} KB · Modified {info.LastWriteTime:dd MMM yyyy}\n{info.DirectoryName}\n{ViewModel.GetLastOpenedLabel(path)}";
        }
        catch
        {
            return $"File details unavailable\n{path}";
        }
    }

    private async Task OpenHomeFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this,
                $"This file is no longer available at its saved location:\n\n{path}\n\nYou can remove the stale entry from Home without deleting any file.",
                "File not found", MessageBoxButton.OK, MessageBoxImage.Information);
            ViewModel.StatusMessage = "The recent or pinned file is missing. Its Home entry was kept unchanged.";
            return;
        }

        NavViewPdf.IsChecked = true;
        await ViewModel.OpenExternalFilesAsync(new[] { path });
    }

    private Border AddWorkspaceCard(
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
            MinHeight = 196,
            Margin = new Thickness(0, 0, 16, 16),
            Padding = new Thickness(16),
            Background = (Brush)FindResource("BgSecondaryBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            SnapsToDevicePixels = true
        };

        var content = new StackPanel();
        card.ToolTip = $"{title}\n{description}";
        System.Windows.Automation.AutomationProperties.SetName(card, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(card, description);
        var cardTransform = new TranslateTransform();
        card.RenderTransform = cardTransform;
        card.MouseEnter += (_, _) =>
        {
            card.BorderBrush = (Brush)FindResource("AccentBrush");
            if (!_reduceMotion)
                cardTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -2, TimeSpan.FromMilliseconds(110))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
        };
        card.MouseLeave += (_, _) =>
        {
            card.BorderBrush = (Brush)FindResource("BorderBrush");
            cardTransform.BeginAnimation(TranslateTransform.YProperty, null);
            cardTransform.Y = 0;
        };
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
        return card;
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
            await AtomicFileWriter.WriteAllBytesAsync(saveDialog.FileName, protectedBytes);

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

    private void SidebarSearch_TextChanged(object sender, TextChangedEventArgs e) =>
        ApplySidebarSearchFilter();

    private void ApplySidebarSearchFilter()
    {
        if (SidebarSearchBox is null || AppNavigationSidebar is null) return;
        if (_isAppNavigationCollapsed)
        {
            // Keep the compact rail fully navigable even if it was collapsed mid-search.
            if (_isSidebarSearchExpansionApplied)
            {
                foreach (var expander in FindVisualChildren<Expander>(AppNavigationSidebar))
                    if (_sidebarExpanderStatesBeforeSearch.TryGetValue(expander, out bool wasExpanded))
                        expander.IsExpanded = wasExpanded;
                _sidebarExpanderStatesBeforeSearch.Clear();
                _isSidebarSearchExpansionApplied = false;
            }
            foreach (var item in FindVisualChildren<RadioButton>(AppNavigationSidebar))
                item.Visibility = Visibility.Visible;
            foreach (var item in FindVisualChildren<Button>(AppNavigationSidebar))
                if (item.Content is string label && !label.StartsWith("☰", StringComparison.Ordinal))
                    item.Visibility = Visibility.Visible;
            if (SidebarSearchEmptyText is not null)
                SidebarSearchEmptyText.Visibility = Visibility.Collapsed;
            return;
        }

        string query = SidebarSearchBox.Text.Trim();
        bool isFiltering = !string.IsNullOrWhiteSpace(query);
        var expanders = FindVisualChildren<Expander>(AppNavigationSidebar).ToList();

        // Expand matching tool groups while searching, but remember and restore the
        // user's previous open/closed choices when the search is cleared.
        if (isFiltering && !_isSidebarSearchExpansionApplied)
        {
            _sidebarExpanderStatesBeforeSearch.Clear();
            foreach (var expander in expanders)
            {
                _sidebarExpanderStatesBeforeSearch[expander] = expander.IsExpanded;
                expander.IsExpanded = true;
            }
            _isSidebarSearchExpansionApplied = true;
        }
        else if (!isFiltering && _isSidebarSearchExpansionApplied)
        {
            foreach (var expander in expanders)
                if (_sidebarExpanderStatesBeforeSearch.TryGetValue(expander, out bool wasExpanded))
                    expander.IsExpanded = wasExpanded;
            _sidebarExpanderStatesBeforeSearch.Clear();
            _isSidebarSearchExpansionApplied = false;
        }

        foreach (var item in FindVisualChildren<RadioButton>(AppNavigationSidebar))
        {
            string label = item.Tag?.ToString() ?? string.Empty;
            string searchable = GetSidebarSearchTerms(label);
            item.Visibility = !isFiltering ||
                searchable.Contains(query, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        var toolButtons = FindVisualChildren<Button>(AppNavigationSidebar)
            .Where(item => item.Content is string label &&
                           !label.StartsWith("☰", StringComparison.Ordinal))
            .ToList();
        foreach (var item in toolButtons)
        {
            string label = (string)item.Content;
            item.Visibility = !isFiltering ||
                label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        // While filtering, remove category captions so matches form one clean result list.
        foreach (var heading in FindVisualChildren<TextBlock>(AppNavigationSidebar)
                     .Where(t => t.FontSize <= 10.5 && t.FontWeight == FontWeights.Bold))
            heading.Visibility = isFiltering ? Visibility.Collapsed : Visibility.Visible;

        bool hasRadioMatches = FindVisualChildren<RadioButton>(AppNavigationSidebar)
            .Any(item => item.Visibility == Visibility.Visible && item.IsEnabled);
        bool hasButtonMatches = toolButtons.Any(item =>
            item.Visibility == Visibility.Visible && item.IsEnabled);
        SidebarSearchEmptyText.Visibility = isFiltering && !hasRadioMatches && !hasButtonMatches
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string GetSidebarSearchTerms(string label) => label switch
    {
        "Export & Convert" => "Export Convert PDF Word Excel PowerPoint PPT JPEG JPG PNG image images Office",
        "Create PDF" => "Create PDF blank Word Excel PowerPoint images",
        "Combine Files" => "Combine merge join append PDF files",
        "Scan & OCR" => "Scan OCR recognize searchable scanned text",
        "Sign PDF" => "Sign signature certificate",
        "Protect PDF" => "Protect password encrypt permissions security",
        "Organize Pages" => "Organize pages reorder rotate crop insert delete extract split duplicate",
        "Comment & Review" => "Comment review highlight annotate notes markup",
        "Accessibility" => "Accessibility keyboard shortcuts fit page zoom readable",
        "Compare" => "Compare differences revisions two PDFs",
        "Forms" => "Forms fill fields form controls",
        "Edit PDF" => "Edit text objects images links move resize",
        "All Tools" => "All tools browse find features",
        _ => label
    };

    private void ToggleReducedMotion_Click(object sender, RoutedEventArgs e)
    {
        _reduceMotion = !_reduceMotion;
        ViewModel.StatusMessage = _reduceMotion
            ? "Reduced motion enabled for this session."
            : "Workspace animations enabled.";
        bool accessibilityAlreadyActive = NavAccessibility.IsChecked == true;
        NavAccessibility.IsChecked = true;
        // The Checked event performs the workspace transition when changing tabs.
        // Rebuild directly only when Accessibility was already selected.
        if (accessibilityAlreadyActive)
            ShowLandingWorkspace("Accessibility");
    }

    private void StartReviewTool(RadioButton tool)
    {
        if (ViewModel.ActiveTab is null)
        {
            ViewModel.OpenFilesDialog();
            return;
        }

        NavViewPdf.IsChecked = true;
        tool.IsChecked = true;
        ViewModel.StatusMessage = $"{tool.Tag ?? tool.Name} tool selected for document review.";
    }

    private void StartHighlightReview_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null)
        {
            ViewModel.OpenFilesDialog();
            return;
        }

        NavViewPdf.IsChecked = true;
        SideToolHighlight.IsChecked = true;
        ViewModel.StatusMessage = "Highlight tool selected — drag across text or page content to mark it for review.";
    }

    private void ShowKeyboardShortcuts_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "PDF EDITOR keyboard shortcuts\n\n" +
            "Ctrl + O    Open file\n" +
            "Ctrl + N    New blank PDF\n" +
            "Ctrl + S    Save\n" +
            "Ctrl + Shift + S    Save As\n" +
            "Ctrl + P    Print\n" +
            "Ctrl + Z / Ctrl + Y    Undo / Redo\n" +
            "Ctrl + F    Find in PDF\n" +
            "Ctrl + E    Enter Edit PDF\n" +
            "Escape    Finish/leave the current tool or workspace\n" +
            "Space + drag    Pan the page\n" +
            "Arrow keys    Nudge selected object; Shift + Arrow for larger steps",
            "Keyboard Shortcuts",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ToggleAppNavigation_Click(object sender, RoutedEventArgs e)
    {
        _isAppNavigationCollapsed = !_isAppNavigationCollapsed;
        AppNavigationSidebar.BeginAnimation(FrameworkElement.WidthProperty, null);
        if (_reduceMotion)
        {
            AppNavigationSidebar.Width = _isAppNavigationCollapsed ? 76 : 260;
        }
        else
        {
            AppNavigationSidebar.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(
                AppNavigationSidebar.ActualWidth,
                _isAppNavigationCollapsed ? 76 : 260,
                TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
        SidebarSearchBox.Visibility = _isAppNavigationCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarBrandDetails.Visibility = _isAppNavigationCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarBrandHeader.HorizontalAlignment = _isAppNavigationCollapsed
            ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SidebarBrandLogo.Margin = _isAppNavigationCollapsed
            ? new Thickness(0) : new Thickness(0, 0, 9, 0);
        SidebarQuickToolsPanel.Visibility = _isAppNavigationCollapsed
            ? Visibility.Collapsed : Visibility.Visible;
        foreach (var item in new[]
        {
            NavHome, NavAllTools, NavViewPdf, NavEditPdf, NavOrganizePages, NavExportConvert, NavCreatePdf,
            NavCombineFiles, NavScanOcr, NavSignPdf, NavProtectPdf, NavForms, NavSettings,
            NavCompare, NavReview, NavAccessibility,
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
                                        "PDF TOOLS" or "WORK WITH FILES" or "Edit & Annotate" or "PAGE ORGANIZATION" or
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

        ApplySidebarSearchFilter();

        if (sender is Button toggleButton)
        {
            toggleButton.Content = _isAppNavigationCollapsed ? "☰" : "☰  Collapse menu";
            toggleButton.HorizontalContentAlignment = _isAppNavigationCollapsed
                ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
    }


    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key != Key.Space) return;
        _isSpacePanKeyDown = false;
        if (_isSpacePanning)
        {
            _isSpacePanning = false;
            PageScrollViewer?.ReleaseMouseCapture();
            Mouse.OverrideCursor = null;
        }
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool hasTextFocus = IsTextEntryFocused(e);

        if (key == Key.Space && !hasTextFocus)
        {
            _isSpacePanKeyDown = true;
            return;
        }

        if (key == Key.Enter && ReferenceEquals(Keyboard.FocusedElement, SidebarSearchBox))
        {
            var firstMatch = FindVisualChildren<RadioButton>(AppNavigationSidebar)
                .FirstOrDefault(item => item.Visibility == Visibility.Visible && item.IsEnabled);
            if (firstMatch is not null)
                firstMatch.IsChecked = true;
            else
                ViewModel.StatusMessage = "No tools match this search. Try another word.";
            e.Handled = true;
            return;
        }

        if (key == Key.Escape && ReferenceEquals(Keyboard.FocusedElement, SidebarSearchBox) &&
            !string.IsNullOrWhiteSpace(SidebarSearchBox.Text))
        {
            SidebarSearchBox.Clear();
            e.Handled = true;
            return;
        }

        if (key == Key.Escape)
        {
            // Cancel any in-progress gesture first, then continue the same Escape action
            // so the active tool cannot remain armed after the user asks to leave it.
            foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
                canvas.CancelActiveDrawing();

            if (DismissOpenPopup())
            {
                e.Handled = true;
                return;
            }

            // Escape closes the live inline editor by committing its current text,
            // rather than silently throwing away the words just typed. The dedicated
            // Edit PDF workspace then uses the normal unsaved-changes decision.
            foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
                canvas.CommitInlineTextEdit();

            e.Handled = true;
            if (_isPdfEditMode)
            {
                await RequestExitPdfEditingAsync();
            }
            else if (ViewModel.ActiveTool != ToolMode.Select)
            {
                ResetTransientToolInput();
                ResetDocumentToolSelection();
                if (ViewModel.ActiveTab is not null)
                {
                    NavViewPdf.IsChecked = true;
                    ShowDocumentWorkspace();
                }
                else
                {
                    if (NavHome is not null)
                    NavHome.IsChecked = true;
                }
                UpdateTextContextToolbar();
                ViewModel.StatusMessage = "Tool closed — Select mode restored.";
            }
            else if (NavHome?.IsChecked != true)
            {
                // Every dedicated workspace has a predictable Escape route back to Home.
                // WorkspaceNavigation_Checked still owns unsaved Forms/Edit confirmations.
                if (NavHome is not null)
                    NavHome.IsChecked = true;
            }
            return;
        }

        // Route arrow nudging at window level as well as canvas level. This keeps
        // selected objects movable when focus is on a toolbar, ribbon, or inspector.
        if (!hasTextFocus && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 &&
            key is Key.Left or Key.Right or Key.Up or Key.Down &&
            ViewModel.ActiveTab?.SelectedAnnotation is { } selected)
        {
            var selectedCanvas = FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl)
                .FirstOrDefault(canvas =>
                    canvas.DataContext is PdfPageViewModel page &&
                    page.PageIndex == selected.PageIndex &&
                    ReferenceEquals(canvas.SelectedAnnotation, selected));
            if (selectedCanvas?.NudgeSelectedAnnotation(key, (modifiers & ModifierKeys.Shift) != 0) == true)
            {
                e.Handled = true;
                return;
            }
        }

        // Organizer shortcuts are contextual: they only act while the page grid is
        // visible and never steal keystrokes from text fields or another workspace.
        if (!hasTextFocus && OrganizePagesPanel.Visibility == Visibility.Visible &&
            ViewModel.ActiveTab is not null)
        {
            bool control = (modifiers & ModifierKeys.Control) != 0;
            bool shift = (modifiers & ModifierKeys.Shift) != 0;
            var selectedPages = GetOrganizerSelectedPageIndices();
            if (control && key == Key.A)
            {
                OrganizerPageList.SelectAll();
                e.Handled = true;
                return;
            }
            if (control && key == Key.D)
            {
                if (selectedPages.Count == 1)
                {
                    ViewModel.ActiveTab!.CurrentPageIndex = selectedPages[0];
                    await ViewModel.DuplicateCurrentPageAsync();
                }
                else
                {
                    ViewModel.StatusMessage = "Select exactly one page to duplicate.";
                }
                e.Handled = true;
                return;
            }
            if (control && shift && key == Key.N)
            {
                await ViewModel.InsertBlankPageAtIndexAsync(
                    selectedPages.Count > 0 ? selectedPages[^1] + 1 : ViewModel.ActiveTab.PageCount);
                e.Handled = true;
                return;
            }
            if (control && shift && key == Key.I)
            {
                await ViewModel.InsertPdfAtIndexAsync(
                    selectedPages.Count > 0 ? selectedPages[^1] + 1 : ViewModel.ActiveTab.PageCount);
                e.Handled = true;
                return;
            }
            if (control && shift && key == Key.E)
            {
                if (selectedPages.Count > 0)
                    await ViewModel.ExtractPagesByIndicesAsync(selectedPages);
                else
                    ViewModel.StatusMessage = "Select the pages you want to extract.";
                e.Handled = true;
                return;
            }
            if (control && shift && (key is Key.Left or Key.Right))
            {
                if (selectedPages.Count > 0)
                    await ViewModel.RotatePagesAsync(selectedPages, key == Key.Left ? -90 : 90);
                else
                    ViewModel.StatusMessage = "Select the pages you want to rotate.";
                e.Handled = true;
                return;
            }
            if (key == Key.Delete && modifiers == ModifierKeys.None)
            {
                if (selectedPages.Count > 0)
                    await DeleteOrganizerSelectionOrCurrentPageAsync();
                e.Handled = true;
                return;
            }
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
        // Submenus are hosted in separate WPF popups and are not reliably found by
        // walking the window's visual tree. Close their owning MenuItem explicitly.
        foreach (var item in FindVisualChildren<MenuItem>(this).Where(item => item.IsSubmenuOpen))
        {
            item.IsSubmenuOpen = false;
            dismissed = true;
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

    private void MenuItem_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;

        // WPF creates the submenu Popup after the routed open event. Apply the
        // native fade plus a very short scale-in once that popup is attached.
        item.Dispatcher.BeginInvoke(new Action(() =>
        {
            var popup = item.Template?.FindName("PART_Popup", item) as Popup;
            if (popup is null) return;

            popup.PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade;
            if (popup.Child is not FrameworkElement content) return;

            content.RenderTransformOrigin = new Point(0.5, 0);
            var scale = new ScaleTransform(1, 0.96);
            content.RenderTransform = scale;
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(135))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            content.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.72, 1.0, TimeSpan.FromMilliseconds(135))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ToggleLeftSidebar_Click(object sender, RoutedEventArgs e)
    {
        _isLeftSidebarVisible = !_isLeftSidebarVisible;
        AnimateSidePanel(LeftSidebarPanel, _isLeftSidebarVisible, LeftSidebarRestoreWidth);
        LeftSidebarSplitter.Visibility = _isLeftSidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        UpdatePanelToggleButtons();
    }

    private void ToggleInspector_Click(object sender, RoutedEventArgs e)
    {
        _isInspectorVisible = !_isInspectorVisible;
        AnimateSidePanel(InspectorPanel, _isInspectorVisible, InspectorRestoreWidth);
        InspectorSplitter.Visibility = _isInspectorVisible ? Visibility.Visible : Visibility.Collapsed;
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

    private void AnimateSidePanel(Border panel, bool show, double restoreWidth)
    {
        double currentWidth = panel.Visibility == Visibility.Visible ? panel.ActualWidth : 0;
        panel.BeginAnimation(FrameworkElement.WidthProperty, null);

        if (_reduceMotion)
        {
            panel.Width = restoreWidth;
            panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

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
    private async void TabHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PdfDocumentTab tab }) return;
        if (ReferenceEquals(ViewModel.ActiveTab, tab)) return;
        if (!await ResolvePendingFormChangesAsync()) return;
        ViewModel.ActiveTab = tab;
        UpdateTextContextToolbar();
    }

    private async void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: PdfDocumentTab tab }) return;
        if (ReferenceEquals(ViewModel.ActiveTab, tab) && !await ResolvePendingFormChangesAsync())
            return;

        // Commit any live text editor before the tab's Save / Don't Save / Cancel
        // prompt. Otherwise a just-typed change can be outside the document snapshot.
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CommitInlineTextEdit();
        await _pendingCanvasChange;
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

                        using var ocrCancellation = new CancellationTokenSource();
                        var scanWindow = new Dialogs.OcrScanningWindow(scannedPages.Count, activeTab.PageCount)
                        {
                            Owner = this
                        };
                        scanWindow.CancelRequested += (_, _) => ocrCancellation.Cancel();
                        IsEnabled = false;
                        scanWindow.Show();
                        try
                        {
                            var progress = new Progress<OcrProgressUpdate>(scanWindow.Report);
                            var ocrResult = await ViewModel.RunAutomaticEditableOcrAsync(
                                scannedPages, progress, ocrCancellation.Token);
                            scanWindow.Complete(ocrResult.RecognizedWords);
                            if (ocrResult.UsedFallbackFont)
                                ViewModel.StatusMessage += " Custom font reconstruction is not available yet; unmatched styles used the closest selected installed fallback font.";
                        }
                        catch (OperationCanceledException) when (ocrCancellation.IsCancellationRequested)
                        {
                            scanWindow.CloseAfterFailure();
                            ViewModel.StatusMessage = "OCR cancelled. The active PDF was not changed.";
                            return;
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
        SetEditPdfCommandRowVisibility(Visibility.Collapsed);
        SetExitEditSidebarButtonVisibility(Visibility.Visible);
        ToolSelectText.IsChecked = true;
        ViewModel.ActiveTool = ToolMode.EditContent;
        UpdateTextContextToolbar();
        // Showing the contextual toolbar can otherwise restore keyboard focus to its Size
        // field. Start on the active editing tool so letter shortcuts route to the workspace;
        // clicking the PDF or formatting fields then gives those controls normal text focus.
        ToolSelectText.Focus();
    }

    private async void CancelPdfEditing_Click(object sender, RoutedEventArgs e)
    {
        // Cancel the active text-entry session, then use the same save/discard prompt
        // as Exit so cancellation never silently loses earlier document edits.
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CancelInlineTextEdit();
        await RequestExitPdfEditingAsync();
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
        AddChoice("Stay in Edit PDF", EditExitDecision.ContinueEditing, isDefault: true, isCancel: true);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.ShowDialog();
        return result;
    }

    private void SetEditPdfCommandRowVisibility(Visibility visibility)
    {
        if (FindName("EditPdfCommandRow") is FrameworkElement row)
            row.Visibility = visibility;
    }

    private void SetExitEditSidebarButtonVisibility(Visibility visibility)
    {
        if (FindName("ExitEditSidebarButton") is FrameworkElement button)
            button.Visibility = visibility;
    }

    private void ResetTransientToolInput()
    {
        _isSpacePanKeyDown = false;
        _isSpacePanning = false;
        PageScrollViewer?.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;

        // Release only a capture owned by this window; never disturb another window.
        if (Mouse.Captured is UIElement captured && IsVisualDescendantOf(captured, this))
            Mouse.Capture(null);
    }

    private void ResetDocumentToolSelection()
    {
        // Clear every tool radio group (ribbon and sidebar), not just the visible button.
        foreach (var radio in FindVisualChildren<RadioButton>(this))
        {
            if (radio.Tag is string tag && Enum.TryParse<ToolMode>(tag, out _))
                radio.IsChecked = string.Equals(tag, nameof(ToolMode.Select), StringComparison.Ordinal);
        }

        ToolSelect.IsChecked = true;
        ToolSelectText.IsChecked = false;
        ViewModel.ActiveTool = ToolMode.Select;
    }

    private static bool IsVisualDescendantOf(DependencyObject child, DependencyObject ancestor)
    {
        for (DependencyObject? current = child; current is not null; current = GetKeyboardFocusParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private void ReturnToViewMode()
    {
        // Always release temporary input state and reset every tool group before
        // restoring the document surface. This covers Escape, sidebar Cancel, and
        // the Discard path even if the navigation radio state is already changing.
        ResetTransientToolInput();
        ResetDocumentToolSelection();
        _isPdfEditMode = false;
        EditPdfRibbon.Visibility = Visibility.Collapsed;
        SetEditPdfCommandRowVisibility(Visibility.Collapsed);
        SetExitEditSidebarButtonVisibility(Visibility.Collapsed);
        NormalActionRibbon.Visibility = Visibility.Collapsed;

        ToolSelect.IsChecked = true;
        ToolSelectText.IsChecked = false;
        ViewModel.ActiveTool = ToolMode.Select;
        UpdateTextContextToolbar();

        if (NavViewPdf is not null)
            NavViewPdf.IsChecked = true;

        // Explicitly restore the document surface as well as the navigation state.
        ShowDocumentWorkspace();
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
    private async void CropPage_Click(object sender, RoutedEventArgs e) => await ViewModel.CropCurrentPageAsync();
    private async void ResetCropPage_Click(object sender, RoutedEventArgs e) => await ViewModel.ResetCropCurrentPageAsync();
    private async void MoveUp_Click(object sender, RoutedEventArgs e) => await ViewModel.MoveCurrentPageAsync(-1);
    private async void MoveDown_Click(object sender, RoutedEventArgs e) => await ViewModel.MoveCurrentPageAsync(1);
    private async void InsertPage_Click(object sender, RoutedEventArgs e) => await ViewModel.InsertBlankPageAfterCurrentAsync();
    private async void DeletePage_Click(object sender, RoutedEventArgs e)
    {
        if (OrganizePagesPanel.Visibility == Visibility.Visible)
        {
            await DeleteOrganizerSelectionOrCurrentPageAsync();
            return;
        }

        await ViewModel.DeleteCurrentPageAsync();
    }

    private async Task DeleteOrganizerSelectionOrCurrentPageAsync()
    {
        if (ViewModel.ActiveTab is null) return;
        var selected = GetOrganizerSelectedPageIndices();
        if (selected.Count == 0)
            selected = [ViewModel.ActiveTab.CurrentPageIndex];

        await ViewModel.DeletePagesAsync(selected);
    }
    private async void ExtractPages_Click(object sender, RoutedEventArgs e) => await ViewModel.ExtractPagesAsync();
    private async void MergePdfs_Click(object sender, RoutedEventArgs e) => await ViewModel.MergePdfsAsync();
    private async void SplitPdf_Click(object sender, RoutedEventArgs e) => await ViewModel.SplitPdfAsync();
    private async void ExtractImages_Click(object sender, RoutedEventArgs e) => await ViewModel.ExtractImagesAsync();
    private void DocumentProperties_Click(object sender, RoutedEventArgs e) => ViewModel.ShowDocumentInfo();
    private void EditMetadata_Click(object sender, RoutedEventArgs e) => ViewModel.EditDocumentMetadata();
    private async void FlattenAnnotations_Click(object sender, RoutedEventArgs e) => await ViewModel.FlattenAnnotationsAndFormsAsync();
    private void Attachments_Click(object sender, RoutedEventArgs e) => ViewModel.ManageDocumentAttachments();

    private async void Bookmarks_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        var tab = ViewModel.ActiveTab;
        var dialog = new ManageBookmarksDialog(tab.WorkingPdfBytes, tab.CurrentPageIndex + 1) { Owner = this };
        if (dialog.ShowDialog() == true &&
            !dialog.UpdatedPdfBytes.AsSpan().SequenceEqual(tab.WorkingPdfBytes))
            await ViewModel.ApplyBookmarkChangesAsync(dialog.UpdatedPdfBytes);
    }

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

    // Canvas events
    private void PageCanvas_AnnotationCreated(PdfPageViewModel page, PageAnnotation ann)
    {
        ViewModel.AddAnnotationWithUndo(page, ann);
        if (ViewModel.ActiveTab is { } tab)
            tab.SelectedAnnotation = ann;

        if (ViewModel.ActiveTool is not (ToolMode.EditContent or ToolMode.SelectImage))
        {
            if (_isPdfEditMode) ToolSelectText.IsChecked = true;
            else ToolSelect.IsChecked = true;
        }
        if (!ann.IsNativePdfTextEdit) UpdateTextContextToolbar();
    }

    private async void CloseActiveTabMenu_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not { } activeTab) return;
        if (!await ResolvePendingFormChangesAsync()) return;

        // Commit live text before the unsaved-changes decision so the last
        // keystrokes are included in the document snapshot.
        foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
            canvas.CommitInlineTextEdit();
        await _pendingCanvasChange;
        ViewModel.CloseTab(activeTab);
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
        // Explicitly flush the field before committing the annotation. This avoids relying on
        // WPF binding/LostFocus event ordering, especially for font size's LostFocus trigger.
        if (sender is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        // Moving between Size and Color (or another control in this toolbar) is
        // still one formatting session. Do not tear down the live PDF text editor
        // until keyboard focus actually leaves the whole contextual toolbar.
        if (TextContextToolbar?.IsKeyboardFocusWithin == true) return;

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
            // Push the complete value into the bound annotation before focus changes.
            // This makes Enter deterministic for LostFocus-bound fields such as font size.
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    private void PageCanvas_DeleteSelectedRequested()
    {
        // Keep keyboard deletion identical to the toolbar command, including undo support.
        ViewModel.DeleteSelectedAnnotation();
    }

    private void PageCanvas_AnnotationSelected(PageAnnotation ann)
    {
        if (ViewModel.ActiveTab is not null)
            ViewModel.ActiveTab.SelectedAnnotation = ann;

        if (ann is not null && ann.IsSelected &&
            ViewModel.ActiveTab?.Pages.ElementAtOrDefault(ann.PageIndex) is { } page)
        {
            int selectedCount = page.Annotations.Count(item => item.IsSelected);
            if (selectedCount > 1)
                ViewModel.StatusMessage = $"{selectedCount} objects selected — drag to move, use the blue frame to resize, Delete to remove, or Esc to clear.";
        }

        if (ann is null || !ann.IsNativePdfTextEdit || ViewModel.ActiveTool != ToolMode.EditContent)
            UpdateTextContextToolbar();
    }

    private void ReviewAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PageAnnotation annotation } ||
            ViewModel.ActiveTab is not { } tab ||
            annotation.PageIndex < 0 || annotation.PageIndex >= tab.Pages.Count)
            return;

        tab.CurrentPageIndex = annotation.PageIndex;
        tab.SelectedAnnotation = annotation;
        ScrollToPage(annotation.PageIndex);
        UpdateTextContextToolbar();
    }

    private void PageCanvas_InlineTextEditorFocused(PageAnnotation ann)
    {
        if (ReferenceEquals(ViewModel.ActiveTab?.SelectedAnnotation, ann))
            UpdateTextContextToolbar();
    }

    private void PageCanvas_AnnotationGestureStarted(PageAnnotation ann)
    {
        var tab = ViewModel.ActiveTab;
        if (tab is null) return;

        // A Ctrl+selected group can contain temporary native-text editor hosts alongside
        // ordinary overlays. Exclude all such hosts from the one pre-gesture snapshot while
        // retaining the original positions of every persistent annotation in that group.
        var page = tab.Pages.ElementAtOrDefault(ann.PageIndex);
        var nativeIds = page?.Annotations
            .Where(item => item.IsNativePdfTextEdit && (item.IsSelected || ReferenceEquals(item, ann)))
            .Select(item => item.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? new List<string>();

        if (nativeIds.Count > 0)
        {
            var newIds = nativeIds.Where(id => !_nativeGestureUndoSnapshotIds.Contains(id)).ToList();
            if (newIds.Count > 0)
            {
                foreach (string id in newIds)
                    _nativeGestureUndoSnapshotIds.Add(id);
                ViewModel.PushNativeTextEditUndoSnapshot(tab, nativeIds);
            }
            return;
        }

        // Overlay-only gestures capture one document snapshot before geometry changes.
        ViewModel.PushUndoSnapshot();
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
        if (ownerTab is not null && ann.IsNativePdfTextEdit &&
            !_nativeGestureUndoSnapshotIds.Remove(ann.Id))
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
        if (ViewModel.ActiveTab is { } tab)
        {
            tab.CurrentPageIndex = page.PageIndex;
            // The scroll/viewport handler owns render-window calculation. Rendering
            // from a single focused index here would trim other pages that may also
            // be visible at reduced zoom, causing avoidable blanking and rerenders.
        }
    }

    private void ReplaceSelectedImage_Click(object sender, RoutedEventArgs e) => ViewModel.ReplaceSelectedAnnotationImage();
    private void DeleteSelectedAnnotation_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.DeleteSelectedAnnotation();
        UpdateTextContextToolbar();
    }

    // Search
    private void FocusSearch_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SidebarTabIndex = 1;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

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

    private void SelectAllOrganizerPages_Click(object sender, RoutedEventArgs e) =>
        OrganizerPageList.SelectAll();

    private void ClearOrganizerSelection_Click(object sender, RoutedEventArgs e) =>
        OrganizerPageList.UnselectAll();

    private async void RotateSelectedPagesLeft_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RotatePagesAsync(GetOrganizerSelectedPageIndices(), -90);

    private async void RotateSelectedPagesRight_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RotatePagesAsync(GetOrganizerSelectedPageIndices(), 90);

    private async void ResizeSelectedPagesFitA4_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesFitFillAsync(595.2756, 841.8898, "A4", fill: false);

    private async void ResizeSelectedPagesFillA4_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesFitFillAsync(595.2756, 841.8898, "A4", fill: true);

    private async Task ResizeSelectedPagesFitFillAsync(double width, double height, string sizeName, bool fill)
    {
        if (ViewModel.ActiveTab is null) return;
        string mode = fill ? "Fill (cover page; crop overflow)" : "Fit (show all content; may leave margins)";
        var answer = MessageBox.Show(this,
            $"Apply {mode} to the selected pages using {sizeName}? Content will be scaled proportionally. Undo is available. Pages with rotation or annotations/form fields must be handled separately.",
            $"{mode} — {sizeName}", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        try
        {
            await ViewModel.ResizePagesFitFillAsync(GetOrganizerSelectedPageIndices(), width, height, sizeName, fill);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Fit / Fill could not be applied", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void ResizeSelectedPagesFitCustom_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesFitFillCustomAsync(fill: false);

    private async void ResizeSelectedPagesFillCustom_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesFitFillCustomAsync(fill: true);

    private async Task ResizeSelectedPagesFitFillCustomAsync(bool fill)
    {
        if (ViewModel.ActiveTab is null) return;
        var dialog = new UniversalPdfStudio.Dialogs.ResizePageDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await ResizeSelectedPagesFitFillAsync(dialog.WidthPoints, dialog.HeightPoints, "custom size", fill);
    }

    private async void ResizeSelectedPagesA4_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesPreserveContentAsync(595.2756, 841.8898, "A4");

    private async void ResizeSelectedPagesA3_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesPreserveContentAsync(841.8898, 1190.5512, "A3");

    private async void ResizeSelectedPagesLetter_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesPreserveContentAsync(612, 792, "US Letter");

    private async void ResizeSelectedPagesLegal_Click(object sender, RoutedEventArgs e) =>
        await ResizeSelectedPagesPreserveContentAsync(612, 1008, "US Legal");

    private async void ResizeSelectedPagesCustom_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        var dialog = new UniversalPdfStudio.Dialogs.ResizePageDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await ResizeSelectedPagesPreserveContentAsync(
            dialog.WidthPoints, dialog.HeightPoints, "custom size");
    }

    private async Task ResizeSelectedPagesPreserveContentAsync(double width, double height, string sizeName)
    {
        if (ViewModel.ActiveTab is null) return;
        var answer = MessageBox.Show(this,
            $"Resize the selected pages to {sizeName}? Existing content keeps its original scale and position. Content outside the new page bounds may be clipped. Undo is available.",
            $"Resize Pages to {sizeName}", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        try
        {
            await ViewModel.ResizePagesPreserveContentAsync(GetOrganizerSelectedPageIndices(), width, height, sizeName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Page resize could not be applied", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void CropSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.CropPagesAsync(GetOrganizerSelectedPageIndices());

    private async void ResetCropSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ResetCropPagesAsync(GetOrganizerSelectedPageIndices());

    private async void DeleteSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await DeleteOrganizerSelectionOrCurrentPageAsync();

    private async void ExtractSelectedPages_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ExtractPagesByIndicesAsync(GetOrganizerSelectedPageIndices());

    private async void DuplicatePage_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.DuplicateCurrentPageAsync();

    private async void InsertPageFromPdf_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.InsertFirstPageFromPdfAsync();

    private async void InsertPdfBeforeSelected_Click(object sender, RoutedEventArgs e)
    {
        var selectedIndices = GetOrganizerSelectedPageIndices();
        if (ViewModel.ActiveTab is null || selectedIndices.Count == 0)
        {
            MessageBox.Show(this, "Select at least one page first.", "Organize Pages", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ViewModel.InsertPdfAtIndexAsync(selectedIndices[0]);
    }

    private async void InsertPdfAfterSelected_Click(object sender, RoutedEventArgs e)
    {
        var selectedIndices = GetOrganizerSelectedPageIndices();
        if (ViewModel.ActiveTab is null || selectedIndices.Count == 0)
        {
            MessageBox.Show(this, "Select at least one page first.", "Organize Pages", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ViewModel.InsertPdfAtIndexAsync(selectedIndices[^1] + 1);
    }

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
        if (e.Data.GetDataPresent(typeof(CombineFileItem)))
            e.Effects = DragDropEffects.Move;
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                 e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
                 paths.Any(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void CombineQueue_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            ViewModel.AddPdfsToCombine(paths);
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(typeof(CombineFileItem))) return;
        var source = e.Data.GetData(typeof(CombineFileItem)) as CombineFileItem;
        var targetItem = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (source is not null && targetItem?.DataContext is CombineFileItem target)
            ViewModel.ReorderCombineFile(source, target);
        e.Handled = true;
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

    private void OrganizerPage_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item?.DataContext is not PdfPageViewModel page) return;
        SelectOrganizerContextPage(page);
    }

    private void OrganizerPage_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PdfPageViewModel page })
            SelectOrganizerContextPage(page);
    }

    private void SelectOrganizerContextPage(PdfPageViewModel page)
    {
        // Right-clicking a page outside the current selection makes it the sole
        // target. Right-clicking inside a multi-selection preserves that group.
        if (!OrganizerPageList.SelectedItems.Contains(page))
        {
            OrganizerPageList.SelectedItems.Clear();
            OrganizerPageList.SelectedItem = page;
        }

        if (ViewModel.ActiveTab is not null)
            ViewModel.ActiveTab.CurrentPageIndex = page.PageIndex;
    }

    private async void InsertBlankPageBefore_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        await ViewModel.InsertBlankPageAtIndexAsync(ViewModel.ActiveTab.CurrentPageIndex);
    }

    private async void InsertBlankPageAfter_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        await ViewModel.InsertBlankPageAtIndexAsync(ViewModel.ActiveTab.CurrentPageIndex + 1);
    }

    private async void InsertBlankAtEnd_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        await ViewModel.InsertBlankPageAtIndexAsync(ViewModel.ActiveTab.PageCount);
    }

    private async void InsertPdfAtEnd_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null) return;
        await ViewModel.InsertPdfAtIndexAsync(ViewModel.ActiveTab.PageCount);
    }

    private void OrganizerPageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int selectedCount = OrganizerPageList.SelectedItems.Count;
        if (ViewModel.ActiveTab is null)
        {
            OrganizerSelectionText.Text = "Open a PDF to organize its pages.";
            AutomationProperties.SetHelpText(OrganizerPageList, OrganizerSelectionText.Text);
            return;
        }

        if (OrganizerPageList.SelectedItem is PdfPageViewModel page)
            ViewModel.ActiveTab.CurrentPageIndex = page.PageIndex;

        OrganizerSelectionText.Text = selectedCount switch
        {
            0 => $"{ViewModel.ActiveTab.PageCount} pages — select a page or right-click for actions",
            1 when OrganizerPageList.SelectedItem is PdfPageViewModel selected =>
                $"Page {selected.PageIndex + 1} of {ViewModel.ActiveTab.PageCount} selected",
            _ => $"{selectedCount} pages selected — right-click any selected page for group actions"
        };
        AutomationProperties.SetHelpText(OrganizerPageList, OrganizerSelectionText.Text);
    }

    private void ScrollToPage(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= PagesItemsControl.Items.Count) return;
        if (PagesItemsControl.Items[pageIndex] is PdfPageViewModel page)
            PagesItemsControl.ScrollIntoView(page);

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (PagesItemsControl.ItemContainerGenerator.ContainerFromIndex(pageIndex) is FrameworkElement container)
                container.BringIntoView();
            QueueVisiblePageRenderRefresh();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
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
        Dispatcher.BeginInvoke(new Action(TryAutoFitActiveDocument));
        QueueVisiblePageRenderRefresh();
    }

    private async Task RestorePageVirtualizationAfterEditAsync()
    {
        try
        {
            foreach (var canvas in FindVisualChildren<Controls.PdfPageCanvas>(PagesItemsControl))
                canvas.CommitInlineTextEdit();
            await _pendingCanvasChange;
        }
        catch
        {
            // Keep virtualization disabled if an edit could not be committed.
            return;
        }

        if (_isPdfEditMode) return;
        VirtualizingPanel.SetIsVirtualizing(PagesItemsControl, true);
        PagesItemsControl.UpdateLayout();
        QueueVisiblePageRenderRefresh();
    }

    private void PagesListBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (_pageScrollViewer is not null) return;
        _pageScrollViewer = FindVisualChildren<ScrollViewer>(PagesItemsControl).FirstOrDefault();
        if (_pageScrollViewer is null) return;

        _pageScrollViewer.ScrollChanged += PageScrollViewer_ScrollChanged;
        _pageScrollViewer.SizeChanged += PageScrollViewer_SizeChanged;
        _pageScrollViewer.PreviewMouseWheel += PageScrollViewer_PreviewMouseWheel;
        _pageScrollViewer.PreviewMouseLeftButtonDown += PageScrollViewer_PreviewMouseLeftButtonDown;
        _pageScrollViewer.PreviewMouseMove += PageScrollViewer_PreviewMouseMove;
        _pageScrollViewer.PreviewMouseLeftButtonUp += PageScrollViewer_PreviewMouseLeftButtonUp;
        QueueVisiblePageRenderRefresh();
        Dispatcher.BeginInvoke(new Action(TryAutoFitActiveDocument));
    }

    private void PageScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        QueueVisiblePageRenderRefresh();

    private void QueueVisiblePageRenderRefresh()
    {
        if (_pageRenderRefreshPending) return;
        _pageRenderRefreshPending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _pageRenderRefreshPending = false;
            RefreshVisiblePageRendering();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RefreshVisiblePageRendering()
    {
        if (ViewModel.ActiveTab is not { Pages.Count: > 0 } tab ||
            PageScrollViewer is not { } scrollViewer) return;
        var viewport = new Rect(0, 0, scrollViewer.ViewportWidth, scrollViewer.ViewportHeight);
        var visible = new List<int>();

        for (int index = 0; index < tab.Pages.Count; index++)
        {
            if (PagesItemsControl.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
                continue;

            try
            {
                Rect bounds = container.TransformToAncestor(scrollViewer)
                    .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));
                if (bounds.IntersectsWith(viewport))
                    visible.Add(index);
            }
            catch (InvalidOperationException)
            {
                // Layout may be rebuilding during a tab/document switch.
            }
        }

        if (visible.Count == 0)
            visible.Add(Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1));

        // Keep page navigation and the thumbnail window aligned with the page
        // currently occupying the middle of the viewport.
        tab.CurrentPageIndex = visible[visible.Count / 2];
        _ = ViewModel.EnsurePagesRenderedAsync(tab, visible);
    }

    private void PageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel.ActiveTab is { } tab && !_autoFitDocumentIds.Contains(tab.Id))
            Dispatcher.BeginInvoke(new Action(TryAutoFitActiveDocument));
    }

    private void TryAutoFitActiveDocument()
    {
        if (ViewModel.ActiveTab is not { Pages.Count: > 0 } tab ||
            _autoFitDocumentIds.Contains(tab.Id) || PageScrollViewer is not { } scrollViewer)
            return;

        var firstPage = tab.Pages[0];
        double availableWidth = scrollViewer.ViewportWidth - 64;
        double availableHeight = scrollViewer.ViewportHeight - 64;
        if (availableWidth <= 0 || availableHeight <= 0 ||
            firstPage.WidthPt <= 0 || firstPage.HeightPt <= 0)
            return;

        double fitScale = Math.Min(
            availableWidth / firstPage.WidthPt,
            availableHeight / firstPage.HeightPt);
        if (!double.IsFinite(fitScale) || fitScale <= 0) return;
        tab.Zoom = Math.Clamp(fitScale, 0.05, 3.0);
        _autoFitDocumentIds.Add(tab.Id);
    }

    private void FitPage_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is not { Pages.Count: > 0 } tab ||
            PageScrollViewer is not { } scrollViewer) return;
        var page = tab.Pages[Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1)];
        double availableWidth = scrollViewer.ViewportWidth - 64;
        double availableHeight = scrollViewer.ViewportHeight - 64;
        if (availableWidth <= 0 || availableHeight <= 0 || page.WidthPt <= 0 || page.HeightPt <= 0)
            return;

        tab.Zoom = Math.Clamp(Math.Min(
            availableWidth / page.WidthPt,
            availableHeight / page.HeightPt), 0.05, 3.0);
    }

    private void FitWidth_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null || ViewModel.ActiveTab.Pages.Count == 0 ||
            PageScrollViewer is not { } scrollViewer) return;
        double avail = Math.Max(300, scrollViewer.ViewportWidth - 64);
        double pageW = ViewModel.ActiveTab.Pages[ViewModel.ActiveTab.CurrentPageIndex].WidthPt;
        ViewModel.ActiveTab.Zoom = Math.Clamp(avail / Math.Max(100, pageW), 0.05, 3.0);
    }

    private void PageScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSpacePanKeyDown || sender is not ScrollViewer viewer) return;
        _isSpacePanning = true;
        _spacePanStart = e.GetPosition(viewer);
        _spacePanHorizontalOffset = viewer.HorizontalOffset;
        _spacePanVerticalOffset = viewer.VerticalOffset;
        viewer.CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void PageScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSpacePanning || sender is not ScrollViewer viewer) return;
        Point current = e.GetPosition(viewer);
        Vector delta = current - _spacePanStart;
        viewer.ScrollToHorizontalOffset(_spacePanHorizontalOffset - delta.X);
        viewer.ScrollToVerticalOffset(_spacePanVerticalOffset - delta.Y);
        e.Handled = true;
    }

    private void PageScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSpacePanning || sender is not ScrollViewer viewer) return;
        _isSpacePanning = false;
        viewer.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        e.Handled = true;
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
        _thumbDragSourceCard = FindOrganizerPageCard((DependencyObject)e.OriginalSource);
        var list = sender as ListBox;
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item?.DataContext is not PdfPageViewModel page || list is null)
        {
            _draggedPageIndices = [];
            return;
        }

        // Keep WPF's standard Ctrl/Shift selection behavior. A plain click on
        // an unselected page starts a fresh selection; dragging a selected page
        // preserves the current group.
        bool selectionModifier = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        if (!list.SelectedItems.Contains(page) && !selectionModifier)
        {
            list.SelectedItems.Clear();
            list.SelectedItem = page;
        }

        _draggedPageIndices = list.SelectedItems.Cast<PdfPageViewModel>()
            .Select(selectedPage => selectedPage.PageIndex).Distinct().Order().ToList();
    }

    private void Thumb_MouseMove(object sender, MouseEventArgs e)
    {
        // Do not gate on the cached selection here: PreviewMouseLeftButtonDown
        // runs before ListBox selection updates, so Ctrl/Shift selection can
        // legitimately be empty at mouse-down and populated by this move.
        if (e.LeftButton != MouseButtonState.Pressed || _thumbDragSourceCard is null) return;
        var diff = _thumbDragStart - e.GetPosition(null);
        // The organizer is a wrapping thumbnail grid: dragging across columns
        // must start a reorder just as reliably as dragging between rows.
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            // Re-read after WPF has applied Ctrl/Shift selection from the click.
            var sourceList = sender as ListBox ?? OrganizerPageList;
            var currentSelection = sourceList.SelectedItems
                .Cast<PdfPageViewModel>()
                .Select(page => page.PageIndex).Distinct().Order().ToList();
            if (currentSelection.Count == 0) return;
            _draggedPageIndices = currentSelection;

            _organizerDragHost = sourceList;
            BeginOrganizerPageLift();
            try
            {
                _organizerAdornerLayer = AdornerLayer.GetAdornerLayer(sourceList);
                if (_organizerAdornerLayer is not null && _thumbDragSourceCard is not null)
                {
                    _organizerDragAdorner = new OrganizerPageDragAdorner(sourceList, _thumbDragSourceCard);
                    _organizerAdornerLayer.Add(_organizerDragAdorner);
                    _organizerDragAdorner.UpdatePosition(Mouse.GetPosition(sourceList));
                }
                DragDrop.AddGiveFeedbackHandler(sourceList, OrganizerPage_GiveFeedback);
                DragDrop.AddQueryContinueDragHandler(sourceList, OrganizerPage_QueryContinueDrag);
                DragDrop.DoDragDrop(sourceList, _draggedPageIndices.ToArray(), DragDropEffects.Move);
            }
            finally
            {
                DragDrop.RemoveGiveFeedbackHandler(sourceList, OrganizerPage_GiveFeedback);
                DragDrop.RemoveQueryContinueDragHandler(sourceList, OrganizerPage_QueryContinueDrag);
                EndOrganizerPageDragVisuals();
                _draggedPageIndices = [];
            }
        }
    }

    private void OrganizerPage_GiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        _organizerDragAdorner?.UpdatePosition(Mouse.GetPosition(_organizerDragHost ?? OrganizerPageList));
        e.UseDefaultCursors = true;
        e.Handled = true;
    }

    private void OrganizerPage_QueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.Escape))
        {
            e.Action = DragAction.Cancel;
            ClearOrganizerDropIndicator();
            e.Handled = true;
        }
    }

    private void BeginOrganizerPageLift()
    {
        if (_thumbDragSourceCard is null) return;
        if (_reduceMotion) { _thumbDragSourceCard.Opacity = 0.72; return; }
        var transform = new ScaleTransform(1, 1);
        _thumbDragSourceCard.RenderTransform = transform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.035, TimeSpan.FromMilliseconds(120)));
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.035, TimeSpan.FromMilliseconds(120)));
        _thumbDragSourceCard.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Opacity = 0.28 };
        _thumbDragSourceCard.Opacity = 0.78;
    }

    private void EndOrganizerPageDragVisuals()
    {
        ClearOrganizerDropIndicator();
        if (_organizerAdornerLayer is not null && _organizerDragAdorner is not null)
            _organizerAdornerLayer.Remove(_organizerDragAdorner);
        _organizerDragAdorner = null;
        _organizerAdornerLayer = null;
        if (_thumbDragSourceCard is { } card)
        {
            card.Effect = null;
            if (_reduceMotion)
            {
                card.RenderTransform = Transform.Identity;
                card.Opacity = 1;
            }
            else
            {
                if (card.RenderTransform is ScaleTransform scale)
                {
                    var settle = new DoubleAnimation(1, TimeSpan.FromMilliseconds(150))
                    { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                        new DoubleAnimation(1, TimeSpan.FromMilliseconds(150))
                        { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                    var settleY = new DoubleAnimation(1, TimeSpan.FromMilliseconds(150))
                    { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                    settleY.Completed += (_, _) =>
                    {
                        if (ReferenceEquals(card.RenderTransform, scale))
                            card.RenderTransform = Transform.Identity;
                        card.Opacity = 1;
                    };
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, settleY);
                }
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
            }
        }
        _thumbDragSourceCard = null;
        _organizerDragHost = null;
        _organizerDropTarget = null;
    }

    private static Border? FindOrganizerPageCard(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Border border && Equals(border.Tag, "OrganizerPageCard")) return border;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent, Func<T, bool>? predicate = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && (predicate is null || predicate(match))) return match;
            var nested = FindVisualChild(child, predicate);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void ClearOrganizerDropIndicator()
    {
        if (_organizerDropTarget is not null)
        {
            var oldIndicator = FindVisualChild<Border>(_organizerDropTarget,
                child => Equals(child.Tag, "DropIndicator"));
            if (oldIndicator is not null) oldIndicator.Opacity = 0;
        }
        _organizerDropTarget = null;
    }

    private void UpdateOrganizerDropIndicator(DependencyObject originalSource, Point pointer, ListBoxItem targetItem)
    {
        var card = FindOrganizerPageCard(originalSource);
        var indicator = card is null ? null : FindVisualChild<Border>(card,
            child => Equals(child.Tag, "DropIndicator"));
        if (indicator is null) { ClearOrganizerDropIndicator(); return; }
        if (!ReferenceEquals(_organizerDropTarget, targetItem)) ClearOrganizerDropIndicator();
        _organizerDropTarget = targetItem;
        bool after = pointer.X >= targetItem.ActualWidth / 2;
        indicator.HorizontalAlignment = after ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        indicator.Margin = after ? new Thickness(0, 0, -8, 0) : new Thickness(-8, 0, 0, 0);
        indicator.BeginAnimation(OpacityProperty, null);
        indicator.Opacity = 1;
    }

    private Dictionary<int, Point> CaptureOrganizerPagePositions(ListBox list)
    {
        var positions = new Dictionary<int, Point>();
        for (int index = 0; index < list.Items.Count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item ||
                !item.IsVisible) continue;
            try
            {
                positions[index] = item.TransformToAncestor(list).Transform(new Point(0, 0));
            }
            catch (InvalidOperationException) { }
        }
        return positions;
    }

    private void AnimateOrganizerPageReflow(ListBox list, IReadOnlyDictionary<int, Point> oldPositions, IReadOnlyList<int> newOrder)
    {
        if (_reduceMotion || oldPositions.Count == 0) return;
        list.UpdateLayout();
        for (int newIndex = 0; newIndex < newOrder.Count; newIndex++)
        {
            int oldIndex = newOrder[newIndex];
            if (!oldPositions.TryGetValue(oldIndex, out var oldPoint) ||
                list.ItemContainerGenerator.ContainerFromIndex(newIndex) is not ListBoxItem item ||
                !item.IsVisible) continue;
            try
            {
                Point newPoint = item.TransformToAncestor(list).Transform(new Point(0, 0));
                var offset = new TranslateTransform(oldPoint.X - newPoint.X, oldPoint.Y - newPoint.Y);
                item.RenderTransform = offset;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                offset.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
                var settleY = new DoubleAnimation(0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease };
                settleY.Completed += (_, _) =>
                {
                    if (ReferenceEquals(item.RenderTransform, offset))
                        item.RenderTransform = Transform.Identity;
                };
                offset.BeginAnimation(TranslateTransform.YProperty, settleY);
            }
            catch (InvalidOperationException) { }
        }
    }

    private void AutoScrollOrganizerDuringDrag(ListBox list, Point pointer)
    {
        var scroll = FindVisualChild<ScrollViewer>(list);
        if (scroll is null || scroll.ScrollableHeight <= 0) return;
        const double edge = 42, step = 18;
        if (pointer.Y < edge) scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - step));
        else if (pointer.Y > scroll.ActualHeight - edge)
            scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, scroll.VerticalOffset + step));
    }

    private void OrganizerPageCard_DragOver(object sender, DragEventArgs e)
    {
        bool validDrop = e.Data.GetDataPresent(typeof(int[])) ||
            (e.Data.GetDataPresent(DataFormats.FileDrop) &&
             e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
             paths.Any(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)));
        if (validDrop && sender is Border card)
            card.Opacity = 0.9;
    }

    private void OrganizerPageCard_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border card)
            card.Opacity = 1;
    }

    private void Thumb_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(int[])))
        {
            var target = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
            if (target is not null)
                UpdateOrganizerDropIndicator((DependencyObject)e.OriginalSource, e.GetPosition(target), target);
            else
                ClearOrganizerDropIndicator();

            // Keep scrolling responsive even when the pointer is over the
            // empty area at the end of the thumbnail grid.
            AutoScrollOrganizerDuringDrag(sender as ListBox ?? OrganizerPageList,
                e.GetPosition(sender as ListBox ?? OrganizerPageList));
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(path => string.Equals(
                System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void Thumb_Drop(object sender, DragEventArgs e)
    {
        ClearOrganizerDropIndicator();
        var list = sender as ListBox ?? OrganizerPageList;
        var targetItem = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        int pageCount = ViewModel.ActiveTab?.PageCount ?? 0;
        int[] sourceIndices = e.Data.GetDataPresent(typeof(int[]))
            ? (int[])e.Data.GetData(typeof(int[]))
            : [];
        int insertAt = pageCount;
        if (targetItem?.DataContext is PdfPageViewModel targetPage)
        {
            var pointer = e.GetPosition(targetItem);
            int beforeTarget = targetPage.PageIndex;
            int afterTarget = targetPage.PageIndex + 1;
            insertAt = pointer.X >= targetItem.ActualWidth / 2 ? afterTarget : beforeTarget;

            // When a user grabs near the left edge of a thumbnail and drops it on
            // the immediately adjacent page to the right (or vice versa), the same
            // pointer offset can select the no-op half of the target card. If that
            // insertion would leave the page order unchanged, use the opposite half
            // so a natural page-to-page drag still reorders the pages.
            if (sourceIndices.Length > 0 &&
                !WouldReorderPages(sourceIndices, insertAt, pageCount))
            {
                int alternate = insertAt == beforeTarget ? afterTarget : beforeTarget;
                if (WouldReorderPages(sourceIndices, alternate, pageCount))
                    insertAt = alternate;
            }
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
        {
            var pdfFiles = droppedFiles
                .Where(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (pdfFiles.Length > 0)
            {
                e.Handled = true;
                await ViewModel.InsertPdfFilesAtIndexAsync(insertAt, pdfFiles);
                return;
            }
        }

        if (!e.Data.GetDataPresent(typeof(int[]))) return;
        if (ViewModel.ActiveTab is { } activeTab)
        {
            var oldOrder = Enumerable.Range(0, activeTab.PageCount).ToList();
            var selected = sourceIndices.Distinct()
                .Where(index => index >= 0 && index < oldOrder.Count)
                .Order()
                .ToList();

            // Match the ViewModel's drop validation before calculating any
            // visual reflow. A rejected drop must not animate pages into a
            // temporary order that was never committed to the document.
            if (selected.Count == 0 || insertAt < 0 || insertAt > activeTab.PageCount ||
                (insertAt < activeTab.PageCount && selected.Contains(insertAt)))
            {
                e.Handled = true;
                return;
            }

            var expectedOrder = oldOrder.Where(index => !selected.Contains(index)).ToList();
            int insertion = Math.Clamp(
                insertAt - selected.Count(index => index < insertAt),
                0,
                expectedOrder.Count);
            expectedOrder.InsertRange(insertion, selected);
            if (expectedOrder.SequenceEqual(oldOrder))
            {
                e.Handled = true;
                return;
            }

            var oldPositions = CaptureOrganizerPagePositions(list);
            bool reorderSucceeded = await ViewModel.ReorderPagesAsync(sourceIndices, insertAt);
            if (reorderSucceeded)
                AnimateOrganizerPageReflow(list, oldPositions, expectedOrder);
        }
        e.Handled = true;
    }


    private static bool WouldReorderPages(IReadOnlyCollection<int> pageIndices, int targetIndex, int pageCount)
    {
        var selected = pageIndices.Distinct()
            .Where(index => index >= 0 && index < pageCount)
            .Order()
            .ToList();
        if (selected.Count == 0 || targetIndex < 0 || targetIndex > pageCount ||
            (targetIndex < pageCount && selected.Contains(targetIndex)))
            return false;

        var order = Enumerable.Range(0, pageCount)
            .Where(index => !selected.Contains(index))
            .ToList();
        int insertionIndex = targetIndex - selected.Count(index => index < targetIndex);
        order.InsertRange(Math.Clamp(insertionIndex, 0, order.Count), selected);
        return !order.SequenceEqual(Enumerable.Range(0, pageCount));
    }

    private void OrganizerPanel_DragOver(object sender, DragEventArgs e)
    {
        bool hasPdfFiles = e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase));
        e.Effects = hasPdfFiles && ViewModel.ActiveTab is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OrganizerPanel_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        var pdfFiles = paths.Where(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pdfFiles.Length == 0 || ViewModel.ActiveTab is null) return;
        int insertAt = GetOrganizerSelectedPageIndices() is { Count: > 0 } selected
            ? selected[0]
            : ViewModel.ActiveTab.PageCount;
        e.Handled = true;
        await ViewModel.InsertPdfFilesAtIndexAsync(insertAt, pdfFiles);
    }

    private void CombinePanel_DragOver(object sender, DragEventArgs e)
    {
        bool hasPdfFiles = e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(path => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase));
        e.Effects = hasPdfFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void CombinePanel_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        ViewModel.AddPdfsToCombine(paths);
        e.Handled = true;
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

public sealed class OrganizerPageDragAdorner : Adorner
{
    private readonly VisualBrush _visualBrush;
    private readonly Size _previewSize;
    private Point _position;

    public OrganizerPageDragAdorner(UIElement adornedElement, UIElement pageVisual) : base(adornedElement)
    {
        IsHitTestVisible = false;
        _visualBrush = new VisualBrush(pageVisual) { Opacity = 0.88, Stretch = Stretch.Uniform };
        _previewSize = new Size(Math.Min(204, Math.Max(120, pageVisual.RenderSize.Width)),
            Math.Min(270, Math.Max(150, pageVisual.RenderSize.Height)));
    }

    public void UpdatePosition(Point position)
    {
        double x = position.X + 18;
        double y = position.Y + 18;
        if (AdornedElement is FrameworkElement host)
        {
            x = Math.Clamp(x, 0, Math.Max(0, host.ActualWidth - _previewSize.Width));
            y = Math.Clamp(y, 0, Math.Max(0, host.ActualHeight - _previewSize.Height));
        }

        _position = new Point(x, y);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var rect = new Rect(_position, _previewSize);
        drawingContext.DrawRoundedRectangle(_visualBrush,
            new Pen(new SolidColorBrush(Color.FromArgb(190, 80, 135, 245)), 1.5), rect, 9, 9);
    }
}
