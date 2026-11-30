using System;
using System.Collections.Generic;

namespace StickyTools.App.Services;

public sealed record ConsoleHistoryEntry(string Label, Action Undo, Action Redo);

/// <summary>
/// Session-only undo/redo stack for console tabs and canvas objects. It is kept
/// deliberately independent from the RichTextBox undo stack inside a note.
/// </summary>
public sealed class ConsoleHistory
{
    private readonly Stack<ConsoleHistoryEntry> _undo = new();
    private readonly Stack<ConsoleHistoryEntry> _redo = new();
    private readonly int _capacity;
    private bool _suspended;

    public ConsoleHistory(int capacity = 30)
    {
        _capacity = Math.Max(1, capacity);
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsSuspended => _suspended;

    public void Record(string label, Action undo, Action redo)
    {
        if (_suspended) return;
        _undo.Push(new ConsoleHistoryEntry(label, undo, redo));
        _redo.Clear();
        if (_undo.Count <= _capacity) return;

        var kept = _undo.ToArray();
        _undo.Clear();
        for (var i = Math.Min(kept.Length, _capacity) - 1; i >= 0; i--)
            _undo.Push(kept[i]);
    }

    public bool Undo()
    {
        if (!_undo.TryPop(out var entry)) return false;
        _suspended = true;
        try { entry.Undo(); }
        finally { _suspended = false; }
        _redo.Push(entry);
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var entry)) return false;
        _suspended = true;
        try { entry.Redo(); }
        finally { _suspended = false; }
        _undo.Push(entry);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
