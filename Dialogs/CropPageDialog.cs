using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UniversalPdfStudio.Dialogs;

/// <summary>
/// Collects page crop margins in PDF points. Cropping changes the visible CropBox,
/// not the underlying page content or MediaBox.
/// </summary>
public sealed class CropPageDialog : Window
{
    private readonly TextBox _left = CreateMarginBox("0");
    private readonly TextBox _top = CreateMarginBox("0");
    private readonly TextBox _right = CreateMarginBox("0");
    private readonly TextBox _bottom = CreateMarginBox("0");

    public new double Left => Read(_left);
    public new double Top => Read(_top);
    public double Right => Read(_right);
    public double Bottom => Read(_bottom);

    public CropPageDialog(string pageDescription)
    {
        Title = "Crop PDF Page";
        Width = 390;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        Padding = new Thickness(22);

        var root = new StackPanel { Margin = new Thickness(0) };
        root.Children.Add(new TextBlock
        {
            Text = $"Crop {pageDescription}",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(25, 42, 68)),
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Enter margins in points (72 points = 1 inch). The original page content is retained outside the visible crop.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 16)
        });

        AddMargin(root, "Left", _left);
        AddMargin(root, "Top", _top);
        AddMargin(root, "Right", _right);
        AddMargin(root, "Bottom", _bottom);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 84, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var apply = new Button { Content = "Apply Crop", MinWidth = 100, Padding = new Thickness(12, 7, 12, 7), IsDefault = true };
        apply.Click += Apply_Click;
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        root.Children.Add(buttons);
        Content = root;
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
    }

    private static TextBox CreateMarginBox(string value) =>
        new() { Text = value, Width = 110, Padding = new Thickness(7, 5, 7, 5), VerticalContentAlignment = VerticalAlignment.Center };

    private static void AddMargin(Panel panel, string label, TextBox box)
    {
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 4) };
        var text = new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Black };
        row.Children.Add(text);
        row.Children.Add(box);
        panel.Children.Add(row);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        foreach (var pair in new[] { ("Left", _left), ("Top", _top), ("Right", _right), ("Bottom", _bottom) })
        {
            if (!double.TryParse(pair.Item2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || value < 0)
            {
                MessageBox.Show(this, $"{pair.Item1} margin must be a finite, non-negative number of points.",
                    "Invalid Crop Margin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        DialogResult = true;
    }

    private static double Read(TextBox box) =>
        double.Parse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
