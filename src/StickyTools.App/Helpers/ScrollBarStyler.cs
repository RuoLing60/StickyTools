using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// RichTextBox creates its scroll bars inside a template. Some WPF versions do
/// not resolve an implicit ScrollBar style there, so apply the thin style to the
/// actual visual children after the template has been created.
/// </summary>
public static class ScrollBarStyler
{
    public static void Apply(FrameworkElement root)
    {
        if (root is null) return;
        var style = root.TryFindResource("ThinScrollBarStyle") as Style
                    ?? Application.Current?.TryFindResource("ThinScrollBarStyle") as Style;
        foreach (var bar in FindVisualChildren<ScrollBar>(root))
        {
            if (style is not null && !ReferenceEquals(bar.Style, style))
                bar.Style = style;
            else if (style is null)
            {
                if (bar.Orientation == Orientation.Vertical) bar.Width = 6;
                else bar.Height = 6;
            }
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }
}
