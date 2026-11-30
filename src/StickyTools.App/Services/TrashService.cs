using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StickyTools.App.Data;
using StickyTools.App.Models;

namespace StickyTools.App.Services;

/// <summary>
/// Persistent recycle bin. Deletions are snapshotted into the Trash table before
/// the live rows are removed, so restoring never depends on the current tab state.
/// </summary>
public sealed class TrashService
{
    private static readonly JsonSerializerOptions JsonOptions = new();
    private readonly NoteDatabase _database;

    public TrashService(NoteDatabase database)
    {
        _database = database;
    }

    public int PurgeExpired() => _database.PurgeTrashBefore(DateTime.UtcNow.AddDays(-30));

    public List<TrashRecord> List() => _database.LoadTrash();

    public TrashRecord? Get(long id) => _database.GetTrash(id);

    public void Remove(long id) => _database.DeleteTrash(id);

    public long MoveNote(Note note, IEnumerable<NoteObject> objects)
    {
        var snapshot = CaptureNote(note, objects);
        return Insert(TrashKinds.Note, NoteName(note), note.TabId, snapshot);
    }

    public long MoveImage(CanvasImage image) =>
        Insert(TrashKinds.Image, "畫布圖片", image.TabId, CaptureImage(image));

    public long MoveTab(CanvasTabSnapshot snapshot) =>
        Insert(TrashKinds.Tab, snapshot.Name, snapshot.OriginalId, snapshot);

    public T? ReadPayload<T>(TrashRecord record) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(record.Payload, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static NoteSnapshot CaptureNote(Note note, IEnumerable<NoteObject> objects) => new()
    {
        OriginalId = note.Id,
        Title = note.Title,
        PlainText = note.PlainText,
        Content = note.Content is { Length: > 0 } content ? (byte[])content.Clone() : Array.Empty<byte>(),
        HasImage = note.HasImage,
        ThumbnailBytes = note.ThumbnailBytes is { Length: > 0 } thumbnail ? (byte[])thumbnail.Clone() : null,
        X = note.X,
        Y = note.Y,
        Width = note.Width,
        Height = note.Height,
        Opacity = note.Opacity,
        Topmost = note.Topmost,
        SortOrder = note.SortOrder,
        IsOpen = note.IsOpen,
        ToolbarHidden = note.ToolbarHidden,
        Color = note.Color,
        CreatedAt = note.CreatedAt,
        UpdatedAt = note.UpdatedAt,
        TabId = note.TabId,
        CanvasX = note.CanvasX,
        CanvasY = note.CanvasY,
        CanvasWidth = note.CanvasWidth,
        CanvasHeight = note.CanvasHeight,
        CanvasZ = note.CanvasZ,
        Objects = objects.Select(item => new NoteObjectSnapshot
        {
            Kind = item.Kind,
            X = item.X,
            Y = item.Y,
            Width = item.Width,
            Height = item.Height,
            Z = item.Z,
            Data = item.Data is { Length: > 0 } data ? (byte[])data.Clone() : null,
            Payload = item.Payload
        }).ToList()
    };

    public static CanvasImageSnapshot CaptureImage(CanvasImage image) => new()
    {
        OriginalId = image.Id,
        TabId = image.TabId,
        X = image.X,
        Y = image.Y,
        Width = image.Width,
        Height = image.Height,
        ZIndex = image.ZIndex,
        Data = image.Data is { Length: > 0 } data ? (byte[])data.Clone() : Array.Empty<byte>(),
        CreatedAt = image.CreatedAt,
        UpdatedAt = image.UpdatedAt
    };

    public static CanvasTabSnapshot CaptureTab(
        CanvasTab tab,
        IEnumerable<NoteSnapshot> notes,
        IEnumerable<CanvasImage> images,
        IEnumerable<byte[]> inkSteps) => new()
    {
        OriginalId = tab.Id,
        Name = tab.Name,
        Theme = tab.Theme,
        SortOrder = tab.SortOrder,
        CanvasWidth = tab.CanvasWidth,
        CanvasHeight = tab.CanvasHeight,
        CurrentInkStep = tab.CurrentInkStep,
        CreatedAt = tab.CreatedAt,
        UpdatedAt = tab.UpdatedAt,
        Notes = notes.ToList(),
        Images = images.Select(CaptureImage).ToList(),
        InkSteps = inkSteps.Select(step => (byte[])step.Clone()).ToList()
    };

    private long Insert(string kind, string name, long originalTabId, object payload)
    {
        var record = new TrashRecord
        {
            Kind = kind,
            Name = name,
            OriginalTabId = originalTabId,
            DeletedAt = DateTime.UtcNow,
            Payload = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions)
        };
        _database.InsertTrash(record);
        return record.Id;
    }

    private static string NoteName(Note note)
    {
        if (!string.IsNullOrWhiteSpace(note.Title)) return note.Title.Trim();
        var text = note.PlainText.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length == 0) return "空白便利貼";
        return text.Length <= 24 ? text : text[..24] + "…";
    }
}
