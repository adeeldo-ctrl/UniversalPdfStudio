using System.Windows;

namespace UniversalPdfStudio.Infrastructure;

public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;

    public static void ApplyTheme(bool dark)
    {
        IsDark = dark;
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count == 0) return;

        var uri = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        merged[0] = new ResourceDictionary { Source = uri };
    }
}
