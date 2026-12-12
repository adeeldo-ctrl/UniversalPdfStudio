using System.Windows;

namespace UniversalPdfStudio.Dialogs;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        UniversalPdfStudio.Infrastructure.WindowEscapeBehavior.Attach(this);
    }
}