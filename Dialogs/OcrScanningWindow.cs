using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Shapes;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public sealed class OcrScanningWindow : Window
{
    private readonly TextBlock _stageText = new()
    {
        Text = "Preparing the document scan…",
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _pageText = new()
    {
        Text = "Please keep PDF EDITOR open while OCR is working.",
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.FromRgb(102, 116, 139)),
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly ProgressBar _progress = new()
    {
        Height = 9,
        Minimum = 0,
        Maximum = 1,
        Value = 0,
        Foreground = new SolidColorBrush(Color.FromRgb(14, 165, 233)),
        Background = new SolidColorBrush(Color.FromRgb(226, 232, 240))
    };
    private readonly TranslateTransform _scanTransform = new();
    private readonly Button _cancelButton = new()
    {
        Content = "Cancel scan",
        Width = 112,
        Height = 34,
        Margin = new Thickness(0, 18, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(12, 4, 12, 4)
    };

    public event EventHandler? CancelRequested;

    public OcrScanningWindow(int scannedPages, int totalPages)
    {
        Title = "PDF EDITOR — Scanning Document";
        Width = 430;
        Height = 420;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59));

        var root = new StackPanel { Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Center };
        root.Children.Add(new TextBlock
        {
            Text = "MADE BY M ADEEL  •  PDF EDITOR",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(14, 116, 144)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Making scanned text editable",
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(new TextBlock
        {
            Text = $"Detected {scannedPages} scan-like page(s) in a {totalPages}-page PDF. Rebuilding recognized words as editable text.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });

        var paper = new Grid { Width = 112, Height = 142, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
        paper.Children.Add(new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.15 }
        });
        var documentLines = new StackPanel { Margin = new Thickness(16, 20, 16, 20), IsHitTestVisible = false };
        for (int i = 0; i < 6; i++)
            documentLines.Children.Add(new Border
            {
                Height = 4,
                Width = i % 3 == 2 ? 48 : 76,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 0, 12)
            });
        paper.Children.Add(documentLines);
        var scanLine = new Rectangle
        {
            Height = 3,
            Fill = new SolidColorBrush(Color.FromRgb(6, 182, 212)),
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _scanTransform,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(6, 182, 212), BlurRadius = 9, ShadowDepth = 0, Opacity = 0.9 }
        };
        paper.Children.Add(scanLine);
        root.Children.Add(paper);

        _stageText.Margin = new Thickness(0, 0, 0, 6);
        root.Children.Add(_stageText);
        _pageText.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(_pageText);
        root.Children.Add(_progress);
        _cancelButton.Click += (_, _) => RequestCancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _allowClose) return;
            e.Handled = true;
            RequestCancel();
        };
        root.Children.Add(_cancelButton);
        Content = root;

        Loaded += (_, _) =>
        {
            var scanAnimation = new DoubleAnimation
            {
                From = 0,
                To = 132,
                Duration = TimeSpan.FromSeconds(1.45),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            _scanTransform.BeginAnimation(TranslateTransform.YProperty, scanAnimation);
        };
        Closing += (_, e) => { if (!_allowClose) e.Cancel = true; };
    }

    private bool _allowClose;

    private void RequestCancel()
    {
        if (_allowClose || !_cancelButton.IsEnabled) return;
        _cancelButton.IsEnabled = false;
        _cancelButton.Content = "Cancelling…";
        _stageText.Text = "Stopping OCR safely…";
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Report(OcrProgressUpdate update)
    {
        _stageText.Text = update.Stage;
        _pageText.Text = $"Scanning page {update.CurrentPageNumber} of {update.TotalDocumentPages}  •  " +
                         $"{update.CompletedScannedPages} of {update.TotalScannedPages} scan pages processed  •  " +
                         $"{update.RecognizedWords:N0} words recognized";
        _progress.Maximum = Math.Max(1, update.TotalScannedPages);
        _progress.Value = Math.Clamp(update.CompletedScannedPages, 0, update.TotalScannedPages);
    }

    public void Complete(int recognizedWords)
    {
        _allowClose = true;
        _cancelButton.IsEnabled = false;
        _scanTransform.BeginAnimation(TranslateTransform.YProperty, null);
        _stageText.Text = recognizedWords > 0 ? "Editable text reconstruction complete" : "Scan finished — no readable text found";
        _pageText.Text = recognizedWords > 0
            ? $"{recognizedWords:N0} words were recognized. You can now edit the PDF."
            : "The scanned pages were not changed by text reconstruction.";
        _progress.Value = _progress.Maximum;
        Close();
    }

    public void CloseAfterFailure()
    {
        _allowClose = true;
        _cancelButton.IsEnabled = false;
        _scanTransform.BeginAnimation(TranslateTransform.YProperty, null);
        Close();
    }
}
