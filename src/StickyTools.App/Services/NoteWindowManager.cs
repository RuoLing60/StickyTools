using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using StickyTools.App.Data;
using StickyTools.App.Helpers;
using StickyTools.App.Models;
using StickyTools.App.Views;

namespace StickyTools.App.Services;

public sealed class NoteWindowManager : IDisposable
{
    private readonly NoteDatabase _database;
    private readonly AppSettingsService _settings;
    private readonly Dictionary<long, NoteWindow> _windows = new();

    public ObservableCollection<Note> Notes { get; }

    public long CurrentTabId { get; set; } = 1;

    public NoteWindowManager(NoteDatabase database, AppSettingsService settings)
    {
        _database = database;
        _settings = settings;
        Notes = new ObservableCollection<Note>(_database.LoadNotes());
    }

    public Note CreateNote(Rect anchor) =>
        CreateNote(anchor, CurrentTabId, 24 + (Notes.Count % 4) * 260, 24 + (Notes.Count / 4) * 240);

    public Note CreateNote(Rect anchor, long tabId, double canvasX, double canvasY)
    {
        var note = new Note
        {
            Content = Array.Empty<byte>(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            SortOrder = _database.GetNextSortOrder(),
            IsOpen = true,
            Color = "Yellow",
            TabId = tabId,
            CanvasX = Math.Max(0, canvasX),
            CanvasY = Math.Max(0, canvasY),
            CanvasWidth = 236,
            CanvasHeight = 208
        };
        var rect = ScreenHelper.Cascade(anchor, 360, 340, Math.Min(Notes.Count, 8));
        note.X = rect.X;
        note.Y = rect.Y;
        note.Width = rect.Width;
        note.Height = rect.Height;
        note.Content = RichTextHelper.SaveXamlPackage(RichTextHelper.CreateDefaultDocument());

        _database.InsertNote(note);
        Notes.Insert(0, note);
        Open(note);
        return note;
    }

    public Note CreateImageNote(BitmapSource image, Rect anchor)
    {
        var layout = ImageLoader.FitNoteSize(image);
        var note = new Note
        {
            Title = "圖片便利貼",
            PlainText = string.Empty,
            HasImage = true,
            ThumbnailBytes = ImageLoader.EncodeThumbnail(image),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            SortOrder = _database.GetNextSortOrder(),
            IsOpen = true,
            Color = "Yellow",
            Width = layout.NoteWidth,
            Height = layout.NoteHeight,
            TabId = CurrentTabId,
            CanvasX = 24 + (Notes.Count % 4) * 260,
            CanvasY = 24 + (Notes.Count / 4) * 240,
            CanvasWidth = 236,
            CanvasHeight = 208
        };
        note.Content = RichTextHelper.SaveXamlPackage(RichTextHelper.CreateImageDocument(image, layout.ImageWidth));
        var rect = ScreenHelper.Cascade(anchor, layout.NoteWidth, layout.NoteHeight, Math.Min(Notes.Count, 8));
        note.X = rect.X;
        note.Y = rect.Y;

        _database.InsertNote(note);
        Notes.Insert(0, note);
        Open(note);
        return note;
    }

    public void Open(Note note)
    {
        if (note.Id <= 0) return;
        if (_windows.TryGetValue(note.Id, out var existing))
        {
            existing.ActivateNote();
            return;
        }

        var window = new NoteWindow(note, this, _database, _settings);
        _windows[note.Id] = window;
        window.Closed += (_, _) =>
        {
            _windows.Remove(note.Id);
            HealthMonitor.LogEvent($"關閉便利貼 #{note.Id}，剩 {_windows.Count} 個視窗");
        };
        window.Show();
        HealthMonitor.LogEvent($"開啟便利貼 #{note.Id}，共 {_windows.Count} 個視窗");
        note.IsOpen = true;
        _database.UpdateState(note);
    }

    public void SetTopmost(Note note, bool topmost)
    {
        note.Topmost = topmost;
        _database.UpdateState(note);
        if (_windows.TryGetValue(note.Id, out var window)) window.ApplyTopmost(topmost);
    }

    public void Move(Note source, Note target, bool after)
    {
        if (ReferenceEquals(source, target)) return;
        var oldIndex = Notes.IndexOf(source);
        if (oldIndex < 0) return;
        Notes.RemoveAt(oldIndex);
        var targetIndex = Notes.IndexOf(target);
        if (targetIndex < 0) targetIndex = Notes.Count;
        else if (after) targetIndex++;
        targetIndex = Math.Clamp(targetIndex, 0, Notes.Count);
        Notes.Insert(targetIndex, source);
        for (var i = 0; i < Notes.Count; i++) Notes[i].SortOrder = i;
        _database.UpdateSortOrders(Notes);
    }

    public void Delete(Note note)
    {
        if (_windows.TryGetValue(note.Id, out var window))
        {
            window.CloseForDelete();
            _windows.Remove(note.Id);
        }
        _database.DeleteNote(note.Id);
        Notes.Remove(note);
        for (var i = 0; i < Notes.Count; i++) Notes[i].SortOrder = i;
        _database.UpdateSortOrders(Notes);
    }

    public Note AddClonedNote(Note clone)
    {
        clone.Id = 0;
        clone.CreatedAt = DateTime.UtcNow;
        clone.UpdatedAt = DateTime.UtcNow;
        clone.SortOrder = _database.GetNextSortOrder();
        clone.IsOpen = false; // copied notes stay on the canvas until the user opens them
        _database.InsertNote(clone);
        Notes.Insert(0, clone);
        return clone;
    }

    public void DeleteTabNotes(long tabId)
    {
        foreach (var note in Notes.Where(n => n.TabId == tabId).ToList())
            Delete(note);
    }

    public bool IsOpen(Note note) => _windows.ContainsKey(note.Id);

    public void SaveAll()
    {
        foreach (var window in _windows.Values.ToList())
        {
            try
            {
                window.SaveNow();
            }
            catch
            {
                // Keep shutting down even if one note cannot be written.
            }
        }
    }

    public void Shutdown()
    {
        foreach (var window in _windows.Values.ToList())
        {
            try
            {
                window.CloseForShutdown();
            }
            catch
            {
                // Ignore individual close errors.
            }
        }
        _windows.Clear();
    }

    public void Dispose() => Shutdown();
}
