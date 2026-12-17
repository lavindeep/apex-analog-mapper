using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexMapper.App.Views;

internal static class VisualTree
{
    /// <summary>Every element under <paramref name="root"/>, the parts of templates included, depth first.</summary>
    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    // Keep enough width for the editor, and leave it in view beneath a long list.
    public static void ArrangeEditor(double width, Border panel, ListBox list)
    {
        var stacked = width < 784;
        DockPanel.SetDock(panel, stacked ? Dock.Top : Dock.Left);
        panel.Width = stacked ? double.NaN : 328;
        panel.Margin = stacked ? new Thickness(0, 0, 0, 16) : new Thickness(0, 0, 16, 0);
        list.MaxHeight = stacked ? 160 : 560;
    }
}
