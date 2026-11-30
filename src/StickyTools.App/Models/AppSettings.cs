namespace StickyTools.App.Models;

public sealed class AppSettings
{
    public double? ConsoleX { get; set; }
    public double? ConsoleY { get; set; }
    public double ConsoleWidth { get; set; } = 840;
    public double ConsoleHeight { get; set; } = 650;
    public double ConsoleOpacity { get; set; } = 1.0;
    public bool ConsoleTopmost { get; set; }
    public bool MarkdownShortcuts { get; set; } = true;
    public bool TrayHintShown { get; set; }
}
