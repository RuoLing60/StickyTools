using System;
using System.Collections.Generic;
using System.Globalization;
using StickyTools.App.Models;

namespace StickyTools.App.Data;

public sealed class AppSettingsService : IDisposable
{
    private readonly NoteDatabase _database;
    private readonly AppSettings _settings = new();

    public AppSettingsService(NoteDatabase database)
    {
        _database = database;
        Load();
    }

    public AppSettings Current => _settings;

    public bool MarkdownShortcuts
    {
        get => _settings.MarkdownShortcuts;
        set
        {
            if (_settings.MarkdownShortcuts == value) return;
            _settings.MarkdownShortcuts = value;
            _database.SetSetting("markdown.shortcuts", value ? "1" : "0");
        }
    }

    public bool TrayHintShown
    {
        get => _settings.TrayHintShown;
        set
        {
            if (_settings.TrayHintShown == value) return;
            _settings.TrayHintShown = value;
            _database.SetSetting("tray.hint", value ? "1" : "0");
        }
    }

    private void Load()
    {
        var values = _database.LoadSettings();
        _settings.ConsoleX = ReadDouble(values, "console.x");
        _settings.ConsoleY = ReadDouble(values, "console.y");
        _settings.ConsoleWidth = Math.Max(420, ReadDouble(values, "console.width") ?? 840);
        _settings.ConsoleHeight = Math.Max(360, ReadDouble(values, "console.height") ?? 650);
        _settings.ConsoleOpacity = Math.Clamp(ReadDouble(values, "console.opacity") ?? 1.0, 0.3, 1.0);
        _settings.ConsoleTopmost = ReadBool(values, "console.topmost");
        _settings.MarkdownShortcuts = ReadBool(values, "markdown.shortcuts", true);
        _settings.TrayHintShown = ReadBool(values, "tray.hint");
    }

    public void SaveConsoleState(double left, double top, double width, double height, double opacity, bool topmost)
    {
        _settings.ConsoleX = left;
        _settings.ConsoleY = top;
        _settings.ConsoleWidth = width;
        _settings.ConsoleHeight = height;
        _settings.ConsoleOpacity = opacity;
        _settings.ConsoleTopmost = topmost;

        _database.SetSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["console.x"] = left.ToString("R", CultureInfo.InvariantCulture),
            ["console.y"] = top.ToString("R", CultureInfo.InvariantCulture),
            ["console.width"] = width.ToString("R", CultureInfo.InvariantCulture),
            ["console.height"] = height.ToString("R", CultureInfo.InvariantCulture),
            ["console.opacity"] = opacity.ToString("R", CultureInfo.InvariantCulture),
            ["console.topmost"] = topmost ? "1" : "0"
        });
    }

    private static double? ReadDouble(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var text) &&
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static bool ReadBool(IReadOnlyDictionary<string, string> values, string key, bool fallback = false)
    {
        if (!values.TryGetValue(key, out var text)) return fallback;
        return text == "1" || bool.TryParse(text, out var parsed) && parsed;
    }

    public void Dispose()
    {
        // Settings are written as they change; nothing to flush.
    }
}
