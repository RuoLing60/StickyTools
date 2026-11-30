using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// Builds the runtime brush tables for the console and for each note paper.
/// Every window overrides the same set of brush keys inside its own Resources
/// dictionary, so styles/themes that resolve them with DynamicResource (buttons,
/// hover states, selections, scroll bars) follow the theme instead of keeping a
/// hard-coded beige.
/// </summary>
public static class AppTheme
{
    public static readonly Color Canvas = Colors.White;

    public static void Apply(FrameworkElement scope, IDictionary<string, Brush> map) =>
        Apply(scope.Resources, map);

    public static void Apply(ResourceDictionary target, IDictionary<string, Brush> map)
    {
        foreach (var pair in map)
            target[pair.Key] = pair.Value;
    }

    public static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Builds a gradient at an arbitrary angle (0 = left to right, 90 = top to
    /// bottom). Using a real vector instead of four fixed directions is what lets
    /// the reference cards keep their shallow left-to-right fall.
    /// </summary>
    public static LinearGradientBrush Gradient(double angle, params (Color Color, double Offset)[] stops)
    {
        var radians = angle * Math.PI / 180.0;
        var dx = Math.Cos(radians);
        var dy = Math.Sin(radians);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - dx / 2, 0.5 - dy / 2),
            EndPoint = new Point(0.5 + dx / 2, 0.5 + dy / 2),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        foreach (var stop in stops)
            brush.GradientStops.Add(new GradientStop(stop.Color, stop.Offset));
        brush.Freeze();
        return brush;
    }

    public static Color Mix(Color from, Color to, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    public static Color Lighten(Color color, double amount) => Mix(color, Colors.White, amount);

    public static Color Darken(Color color, double amount) => Mix(color, Colors.Black, amount);

    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    /// <summary>A readable foreground for text drawn on top of the given colour.</summary>
    public static Color InkOn(Color background) =>
        Luminance(background) > 0.52 ? Color.FromRgb(0x2A, 0x24, 0x1D) : Colors.White;

    public static Color Nearest(IReadOnlyList<Color> palette, Color color)
    {
        var best = palette.Count > 0 ? palette[0] : color;
        var bestDistance = double.MaxValue;
        foreach (var candidate in palette)
        {
            var dr = candidate.R - (double)color.R;
            var dg = candidate.G - (double)color.G;
            var db = candidate.B - (double)color.B;
            var distance = dr * dr + dg * dg + db * db;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = candidate;
        }
        return best;
    }

    /// <summary>Preview brush for one of the 12 console gradient themes.</summary>
    public static LinearGradientBrush ConsoleTopPreview(ConsoleThemeSpec spec) =>
        (LinearGradientBrush)ConsoleTopBar(spec);

    private static Brush ConsoleTopBar(ConsoleThemeSpec spec) =>
        Gradient(0, (spec.Chrome, 0), (spec.Middle, 0.5), (spec.Accent, 1));

    private static Brush ConsoleBottomBar(ConsoleThemeSpec spec) =>
        Gradient(0,
            (Mix(spec.Chrome, Colors.White, 0.06), 0),
            (Mix(spec.Middle, Colors.White, 0.05), 0.5),
            (Mix(spec.Accent, spec.Middle, 0.12), 1));

    /// <summary>
    /// The console uses the same left-to-right three-colour fall as the reference:
    /// a saturated chrome, a very pale canvas, and the matching footer band.
    /// </summary>
    public static Dictionary<string, Brush> ConsoleTheme(ConsoleThemeSpec spec)
    {
        var chrome = spec.Chrome;
        var accent = spec.Accent;
        var middle = spec.Middle;
        // Ink is chosen from the *light* cards the console draws (theme sheet,
        // confirm dialog, status pill), not from the dark chrome. Deriving it from
        // the chrome produced white text on a near-white panel for dark themes.
        // Text that sits directly on the chrome bars is recoloured per local
        // background by ConsoleContrastStyler.
        var surface = Mix(Colors.White, middle, 0.16);
        var surfaceAlt = Mix(Colors.White, accent, 0.20);
        var card = Mix(surface, surfaceAlt, 0.5);
        var text = InkOn(card);
        var muted = Mix(text, card, 0.55);
        var accentSoft = Mix(chrome, accent, 0.30);
        var hover = Mix(chrome, accent, 0.22);
        var press = Mix(chrome, accent, 0.36);
        var border = Mix(chrome, accent, 0.42);

        return new Dictionary<string, Brush>
        {
            ["AppBackgroundBrush"] = Brush(accent),
            ["ConsoleTopBarBrush"] = ConsoleTopBar(spec),
            ["ConsoleBottomBarBrush"] = ConsoleBottomBar(spec),
            ["ConsoleContentBrush"] = Gradient(0,
                (Mix(Colors.White, chrome, 0.28), 0),
                (Mix(Colors.White, middle, 0.30), 0.5),
                (Mix(Colors.White, accent, 0.28), 1)),
            ["SurfaceBrush"] = Brush(surface),
            ["SurfaceAltBrush"] = Brush(surfaceAlt),
            ["SurfaceHoverBrush"] = Brush(hover),
            ["BorderBrush"] = Brush(border),
            ["BorderStrongBrush"] = Brush(press),
            ["InkBrush"] = Brush(text),
            ["InkSecondaryBrush"] = Brush(Mix(text, muted, 0.45)),
            ["InkMutedBrush"] = Brush(muted),
            ["AccentBrush"] = Brush(accent),
            ["AccentDarkBrush"] = Brush(InkOn(accentSoft)),
            ["AccentSoftBrush"] = Brush(accentSoft),
            ["AccentInkBrush"] = Brush(InkOn(accent)),
            ["SelectionBrush"] = Brush(WithAlpha(accent, 0x66)),
            ["TrackBrush"] = Brush(Mix(Colors.White, middle, 0.42)),
            ["ScrollThumbBrush"] = Brush(Mix(middle, Colors.White, 0.18)),
            // Pale left-to-right canvas, matching the reference cards.
            ["CanvasBrush"] = Gradient(0,
                (Mix(Colors.White, chrome, 0.42), 0),
                (Mix(Colors.White, middle, 0.48), 0.55),
                (Mix(Colors.White, accent, 0.58), 1)),
            ["TooltipBackgroundBrush"] = Brush(Mix(Colors.White, accent, 0.16)),
            ["TooltipForegroundBrush"] = Brush(Darken(accent, 0.68)),
        };
    }

    /// <summary>
    /// Solid note papers keep their old flat look. Gradient papers use one shallow
    /// diagonal fall across the whole card, exactly like the supplied reference:
    /// pale blue/green at the top-left, warm pastel at the bottom-right.
    /// </summary>
    public static Dictionary<string, Brush> NoteTheme(NotePaletteInfo palette)
    {
        var gradient = palette.IsGradient;
        var a = gradient ? palette.GradientA : palette.Background;
        var c = gradient ? palette.GradientC : palette.Background;
        var b = gradient ? palette.GradientB : palette.Background;
        var dark = NotePalette.IsDark(palette);

        var body = gradient ? TintOrMix(a, b, 0.45) : palette.Background;
        var toolbar = gradient ? b : palette.Background;
        var table = gradient ? Mix(Colors.White, b, 0.10) : palette.Background;
        var edge = gradient ? Mix(a, b, 0.40) : palette.Edge;
        var text = palette.Ink;
        var muted = Mix(text, body, 0.42);
        var accent = palette.Accent;
        var accentSoft = Mix(body, accent, 0.22);
        var hover = gradient ? Mix(accentSoft, Colors.White, 0.30) : NotePalette.Tint(palette.Background, Colors.Black, 0.07);
        // Dividers need to read as real separators on the pale gradient papers.
        // Mixing toward the ink instead of merely darkening the pale edge keeps
        // them visible without turning them into a heavy border.
        var divider = gradient
            ? Mix(edge, text, 0.30)
            : (dark ? Lighten(palette.Accent, 0.10) : Darken(palette.Accent, 0.12));

        Brush surface = gradient
            ? Gradient(14, (a, 0), (c, 0.48), (b, 1))
            : Brush(palette.Background);

        Brush tableBrush = gradient
            ? Gradient(14, (Mix(a, Colors.White, 0.20), 0), (Mix(b, Colors.White, 0.12), 1))
            : Brush(palette.Background);

        return new Dictionary<string, Brush>
        {
            ["AppBackgroundBrush"] = Brush(gradient ? b : palette.Background),
            ["NoteSurfaceBrush"] = surface,
            ["NoteBrush"] = Brush(gradient ? toolbar : palette.Background),
            ["NoteDeepBrush"] = Brush(Darken(gradient ? toolbar : palette.Background, 0.08)),
            ["NoteEdgeBrush"] = gradient ? Gradient(14, (edge, 0), (b, 1)) : Brush(palette.Edge),
            ["NoteInkBrush"] = Brush(text),
            ["NoteTableBrush"] = tableBrush,
            ["NoteTableHeaderBrush"] = gradient
                ? Gradient(14, (Mix(a, Colors.White, 0.10), 0), (Mix(b, Colors.White, 0.04), 1))
                : Brush(dark ? NotePalette.Tint(palette.Background, Colors.White, 0.12) : palette.Edge),
            ["NoteDividerBrush"] = Brush(divider),
            ["SurfaceBrush"] = Brush(gradient ? body : palette.Background),
            ["SurfaceAltBrush"] = Brush(gradient ? toolbar : palette.Background),
            ["SurfaceHoverBrush"] = Brush(hover),
            ["BorderBrush"] = Brush(edge),
            ["BorderStrongBrush"] = Brush(edge),
            ["InkBrush"] = Brush(text),
            ["InkSecondaryBrush"] = Brush(muted),
            ["InkMutedBrush"] = Brush(muted),
            ["AccentBrush"] = Brush(accent),
            ["AccentDarkBrush"] = Brush(dark ? Lighten(accent, 0.35) : Darken(accent, 0.15)),
            ["AccentSoftBrush"] = Brush(accentSoft),
            ["AccentInkBrush"] = Brush(InkOn(accent)),
            ["SelectionBrush"] = Brush(gradient ? WithAlpha(accent, 0x66) : accent),
            ["TrackBrush"] = Brush(gradient ? Mix(b, accent, 0.22) : edge),
            ["ScrollThumbBrush"] = Brush(gradient ? accent : (dark ? Lighten(edge, 0.25) : edge))
        };
    }

    private static Color TintOrMix(Color from, Color to, double amount) => Mix(from, to, amount);

    /// <summary>Snaps a stored text colour onto the shared 10-colour palette.</summary>
    public static Color SnapTextColor(Color color, bool darkPaper, IReadOnlyList<Color> palette)
    {
        var snapped = Nearest(palette, color);
        if (!darkPaper) return snapped;
        // Black on black paper is unreadable: swap the two extremes for dark notes.
        if (IsNear(snapped, Colors.Black)) return Colors.White;
        if (IsNear(snapped, Colors.White)) return Color.FromRgb(0x1A, 0x17, 0x15);
        return snapped;
    }

    public static bool IsNear(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;

    public static IEnumerable<Color> PaletteColors() => PalettePopup.ContentColors.AsEnumerable();
}
