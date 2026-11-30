using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// One console theme: the two end colours and the middle colour of its gradient.
/// Chrome is the left-hand colour, Accent the right-hand colour.
/// </summary>
public sealed record ConsoleThemeSpec(string Key, string Name, Color Chrome, Color Accent, Color Middle)
{
    /// <summary>
    /// The seventeen original console colours. Only the rendering changed: each
    /// pair is now a left-to-right three-stop gradient instead of a flat chrome.
    /// </summary>
    public static IReadOnlyList<ConsoleThemeSpec> All { get; } = new[]
    {
        New("01", "玫瑰", "#963C4B", "#FFB6C1"),
        New("02", "杏仁", "#6E2314", "#F3CC8A"),
        New("03", "亞麻", "#5E312E", "#EDE6B8"),
        New("04", "檸檬草", "#484A72", "#EDE9AD"),
        New("05", "沙丘", "#5E6F92", "#DCD494"),
        New("06", "藕荷", "#6AB0C4", "#F1D2D5"),
        New("07", "蜜桃", "#72CCE4", "#F7DCC9"),
        New("08", "杏桃", "#C2B6F2", "#FDD7BF"),
        New("09", "薄荷", "#FDA782", "#7CD6D4"),
        New("10", "青檸", "#FD787B", "#DADC91"),
        New("11", "香草", "#00B7FF", "#FFFFC7"),
        New("13", "抹茶", "#0EA4CA", "#B4C567"),
        New("14", "海棠", "#A5D6C9", "#FABFCF"),
        New("15", "嫩芽", "#9DD596", "#F8F4D0"),
        New("16", "青蘋果", "#DB5375", "#B3FF83"),
        New("17", "薰衣草", "#1EAE98", "#D8B5FF"),
    };

    public ConsoleThemeSpec(string key, string name, Color chrome, Color accent)
        : this(key, name, chrome, accent, Mix(chrome, accent, 0.5))
    {
    }

    public string ToStorage() => $"{Hex(Chrome)}|{Hex(Accent)}|{Hex(Middle)}";

    public string ToDisplay() => $"{Hex(Chrome)} / {Hex(Accent)}";

    /// <summary>Parses "start|end" or the newer "start|end|middle" form.</summary>
    public static ConsoleThemeSpec? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var parts = text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2)
            {
                var chrome = ParseHex(parts[0]);
                var accent = ParseHex(parts[1]);
                Color? middle = parts.Length >= 3 ? ParseHex(parts[2]) : null;
                foreach (var spec in All)
                    if (spec.Chrome == chrome && spec.Accent == accent)
                        return spec;
                foreach (var pair in LegacyPairs)
                    if (pair.Chrome == chrome && pair.Accent == accent)
                        return Nearest(chrome, accent);
                foreach (var pair in RemovedPairs)
                    if (pair.Chrome == chrome && pair.Accent == accent)
                        return Nearest(chrome, accent);
                return middle is { } m
                    ? new ConsoleThemeSpec("Custom", "自訂", chrome, accent, m)
                    : new ConsoleThemeSpec("Custom", "自訂", chrome, accent);
            }
            return FromLegacy(ParseHex(parts[0]));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The #03749C/#F17666 console theme was removed; existing tabs move to a remaining theme.</summary>
    private static readonly (Color Chrome, Color Accent)[] RemovedPairs =
    {
        (ParseHex("#03749C"), ParseHex("#F17666")),
    };

    /// <summary>Pairs written by the short-lived 12-gradient build; they migrate to the closest original theme.</summary>
    private static readonly (Color Chrome, Color Accent)[] LegacyPairs =
    {
        (ParseHex("#34C1D4"), ParseHex("#B2E5B9")),
        (ParseHex("#FD89A6"), ParseHex("#FDCAA6")),
        (ParseHex("#89C2A1"), ParseHex("#C3E4B1")),
        (ParseHex("#969BF4"), ParseHex("#CCB6F8")),
        (ParseHex("#E8A3C8"), ParseHex("#F8BBD0")),
        (ParseHex("#80D3EF"), ParseHex("#BFD3EE")),
        (ParseHex("#FD9683"), ParseHex("#FCD993")),
        (ParseHex("#8B96F2"), ParseHex("#CBBEF3")),
        (ParseHex("#E0B2E3"), ParseHex("#B1DEFB")),
        (ParseHex("#9994D1"), ParseHex("#CDC8E1")),
        (ParseHex("#5CD2DD"), ParseHex("#ADE6CF")),
        (ParseHex("#EBA5C1"), ParseHex("#DCBEF7")),
    };

    /// <summary>Maps a colour stored by an older build onto the closest new theme.</summary>
    public static ConsoleThemeSpec FromLegacy(Color color)
    {
        var best = All[0];
        var bestDistance = double.MaxValue;
        foreach (var spec in All)
        {
            var distance = Distance(spec.Chrome, color) + Distance(spec.Accent, color) * 0.35;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = spec;
        }
        return best;
    }

    private static ConsoleThemeSpec Nearest(Color chrome, Color accent)
    {
        var best = All[0];
        var bestDistance = double.MaxValue;
        foreach (var spec in All)
        {
            var distance = Distance(spec.Chrome, chrome) + Distance(spec.Accent, accent);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = spec;
        }
        return best;
    }

    /// <summary>Builds a pair from a single custom colour: dark chrome + readable accent.</summary>
    public static ConsoleThemeSpec Custom(Color color)
    {
        var chrome = color;
        for (var i = 0; i < 12 && Luminance(chrome) > 0.34; i++)
            chrome = Mix(chrome, Colors.Black, 0.18);
        if (Luminance(chrome) < 0.14) chrome = Mix(chrome, Colors.White, 0.16);

        var accent = color;
        for (var i = 0; i < 8 && Luminance(accent) < 0.42; i++)
            accent = Mix(accent, Colors.White, 0.35);

        return new ConsoleThemeSpec("Custom", "自訂", chrome, accent);
    }

    public static Color ParseHex(string text)
    {
        if (!text.StartsWith('#')) text = "#" + text;
        return (Color)ColorConverter.ConvertFromString(text);
    }

    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static ConsoleThemeSpec New(string key, string name, string chrome, string accent) =>
        new(key, name, ParseHex(chrome), ParseHex(accent));

    private static double Distance(Color a, Color b)
    {
        var dr = a.R - (double)b.R;
        var dg = a.G - (double)b.G;
        var db = a.B - (double)b.B;
        return dr * dr + dg * dg + db * db;
    }

    private static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    private static Color Mix(Color from, Color to, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}
