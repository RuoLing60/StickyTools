using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace StickyTools.App.Models;

/// <summary>One Excel-like canvas tab. Notes, images and ink belong to exactly one tab.</summary>
public sealed class CanvasTab : INotifyPropertyChanged
{
    private string _name = "畫布 1";

    public long Id { get; set; }

    public string Name
    {
        get => _name;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "未命名畫布" : value.Trim();
            if (_name == next) return;
            _name = next;
            OnPropertyChanged();
        }
    }

    private string _theme = string.Empty;

    /// <summary>Serialized console theme for this tab; empty means "inherit the console default".</summary>
    public string Theme
    {
        get => _theme;
        set
        {
            var next = value ?? string.Empty;
            if (_theme == next) return;
            _theme = next;
            OnPropertyChanged();
        }
    }

    public int SortOrder { get; set; }
    public double CanvasWidth { get; set; } = 2000;
    public double CanvasHeight { get; set; } = 1400;
    public int CurrentInkStep { get; set; } = -1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
