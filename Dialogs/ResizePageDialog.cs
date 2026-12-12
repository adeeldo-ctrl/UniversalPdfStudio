using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UniversalPdfStudio.Dialogs;

/// <summary>Collects custom PDF page dimensions in points (72 points per inch).</summary>
public sealed class ResizePageDialog : Window
{
    private readonly TextBox _width = new() { Text = "612", Width = 120, Padding = new Thickness(7, 5, 7, 5) };
    private readonly TextBox _height = new() { Text = "792", Width = 120, Padding = new Thickness(7, 5, 7, 5) };

    public double WidthPoints => double.Parse(_width.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
    public double HeightPoints => double.Parse(_height.Text, NumberStyles.Float, CultureInfo.InvariantCulture);

    public ResizePageDialog()
    {
        Title = "Custom Page Size";
        Width = 390;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        Padding = new Thickness(22);

        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "Custom page dimensions",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(25, 42, 68)),
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Enter width and height in PDF points (72 points = 1 inch). Existing content keeps its scale and position; content outside the new bounds may be clipped.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 14)
        });
        AddRow(root, "Width (pt)", _width);
        AddRow(root, "Height (pt)", _height);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        buttons.Children.Add(new Button
        {
            Content = "Cancel", MinWidth = 84, Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 8, 0), IsCancel = true
        });
        var apply = new Button
        {
            Content = "Resize", MinWidth = 90, Padding = new Thickness(12, 7, 12, 7), IsDefault = true
        };
        apply.Click += Apply_Click;
        buttons.Children.Add(apply);
        root.Children.Add(buttons);
        Content = root;
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
    }

    private static void AddRow(Panel panel, string label, TextBox box)
    {
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 5, 0, 5) };
        row.Children.Add(new TextBlock
        {
            Text = label, Width = 105, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Black
        });
        row.Children.Add(box);
        panel.Children.Add(row);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in new[] { ("Width", _width), ("Height", _height) })
        {
            if (!double.TryParse(item.Item2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || value <= 0 || value > 14400)
            {
                MessageBox.Show(this, $"{item.Item1} must be a finite value greater than 0 and no more than 14,400 points.",
                    "Invalid Page Size", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        DialogResult = true;
    }
}
