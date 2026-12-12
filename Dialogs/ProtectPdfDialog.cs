using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public sealed class ProtectPdfDialog : Window
{
    private readonly PasswordBox _userPassword = new();
    private readonly PasswordBox _confirmPassword = new();
    private readonly PasswordBox _ownerPassword = new();
    private readonly CheckBox _print = new() { Content = "Allow printing", IsChecked = true };
    private readonly CheckBox _fullPrint = new() { Content = "Allow high-quality printing", IsChecked = true, Margin = new Thickness(22, 2, 0, 6) };
    private readonly CheckBox _copy = new() { Content = "Allow copying text and images" };
    private readonly CheckBox _edit = new() { Content = "Allow document editing" };
    private readonly CheckBox _annotations = new() { Content = "Allow comments and annotations", IsChecked = true };
    private readonly CheckBox _forms = new() { Content = "Allow filling existing forms", IsChecked = true };
    private readonly CheckBox _assemble = new() { Content = "Allow inserting, rotating, and deleting pages" };

    public PdfProtectionOptions Options { get; private set; } = new("", "", true, true, false, false, true, true, false);

    public ProtectPdfDialog()
    {
        Title = "Protect PDF";
        Width = 470;
        Height = 650;
        MinWidth = 470;
        MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51));
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 20) };
        root.Children.Add(new TextBlock { Text = "Add password protection", FontSize = 22, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock
        {
            Text = "Set a password to open the PDF and a separate owner password to control permissions.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(83, 97, 118)),
            Margin = new Thickness(0, 7, 0, 18)
        });

        AddField(root, "Open password", _userPassword);
        AddField(root, "Confirm open password", _confirmPassword);
        AddField(root, "Owner password (must be different)", _ownerPassword);

        root.Children.Add(new TextBlock { Text = "PERMISSIONS", FontSize = 10, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 16, 0, 8), Foreground = new SolidColorBrush(Color.FromRgb(83, 97, 118)) });
        root.Children.Add(_print);
        root.Children.Add(_fullPrint);
        root.Children.Add(_copy);
        root.Children.Add(_edit);
        root.Children.Add(_annotations);
        root.Children.Add(_forms);
        root.Children.Add(_assemble);

        root.Children.Add(new TextBlock
        {
            Text = "Note: PDF permission flags are honored differently by some third-party viewers. Password protection encrypts the file; permission restrictions are not a substitute for controlling access to the original document.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(83, 97, 118)),
            Margin = new Thickness(0, 14, 0, 12)
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 86, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var protect = new Button { Content = "Protect PDF", MinWidth = 110, Padding = new Thickness(14, 7, 14, 7), Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)), Foreground = Brushes.White, BorderThickness = new Thickness(0), IsDefault = true };
        protect.Click += Protect_Click;
        buttons.Children.Add(cancel);
        buttons.Children.Add(protect);
        root.Children.Add(buttons);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
    }

    private static void AddField(Panel parent, string label, PasswordBox box)
    {
        parent.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) });
        box.Padding = new Thickness(9, 7, 9, 7);
        box.Margin = new Thickness(0, 0, 0, 12);
        parent.Children.Add(box);
    }

    private void Protect_Click(object sender, RoutedEventArgs e)
    {
        if (_userPassword.Password.Length < 8 || _ownerPassword.Password.Length < 8)
        {
            MessageBox.Show(this, "Use at least 8 characters for both passwords.", "Password too short", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!string.Equals(_userPassword.Password, _confirmPassword.Password, StringComparison.Ordinal))
        {
            MessageBox.Show(this, "The open password and confirmation do not match.", "Check password", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.Equals(_userPassword.Password, _ownerPassword.Password, StringComparison.Ordinal))
        {
            MessageBox.Show(this, "Choose a different owner password.", "Use separate passwords", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Options = new PdfProtectionOptions(
            _userPassword.Password,
            _ownerPassword.Password,
            _print.IsChecked == true,
            _fullPrint.IsChecked == true,
            _copy.IsChecked == true,
            _edit.IsChecked == true,
            _annotations.IsChecked == true,
            _forms.IsChecked == true,
            _assemble.IsChecked == true);
        DialogResult = true;
    }
}
