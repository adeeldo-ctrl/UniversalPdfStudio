using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Controls;

public partial class PdfPageCanvas : UserControl
{
    public static readonly DependencyProperty ZoomProperty =
        DependencyProperty.Register(nameof(Zoom), typeof(double), typeof(PdfPageCanvas), new PropertyMetadata(1.0));

    public static readonly DependencyProperty ActiveToolProperty =
        DependencyProperty.Register(nameof(ActiveTool), typeof(ToolMode), typeof(PdfPageCanvas),
            new PropertyMetadata(ToolMode.Select, (d, _) => ((PdfPageCanvas)d).RebuildDetectedLayer()));

    public static readonly DependencyProperty ActiveColorHexProperty =
        DependencyProperty.Register(nameof(ActiveColorHex), typeof(string), typeof(PdfPageCanvas), new PropertyMetadata("#EF4444"));

    public static readonly DependencyProperty SelectedAnnotationProperty =
        DependencyProperty.Register(nameof(SelectedAnnotation), typeof(PageAnnotation), typeof(PdfPageCanvas),
            new PropertyMetadata(null, (d, _) =>
            {
                var canvas = (PdfPageCanvas)d;
                // Selection changes can arrive while the user is typing. Rebuilding the
                // entire annotation layer would destroy and recreate the live TextBox,
                // causing the page/editor to flash and the caret to jump.
                if (canvas._activeInlineBox is null)
                    canvas.RebuildAnnotationLayer();
            }));
    public static readonly DependencyProperty ActiveStampTextProperty =
        DependencyProperty.Register(nameof(ActiveStampText), typeof(string), typeof(PdfPageCanvas),
            new PropertyMetadata("APPROVED"));

    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public ToolMode ActiveTool
    {
        get => (ToolMode)GetValue(ActiveToolProperty);
        set => SetValue(ActiveToolProperty, value);
    }

    public string ActiveColorHex
    {
        get => (string)GetValue(ActiveColorHexProperty);
        set => SetValue(ActiveColorHexProperty, value);
    }

    public PageAnnotation? SelectedAnnotation
    {
        get => (PageAnnotation?)GetValue(SelectedAnnotationProperty);
        set => SetValue(SelectedAnnotationProperty, value);
    }

    public string ActiveStampText
    {
        get => (string)GetValue(ActiveStampTextProperty);
        set => SetValue(ActiveStampTextProperty, value);
    }

    public event Action<PdfPageViewModel, PageAnnotation>? AnnotationCreated;
    public event Action<PageAnnotation>? AnnotationSelected;
    public event Action<PageAnnotation>? AnnotationChanged;
    public event Action<PageAnnotation>? AnnotationGestureStarted;
    public event Action<PageAnnotation>? InlineTextEditorFocused;
    public event Action<PdfPageViewModel, Point>? ImagePlacementRequested;
    public event Action<PdfPageViewModel, Point>? SignaturePlacementRequested;
    public event Action<PdfPageViewModel>? PageFocused;
    public event Action? DeleteSelectedRequested;

    private PdfPageViewModel? _vm;
    private bool _isDrawing;
    private Point _drawStart;
    private FrameworkElement? _drawPreview;
    private readonly List<Point> _inkStrokePoints = [];
    private readonly HashSet<PageAnnotation> _groupSelection = [];
    private bool _isUpdatingGroupSelection;
    private string? _pendingInlineEditId;
    private TextBox? _activeInlineBox;
    private PageAnnotation? _activeInlineAnnotation;
    private Point? _pendingInlineCaretPoint;

    public PdfPageCanvas()
    {
        InitializeComponent();
        Focusable = true;
        PreviewKeyDown += OnCanvasPreviewKeyDown;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnCanvasPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Never steal editing keys from a live text editor or another text-entry control.
        if (Keyboard.FocusedElement is TextBoxBase) return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.A && _vm is not null)
        {
            _groupSelection.Clear();
            _isUpdatingGroupSelection = true;
            try
            {
                foreach (var item in _vm.Annotations.Where(item => !item.IsDeletedReplacement))
                {
                    item.IsSelected = true;
                    _groupSelection.Add(item);
                }
            }
            finally
            {
                _isUpdatingGroupSelection = false;
            }
            if (_groupSelection.Count > 0)
                AnnotationSelected?.Invoke(_groupSelection.First());
            RebuildAnnotationLayer();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_isDrawing)
            {
                _isDrawing = false;
                AnnotationLayer.ReleaseMouseCapture();
                if (_drawPreview is not null)
                    AnnotationLayer.Children.Remove(_drawPreview);
                _drawPreview = null;
                _inkStrokePoints.Clear();
                e.Handled = true;
                return;
            }

            if (SelectedAnnotation is not null || _groupSelection.Count > 0)
            {
                _isUpdatingGroupSelection = true;
                try
                {
                    foreach (var item in _groupSelection)
                        item.IsSelected = false;
                    _groupSelection.Clear();
                }
                finally
                {
                    _isUpdatingGroupSelection = false;
                }
                AnnotationSelected?.Invoke(null!);
                RebuildAnnotationLayer();
                Focus();
                e.Handled = true;
            }
            return;
        }

        if (SelectedAnnotation is not { } ann || _vm is null ||
            ann.PageIndex != _vm.PageIndex)
            return;

        // Delete only the selected annotation object. The underlying PDF page content
        // is never removed by this shortcut.
        if (e.Key is Key.Delete or Key.Back)
        {
            if (_vm.Annotations.Contains(ann))
            {
                // Delegate deletion to the document view-model so the normal undo
                // snapshot/history path is used instead of mutating the collection here.
                DeleteSelectedRequested?.Invoke();
                Focus();
                e.Handled = true;
            }
            return;
        }

        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            NudgeSelectedAnnotation(e.Key, (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
            e.Handled = true;
        }
    }

    // Shared by the canvas and window-level keyboard routing so arrow nudging works
    // even when focus is on a toolbar or another non-text control.
    public bool NudgeSelectedAnnotation(Key key, bool fineMovement = false)
    {
        if (_vm is null || SelectedAnnotation is not { } ann ||
            ann.PageIndex != _vm.PageIndex ||
            key is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return false;

        double step = fineMovement ? 10 : 1;
        double dx = key == Key.Left ? -step : key == Key.Right ? step : 0;
        double dy = key == Key.Up ? -step : key == Key.Down ? step : 0;
        List<PageAnnotation> moving = ann.IsSelected
            ? _vm.Annotations.Where(candidate => candidate.IsSelected).ToList()
            : new List<PageAnnotation> { ann };
        if (moving.Count == 0) moving = new List<PageAnnotation> { ann };

        var targets = moving.Select(item => new
        {
            Item = item,
            X = Math.Clamp(item.X + dx, 0, Math.Max(0, _vm.WidthPt - item.Width)),
            Y = Math.Clamp(item.Y + dy, 0, Math.Max(0, _vm.HeightPt - item.Height))
        }).Where(target => Math.Abs(target.X - target.Item.X) >= 0.001 ||
                           Math.Abs(target.Y - target.Item.Y) >= 0.001).ToList();

        // One arrow-key press is one undoable movement, including a multi-selection.
        if (targets.Count > 0)
        {
            AnnotationGestureStarted?.Invoke(targets[0].Item);
            foreach (var target in targets)
            {
                target.Item.X = target.X;
                target.Item.Y = target.Y;
                AnnotationChanged?.Invoke(target.Item);
            }
        }
        return true;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // ItemsControl may recycle a page canvas for another page. Commit its live editor
        // while the old page view-model is still attached, so text/geometry cannot leak into
        // the next page or leave a stale TextBox layered over it.
        if (_activeInlineBox is not null)
            CommitInlineTextEdit();

        if (_vm is not null)
        {
            _vm.Annotations.CollectionChanged -= OnCollectionChanged;
            _vm.SearchHighlights.CollectionChanged -= OnCollectionChanged;
            _vm.DetectedTextBlocks.CollectionChanged -= OnCollectionChanged;
            _vm.DetectedImages.CollectionChanged -= OnCollectionChanged;
        }

        _vm = e.NewValue as PdfPageViewModel;
        if (_vm is not null)
        {
            _vm.Annotations.CollectionChanged += OnCollectionChanged;
            _vm.SearchHighlights.CollectionChanged += OnCollectionChanged;
            _vm.DetectedTextBlocks.CollectionChanged += OnCollectionChanged;
            _vm.DetectedImages.CollectionChanged += OnCollectionChanged;
        }

        RebuildSearchLayer();
        RebuildDetectedLayer();
        RebuildAnnotationLayer();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _vm?.SearchHighlights))
            RebuildSearchLayer();
        else if (ReferenceEquals(sender, _vm?.Annotations))
        {
            if (e.NewItems is not null)
                foreach (PageAnnotation item in e.NewItems)
                    item.PropertyChanged += OnAnnotationItemPropertyChanged;
            if (e.OldItems is not null)
                foreach (PageAnnotation item in e.OldItems)
                    item.PropertyChanged -= OnAnnotationItemPropertyChanged;
            RebuildAnnotationLayer();
        }
        else
        {
            RebuildDetectedLayer();
        }
    }

    private void OnAnnotationItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PageAnnotation ann) return;

        if (e.PropertyName is nameof(PageAnnotation.X) or nameof(PageAnnotation.Y)
            or nameof(PageAnnotation.Width) or nameof(PageAnnotation.Height))
        {
            UpdateAnnotationElementPosition(ann);
            return;
        }

        if (e.PropertyName == nameof(PageAnnotation.IsSelected))
        {
            if (!_isUpdatingGroupSelection)
                RebuildAnnotationLayer();
            return;
        }

        if (ReferenceEquals(ann, _activeInlineAnnotation) && _activeInlineBox is not null)
        {
            ApplyTextFormattingToTextBox(_activeInlineBox, ann);
            return;
        }

        RebuildAnnotationLayer();
    }

    private void RebuildSearchLayer()
    {
        SearchLayer.Children.Clear();
        if (_vm is null) return;

        var brush = new SolidColorBrush(Color.FromArgb(110, 250, 204, 21));
        var stroke = new SolidColorBrush(Color.FromArgb(220, 234, 179, 8));

        foreach (var box in _vm.SearchHighlights)
        {
            var rect = new Rectangle
            {
                Width = box.Width + 2,
                Height = box.Height + 2,
                Fill = brush,
                Stroke = stroke,
                StrokeThickness = 0.8,
                RadiusX = 2,
                RadiusY = 2
            };
            Canvas.SetLeft(rect, box.X - 1);
            Canvas.SetTop(rect, box.Y - 1);
            SearchLayer.Children.Add(rect);
        }
    }

    private void RebuildDetectedLayer()
    {
        DetectedLayer.Children.Clear();
        if (_vm is null || ActiveTool is not (ToolMode.EditContent or ToolMode.SelectImage or ToolMode.MoveContent))
        {
            DetectedLayer.IsHitTestVisible = false;
            AnnotationLayer.Background = Brushes.Transparent;
            return;
        }

        // Allow clicks on unedited background areas to pass cleanly through AnnotationLayer to DetectedLayer
        AnnotationLayer.Background = null;
        DetectedLayer.IsHitTestVisible = true;

        if (ActiveTool is ToolMode.EditContent or ToolMode.MoveContent)
        foreach (var tb in _vm.DetectedTextBlocks)
        {
            if (tb.IsEdited) continue;
            var border = new Border
            {
                Width = tb.Width,
                Height = tb.Height,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Cursor = ActiveTool == ToolMode.EditContent ? Cursors.IBeam : Cursors.SizeAll,
                ToolTip = $"Click to edit: \"{tb.Text}\""
            };
            border.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                PageFocused?.Invoke(_vm);
                Focus();
                if (ActiveTool is ToolMode.Select or ToolMode.MoveContent)
                {
                    var move = new PageAnnotation { PageIndex = _vm.PageIndex, Type = AnnotationType.EditedText,
                        SourceDetectedId = tb.Id, OriginalBounds = new RectPt(tb.X, tb.Y, tb.Width, tb.Height),
                        X = tb.X, Y = tb.Y, Width = tb.Width, Height = tb.Height, Text = tb.Text[tb.NativeTextPrefix.Length..],
                        FontFamily = tb.FontName, FontSize = tb.FontSize, IsBold = tb.IsBold, IsItalic = tb.IsItalic,
                        ColorHex = tb.ColorHex, BackgroundColorHex = "#FFFFFFFF" };
                    tb.IsEdited = true; RebuildDetectedLayer(); AnnotationCreated?.Invoke(_vm, move); return;
                }
                var click = args.GetPosition(border);
                // The hit target and editor now share the exact visible-glyph origin.
                _pendingInlineCaretPoint = new Point(click.X, click.Y);
                tb.IsEdited = true;
                var ann = new PageAnnotation
                {
                    PageIndex = _vm.PageIndex,
                    Type = AnnotationType.EditedText,
                    SourceDetectedId = tb.Id,
                    PdfiumObjectIndex = tb.PdfiumObjectIndex,
                    IsNativePdfTextEdit = true,
                    NativeTextPrefix = tb.NativeTextPrefix,
                    OriginalBounds = new RectPt(tb.X, tb.Y, tb.Width, tb.Height),
                    X = tb.X,
                    Y = tb.Y,
                    Width = Math.Max(8, tb.Width),
                    Height = Math.Max(8, tb.Height),
                    Text = tb.Text[tb.NativeTextPrefix.Length..],
                    FontFamily = tb.FontName,
                    FontSize = tb.FontSize,
                    OriginalNativeFontSize = tb.FontSize,
                    OriginalNativeColorHex = tb.ColorHex,
                    IsBold = tb.IsBold,
                    IsItalic = tb.IsItalic,
                    ColorHex = tb.ColorHex,
                    BackgroundColorHex = "#FFFFFFFF"
                };
                _pendingInlineEditId = ann.Id;
                RebuildDetectedLayer();
                AnnotationCreated?.Invoke(_vm, ann);
            };
            Canvas.SetLeft(border, tb.X);
            Canvas.SetTop(border, tb.Y);
            DetectedLayer.Children.Add(border);
        }

        if (ActiveTool is ToolMode.SelectImage or ToolMode.MoveContent)
        foreach (var img in _vm.DetectedImages)
        {
            if (img.IsEdited) continue;
            var border = new Border
            {
                Width = img.Width,
                Height = img.Height,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                ToolTip = "Click to move, resize, replace, or delete this image"
            };
            border.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                Focus();
                img.IsEdited = true;
                var ann = new PageAnnotation
                {
                    PageIndex = _vm.PageIndex,
                    Type = AnnotationType.EditedImage,
                    SourceDetectedId = img.Id,
                    OriginalBounds = new RectPt(img.X, img.Y, img.Width, img.Height),
                    X = img.X,
                    Y = img.Y,
                    Width = img.Width,
                    Height = img.Height,
                    ImageBytes = img.PngBytes,
                    BackgroundColorHex = "#FFFFFFFF"
                };
                RebuildDetectedLayer();
                AnnotationCreated?.Invoke(_vm, ann);
            };
            Canvas.SetLeft(border, img.X);
            Canvas.SetTop(border, img.Y);
            DetectedLayer.Children.Add(border);
        }
    }

    private void RebuildAnnotationLayer()
    {
        // Keep the live TextBox attached for the entire edit session. Collection and
        // selection notifications can request a refresh while another annotation changes;
        // defer that refresh until Commit removes the editor, avoiding caret loss/flicker.
        if (_activeInlineBox is not null)
        {
            return;
        }

        AnnotationLayer.Children.Clear();
        if (_vm is null) return;

        foreach (var ann in _vm.Annotations)
        {
            // Cover patch if replacing/deleting existing PDF content
            if (!ann.IsNativePdfTextEdit && ann.OriginalBounds is { } orig && ann.Type is AnnotationType.EditedText or AnnotationType.EditedImage)
            {
                var cover = new Rectangle
                {
                    Width = orig.Width + 2,
                    Height = orig.Height + 2,
                    Fill = ParseBrush(ann.BackgroundColorHex, 1.0),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(cover, orig.X - 1);
                Canvas.SetTop(cover, orig.Y - 1);
                AnnotationLayer.Children.Add(cover);
                if (ann.IsDeletedReplacement) continue;
            }

            var container = CreateAnnotationVisual(ann);
            container.Tag = ann;
            Canvas.SetLeft(container, ann.X);
            Canvas.SetTop(container, ann.Y);
            AnnotationLayer.Children.Add(container);

            if (ann.IsTextType && string.Equals(_pendingInlineEditId, ann.Id, StringComparison.Ordinal))
            {
                _pendingInlineEditId = null;
                Dispatcher.BeginInvoke(() =>
                {
                    // A selection refresh can replace this visual before the dispatcher callback runs.
                    var attachedHost = AnnotationLayer.Children
                        .OfType<Grid>()
                        .FirstOrDefault(candidate => ReferenceEquals(candidate.Tag, ann));
                    if (attachedHost is not null)
                        OpenInlineTextEditor(attachedHost, ann);
                });
            }
        }

        if (_vm.Annotations.Count(item => item.IsSelected) > 1)
            AddGroupResizeOverlay();
    }

    private void AddGroupResizeOverlay()
    {
        if (_vm is null) return;
        var selected = _vm.Annotations.Where(item => item.IsSelected).ToList();
        if (selected.Count < 2) return;

        double left = selected.Min(item => item.X);
        double top = selected.Min(item => item.Y);
        double right = selected.Max(item => item.X + item.Width);
        double bottom = selected.Max(item => item.Y + item.Height);
        double width = Math.Max(4, right - left);
        double height = Math.Max(4, bottom - top);
        // Avoid forcing small native text selections to jump to a large fixed size.
        double minGroupWidth = Math.Min(selected.Any(item => item.IsTextType) ? 24 : 12, Math.Min(_vm.WidthPt, width));
        double minGroupHeight = Math.Min(12, Math.Min(_vm.HeightPt, height));

        var frame = new Border
        {
            Width = width,
            Height = height,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1.2),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(frame, left);
        Canvas.SetTop(frame, top);
        Panel.SetZIndex(frame, 30);
        AnnotationLayer.Children.Add(frame);

        foreach (var (horizontal, vertical, cursor, hEdge, vEdge) in new[]
        {
            (HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, -1, -1),
            (HorizontalAlignment.Center, VerticalAlignment.Top, Cursors.SizeNS, 0, -1),
            (HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, 1, -1),
            (HorizontalAlignment.Left, VerticalAlignment.Center, Cursors.SizeWE, -1, 0),
            (HorizontalAlignment.Right, VerticalAlignment.Center, Cursors.SizeWE, 1, 0),
            (HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, -1, 1),
            (HorizontalAlignment.Center, VerticalAlignment.Bottom, Cursors.SizeNS, 0, 1),
            (HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, 1, 1)
        })
        {
            var handle = new Thumb
            {
                Width = 10,
                Height = 10,
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                Margin = new Thickness(horizontal == HorizontalAlignment.Left || horizontal == HorizontalAlignment.Right ? -5 : 0,
                    vertical == VerticalAlignment.Top || vertical == VerticalAlignment.Bottom ? -5 : 0, 0, 0),
                Cursor = cursor,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                ToolTip = "Resize selected group"
            };

            double startLeft = left, startTop = top, startWidth = width, startHeight = height;
            Dictionary<PageAnnotation, Rect> origins = [];
            double pendingGroupX = 0, pendingGroupY = 0;
            bool groupResizeSnapshotRequested = false;
            handle.DragStarted += (_, _) =>
            {
                pendingGroupX = pendingGroupY = 0;
                groupResizeSnapshotRequested = false;
                startLeft = selected.Min(item => item.X);
                startTop = selected.Min(item => item.Y);
                startWidth = selected.Max(item => item.X + item.Width) - startLeft;
                startHeight = selected.Max(item => item.Y + item.Height) - startTop;
                origins = selected.ToDictionary(item => item,
                    item => new Rect(item.X, item.Y, item.Width, item.Height));
            };
            handle.DragDelta += (_, e) =>
            {
                pendingGroupX += e.HorizontalChange;
                pendingGroupY += e.VerticalChange;
                if (!groupResizeSnapshotRequested &&
                    pendingGroupX * pendingGroupX + pendingGroupY * pendingGroupY < 9)
                    return;
                if (!groupResizeSnapshotRequested)
                {
                    if (selected.Count > 0) AnnotationGestureStarted?.Invoke(selected[0]);
                    groupResizeSnapshotRequested = true;
                }
                double scale = Math.Max(0.1, Zoom);
                // Group geometry is recalculated from the drag-start snapshot, so use
                // the cumulative pointer offset rather than only the latest delta.
                double dx = pendingGroupX / scale;
                double dy = pendingGroupY / scale;
                double newLeft = startLeft, newTop = startTop;
                double newRight = startLeft + startWidth, newBottom = startTop + startHeight;

                if (hEdge < 0) newLeft = Math.Clamp(startLeft + dx, 0, newRight - minGroupWidth);
                if (hEdge > 0) newRight = Math.Clamp(startLeft + startWidth + dx, newLeft + minGroupWidth, _vm.WidthPt);
                if (vEdge < 0) newTop = Math.Clamp(startTop + dy, 0, newBottom - minGroupHeight);
                if (vEdge > 0) newBottom = Math.Clamp(startTop + startHeight + dy, newTop + minGroupHeight, _vm.HeightPt);

                double sx = Math.Max(0.01, (newRight - newLeft) / startWidth);
                double sy = Math.Max(0.01, (newBottom - newTop) / startHeight);
                foreach (var pair in origins)
                {
                    var item = pair.Key;
                    var origin = pair.Value;
                    item.X = newLeft + (origin.X - startLeft) * sx;
                    item.Y = newTop + (origin.Y - startTop) * sy;
                    item.Width = Math.Max(item.IsTextType ? Math.Min(24, Math.Max(8, origin.Width)) : 12, origin.Width * sx);
                    item.Height = Math.Max(item.IsTextType ? Math.Min(12, Math.Max(8, origin.Height)) : 12, origin.Height * sy);
                }
            };
            handle.DragCompleted += (_, _) =>
            {
                if (!groupResizeSnapshotRequested) return;
                foreach (var item in selected)
                    AnnotationChanged?.Invoke(item);
                RebuildAnnotationLayer();
            };
            Panel.SetZIndex(handle, 31);
            // Handles are attached to the page canvas so their positions follow the
            // union bounds rather than any one annotation's local rectangle.
            var positioned = new Grid { Width = width, Height = height, IsHitTestVisible = true };
            positioned.Children.Add(handle);
            handle.IsHitTestVisible = true;
            Canvas.SetLeft(positioned, left);
            Canvas.SetTop(positioned, top);
            Panel.SetZIndex(positioned, 32);
            AnnotationLayer.Children.Add(positioned);
        }
    }

    private void UpdateAnnotationElementPosition(PageAnnotation ann)
    {
        foreach (FrameworkElement child in AnnotationLayer.Children)
        {
            if (ReferenceEquals(child.Tag, ann))
            {
                Canvas.SetLeft(child, ann.X);
                Canvas.SetTop(child, ann.Y);
                child.Width = ann.Width;
                child.Height = ann.Height;
                break;
            }
        }
    }

    private Grid CreateAnnotationVisual(PageAnnotation ann)
    {
        bool isSelected = ReferenceEquals(SelectedAnnotation, ann) || ann.IsSelected;
        var host = new Grid
        {
            Width = ann.Width,
            Height = ann.Height,
            Cursor = ActiveTool == ToolMode.EditContent ? Cursors.IBeam :
                ActiveTool == ToolMode.MoveContent || isSelected ? Cursors.SizeAll :
                ActiveTool == ToolMode.Select ? Cursors.Hand : Cursors.Arrow,
            ToolTip = ann.IsTextType
                ? "Click to select • Drag to move • Double-click to edit • Drag blue handles to resize"
                : "Click to select • Drag to move • Drag blue handles to resize • Green handle to rotate",
            Background = Brushes.Transparent
        };

        FrameworkElement content = ann.Type switch
        {
            AnnotationType.AddedText or AnnotationType.EditedText => CreateTextVisual(ann),
            AnnotationType.StickyNote => CreateStickyNoteVisual(ann),
            AnnotationType.Stamp => CreateStampVisual(ann),
            AnnotationType.AddedImage or AnnotationType.EditedImage or AnnotationType.Signature => CreateImageVisual(ann),
            AnnotationType.Highlight => new Rectangle
            {
                Fill = ParseBrush(ann.ColorHex, Math.Min(0.45, ann.Opacity)),
                RadiusX = 2,
                RadiusY = 2
            },
            AnnotationType.ShapeRect => new Rectangle
            {
                Stroke = ParseBrush(ann.ColorHex, ann.Opacity),
                StrokeThickness = ann.StrokeThickness,
                Fill = ParseOptionalBrush(ann.FillColorHex, ann.Opacity)
            },
            AnnotationType.ShapeEllipse => new Ellipse
            {
                Stroke = ParseBrush(ann.ColorHex, ann.Opacity),
                StrokeThickness = ann.StrokeThickness,
                Fill = ParseOptionalBrush(ann.FillColorHex, ann.Opacity)
            },
            AnnotationType.ShapeLine or AnnotationType.Underline or AnnotationType.Strikeout => CreateLineVisual(ann, false),
            AnnotationType.Ink => CreateInkVisual(ann),
            AnnotationType.ShapeArrow => CreateLineVisual(ann, true),
            _ => new Border()
        };

        content.RenderTransformOrigin = new Point(0.5, 0.5);
        content.RenderTransform = new RotateTransform(ann.RotationDegrees);
        host.Children.Add(content);

        if (isSelected)
        {
            host.Children.Add(new Border
            {
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.2),
                IsHitTestVisible = false
            });

            bool hasMultiSelection = _vm is not null && _vm.Annotations.Count(item => item.IsSelected) > 1;
            if (!hasMultiSelection)
            {
                bool isLineLike = ann.Type is AnnotationType.ShapeLine or AnnotationType.ShapeArrow
                    or AnnotationType.Underline or AnnotationType.Strikeout;
                // Rotate with a dedicated top handle; only the artwork rotates, while
                // the selection frame and resize handles remain easy to grab.
                var rotationHandle = new Thumb
                {
                    Width = 11,
                    Height = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -25, 0, 0),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    ToolTip = "Rotate object"
                };
                double rotationStart = ann.RotationDegrees;
                double pointerStartAngle = 0;
                bool rotationSnapshotRequested = false;
                rotationHandle.DragStarted += (_, _) =>
                {
                    rotationSnapshotRequested = false;
                    Point center = new(ann.X + ann.Width / 2, ann.Y + ann.Height / 2);
                    Point pointer = Mouse.GetPosition(AnnotationLayer);
                    pointerStartAngle = Math.Atan2(pointer.Y - center.Y, pointer.X - center.X) * 180 / Math.PI;
                    rotationStart = ann.RotationDegrees;
                };
                rotationHandle.DragDelta += (_, _) =>
                {
                    Point center = new(ann.X + ann.Width / 2, ann.Y + ann.Height / 2);
                    Point pointer = Mouse.GetPosition(AnnotationLayer);
                    double pointerAngle = Math.Atan2(pointer.Y - center.Y, pointer.X - center.X) * 180 / Math.PI;
                    double delta = pointerAngle - pointerStartAngle;
                    if (delta > 180) delta -= 360;
                    if (delta < -180) delta += 360;
                    // Do not create a rotation or undo item from a simple click on the handle.
                    if (!rotationSnapshotRequested && Math.Abs(delta) < 1.0)
                        return;
                    if (!rotationSnapshotRequested)
                    {
                        AnnotationGestureStarted?.Invoke(ann);
                        rotationSnapshotRequested = true;
                    }
                    ann.RotationDegrees = rotationStart + delta;
                    content.RenderTransform = new RotateTransform(ann.RotationDegrees);
                };
                rotationHandle.DragCompleted += (_, _) =>
                {
                    if (rotationSnapshotRequested)
                        AnnotationChanged?.Invoke(ann);
                };
                Panel.SetZIndex(rotationHandle, 21);
                host.Children.Add(rotationHandle);

                if (isLineLike)
            {
                AddGeometryHandle(HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.Cross,
                    (dx, dy) =>
                    {
                        double oldRight = ann.X + ann.Width;
                        double oldBottom = ann.Y + ann.Height;
                        double nx = Math.Clamp(ann.X + dx, 0, Math.Max(0, oldRight - 4));
                        double ny = Math.Clamp(ann.Y + dy, 0, Math.Max(0, oldBottom - 4));
                        ann.Width = Math.Max(4, oldRight - nx);
                        ann.Height = Math.Max(4, oldBottom - ny);
                        ann.X = nx;
                        ann.Y = ny;
                    });
                AddGeometryHandle(HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.Cross,
                    (dx, dy) =>
                    {
                        ann.Width = Math.Clamp(ann.Width + dx, 4, Math.Max(4, (_vm?.WidthPt ?? 612) - ann.X));
                        ann.Height = Math.Clamp(ann.Height + dy, 4, Math.Max(4, (_vm?.HeightPt ?? 792) - ann.Y));
                    });
            }
            else
            {
                AddResizeHandle(HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, -1, -1);
                AddResizeHandle(HorizontalAlignment.Center, VerticalAlignment.Top, Cursors.SizeNS, 0, -1);
                AddResizeHandle(HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, 1, -1);
                AddResizeHandle(HorizontalAlignment.Left, VerticalAlignment.Center, Cursors.SizeWE, -1, 0);
                AddResizeHandle(HorizontalAlignment.Right, VerticalAlignment.Center, Cursors.SizeWE, 1, 0);
                AddResizeHandle(HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, -1, 1);
                AddResizeHandle(HorizontalAlignment.Center, VerticalAlignment.Bottom, Cursors.SizeNS, 0, 1);
                AddResizeHandle(HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, 1, 1);
            }
            }

            void AddResizeHandle(HorizontalAlignment horizontal, VerticalAlignment vertical,
                Cursor cursor, int horizontalEdge, int verticalEdge)
            {
                AddGeometryHandle(horizontal, vertical, cursor, (dx, dy) =>
                {
                    // Keep resize usable for small native PDF text runs too. A fixed 160×30
                    // minimum made short labels jump larger as soon as a handle was dragged.
                    double minWidth = ann.IsTextType ? Math.Min(24, Math.Max(8, ann.Width)) : 12;
                    double minHeight = ann.IsTextType ? Math.Min(12, Math.Max(8, ann.Height)) : 12;
                    double left = ann.X, top = ann.Y, width = ann.Width, height = ann.Height;
                    if (horizontalEdge < 0)
                    {
                        double shift = Math.Clamp(dx, -left, width - minWidth);
                        left += shift; width -= shift;
                    }
                    else if (horizontalEdge > 0)
                        width = Math.Clamp(width + dx, minWidth, Math.Max(minWidth, (_vm?.WidthPt ?? 612) - left));

                    if (verticalEdge < 0)
                    {
                        double shift = Math.Clamp(dy, -top, height - minHeight);
                        top += shift; height -= shift;
                    }
                    else if (verticalEdge > 0)
                        height = Math.Clamp(height + dy, minHeight, Math.Max(minHeight, (_vm?.HeightPt ?? 792) - top));

                    ann.X = left; ann.Y = top; ann.Width = width; ann.Height = height;
                });
            }

            void AddGeometryHandle(HorizontalAlignment horizontal, VerticalAlignment vertical,
                Cursor cursor, Action<double, double> resize)
            {
                var handle = new Thumb
                {
                    Width = 9,
                    Height = 9,
                    HorizontalAlignment = horizontal,
                    VerticalAlignment = vertical,
                    Margin = new Thickness(horizontal == HorizontalAlignment.Left ? -4 :
                        horizontal == HorizontalAlignment.Right ? -4 : 0,
                        vertical == VerticalAlignment.Top ? -4 :
                        vertical == VerticalAlignment.Bottom ? -4 : 0, 0, 0),
                    Cursor = cursor,
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(0.8),
                    ToolTip = "Resize object"
                };
                double pendingResizeX = 0;
                double pendingResizeY = 0;
                double appliedResizeX = 0;
                double appliedResizeY = 0;
                bool resizeSnapshotRequested = false;
                handle.DragStarted += (_, _) =>
                {
                    pendingResizeX = pendingResizeY = 0;
                    appliedResizeX = appliedResizeY = 0;
                    resizeSnapshotRequested = false;
                };
                handle.DragDelta += (_, e) =>
                {
                    // Wait for a deliberate movement before changing geometry or creating
                    // an undo entry. Accumulate the initial sub-threshold deltas so no
                    // movement is lost when the threshold is crossed.
                    pendingResizeX += e.HorizontalChange;
                    pendingResizeY += e.VerticalChange;
                    if (!resizeSnapshotRequested &&
                        pendingResizeX * pendingResizeX + pendingResizeY * pendingResizeY < 9)
                        return;
                    if (!resizeSnapshotRequested)
                    {
                        AnnotationGestureStarted?.Invoke(ann);
                        resizeSnapshotRequested = true;
                    }

                    double scale = Math.Max(0.1, Zoom);
                    double totalX = pendingResizeX / scale;
                    double totalY = pendingResizeY / scale;
                    resize(totalX - appliedResizeX, totalY - appliedResizeY);
                    appliedResizeX = totalX;
                    appliedResizeY = totalY;
                };
                handle.DragCompleted += (_, _) =>
                {
                    if (resizeSnapshotRequested)
                        AnnotationChanged?.Invoke(ann);
                };
                Panel.SetZIndex(handle, 20);
                host.Children.Add(handle);
            }
        }

        // Drag to move
        Point dragStart = default;
        Dictionary<PageAnnotation, Point> dragOrigins = [];
        bool dragging = false;
        bool dragThresholdPassed = false;
        bool gestureSnapshotRequested = false;

        host.MouseLeftButtonDown += (_, e) =>
        {
            // Resize thumbs must own their mouse gesture; do not turn a resize into a
            // text-editor click or restart the inline editing session.
            if (FindVisualAncestor<Thumb>(e.OriginalSource as DependencyObject) is not null)
            {
                e.Handled = true;
                return;
            }

            // Let drawing/placement tools receive clicks that land on an existing
            // annotation. Otherwise the annotation host swallows the event and makes
            // it impossible to draw a new mark over previously added content.
            if (ActiveTool is not (ToolMode.Select or ToolMode.MoveContent or ToolMode.EditContent))
                return;

            if (_vm is not null) PageFocused?.Invoke(_vm);
            e.Handled = true;

            // Start the inline editor before publishing the selection change. The selection
            // callback can refresh annotation visuals; by marking the editor active first,
            // that refresh is skipped and the live TextBox/caret remain attached and stable.
            if (ann.IsTextType && ActiveTool == ToolMode.EditContent)
            {
                _pendingInlineCaretPoint = e.GetPosition(host);
                OpenInlineTextEditor(host, ann);
                AnnotationSelected?.Invoke(ann);
                return;
            }

            if (ann.IsTextType && ActiveTool == ToolMode.Select &&
                e.ClickCount >= 2 && !ann.IsNativePdfTextEdit)
            {
                _pendingInlineCaretPoint = e.GetPosition(host);
                OpenInlineTextEditor(host, ann);
                AnnotationSelected?.Invoke(ann);
                return;
            }

            // Ctrl+click toggles an individual annotation in the current page's group.
            // Suppress per-item visual rebuilds until the primary selection is updated.
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && ActiveTool == ToolMode.Select)
            {
                _isUpdatingGroupSelection = true;
                try
                {
                    if (ann.IsSelected)
                    {
                        ann.IsSelected = false;
                        _groupSelection.Remove(ann);
                    }
                    else
                    {
                        ann.IsSelected = true;
                        _groupSelection.Add(ann);
                    }
                }
                finally
                {
                    _isUpdatingGroupSelection = false;
                }

                PageAnnotation? primary = _groupSelection.FirstOrDefault();
                AnnotationSelected?.Invoke(primary!);
                RebuildAnnotationLayer();
                return;
            }
            else
            {
                // A normal click starts a fresh single selection unless the clicked item
                // is already part of a multi-selection group.
                if (!ann.IsSelected && _groupSelection.Count > 0)
                {
                    _isUpdatingGroupSelection = true;
                    try
                    {
                        foreach (var selected in _groupSelection)
                            selected.IsSelected = false;
                        _groupSelection.Clear();
                    }
                    finally
                    {
                        _isUpdatingGroupSelection = false;
                    }
                }
                AnnotationSelected?.Invoke(ann);
            }
            // A single click selects and continues into the common drag handler.

            if (ActiveTool is not (ToolMode.Select or ToolMode.MoveContent)) return;

            Focus();
            dragging = true;
            dragThresholdPassed = false;
            gestureSnapshotRequested = false;
            dragStart = e.GetPosition(AnnotationLayer);
            List<PageAnnotation> moving = ann.IsSelected
                ? _vm?.Annotations.Where(candidate => candidate.IsSelected).ToList() ?? new List<PageAnnotation> { ann }
                : new List<PageAnnotation> { ann };
            if (moving.Count == 0) moving = new List<PageAnnotation> { ann };
            dragOrigins = moving.ToDictionary(candidate => candidate, candidate => new Point(candidate.X, candidate.Y));
            host.CaptureMouse();
        };

        host.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            var cur = e.GetPosition(AnnotationLayer);
            double dx = cur.X - dragStart.X;
            double dy = cur.Y - dragStart.Y;
            // Ignore hand tremor/click jitter until the pointer has moved a few page DIPs.
            // This keeps a simple selection click from nudging an object without an undo step.
            if (!dragThresholdPassed && dx * dx + dy * dy < 9)
                return;
            dragThresholdPassed = true;
            var nextPositions = dragOrigins.Select(pair => new
            {
                Item = pair.Key,
                X = Math.Clamp(pair.Value.X + dx, 0, Math.Max(0, (_vm?.WidthPt ?? 612) - pair.Key.Width)),
                Y = Math.Clamp(pair.Value.Y + dy, 0, Math.Max(0, (_vm?.HeightPt ?? 792) - pair.Key.Height))
            }).Where(next => Math.Abs(next.X - next.Item.X) > 0.001 ||
                             Math.Abs(next.Y - next.Item.Y) > 0.001).ToList();
            if (nextPositions.Count == 0)
                return;

            if (!gestureSnapshotRequested)
            {
                AnnotationGestureStarted?.Invoke(ann);
                gestureSnapshotRequested = true;
            }
            foreach (var next in nextPositions)
            {
                next.Item.X = next.X;
                next.Item.Y = next.Y;
            }
        };

        host.MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            dragThresholdPassed = false;
            gestureSnapshotRequested = false;
            host.ReleaseMouseCapture();
            var changed = dragOrigins.Keys.Where(item =>
                Math.Abs(item.X - dragOrigins[item].X) > 1.5 ||
                Math.Abs(item.Y - dragOrigins[item].Y) > 1.5).ToList();
            bool moved = changed.Count > 0;
            if (moved)
            {
                foreach (var item in changed)
                    AnnotationChanged?.Invoke(item);
                if (changed.Count > 1)
                    RebuildAnnotationLayer();
                // A one-shot Move Content action returns to the normal Select tool
                // as soon as the drag finishes, rather than leaving move mode armed.
                if (ActiveTool == ToolMode.MoveContent)
                    ActiveTool = ToolMode.Select;
            }
            else if (ann.IsTextType && (ActiveTool == ToolMode.EditContent ||
                     ActiveTool == ToolMode.Select && e.ClickCount >= 2))
            {
                OpenInlineTextEditor(host, ann);
            }
        };

        return host;
    }

    private void OpenInlineTextEditor(Grid host, PageAnnotation ann)
    {
        if (_activeInlineBox is not null && ReferenceEquals(_activeInlineAnnotation, ann))
        {
            _activeInlineBox.Focus();
            return;
        }

        var initialState = new InlineTextState(ann.Text, ann.FontFamily, ann.FontSize,
            ann.IsBold, ann.IsItalic, ann.ColorHex, ann.TextAlign);
        double initialWidth = ann.Width;
        double initialHeight = ann.Height;
        double initialX = ann.X;
        double initialY = ann.Y;
        bool completed = false;
        var tb = new TextBox
        {
            Text = ann.Text,
            AcceptsReturn = true,
            AcceptsTab = true,
            IsUndoEnabled = true,
            UndoLimit = 2000,
            TextWrapping = TextWrapping.Wrap,
            // Keep the source object's dimensions fixed while still letting users reach
            // every character in longer replacements. Scrolling stays inside this editor
            // and never changes the position of surrounding PDF content.
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Keep the editor surface opaque while editing native PDF text so the
            // original glyphs underneath are not drawn twice. The move grip itself is
            // transparent and compact, independent of this text-entry surface.
            Background = new SolidColorBrush(Color.FromArgb(250, 255, 255, 255)),
            // Only the active text object receives a visible selection frame. Its fill
            // masks the original glyphs to prevent doubled text while the outline stays clear.
            BorderThickness = new Thickness(0),
            ToolTip = "Edit text here. The PDF box stays in place; use the small move grip to move it and the corner handle to resize.",
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(0),
            MinHeight = 8,
            MinWidth = 8,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        ApplyTextFormattingToTextBox(tb, ann);
        tb.Focusable = true;
        tb.IsTabStop = true;
        AutomationProperties.SetName(tb, "Inline PDF text editor");
        tb.Loaded += (_, _) => FocusEditorAtPendingCaret();

        _activeInlineBox = tb;
        _activeInlineAnnotation = ann;
        // Keep the editor on the exact source bounds. Typing must never resize or
        // reposition the PDF object; only the explicit move/resize grips may do that.
        tb.Width = Math.Clamp(ann.Width, 8, Math.Max(8, (_vm?.WidthPt ?? 612) - ann.X));
        if (ann.IsNativePdfTextEdit)
        {
            // A replacement may grow to the right, but its left edge is fixed at
            // the original visible-glyph origin. Never expand into leading whitespace.
            tb.TextWrapping = TextWrapping.NoWrap;
            tb.TextChanged += (_, _) =>
            {
                if (!host.Children.Contains(tb)) return;
                double pageRight = _vm?.WidthPt ?? 612;
                double maxWidth = Math.Max(8, pageRight - ann.X);
                // Remove the explicit current width for measurement; otherwise WPF
                // reports the old width and the editor cannot grow as text is appended.
                double currentWidth = tb.Width;
                tb.Width = double.NaN;
                tb.Measure(new Size(maxWidth, Math.Max(8, ann.Height)));
                double measuredWidth = tb.DesiredSize.Width;
                tb.Width = currentWidth;
                double expandedWidth = Math.Clamp(measuredWidth + 2, initialWidth, maxWidth);
                if (expandedWidth > currentWidth + 0.25)
                {
                    tb.Width = expandedWidth;
                    host.Width = expandedWidth;
                    ann.Width = expandedWidth;
                    if (activeTextFrame is not null) activeTextFrame.Width = expandedWidth;
                }
            };
        }
        tb.Height = Math.Clamp(ann.Height, 8, Math.Max(8, (_vm?.HeightPt ?? 792) - ann.Y));
        tb.HorizontalAlignment = HorizontalAlignment.Left;
        tb.VerticalAlignment = VerticalAlignment.Top;
        host.Children.Add(tb);

        // A separate non-hit-testable outline keeps the editor's text origin unchanged.
        // Only this active object gets a blue frame; all other text hit targets stay invisible.
        Border? activeTextFrame = null;
        if (ann.IsNativePdfTextEdit)
        {
            activeTextFrame = new Border
            {
                Width = tb.Width,
                Height = tb.Height,
                BorderBrush = new SolidColorBrush(Color.FromArgb(190, 37, 99, 235)),
                BorderThickness = new Thickness(0.8),
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            };
            Panel.SetZIndex(activeTextFrame, 50);
            host.Children.Add(activeTextFrame);
        }

        // Keep a visible resize grip above the editor while typing. Resizing updates the
        // annotation geometry without ending the inline edit session.
        var inlineResizeGrip = new Thumb
        {
            Width = 13,
            Height = 13,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -6, -6),
            Cursor = Cursors.SizeNWSE,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Focusable = false,
            ToolTip = "Resize text box (only changes when you drag this handle)"
        };
        AutomationProperties.SetName(inlineResizeGrip, "Resize text box");
        double pendingInlineResizeX = 0, pendingInlineResizeY = 0;
        double appliedInlineResizeX = 0, appliedInlineResizeY = 0;
        bool inlineResizeSnapshotRequested = false;
        inlineResizeGrip.DragStarted += (_, _) =>
        {
            pendingInlineResizeX = pendingInlineResizeY = 0;
            appliedInlineResizeX = appliedInlineResizeY = 0;
            inlineResizeSnapshotRequested = false;
        };
        inlineResizeGrip.DragDelta += (_, e) =>
        {
            pendingInlineResizeX += e.HorizontalChange;
            pendingInlineResizeY += e.VerticalChange;
            if (!inlineResizeSnapshotRequested &&
                pendingInlineResizeX * pendingInlineResizeX + pendingInlineResizeY * pendingInlineResizeY < 9)
                return;
            if (!inlineResizeSnapshotRequested)
            {
                AnnotationGestureStarted?.Invoke(ann);
                inlineResizeSnapshotRequested = true;
            }
            double scale = Math.Max(0.1, Zoom);
            double totalX = pendingInlineResizeX / scale;
            double totalY = pendingInlineResizeY / scale;
            ann.Width = Math.Clamp(ann.Width + totalX - appliedInlineResizeX, 8,
                Math.Max(8, (_vm?.WidthPt ?? 612) - ann.X));
            ann.Height = Math.Clamp(ann.Height + totalY - appliedInlineResizeY, 8,
                Math.Max(8, (_vm?.HeightPt ?? 792) - ann.Y));
            appliedInlineResizeX = totalX;
            appliedInlineResizeY = totalY;
            tb.Width = ann.Width;
            tb.Height = ann.Height;
            host.Width = ann.Width;
            if (activeTextFrame is not null)
            {
                activeTextFrame.Width = ann.Width;
                activeTextFrame.Height = ann.Height;
            }
        };
        inlineResizeGrip.DragCompleted += (_, _) =>
        {
            // Keep the inline session active after resizing so the user can continue
            // typing immediately. The normal single-shot editor commit persists the
            // updated geometry when focus leaves the editing session.
            tb.Focus();
            Keyboard.Focus(tb);
        };
        Panel.SetZIndex(inlineResizeGrip, 100);
        host.Children.Add(inlineResizeGrip);

        // Provide a dedicated move grip so dragging the text box does not compete with
        // normal caret placement inside the TextBox. This remains available in Edit PDF.
        var inlineMoveGrip = new Thumb
        {
            // Compact transparent grip: keep the move affordance without hiding
            // the document text beneath a large opaque blue MOVE badge.
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-2, -8, 0, 0),
            Cursor = Cursors.SizeAll,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Focusable = false,
            Opacity = 1.0,
            ToolTip = "Drag to move the complete text box"
        };
        AutomationProperties.SetName(inlineMoveGrip, "Move complete text box");
        Point moveStart = default;
        double moveOriginX = ann.X;
        double moveOriginY = ann.Y;
        bool inlineMoveSnapshotRequested = false;
        inlineMoveGrip.DragStarted += (_, _) =>
        {
            inlineMoveSnapshotRequested = false;
            moveStart = Mouse.GetPosition(AnnotationLayer);
            moveOriginX = ann.X;
            moveOriginY = ann.Y;
        };
        inlineMoveGrip.DragDelta += (_, _) =>
        {
            // Read the pointer in page coordinates, not screen pixels. Do not update the
            // object until a deliberate drag crosses the threshold; this prevents tiny
            // mouse jitter from changing geometry without an undo snapshot.
            Point current = Mouse.GetPosition(AnnotationLayer);
            double dx = current.X - moveStart.X;
            double dy = current.Y - moveStart.Y;
            if (!inlineMoveSnapshotRequested && dx * dx + dy * dy < 9)
                return;
            if (!inlineMoveSnapshotRequested)
            {
                AnnotationGestureStarted?.Invoke(ann);
                inlineMoveSnapshotRequested = true;
            }
            ann.X = Math.Clamp(moveOriginX + dx, 0,
                Math.Max(0, (_vm?.WidthPt ?? 612) - ann.Width));
            ann.Y = Math.Clamp(moveOriginY + dy, 0,
                Math.Max(0, (_vm?.HeightPt ?? 792) - ann.Height));
        };
        inlineMoveGrip.DragCompleted += (_, _) =>
        {
            if (!inlineMoveSnapshotRequested)
            {
                tb.Focus();
                Keyboard.Focus(tb);
                return;
            }
            // Commit also persists position-only changes for native PDF text.
            Commit();
            // Stay in Edit PDF mode; the user can click the text again to continue
            // editing without having to re-arm the editing tool.
        };
        Panel.SetZIndex(inlineMoveGrip, 101);
        host.Children.Add(inlineMoveGrip);

        void FocusEditorAtPendingCaret()
        {
            if (!tb.IsVisible || !host.IsLoaded) return;
            tb.Focus();
            Keyboard.Focus(tb);
            if (_pendingInlineCaretPoint is { } caretPoint)
            {
                int index = tb.GetCharacterIndexFromPoint(caretPoint, snapToText: true);
                tb.CaretIndex = index >= 0 ? index : tb.Text.Length;
                _pendingInlineCaretPoint = null;
            }
            else
            {
                tb.CaretIndex = tb.Text.Length;
            }
            if (tb.IsKeyboardFocused && ann.IsNativePdfTextEdit)
                InlineTextEditorFocused?.Invoke(ann);
        }

        void Commit(bool cancel = false)
        {
            // LostFocus can be followed by an explicit Save/Exit/tool-change commit. Make the
            // inline session single-shot before removing the textbox (which itself can raise
            // another focus transition).
            if (completed || !host.Children.Contains(tb)) return;
            completed = true;
            if (ReferenceEquals(_activeInlineBox, tb))
            {
                _activeInlineBox = null;
                _activeInlineAnnotation = null;
                _completeInlineEdit = null;
            }

            string finalText = tb.Text;
            bool textChanged = !string.Equals(initialState.Text, finalText, StringComparison.Ordinal);
            bool formattingChanged = !initialState.MatchesFormatting(ann);
            bool geometryChanged = Math.Abs(initialX - ann.X) > 0.5 ||
                                   Math.Abs(initialY - ann.Y) > 0.5 ||
                                   Math.Abs(initialWidth - ann.Width) > 0.5 ||
                                   Math.Abs(initialHeight - ann.Height) > 0.5;

            // Cancel must restore the complete pre-edit state, not only the text.
            // This matters when the user moved/resized a box and then pressed Escape.
            if (cancel)
            {
                host.Children.Remove(tb);
                if (_vm is not null && ann.IsNativePdfTextEdit)
                {
                    _vm.Annotations.Remove(ann);
                    var detected = _vm.DetectedTextBlocks.FirstOrDefault(t => t.Id == ann.SourceDetectedId);
                    if (detected is not null) detected.IsEdited = false;
                    if (ReferenceEquals(SelectedAnnotation, ann)) AnnotationSelected?.Invoke(null!);
                    RebuildAnnotationLayer();
                    RebuildDetectedLayer();
                }
                else if (_vm is not null && ann.Type == AnnotationType.AddedText)
                {
                    _vm.Annotations.Remove(ann);
                    if (ReferenceEquals(SelectedAnnotation, ann)) AnnotationSelected?.Invoke(null!);
                    RebuildAnnotationLayer();
                }
                else
                {
                    ann.Text = initialState.Text;
                    ann.FontFamily = initialState.FontFamily;
                    ann.FontSize = initialState.FontSize;
                    ann.IsBold = initialState.IsBold;
                    ann.IsItalic = initialState.IsItalic;
                    ann.ColorHex = initialState.ColorHex;
                    ann.TextAlign = initialState.TextAlign;
                    ann.X = initialX;
                    ann.Y = initialY;
                    ann.Width = initialWidth;
                    ann.Height = initialHeight;
                    RebuildAnnotationLayer();
                }
                return;
            }

            // A native PDF text object gets a temporary annotation only to host the editor.
            // If the user made no changes, discard that temporary object and reveal the source.
            if (ann.IsNativePdfTextEdit && !textChanged && !formattingChanged && !geometryChanged)
            {
                host.Children.Remove(tb);
                if (_vm is not null)
                {
                    _vm.Annotations.Remove(ann);
                    var detected = _vm.DetectedTextBlocks.FirstOrDefault(t => t.Id == ann.SourceDetectedId);
                    if (detected is not null) detected.IsEdited = false;
                    if (ReferenceEquals(SelectedAnnotation, ann)) AnnotationSelected?.Invoke(null!);
                    RebuildAnnotationLayer();
                    RebuildDetectedLayer();
                }
                return;
            }

            host.Children.Remove(tb);

            if (textChanged) ann.Text = finalText;

            // Preserve the source text object's geometry. Reflowing the editor to fit newly
            // typed characters changes its bounds and can visually disturb neighbouring
            // content. Geometry changes are allowed only through the explicit grips.
            tb.Width = ann.Width;
            tb.Height = ann.Height;

            if (textChanged || formattingChanged || geometryChanged) AnnotationChanged?.Invoke(ann);
            RebuildAnnotationLayer();
        }

        _completeInlineEdit = Commit;

        tb.LostKeyboardFocus += (_, e) =>
        {
            // Keep the session alive while the user moves to the contextual formatting fields;
            // their LostFocus handler below commits through this same single-shot session.
            if (IsFocusWithinTextContextToolbar(e.NewFocus as DependencyObject)) return;
            // WPF may briefly transfer keyboard focus while the resize Thumb captures the
            // mouse. That is part of the same edit gesture, not a request to finish editing.
            if (host.IsMouseCaptureWithin ||
                IsVisualDescendantOf(e.NewFocus as DependencyObject, host)) return;
            Commit();
        };
        tb.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                // Escape ends the current inline edit while preserving what was typed.
                // The window-level handler may then offer the normal Edit PDF exit prompt.
                ke.Handled = true;
                Commit();
            }
            else if (ke.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    int caret = tb.CaretIndex;
                    tb.Text = tb.Text.Insert(caret, Environment.NewLine);
                    tb.CaretIndex = caret + Environment.NewLine.Length;
                    ke.Handled = true;
                }
                else
                {
                    ke.Handled = true;
                    Commit();
                }
            }
        };
    }

    private Action<bool>? _completeInlineEdit;

    private static T? FindVisualAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    private static bool IsVisualDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (DependencyObject? current = node; current is not null; current = current switch
        {
            Visual or Visual3D => VisualTreeHelper.GetParent(current),
            FrameworkContentElement content => content.Parent,
            _ => LogicalTreeHelper.GetParent(current)
        })
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static bool IsFocusWithinTextContextToolbar(DependencyObject? focused)
    {
        if (focused is null || Application.Current?.MainWindow is not { } window)
            return false;
        var toolbar = window.FindName("TextContextToolbar") as DependencyObject;
        for (DependencyObject? current = focused; current is not null; current = GetParent(current))
            if (ReferenceEquals(current, toolbar)) return true;
        return false;

        static DependencyObject? GetParent(DependencyObject node) => node switch
        {
            Visual or Visual3D => VisualTreeHelper.GetParent(node),
            FrameworkContentElement content => content.Parent,
            _ => LogicalTreeHelper.GetParent(node)
        };
    }

    private sealed record InlineTextState(
        string Text, string FontFamily, double FontSize, bool IsBold, bool IsItalic,
        string ColorHex, TextAlignMode TextAlign)
    {
        public bool MatchesFormatting(PageAnnotation annotation) =>
            string.Equals(FontFamily, annotation.FontFamily, StringComparison.Ordinal) &&
            FontSize.Equals(annotation.FontSize) && IsBold == annotation.IsBold &&
            IsItalic == annotation.IsItalic &&
            string.Equals(ColorHex, annotation.ColorHex, StringComparison.OrdinalIgnoreCase) &&
            TextAlign == annotation.TextAlign;

    }

    public bool IsInlineTextEditorKeyboardFocused =>
        _activeInlineBox?.IsKeyboardFocused == true && _activeInlineAnnotation?.IsNativePdfTextEdit == true;

    public bool CancelActiveDrawing()
    {
        if (!_isDrawing) return false;
        _isDrawing = false;
        AnnotationLayer.ReleaseMouseCapture();
        if (_drawPreview is not null)
            AnnotationLayer.Children.Remove(_drawPreview);
        _drawPreview = null;
        _inkStrokePoints.Clear();
        return true;
    }

    public void CancelInlineTextEdit() => _completeInlineEdit?.Invoke(true);
    public void CommitInlineTextEdit() => _completeInlineEdit?.Invoke(false);

    private static void ApplyTextFormattingToTextBox(TextBox tb, PageAnnotation ann)
    {
        tb.FontFamily = new FontFamily(ann.FontFamily);
        tb.FontSize = ann.FontSize;
        tb.FontWeight = ann.IsBold ? FontWeights.Bold : FontWeights.Normal;
        tb.FontStyle = ann.IsItalic ? FontStyles.Italic : FontStyles.Normal;
        var brush = ParseBrush(ann.ColorHex, 1.0);
        tb.Foreground = brush;
        tb.CaretBrush = brush;
        tb.TextAlignment = ann.TextAlign switch
        {
            TextAlignMode.Center => TextAlignment.Center,
            TextAlignMode.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
    }

    private static FrameworkElement CreateTextVisual(PageAnnotation ann)
    {
        var text = new TextBlock
        {
            Text = ann.Text,
            FontFamily = new FontFamily(ann.FontFamily),
            FontSize = ann.FontSize,
            FontWeight = ann.IsBold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = ann.IsItalic ? FontStyles.Italic : FontStyles.Normal,
            Foreground = ParseBrush(ann.ColorHex, ann.Opacity),
            TextAlignment = ann.TextAlign switch
            {
                TextAlignMode.Center => TextAlignment.Center,
                TextAlignMode.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            },
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(2, 0, 2, 0)
        };

        // Pending edits are previews until Ctrl+S. Mask the source glyphs beneath
        // an EditedText overlay so the original and replacement are never shown
        // together while the document remains unsaved.
        if (ann.Type == AnnotationType.EditedText)
        {
            return new Border
            {
                Background = ParseBrush(ann.BackgroundColorHex, 1.0),
                Child = text
            };
        }

        return text;
    }

    private static FrameworkElement CreateStickyNoteVisual(PageAnnotation ann)
    {
        var border = new Border
        {
            Background = ParseBrush(ann.BackgroundColorHex, 1.0),
            BorderBrush = new SolidColorBrush(Color.FromRgb(202, 138, 4)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8),
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(ann.Text) ? "Double-click to add a note..." : ann.Text,
                FontFamily = new FontFamily(ann.FontFamily),
                FontSize = ann.FontSize,
                Foreground = ParseBrush(ann.ColorHex, ann.Opacity),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top
            }
        };
        return border;
    }

    private static FrameworkElement CreateStampVisual(PageAnnotation ann)
    {
        return new Border
        {
            BorderBrush = ParseBrush(ann.ColorHex, ann.Opacity),
            BorderThickness = new Thickness(2.2),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 3, 7, 3),
            Child = new TextBlock
            {
                Text = ann.Text,
                Foreground = ParseBrush(ann.ColorHex, ann.Opacity),
                FontFamily = new FontFamily("Arial"),
                FontSize = ann.FontSize,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static FrameworkElement CreateImageVisual(PageAnnotation ann)
    {
        if (ann.ImageBytes is not { Length: > 0 })
            return new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };

        try
        {
            using var ms = new MemoryStream(ann.ImageBytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.Fill,
                Opacity = ann.Opacity
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }
        catch
        {
            return new Border { BorderBrush = Brushes.Red, BorderThickness = new Thickness(1) };
        }
    }

    private static Canvas CreateLineVisual(PageAnnotation ann, bool arrow)
    {
        var c = new Canvas();
        var brush = ParseBrush(ann.ColorHex, ann.Opacity);
        var line = new Line
        {
            X1 = 0,
            Y1 = 0,
            X2 = ann.Width,
            Y2 = ann.Height,
            Stroke = brush,
            StrokeThickness = ann.StrokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        c.Children.Add(line);

        if (arrow)
        {
            double angle = Math.Atan2(ann.Height, ann.Width);
            double headLen = Math.Max(10, ann.StrokeThickness * 4.0);
            double spread = Math.PI / 6.5;
            var poly = new Polygon
            {
                Fill = brush,
                Points =
                [
                    new Point(ann.Width, ann.Height),
                    new Point(ann.Width - headLen * Math.Cos(angle - spread), ann.Height - headLen * Math.Sin(angle - spread)),
                    new Point(ann.Width - headLen * Math.Cos(angle + spread), ann.Height - headLen * Math.Sin(angle + spread))
                ]
            };
            c.Children.Add(poly);
        }

        return c;
    }

    private static FrameworkElement CreateInkVisual(PageAnnotation ann)
    {
        return new Polyline
        {
            Points = new PointCollection(ann.InkPoints.Select(p => new Point(p.X * ann.Width, p.Y * ann.Height))),
            Stroke = ParseBrush(ann.ColorHex, ann.Opacity),
            StrokeThickness = ann.StrokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent
        };
    }

    private void AnnotationLayer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        PageFocused?.Invoke(_vm);

        var pos = e.GetPosition(AnnotationLayer);

        if (ActiveTool == ToolMode.Select)
        {
            AnnotationSelected?.Invoke(null!);
            return;
        }

        if (ActiveTool == ToolMode.Stamp)
        {
            string stampText = string.IsNullOrWhiteSpace(ActiveStampText) ? "APPROVED" : ActiveStampText.Trim().ToUpperInvariant();
            var stamp = new PageAnnotation
            {
                PageIndex = _vm.PageIndex,
                Type = AnnotationType.Stamp,
                X = Math.Clamp(pos.X, 0, Math.Max(0, _vm.WidthPt - 150)),
                Y = Math.Clamp(pos.Y, 0, Math.Max(0, _vm.HeightPt - 52)),
                Width = Math.Max(100, stampText.Length * 12 + 24),
                Height = 42,
                Text = stampText,
                FontSize = 18,
                ColorHex = "#DC2626",
                StrokeThickness = 2.2
            };
            AnnotationCreated?.Invoke(_vm, stamp);
            return;
        }

        if (ActiveTool == ToolMode.StickyNote)
        {
            var note = new PageAnnotation
            {
                PageIndex = _vm.PageIndex,
                Type = AnnotationType.StickyNote,
                X = Math.Clamp(pos.X, 0, Math.Max(0, _vm.WidthPt - 190)),
                Y = Math.Clamp(pos.Y, 0, Math.Max(0, _vm.HeightPt - 110)),
                Width = 190,
                Height = 110,
                Text = "Double-click to add a note...",
                FontFamily = "Segoe UI",
                FontSize = 11,
                ColorHex = "#713F12",
                BackgroundColorHex = "#FFFFD966"
            };
            _pendingInlineEditId = note.Id;
            AnnotationCreated?.Invoke(_vm, note);
            return;
        }

        if (ActiveTool == ToolMode.AddText)
        {
            var ann = new PageAnnotation
            {
                PageIndex = _vm.PageIndex,
                Type = AnnotationType.AddedText,
                X = pos.X,
                Y = pos.Y,
                Width = 260,
                Height = 64,
                Text = "Type text...",
                FontFamily = "Segoe UI",
                FontSize = 14,
                ColorHex = ActiveColorHex
            };
            _pendingInlineEditId = ann.Id;
            AnnotationCreated?.Invoke(_vm, ann);
            return;
        }

        if (ActiveTool == ToolMode.AddImage)
        {
            ImagePlacementRequested?.Invoke(_vm, pos);
            return;
        }

        if (ActiveTool == ToolMode.Signature)
        {
            SignaturePlacementRequested?.Invoke(_vm, pos);
            return;
        }

        if (ActiveTool is ToolMode.Highlight or ToolMode.Underline or ToolMode.Strikeout or ToolMode.ShapeRect or ToolMode.ShapeEllipse or ToolMode.ShapeLine or ToolMode.ShapeArrow or ToolMode.Ink)
        {
            _isDrawing = true;
            _drawStart = pos;
            _inkStrokePoints.Clear();
            if (ActiveTool == ToolMode.Ink)
            {
                _inkStrokePoints.Add(pos);
                _drawPreview = new Polyline
                {
                    Points = new PointCollection { pos },
                    Stroke = ParseBrush(ActiveColorHex, 1.0),
                    StrokeThickness = 2.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                AnnotationLayer.Children.Add(_drawPreview);
                AnnotationLayer.CaptureMouse();
                return;
            }
            _drawPreview = new Rectangle
            {
                Stroke = ActiveTool == ToolMode.Highlight ? Brushes.Goldenrod : ParseBrush(ActiveColorHex, 0.9),
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2],
                Fill = ActiveTool == ToolMode.Highlight
                    ? new SolidColorBrush(Color.FromArgb(75, 250, 204, 21))
                    : Brushes.Transparent
            };
            Canvas.SetLeft(_drawPreview, pos.X);
            Canvas.SetTop(_drawPreview, pos.Y);
            AnnotationLayer.Children.Add(_drawPreview);
            AnnotationLayer.CaptureMouse();
        }
    }

    private void AnnotationLayer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDrawing || _drawPreview is null) return;
        var pos = e.GetPosition(AnnotationLayer);
        if (ActiveTool == ToolMode.Ink && _drawPreview is Polyline inkPreview)
        {
            if (_inkStrokePoints.Count == 0 || (pos - _inkStrokePoints[^1]).Length >= 1.5)
            {
                _inkStrokePoints.Add(pos);
                inkPreview.Points.Add(pos);
            }
            return;
        }
        double x = Math.Min(_drawStart.X, pos.X);
        double y = Math.Min(_drawStart.Y, pos.Y);
        double w = Math.Abs(pos.X - _drawStart.X);
        double h = Math.Abs(pos.Y - _drawStart.Y);
        Canvas.SetLeft(_drawPreview, x);
        Canvas.SetTop(_drawPreview, y);
        _drawPreview.Width = Math.Max(4, w);
        _drawPreview.Height = Math.Max(4, h);
    }

    private void AnnotationLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing || _vm is null) return;
        _isDrawing = false;
        AnnotationLayer.ReleaseMouseCapture();
        if (_drawPreview is not null)
        {
            AnnotationLayer.Children.Remove(_drawPreview);
            _drawPreview = null;
        }

        var pos = e.GetPosition(AnnotationLayer);
        if (ActiveTool == ToolMode.Ink && _inkStrokePoints.Count >= 2)
        {
            _inkStrokePoints.Add(pos);
            double minX = _inkStrokePoints.Min(p => p.X);
            double minY = _inkStrokePoints.Min(p => p.Y);
            double maxX = _inkStrokePoints.Max(p => p.X);
            double maxY = _inkStrokePoints.Max(p => p.Y);
            var ink = new PageAnnotation
            {
                PageIndex = _vm.PageIndex,
                Type = AnnotationType.Ink,
                X = minX,
                Y = minY,
                Width = Math.Max(4, maxX - minX),
                Height = Math.Max(4, maxY - minY),
                ColorHex = ActiveColorHex,
                StrokeThickness = 2.5,
                InkPoints = _inkStrokePoints.Select(p => new InkPoint(
                    (p.X - minX) / Math.Max(4, maxX - minX),
                    (p.Y - minY) / Math.Max(4, maxY - minY))).ToList()
            };
            _inkStrokePoints.Clear();
            AnnotationCreated?.Invoke(_vm, ink);
            return;
        }
        _inkStrokePoints.Clear();
        double x = Math.Min(_drawStart.X, pos.X);
        double y = Math.Min(_drawStart.Y, pos.Y);
        double w = Math.Abs(pos.X - _drawStart.X);
        double h = Math.Abs(pos.Y - _drawStart.Y);

        if (w < 6 && h < 6)
        {
            w = ActiveTool == ToolMode.Highlight ? 140 : 90;
            h = ActiveTool == ToolMode.Highlight ? 18 : 50;
        }

        AnnotationType? type = ActiveTool switch
        {
            ToolMode.Highlight => AnnotationType.Highlight,
            ToolMode.Underline => AnnotationType.Underline,
            ToolMode.Strikeout => AnnotationType.Strikeout,
            ToolMode.ShapeRect => AnnotationType.ShapeRect,
            ToolMode.ShapeEllipse => AnnotationType.ShapeEllipse,
            ToolMode.ShapeLine => AnnotationType.ShapeLine,
            ToolMode.ShapeArrow => AnnotationType.ShapeArrow,
            _ => null
        };
        if (type is null) return;

        bool isRule = type is AnnotationType.Underline or AnnotationType.Strikeout;
        bool isVector = type is AnnotationType.ShapeLine or AnnotationType.ShapeArrow or AnnotationType.Underline or AnnotationType.Strikeout;
        var ann = new PageAnnotation
        {
            PageIndex = _vm.PageIndex,
            Type = type.Value,
            X = isRule ? x : isVector ? _drawStart.X : x,
            Y = isRule ? (type == AnnotationType.Underline ? Math.Max(_drawStart.Y, pos.Y) : (_drawStart.Y + pos.Y) / 2) : isVector ? _drawStart.Y : y,
            Width = isRule ? Math.Max(8, w) : isVector ? (pos.X - _drawStart.X == 0 ? 80 : pos.X - _drawStart.X) : w,
            Height = isRule ? 0 : isVector ? (pos.Y - _drawStart.Y == 0 ? 0 : pos.Y - _drawStart.Y) : h,
            ColorHex = type == AnnotationType.Highlight ? "#FACC15" : ActiveColorHex,
            Opacity = type == AnnotationType.Highlight ? 0.40 : 1.0,
            StrokeThickness = 2.0
        };

        // Ensure positive box dimensions for line/arrow rendering cleanly
        if (ann.Width < 0 || ann.Height < 0)
        {
            ann.X = Math.Min(_drawStart.X, pos.X);
            ann.Y = Math.Min(_drawStart.Y, pos.Y);
            ann.Width = Math.Max(8, Math.Abs(pos.X - _drawStart.X));
            ann.Height = Math.Max(8, Math.Abs(pos.Y - _drawStart.Y));
        }

        AnnotationCreated?.Invoke(_vm, ann);
    }

    private static SolidColorBrush ParseBrush(string hex, double opacity)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            c.A = (byte)Math.Clamp(Math.Round(c.A * opacity), 0, 255);
            return new SolidColorBrush(c);
        }
        catch
        {
            return new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), 17, 24, 39));
        }
    }

    private static Brush ParseOptionalBrush(string hex, double opacity)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex == "#00000000")
            return Brushes.Transparent;
        return ParseBrush(hex, opacity);
    }
}
