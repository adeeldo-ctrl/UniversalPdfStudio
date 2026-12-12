using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace UniversalPdfStudio.Infrastructure;

/// <summary>
/// Gives modal tool windows a predictable Escape path. Escape first dismisses
/// an open picker/menu; a second Escape closes the dialog without applying it.
/// </summary>
public static class WindowEscapeBehavior
{
    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;

            foreach (var combo in FindVisualChildren<ComboBox>(window).Where(x => x.IsDropDownOpen))
            {
                combo.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }

            foreach (var element in FindVisualChildren<FrameworkElement>(window))
            {
                if (element.ContextMenu is not { IsOpen: true } menu) continue;
                menu.IsOpen = false;
                e.Handled = true;
                return;
            }

            foreach (var item in FindVisualChildren<MenuItem>(window).Where(x => x.IsSubmenuOpen))
            {
                item.IsSubmenuOpen = false;
                e.Handled = true;
                return;
            }

            e.Handled = true;
            window.Close();
        };
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is not Visual && root is not Visual3D) yield break;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }
}
