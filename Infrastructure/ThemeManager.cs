using System.Windows;

namespace UniversalPdfStudio.Infrastructure;

public static class ThemeManager
{
    public static bool IsDark { get; private set; }

    public static void ApplyTheme(bool dark)
    {
        IsDark = dark;
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count == 0) return;

        // The non-dark mode is the approved Hybrid theme, not a plain all-white theme.
        var uri = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/HybridTheme.xaml", UriKind.Relative);
        merged[0] = new ResourceDictionary { Source = uri };
    }
}
