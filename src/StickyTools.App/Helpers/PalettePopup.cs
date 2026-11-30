using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StickyTools.App.Services;

namespace StickyTools.App.Helpers;

/// <summary>
/// Small colour choosers. Everything is built from the owning window's themed
/// brushes so a dark console chrome does not open a light popup.
/// </summary>
public static class PalettePopup
{
    /// <summary>The shared 10-colour palette used by the pen and by note text.</summary>
    public static readonly Color[] ContentColors =
    {
        Color.FromRgb(0xFF, 0x00, 0x00),
        Color.FromRgb(0xFF, 0x8A, 0x00),
        Color.FromRgb(0xFF, 0xD4, 0x00),
        Color.FromRgb(0x29, 0xA8, 0xE0),
        Color.FromRgb(0xE8, 0x46, 0x9B),
        Color.FromRgb(0x00, 0x00, 0x00),
        Color.FromRgb(0xFF, 0xFF, 0xFF),
        Color.FromRgb(0x12, 0xB9, 0x4A),
        Color.FromRgb(0x0C, 0x46, 0xD6),
        Color.FromRgb(0x7A, 0x2C, 0xC9),
    };

    public static readonly Color[] HighlightColors =
    {
        Color.FromRgb(0xFF, 0xE8, 0x7A),
        Color.FromRgb(0xB8, 0xF0, 0xA8),
        Color.FromRgb(0xFF, 0xC7, 0xD8),
        Color.FromRgb(0xC9, 0xDC, 0xFF),
        Color.FromRgb(0xFF, 0xD2, 0xA8),
        Color.FromRgb(0xE2, 0xD0, 0xFF),
        Color.FromRgb(0xB8, 0xF0, 0xE2),
        Color.FromRgb(0xFF, 0xB3, 0xA8),
    };

    /// <summary>The seventeen original console themes, now rendered as gradients.</summary>
    public static readonly IReadOnlyList<ConsoleThemeSpec> ConsoleThemes = ConsoleThemeSpec.All;

    private static Popup? _open;
    private static ToggleButton? _toggleOwner;

    private static Brush Res(FrameworkElement target, string key, Brush fallback) =>
        target.TryFindResource(key) as Brush ?? fallback;

    private static void CloseCurrent()
    {
        if (_open is null) return;
        _open.IsOpen = false;
        _open = null;
        if (_toggleOwner is { } toggle)
        {
            _toggleOwner = null;
            toggle.IsChecked = false;
        }
    }

    public static void CloseOpen() => CloseCurrent();

    public static bool IsOpenFor(FrameworkElement target) =>
        _open is not null && ReferenceEquals(_toggleOwner, target);

    public static void Show(FrameworkElement target, IEnumerable<Color> colors, Action<Color> picked, bool includeNone = false)
    {
        HealthMonitor.LogEvent("開啟色票面板（文字／畫筆色）");
        CloseCurrent();
        var items = colors.ToList();
        var popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            HorizontalOffset = -6,
            VerticalOffset = 4,
        };

        var panel = new WrapPanel { Width = 192, Margin = new Thickness(2) };
        if (includeNone)
        {
            var none = MakeSwatch(Colors.Transparent, "無", true, target);
            none.Click += (_, _) =>
            {
                popup.IsOpen = false;
                picked(Colors.Transparent);
            };
            panel.Children.Add(none);
        }

        foreach (var color in items)
        {
            var swatch = MakeSwatch(color, null, false, target);
            swatch.Click += (_, _) =>
            {
                popup.IsOpen = false;
                picked(color);
            };
            panel.Children.Add(swatch);
        }

        // 27 paper colours no longer fit on a short screen; scroll instead of
        // letting the popup run off the edge.
        UIElement body = panel;
        if (items.Count > 15)
        {
            body = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        popup.Child = Card(body, target);
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, popup)) _open = null;
        };
        _open = popup;
        popup.IsOpen = true;
    }

    /// <summary>Paper-colour picker that can show both flat and gradient themes.</summary>
    public static void ShowNoteThemes(FrameworkElement target, IEnumerable<NotePaletteInfo> themes, Action<NotePaletteInfo> picked)
    {
        HealthMonitor.LogEvent("開啟便利貼主題色面板");
        CloseCurrent();
        var items = themes.ToList();
        var popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
            HorizontalOffset = -6,
            VerticalOffset = 4,
        };

        var panel = new WrapPanel { Width = 192, Margin = new Thickness(2) };
        foreach (var theme in items)
        {
            var brush = theme.IsGradient
                ? AppTheme.Gradient(14,
                    (theme.GradientA, 0),
                    (theme.GradientC, 0.48),
                    (theme.GradientB, 1))
                : (Brush)new SolidColorBrush(theme.Background);
            var swatch = MakeThemeSwatch(brush, theme.Name, target);
            swatch.Click += (_, _) =>
            {
                popup.IsOpen = false;
                picked(theme);
            };
            panel.Children.Add(swatch);
        }

        UIElement body = panel;
        if (items.Count > 15)
        {
            body = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        popup.Child = Card(body, target);
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, popup)) _open = null;
        };
        _open = popup;
        popup.IsOpen = true;
    }

    private static Button MakeThemeSwatch(Brush background, string label, FrameworkElement target)
    {
        var content = new Grid { Width = 28, Height = 28 };
        content.Children.Add(new Border
        {
            Background = background,
            BorderBrush = Res(target, "BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
        });

        return new Button
        {
            Content = content,
            Width = 40,
            Height = 40,
            Margin = new Thickness(2),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = label,
        };
    }

    private static Border Card(UIElement content, FrameworkElement target) => new()
    {
        Background = Res(target, "SurfaceBrush", Brushes.White),
        BorderBrush = Res(target, "BorderStrongBrush", Brushes.Gray),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(8),
        Child = content,
        Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 18,
            ShadowDepth = 3,
            Opacity = 0.28,
            Color = Color.FromRgb(0x14, 0x0F, 0x0A),
        },
    };

    private static Button MakeSwatch(Color color, string? label, bool none, FrameworkElement target)
    {
        var content = new Grid { Width = 28, Height = 28 };
        content.Children.Add(new Border
        {
            Background = new SolidColorBrush(color),
            BorderBrush = Res(target, "BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
        });
        if (none)
        {
            content.Children.Add(new TextBlock
            {
                Text = "×",
                FontSize = 18,
                Foreground = Brushes.Gray,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        return new Button
        {
            Content = content,
            Width = 40,
            Height = 40,
            Margin = new Thickness(2),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = label,
        };
    }

    public static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
