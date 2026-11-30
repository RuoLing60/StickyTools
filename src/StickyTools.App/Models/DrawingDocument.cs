using System;
using System.Collections.Generic;
using System.Text.Json;

namespace StickyTools.App.Models;

public sealed class DrawPoint
{
    public double X { get; set; }
    public double Y { get; set; }

    public DrawPoint() { }
    public DrawPoint(double x, double y) { X = x; Y = y; }
}

/// <summary>One persisted drawing element. Kind is pen/highlighter/line/rect/ellipse.</summary>
public sealed class DrawingItem
{
    public string Kind { get; set; } = "pen";
    public List<DrawPoint> Points { get; set; } = new();
    public string Color { get; set; } = "#D97757";
    public double Thickness { get; set; } = 3;
    public double Opacity { get; set; } = 1;
}

public sealed class DrawingDocument
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public List<DrawingItem> Items { get; set; } = new();

    public DrawingDocument Clone() => new()
    {
        Items = JsonSerializer.Deserialize<List<DrawingItem>>(ToJson()) ?? new List<DrawingItem>()
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static DrawingDocument FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new DrawingDocument();
        try
        {
            return JsonSerializer.Deserialize<DrawingDocument>(json) ?? new DrawingDocument();
        }
        catch
        {
            return new DrawingDocument();
        }
    }

    public static DrawingDocument Empty() => new();
}
