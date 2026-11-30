using System;
using System.Collections.Generic;
using System.Linq;
using StickyTools.App.Models;

namespace StickyTools.App.Services;

/// <summary>Internal, process-local clipboard for canvas notes and images.</summary>
public static class CanvasClipboard
{
    public static List<Note> Notes { get; } = new();
    public static List<CanvasImage> Images { get; } = new();

    public static bool HasContent => Notes.Count > 0 || Images.Count > 0;

    public static void Copy(IEnumerable<Note> notes, IEnumerable<CanvasImage> images)
    {
        Notes.Clear();
        Images.Clear();
        foreach (var note in notes)
        {
            Notes.Add(new Note
            {
                Title = note.Title,
                PlainText = note.PlainText,
                Content = (byte[])note.Content.Clone(),
                HasImage = note.HasImage,
                ThumbnailBytes = note.ThumbnailBytes is null ? null : (byte[])note.ThumbnailBytes.Clone(),
                CanvasWidth = note.CanvasWidth,
                CanvasHeight = note.CanvasHeight,
                Color = note.Color,
                ToolbarHidden = note.ToolbarHidden,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }
        foreach (var image in images)
        {
            var copy = new CanvasImage
            {
                X = image.X,
                Y = image.Y,
                Width = image.Width,
                Height = image.Height,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            copy.SetData((byte[])image.Data.Clone());
            Images.Add(copy);
        }
    }

    public static void Clear()
    {
        Notes.Clear();
        Images.Clear();
    }
}
