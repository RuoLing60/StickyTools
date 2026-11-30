using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

public sealed record NotePaletteInfo(
    string Key,
    string Name,
    Color Background,
    Color Accent,
    Color Ink,
    Color Edge,
    bool IsGradient = false,
    Color GradientA = default,
    Color GradientB = default,
    Color GradientC = default);

public static class NotePalette
{
    public static readonly IReadOnlyList<NotePaletteInfo> Items = new[]
    {
        // The ten original solid papers stay exactly as they were.
        New("Yellow", "鵝黃", "#FFF2B3", "#D6A23A", "#3A3126", "#EAD58A"),
        New("Red", "暖紅", "#FFD6D1", "#C85B52", "#4A2624", "#E9A39D"),
        New("Pink", "櫻粉", "#FFE0EB", "#C85F8A", "#4A2A36", "#E8B3C6"),
        New("Purple", "薰衣草", "#E9DFFF", "#8264C7", "#352A4A", "#C9B8E8"),
        New("Blue", "天空藍", "#DCEBFF", "#4F7FC9", "#23384F", "#AFC7E8"),
        New("Teal", "薄荷綠", "#D8F3EC", "#3E9C8A", "#1F3F38", "#A8D8CD"),
        New("Green", "嫩綠", "#E4F4D4", "#6A9E3F", "#2F3F22", "#C4DCA8"),
        New("Orange", "蜜桃橘", "#FFE4CC", "#C9783F", "#4A3122", "#E8C0A0"),
        New("Gray", "暖灰", "#ECEAE5", "#77706A", "#302C28", "#D0CBC3"),
        New("Black", "曜石黑", "#1F1C1A", "#D9A15B", "#F7F1E8", "#3B3430"),

        // Ten gradient papers use the user-supplied from/to pairs. Grad07 and
        // Grad08 were removed at the user's request; console themes are unaffected.
        Gradient("Grad01", "珊瑚粉→黃綠", "#DB5375", "#B3FF83"),
        Gradient("Grad02", "天藍→鵝黃", "#00B7FF", "#FFFFC7"),
        Gradient("Grad03", "紫→青綠", "#D8B5FF", "#1EAE98"),
        Gradient("Grad04", "蜜桃→薄荷", "#FDA782", "#7CD6D4"),
        Gradient("Grad05", "淺紫→蜜桃", "#C2B6F2", "#FDD7BF"),
        Gradient("Grad06", "嫩綠→奶油", "#9DD596", "#F8F4D0"),
        Gradient("Grad09", "灰綠→粉", "#A5D6C9", "#FABFCF"),
        Gradient("Grad10", "硃紅→檸檬", "#FD787B", "#DADC91"),
        Gradient("Grad11", "杏橘→天藍", "#F7DCC9", "#72CCE4"),
        Gradient("Grad12", "湖藍→粉霞", "#6AB0C4", "#F1D2D5"),
    };

    /// <summary>Colours that earlier builds stored, used only to migrate a note to the nearest new key.</summary>
    private static readonly Dictionary<string, string> LegacyColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cream"] = "#FFF2B3",
        ["Pair01"] = "#FFB6C1", ["Pair02"] = "#F3CC8A", ["Pair03"] = "#EDE6B8",
        ["Pair04"] = "#EDE9AD", ["Pair05"] = "#DCD494", ["Pair06"] = "#F1D2D5",
        ["Pair07"] = "#F7DCC9", ["Pair08"] = "#FDD7BF", ["Pair09"] = "#7CD6D4",
        ["Pair10"] = "#DADC91", ["Pair11"] = "#FFFFC7", ["Pair12"] = "#F17666",
        ["Pair13"] = "#B4C567", ["Pair14"] = "#FABFCF", ["Pair15"] = "#F8F4D0",
        ["Pair16"] = "#B3FF83", ["Pair17"] = "#D8B5FF",
        // Removed gradients: nearest-colour migration still applies to existing notes.
        ["Grad07"] = "#7A7581", ["Grad08"] = "#61B599",
    };

    public static IReadOnlyList<NotePaletteInfo> All => Items;

    public static string MigrateLegacyKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Items[0].Key;
        foreach (var item in Items)
            if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                return item.Key;
        if (!LegacyColors.TryGetValue(key, out var hex)) return Items[0].Key;

        var color = Parse(hex);
        var best = Items[0];
        var bestDistance = double.MaxValue;
        foreach (var item in Items)
        {
            var representative = item.IsGradient
                ? Tint(item.GradientA, item.GradientB, 0.5)
                : item.Background;
            var dr = representative.R - (double)color.R;
            var dg = representative.G - (double)color.G;
            var db = representative.B - (double)color.B;
            var distance = dr * dr + dg * dg + db * db;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = item;
        }
        return best.Key;
    }

    public static NotePaletteInfo Get(string? key)
    {
        var migrated = MigrateLegacyKey(key);
        foreach (var item in Items)
            if (string.Equals(item.Key, migrated, StringComparison.OrdinalIgnoreCase))
                return item;
        return Items[0];
    }

    private static NotePaletteInfo New(string key, string name, string bg, string accent, string ink, string edge) =>
        new(key, name, Parse(bg), Parse(accent), Parse(ink), Parse(edge));

    private static NotePaletteInfo Gradient(string key, string name, string start, string end)
    {
        // Keep the user's original endpoint colours untouched.
        var colorA = Parse(start);
        var colorB = Parse(end);
        var colorC = Tint(colorA, colorB, 0.5);
        // Keep interactive accents readable against the very pale paper.
        var accent = Tint(colorB, Colors.Black, 0.18);
        // Auto text colour: dark gradients get light ink, pale gradients dark ink.
        var ink = Luminance(colorC) < 0.42 ? Parse("#F7F1E8") : Parse("#2A241D");
        return new NotePaletteInfo(
            key, name,
            Tint(colorA, colorB, 0.45),
            accent,
            ink,
            Tint(colorA, colorB, 0.40),
            true, colorA, colorB, colorC);
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static SolidColorBrush BackgroundBrush(string? key) => Brush(Get(key).Background);
    public static SolidColorBrush AccentBrush(string? key) => Brush(Get(key).Accent);
    public static SolidColorBrush InkBrush(string? key) => Brush(Get(key).Ink);
    public static SolidColorBrush EdgeBrush(string? key) => Brush(Get(key).Edge);

    /// <summary>True for dark papers, including gradient papers whose middle is dark.</summary>
    public static bool IsDark(NotePaletteInfo palette)
    {
        var representative = palette.IsGradient
            ? Tint(palette.GradientA, palette.GradientB, 0.5)
            : palette.Background;
        return Luminance(representative) < 0.40;
    }

    public static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    public static Color Tint(Color from, Color to, double amount)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }
}
