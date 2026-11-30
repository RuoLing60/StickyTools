using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// Console bars can be gradients, so a single fixed ink colour cannot stay
/// readable across them. This chooses black/white for every text/icon from the
/// actual local background colour.
/// </summary>
public static class ConsoleContrastStyler
{
    public static void Apply(Border root)
    {
        if (root is null || root.ActualWidth < 1 || root.ActualHeight < 1) return;
        if (root.Background is not Brush background) return;
        foreach (var child in FindVisualChildren<FrameworkElement>(root))
        {
            Color? local = null;
            if (child is TextBlock)
            {
                local = Sample(background, child, root);
            }
            else if (child is ContentControl contentControl && contentControl.Content is string)
            {
                local = Sample(background, child, root);
            }
            if (local is not { } color) continue;
            var ink = AppTheme.Luminance(color) > 0.52 ? Brushes.Black : Brushes.White;
            if (child is TextBlock text)
            {
                if (text.Foreground is SolidColorBrush current && current.Color == ((SolidColorBrush)ink).Color)
                    continue;
                text.Foreground = ink;
            }
            else if (child is ContentControl contentControl)
            {
                if (contentControl.Foreground is SolidColorBrush current &&
                    current.Color == ((SolidColorBrush)ink).Color)
                    continue;
                contentControl.Foreground = ink;
            }
        }
    }

    private static Color? Sample(Brush background, FrameworkElement element, Border root)
    {
        if (background is SolidColorBrush solid)
            return solid.Color;
        if (background is not LinearGradientBrush gradient)
            return null;

        try
        {
            var centre = element.TranslatePoint(
                new Point(element.ActualWidth / 2, element.ActualHeight / 2), root);
            var u = centre.X / Math.Max(1, root.ActualWidth);
            var v = centre.Y / Math.Max(1, root.ActualHeight);
            var dx = gradient.EndPoint.X - gradient.StartPoint.X;
            var dy = gradient.EndPoint.Y - gradient.StartPoint.Y;
            var lengthSquared = dx * dx + dy * dy;
            if (lengthSquared < 0.0001) return null;
            var t = ((u - gradient.StartPoint.X) * dx + (v - gradient.StartPoint.Y) * dy) / lengthSquared;
            t = Math.Clamp(t, 0, 1);

            var stops = new List<GradientStop>(gradient.GradientStops);
            stops.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            if (stops.Count == 0) return null;
            if (t <= stops[0].Offset) return stops[0].Color;
            for (var i = 1; i < stops.Count; i++)
            {
                if (t > stops[i].Offset) continue;
                var span = stops[i].Offset - stops[i - 1].Offset;
                var amount = span <= 0.0001 ? 0 : (t - stops[i - 1].Offset) / span;
                return AppTheme.Mix(stops[i - 1].Color, stops[i].Color, amount);
            }
            return stops[^1].Color;
        }
        catch
        {
            return null;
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
