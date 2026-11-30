using System;
using System.Collections.Generic;

namespace StickyTools.App.Models;

/// <summary>Serializable snapshot of a note and its floating objects.</summary>
public sealed class NoteSnapshot
{
    public long OriginalId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string PlainText { get; set; } = string.Empty;
    public byte[] Content { get; set; } = Array.Empty<byte>();
    public bool HasImage { get; set; }
    public byte[]? ThumbnailBytes { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Opacity { get; set; } = 1;
    public bool Topmost { get; set; }
    public int SortOrder { get; set; }
    public bool IsOpen { get; set; }
    public bool ToolbarHidden { get; set; }
    public string Color { get; set; } = "Yellow";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public long TabId { get; set; }
    public double CanvasX { get; set; }
    public double CanvasY { get; set; }
    public double CanvasWidth { get; set; }
    public double CanvasHeight { get; set; }
    public int CanvasZ { get; set; }
    public List<NoteObjectSnapshot> Objects { get; set; } = new();
}

public sealed class NoteObjectSnapshot
{
    public string Kind { get; set; } = "image";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int Z { get; set; }
    public byte[]? Data { get; set; }
    public string? Payload { get; set; }
}

public sealed class CanvasImageSnapshot
{
    public long OriginalId { get; set; }
    public long TabId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int ZIndex { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class CanvasTabSnapshot
{
    public long OriginalId { get; set; }
    public string Name { get; set; } = "畫布";
    public string Theme { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public double CanvasWidth { get; set; } = 2000;
    public double CanvasHeight { get; set; } = 1400;
    public int CurrentInkStep { get; set; } = -1;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<NoteSnapshot> Notes { get; set; } = new();
    public List<CanvasImageSnapshot> Images { get; set; } = new();
    public List<byte[]> InkSteps { get; set; } = new();
}

public sealed class TrashRecord
{
    public long Id { get; set; }
    public string Kind { get; set; } = "note";
    public string Name { get; set; } = string.Empty;
    public long OriginalTabId { get; set; }
    public DateTime DeletedAt { get; set; }
    public byte[] Payload { get; set; } = Array.Empty<byte>();
}

public static class TrashKinds
{
    public const string Tab = "tab";
    public const string Note = "note";
    public const string Image = "image";
}
