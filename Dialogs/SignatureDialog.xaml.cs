using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public partial class SignatureDialog : Window
{
    public byte[]? ResultPngBytes { get; private set; }
    private byte[]? _uploadedBytes;

    public SignatureDialog()
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
        SigInkCanvas.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = Colors.Black,
            Width = 3,
            Height = 3,
            FitToCurve = true
        };
    }

    private void InkBlack_Click(object sender, RoutedEventArgs e) => SigInkCanvas.DefaultDrawingAttributes.Color = Colors.Black;
    private void InkBlue_Click(object sender, RoutedEventArgs e) => SigInkCanvas.DefaultDrawingAttributes.Color = Color.FromRgb(30, 58, 138);
    private void InkRed_Click(object sender, RoutedEventArgs e) => SigInkCanvas.DefaultDrawingAttributes.Color = Color.FromRgb(185, 28, 28);
    private void ClearInk_Click(object sender, RoutedEventArgs e) => SigInkCanvas.Strokes.Clear();

    private void InkSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SigInkCanvas?.DefaultDrawingAttributes is null) return;
        SigInkCanvas.DefaultDrawingAttributes.Width = e.NewValue;
        SigInkCanvas.DefaultDrawingAttributes.Height = e.NewValue;
    }

    private void TypedPreview_Changed(object sender, EventArgs e)
    {
        if (TypedPreview is null || TypedNameBox is null || FontCombo is null || ColorCombo is null) return;
        TypedPreview.Text = TypedNameBox.Text;
        if (FontCombo.SelectedItem is ComboBoxItem fi)
            TypedPreview.FontFamily = new FontFamily(fi.Content?.ToString() ?? "Segoe Script");
        if (ColorCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string hex)
            TypedPreview.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp"
        };
        if (dlg.ShowDialog() != true) return;

        var raw = File.ReadAllBytes(dlg.FileName);
        _uploadedBytes = OfficeConversionService.NormalizeImageForXImage(raw);
        if (_uploadedBytes is null) return;

        using var ms = new MemoryStream(_uploadedBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        UploadedPreview.Source = bmp;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        switch (ModeTabs.SelectedIndex)
        {
            case 0:
                if (SigInkCanvas.Strokes.Count == 0)
                {
                    MessageBox.Show("Please draw your signature first.", "Signature", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ResultPngBytes = RenderVisualToTransparentPng(SigInkCanvas, (int)Math.Max(300, SigInkCanvas.ActualWidth), (int)Math.Max(140, SigInkCanvas.ActualHeight));
                break;

            case 1:
                if (string.IsNullOrWhiteSpace(TypedNameBox.Text))
                {
                    MessageBox.Show("Please type a signature.", "Signature", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ResultPngBytes = RenderTypedSignaturePng();
                break;

            case 2:
                if (_uploadedBytes is null)
                {
                    MessageBox.Show("Please choose a signature image.", "Signature", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ResultPngBytes = _uploadedBytes;
                break;
        }

        DialogResult = true;
        Close();
    }

    private byte[] RenderTypedSignaturePng()
    {
        var tb = new TextBlock
        {
            Text = TypedPreview.Text,
            FontFamily = TypedPreview.FontFamily,
            FontSize = 48,
            Foreground = TypedPreview.Foreground,
            Padding = new Thickness(12, 8, 12, 8)
        };
        tb.Measure(new Size(1200, 300));
        tb.Arrange(new Rect(tb.DesiredSize));
        return RenderVisualToTransparentPng(tb, (int)Math.Ceiling(tb.DesiredSize.Width), (int)Math.Ceiling(tb.DesiredSize.Height));
    }

    private static byte[] RenderVisualToTransparentPng(Visual visual, int width, int height)
    {
        var rtb = new RenderTargetBitmap(Math.Max(1, width * 2), Math.Max(1, height * 2), 192, 192, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
