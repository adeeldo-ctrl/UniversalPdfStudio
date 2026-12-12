using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public partial class PageNumberDialog : Window
{
    public string Prefix => PrefixTextBox.Text;
    public string Suffix => SuffixTextBox.Text;
    public string HeaderText => HeaderTextBox.Text;
    public string FooterText => FooterTextBox.Text;
    public int StartingNumber { get; private set; } = 1;
    public int DigitWidth { get; private set; } = 6;
    public double PageNumberFontSize { get; private set; } = 10;
    public bool IncludeTotalPages => IncludeTotalCheckBox.IsChecked == true;
    public PdfEditorService.PdfPageNumberPosition Position { get; private set; } =
        PdfEditorService.PdfPageNumberPosition.BottomCenter;

    public PageNumberDialog()
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(StartingNumberTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ||
            start < 0)
        {
            MessageBox.Show(this, "Starting number must be a non-negative whole number.", "Invalid Number",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(DigitWidthTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int digits) ||
            digits is < 1 or > 12)
        {
            MessageBox.Show(this, "Number digits must be between 1 and 12.", "Invalid Number Format",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!double.TryParse(FontSizeTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ||
            size is < 5 or > 48)
        {
            MessageBox.Show(this, "Font size must be between 5 and 48 points.", "Invalid Font Size",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StartingNumber = start;
        DigitWidth = digits;
        PageNumberFontSize = size;
        Position = PositionComboBox.SelectedIndex switch
        {
            0 => PdfEditorService.PdfPageNumberPosition.TopLeft,
            1 => PdfEditorService.PdfPageNumberPosition.TopCenter,
            2 => PdfEditorService.PdfPageNumberPosition.TopRight,
            3 => PdfEditorService.PdfPageNumberPosition.BottomLeft,
            5 => PdfEditorService.PdfPageNumberPosition.BottomRight,
            _ => PdfEditorService.PdfPageNumberPosition.BottomCenter
        };
        DialogResult = true;
    }
}