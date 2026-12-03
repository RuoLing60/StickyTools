using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using StickyTools.App.Models;
using StickyTools.App.Services;

namespace StickyTools.App.Helpers;

/// <summary>
/// Chooses black or white per paragraph from the local gradient colour beneath
/// that paragraph. Explicit coloured runs are preserved; only default, black and
/// white text participates.
/// </summary>
public static class GradientTextContrast
{
    private const double GradientAngle = 14;
    private const double WhiteThreshold = 0.52;

    public static void Apply(FlowDocument document, FrameworkElement textHost,
        FrameworkElement backgroundHost, NotePaletteInfo palette)
    {
        if (!palette.IsGradient || backgroundHost.ActualWidth < 1 || backgroundHost.ActualHeight < 1)
            return;

        Diagnostics.GradientContrast++;

        foreach (var paragraph in EnumerateParagraphs(document))
        {
            var point = GetParagraphPoint(paragraph, textHost, backgroundHost);
            var background = Sample(palette, point, backgroundHost.ActualWidth, backgroundHost.ActualHeight);
            var brush = AppTheme.Luminance(background) > WhiteThreshold ? Brushes.Black : Brushes.White;

            var paragraphLocal = paragraph.ReadLocalValue(TextElement.ForegroundProperty) as SolidColorBrush;
            if ((paragraphLocal is null || IsNeutral(paragraphLocal.Color)) &&
                !SameColor(paragraphLocal, brush))
                paragraph.Foreground = brush;

            foreach (var run in CollectRuns(paragraph.Inlines))
            {
                var local = run.ReadLocalValue(TextElement.ForegroundProperty) as SolidColorBrush;
                if (local is not null && !IsNeutral(local.Color)) continue;
                if (SameColor(local, brush)) continue;
                run.Foreground = brush;
            }
        }
    }

    private static Point GetParagraphPoint(Paragraph paragraph, FrameworkElement textHost,
        FrameworkElement backgroundHost)
    {
        try
        {
            var rect = paragraph.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var point = textHost.TranslatePoint(new Point(rect.Left, rect.Top + rect.Height / 2), backgroundHost);
            return new Point(
                Math.Clamp(point.X, 0, backgroundHost.ActualWidth),
                Math.Clamp(point.Y, 0, backgroundHost.ActualHeight));
        }
        catch
        {
            return new Point(0, 0);
        }
    }

    private static Color Sample(NotePaletteInfo palette, Point point, double width, double height)
    {
        var radians = GradientAngle * Math.PI / 180.0;
        var dx = Math.Cos(radians);
        var dy = Math.Sin(radians);
        var u = point.X / width;
        var v = point.Y / height;
        var t = Math.Clamp(0.5 + dx * (u - 0.5) + dy * (v - 0.5), 0, 1);
        return t <= 0.48
            ? AppTheme.Mix(palette.GradientA, palette.GradientC, t / 0.48)
            : AppTheme.Mix(palette.GradientC, palette.GradientB, (t - 0.48) / 0.52);
    }

    private static bool SameColor(SolidColorBrush? current, Brush desired) =>
        current is not null && desired is SolidColorBrush solid && current.Color == solid.Color;

    private static bool IsNeutral(Color color) =>
        (color.R < 55 && color.G < 55 && color.B < 55) ||
        (color.R > 235 && color.G > 235 && color.B > 235);

    private static IEnumerable<Paragraph> EnumerateParagraphs(FlowDocument document)
    {
        foreach (var paragraph in RichTextHelper.EnumerateParagraphs(document)) yield return paragraph;
    }

    private static IEnumerable<Run> CollectRuns(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run) yield return run;
            else if (inline is Span span)
                foreach (var nested in CollectRuns(span.Inlines)) yield return nested;
        }
    }
}
