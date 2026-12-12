using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public partial class WatermarkDialog : Window
{
    public ObservableCollection<WatermarkConfig> Watermarks { get; } = [];
    private readonly byte[] _pdfBytes;
    private readonly List<PdfPageViewModel> _pages;
    private readonly List<int> _selectedPages;
    private int _previewPageIndex;
    private bool _suppressEvents;
    private bool _draggingPreview;
    private Point _dragStart;
    private double _dragOrigX;
    private double _dragOrigY;

    public WatermarkDialog(byte[] pdfBytes, IReadOnlyList<PdfPageViewModel> pages, IReadOnlyList<WatermarkConfig> existingWatermarks, int currentPageIndex, IReadOnlyList<int> selectedPages)
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
        _pdfBytes = pdfBytes;
        _pages = pages.ToList();
        _selectedPages = selectedPages.ToList();
        _previewPageIndex = Math.Clamp(currentPageIndex, 0, Math.Max(0, _pages.Count - 1));

        foreach (var wm in existingWatermarks)
            Watermarks.Add(wm.Clone());

        if (Watermarks.Count == 0)
        {
            Watermarks.Add(new WatermarkConfig
            {
                Name = "Confidential Diagonal",
                Text = "CONFIDENTIAL",
                LayoutMode = WatermarkLayoutMode.Diagonal,
                RotationDegrees = -45,
                Opacity = 0.28,
                ColorHex = "#DC2626"
            });
        }

        WatermarkList.ItemsSource = Watermarks;
        WatermarkList.SelectedIndex = 0;
        LoadPreviewPage();
    }

    private WatermarkConfig? ActiveWatermark => WatermarkList.SelectedItem as WatermarkConfig;

    private void LoadPreviewPage()
    {
        if (_pages.Count == 0) return;
        var p = _pages[_previewPageIndex];
        PreviewPageBox.Width = p.WidthPt;
        PreviewPageBox.Height = p.HeightPt;
        PreviewBgImage.Source = p.PageImage ?? PdfRenderService.RenderPageToBitmapSource(_pdfBytes, _previewPageIndex, 110);
        PreviewPageLabel.Text = $"Page {_previewPageIndex + 1} of {_pages.Count}";
        RenderPreview();
    }

    private void WatermarkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PopulateEditorFromSelected();
        RenderPreview();
    }

    private void PopulateEditorFromSelected()
    {
        var wm = ActiveWatermark;
        EditorPanel.IsEnabled = wm is not null;
        if (wm is null) return;

        _suppressEvents = true;
        try
        {
            NameBox.Text = wm.Name;
            TextModeRadio.IsChecked = !wm.IsImage;
            ImageModeRadio.IsChecked = wm.IsImage;
            TextSettingsPanel.Visibility = wm.IsImage ? Visibility.Collapsed : Visibility.Visible;
            ImageSettingsPanel.Visibility = wm.IsImage ? Visibility.Visible : Visibility.Collapsed;

            TextContentBox.Text = wm.Text;
            SelectComboByText(FontFamilyCombo, wm.FontFamily);
            FontSizeBox.Text = ((int)wm.FontSize).ToString();
            BoldCheck.IsChecked = wm.IsBold;
            ItalicCheck.IsChecked = wm.IsItalic;
            ColorHexBox.Text = wm.ColorHex;

            ImageScaleSlider.Value = wm.ImageScalePercent;
            ScaleValText.Text = $"{(int)wm.ImageScalePercent}%";

            OpacitySlider.Value = wm.Opacity;
            OpacityValText.Text = $"{(int)(wm.Opacity * 100)}%";

            RotationSlider.Value = wm.RotationDegrees;
            RotationValText.Text = $"{(int)wm.RotationDegrees}°";

            SelectComboByTag(LayoutCombo, wm.LayoutMode.ToString());
            TileGrid.Visibility = wm.LayoutMode == WatermarkLayoutMode.Tiled ? Visibility.Visible : Visibility.Collapsed;
            OffsetGrid.Visibility = wm.LayoutMode == WatermarkLayoutMode.Tiled ? Visibility.Collapsed : Visibility.Visible;

            OffsetXSlider.Value = wm.OffsetX;
            OffsetYSlider.Value = wm.OffsetY;
            TileXSlider.Value = wm.TileSpacingX;
            TileYSlider.Value = wm.TileSpacingY;

            SelectComboByTag(PageScopeCombo, wm.PageScope.ToString());
            PageRangeBox.Text = wm.PageRangeText;
            PageRangeBox.Visibility = wm.PageScope == WatermarkPageScope.PageRange ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ConfigChanged(object sender, RoutedEventArgs e) => RenderPreview();

    private void KindRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || ActiveWatermark is null) return;
        ActiveWatermark.IsImage = ImageModeRadio.IsChecked == true;
        TextSettingsPanel.Visibility = ActiveWatermark.IsImage ? Visibility.Collapsed : Visibility.Visible;
        ImageSettingsPanel.Visibility = ActiveWatermark.IsImage ? Visibility.Visible : Visibility.Collapsed;
        WatermarkList.Items.Refresh();
        RenderPreview();
    }

    private void LayoutCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || ActiveWatermark is null) return;
        if (LayoutCombo.SelectedItem is ComboBoxItem ci && Enum.TryParse<WatermarkLayoutMode>(ci.Tag?.ToString(), out var mode))
        {
            ActiveWatermark.LayoutMode = mode;
            if (mode == WatermarkLayoutMode.Diagonal && Math.Abs(ActiveWatermark.RotationDegrees) < 0.01)
            {
                _suppressEvents = true;
                RotationSlider.Value = -45;
                ActiveWatermark.RotationDegrees = -45;
                _suppressEvents = false;
            }
            else if (mode == WatermarkLayoutMode.Centered && Math.Abs(ActiveWatermark.RotationDegrees + 45) < 0.01)
            {
                _suppressEvents = true;
                RotationSlider.Value = 0;
                ActiveWatermark.RotationDegrees = 0;
                _suppressEvents = false;
            }

            TileGrid.Visibility = mode == WatermarkLayoutMode.Tiled ? Visibility.Visible : Visibility.Collapsed;
            OffsetGrid.Visibility = mode == WatermarkLayoutMode.Tiled ? Visibility.Collapsed : Visibility.Visible;
            WatermarkList.Items.Refresh();
            RenderPreview();
        }
    }

    private void EditorControl_Changed(object sender, EventArgs e)
    {
        if (_suppressEvents || ActiveWatermark is null) return;
        var wm = ActiveWatermark;

        wm.Name = NameBox.Text;
        wm.Text = TextContentBox.Text;
        if (FontFamilyCombo.SelectedItem is ComboBoxItem fi)
            wm.FontFamily = fi.Content?.ToString() ?? "Segoe UI";
        if (double.TryParse(FontSizeBox.Text, out double fs))
            wm.FontSize = Math.Clamp(fs, 8, 220);
        wm.IsBold = BoldCheck.IsChecked == true;
        wm.IsItalic = ItalicCheck.IsChecked == true;
        wm.ColorHex = ColorHexBox.Text;

        wm.ImageScalePercent = ImageScaleSlider.Value;
        ScaleValText.Text = $"{(int)wm.ImageScalePercent}%";

        wm.Opacity = OpacitySlider.Value;
        OpacityValText.Text = $"{(int)(wm.Opacity * 100)}%";

        wm.RotationDegrees = RotationSlider.Value;
        RotationValText.Text = $"{(int)wm.RotationDegrees}°";

        wm.OffsetX = OffsetXSlider.Value;
        wm.OffsetY = OffsetYSlider.Value;
        wm.TileSpacingX = TileXSlider.Value;
        wm.TileSpacingY = TileYSlider.Value;

        if (PageScopeCombo.SelectedItem is ComboBoxItem psi && Enum.TryParse<WatermarkPageScope>(psi.Tag?.ToString(), out var scope))
        {
            wm.PageScope = scope;
            PageRangeBox.Visibility = scope == WatermarkPageScope.PageRange ? Visibility.Visible : Visibility.Collapsed;
        }
        wm.PageRangeText = PageRangeBox.Text;

        WatermarkList.Items.Refresh();
        RenderPreview();
    }

    private void ColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
            ColorHexBox.Text = hex;
    }

    private void AnglePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string s } && double.TryParse(s, out double deg))
            RotationSlider.Value = deg;
    }

    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWatermark is null) return;
        var dlg = new OpenFileDialog { Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog() != true) return;
        var normalized = OfficeConversionService.NormalizeImageForXImage(File.ReadAllBytes(dlg.FileName));
        if (normalized is null) return;
        ActiveWatermark.SetImageBytes(normalized);
        ActiveWatermark.IsImage = true;
        PopulateEditorFromSelected();
        WatermarkList.Items.Refresh();
        RenderPreview();
    }

    private void AddTextWatermark_Click(object sender, RoutedEventArgs e)
    {
        var wm = new WatermarkConfig
        {
            Name = $"Text Watermark {Watermarks.Count + 1}",
            Text = "DRAFT",
            ColorHex = "#2563EB",
            Opacity = 0.25,
            RotationDegrees = -45,
            LayoutMode = WatermarkLayoutMode.Diagonal
        };
        Watermarks.Add(wm);
        WatermarkList.SelectedItem = wm;
    }

    private void AddImageWatermark_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog() != true) return;
        var normalized = OfficeConversionService.NormalizeImageForXImage(File.ReadAllBytes(dlg.FileName));
        if (normalized is null) return;

        var wm = new WatermarkConfig
        {
            Name = Path.GetFileNameWithoutExtension(dlg.FileName),
            IsImage = true,
            LayoutMode = WatermarkLayoutMode.Centered,
            RotationDegrees = 0,
            Opacity = 0.30,
            ImageScalePercent = 35
        };
        wm.SetImageBytes(normalized);
        Watermarks.Add(wm);
        WatermarkList.SelectedItem = wm;
    }

    private void DuplicateWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWatermark is null) return;
        var copy = ActiveWatermark.Clone();
        copy.Id = Guid.NewGuid().ToString("N")[..12];
        copy.Name += " (Copy)";
        Watermarks.Add(copy);
        WatermarkList.SelectedItem = copy;
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWatermark is null) return;
        int idx = WatermarkList.SelectedIndex;
        Watermarks.Remove(ActiveWatermark);
        if (Watermarks.Count > 0)
            WatermarkList.SelectedIndex = Math.Clamp(idx, 0, Watermarks.Count - 1);
        else
        {
            PopulateEditorFromSelected();
            RenderPreview();
        }
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        Watermarks.Clear();
        PopulateEditorFromSelected();
        RenderPreview();
    }

    private void RenderPreview()
    {
        PreviewWatermarkCanvas.Children.Clear();
        double pw = PreviewPageBox.Width;
        double ph = PreviewPageBox.Height;

        foreach (var wm in Watermarks.Where(w => w.IsEnabled))
        {
            var targets = WatermarkService.ResolveTargetPages(wm, Math.Max(1, _pages.Count), _previewPageIndex, _selectedPages);
            if (!targets.Contains(_previewPageIndex)) continue;
            DrawWatermarkPreview(wm, pw, ph);
        }
    }

    private void DrawWatermarkPreview(WatermarkConfig wm, double pw, double ph)
    {
        if (wm.IsImage)
        {
            var bytes = wm.GetImageBytes();
            if (bytes is not { Length: > 0 }) return;
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            double maxDim = Math.Min(pw, ph) * (wm.ImageScalePercent / 100.0);
            double aspect = bmp.PixelWidth > 0 && bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 1.0;
            double w = aspect >= 1 ? maxDim : maxDim * aspect;
            double h = aspect >= 1 ? maxDim / aspect : maxDim;

            if (wm.LayoutMode == WatermarkLayoutMode.Tiled)
            {
                double stepX = Math.Max(w + 24, wm.TileSpacingX);
                double stepY = Math.Max(h + 24, wm.TileSpacingY);
                for (double y = stepY * 0.4; y < ph + h; y += stepY)
                    for (double x = stepX * 0.4; x < pw + w; x += stepX)
                        AddPreviewImage(bmp, x, y, w, h, wm.RotationDegrees, wm.Opacity);
            }
            else
            {
                var (cx, cy, angle) = WatermarkService.ComputePlacement(wm, pw, ph, w, h);
                AddPreviewImage(bmp, cx, cy, w, h, angle, wm.Opacity);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(wm.Text)) return;
            var tbMeasure = CreatePreviewTextBlock(wm);
            tbMeasure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = tbMeasure.DesiredSize.Width;
            double th = tbMeasure.DesiredSize.Height;

            if (wm.LayoutMode == WatermarkLayoutMode.Tiled)
            {
                double stepX = Math.Max(tw + 30, wm.TileSpacingX);
                double stepY = Math.Max(th + 30, wm.TileSpacingY);
                for (double y = stepY * 0.35; y < ph + th; y += stepY)
                    for (double x = stepX * 0.35; x < pw + tw; x += stepX)
                        AddPreviewText(wm, x, y, tw, th, wm.RotationDegrees);
            }
            else
            {
                var (cx, cy, angle) = WatermarkService.ComputePlacement(wm, pw, ph, tw, th);
                AddPreviewText(wm, cx, cy, tw, th, angle);
            }
        }
    }

    private void AddPreviewText(WatermarkConfig wm, double cx, double cy, double w, double h, double angle)
    {
        var tb = CreatePreviewTextBlock(wm);
        tb.RenderTransformOrigin = new Point(0.5, 0.5);
        tb.RenderTransform = new RotateTransform(angle);
        Canvas.SetLeft(tb, cx - w / 2.0);
        Canvas.SetTop(tb, cy - h / 2.0);
        PreviewWatermarkCanvas.Children.Add(tb);
    }

    private void AddPreviewImage(BitmapImage bmp, double cx, double cy, double w, double h, double angle, double opacity)
    {
        var img = new Image
        {
            Source = bmp,
            Width = w,
            Height = h,
            Stretch = Stretch.Fill,
            Opacity = opacity,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(angle)
        };
        Canvas.SetLeft(img, cx - w / 2.0);
        Canvas.SetTop(img, cy - h / 2.0);
        PreviewWatermarkCanvas.Children.Add(img);
    }

    private static TextBlock CreatePreviewTextBlock(WatermarkConfig wm)
    {
        Color col;
        try { col = (Color)ColorConverter.ConvertFromString(wm.ColorHex); }
        catch { col = Colors.Red; }
        col.A = (byte)Math.Clamp(Math.Round(wm.Opacity * 255), 0, 255);

        return new TextBlock
        {
            Text = wm.Text,
            FontFamily = new FontFamily(wm.FontFamily),
            FontSize = wm.FontSize,
            FontWeight = wm.IsBold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = wm.IsItalic ? FontStyles.Italic : FontStyles.Normal,
            Foreground = new SolidColorBrush(col)
        };
    }

    private void Preview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ActiveWatermark is null || ActiveWatermark.LayoutMode == WatermarkLayoutMode.Tiled) return;
        _draggingPreview = true;
        _dragStart = e.GetPosition(PreviewPageBox);
        _dragOrigX = ActiveWatermark.OffsetX;
        _dragOrigY = ActiveWatermark.OffsetY;
        PreviewPageBox.CaptureMouse();
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_draggingPreview || ActiveWatermark is null) return;
        var pos = e.GetPosition(PreviewPageBox);
        OffsetXSlider.Value = Math.Clamp(_dragOrigX + (pos.X - _dragStart.X), -260, 260);
        OffsetYSlider.Value = Math.Clamp(_dragOrigY + (pos.Y - _dragStart.Y), -350, 350);
    }

    private void Preview_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingPreview) return;
        _draggingPreview = false;
        PreviewPageBox.ReleaseMouseCapture();
    }

    private void PrevPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPageIndex <= 0) return;
        _previewPageIndex--;
        LoadPreviewPage();
    }

    private void NextPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPageIndex >= _pages.Count - 1) return;
        _previewPageIndex++;
        LoadPreviewPage();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private static void SelectComboByText(ComboBox combo, string text)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }
}
