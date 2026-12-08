using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;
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
    private Task _pendingCanvasChange = Task.CompletedTask;
    private bool _isPdfEditMode;
    private bool _isLeftSidebarVisible = true;
    private bool _isInspectorVisible = true;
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
        UpdatePanelToggleButtons();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveTab))
                ReturnToViewMode();
        };
        Activated += (_, _) => ViewModel.RefreshDefaultAppStatus();
    }

    // Top bar
    private void Open_Click(object sender, RoutedEventArgs e) => ViewModel.OpenFilesDialog();
    private void NewBlank_Click(object sender, RoutedEventArgs e) => ViewModel.CreateNewBlankTab();
    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAfterInlineCommitAsync();
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveAfterInlineCommitAsync(forceSaveAs: true);
    private void Print_Click(object sender, RoutedEventArgs e) => ViewModel.OpenPrintDialog();
    private void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(
        "PDF EDITOR\nMADE BY M ADEEL\nVersion 1.0.0\n\nA standalone Windows PDF editor.",
        "About PDF EDITOR", MessageBoxButton.OK, MessageBoxImage.Information);
    private void Undo_Click(object sender, RoutedEventArgs e) => ViewModel.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => ViewModel.Redo();
    private void ToggleTheme_Click(object sender, RoutedEventArgs e) => ViewModel.IsDarkTheme = !ViewModel.IsDarkTheme;
    private void DefaultPdfApp_Click(object sender, RoutedEventArgs e) => ViewModel.OpenDefaultPdfAppSettings();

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
                case Key.E: EnterPdfEditing(); break;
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
                if (!_isPdfEditMode) EnterPdfEditing();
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

    private void EnterPdfEditing()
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
        UpdateTextContextToolbar();
    }

    private void EditPdfEntry_Click(object sender, RoutedEventArgs e)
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
        NormalActionRibbon.Visibility = Visibility.Visible;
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

    private void FitWidth_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveTab is null || ViewModel.ActiveTab.Pages.Count == 0) return;
        double avail = Math.Max(300, PageScrollViewer.ViewportWidth - 64);
        double pageW = ViewModel.ActiveTab.Pages[ViewModel.ActiveTab.CurrentPageIndex].WidthPt;
        ViewModel.ActiveTab.Zoom = Math.Clamp(avail / Math.Max(100, pageW), 0.25, 3.0);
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
            DragDrop.DoDragDrop(ThumbnailList, _draggedPage, DragDropEffects.Move);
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
