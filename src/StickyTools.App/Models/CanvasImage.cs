using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace StickyTools.App.Models;

/// <summary>A standalone image object living on a canvas tab (not a note).</summary>
public sealed class CanvasImage : INotifyPropertyChanged
{
    private double _x;
    private double _y;
    private double _width = 320;
    private double _height = 240;
    private BitmapSource? _preview;

    public long Id { get; set; }
    public long TabId { get; set; }

    public double X
    {
        get => _x;
        set { if (Math.Abs(_x - value) < 0.01) return; _x = value; OnPropertyChanged(); }
    }

    public double Y
    {
        get => _y;
        set { if (Math.Abs(_y - value) < 0.01) return; _y = value; OnPropertyChanged(); }
    }

    public double Width
    {
        get => _width;
        set { if (Math.Abs(_width - value) < 0.01) return; _width = Math.Max(48, value); OnPropertyChanged(); }
    }

    public double Height
    {
        get => _height;
        set { if (Math.Abs(_height - value) < 0.01) return; _height = Math.Max(28, value); OnPropertyChanged(); }
    }

    public byte[] Data { get; set; } = Array.Empty<byte>();

    private int _zIndex;

    /// <summary>Layer order on the canvas. A larger value renders above smaller ones.</summary>
    public int ZIndex
    {
        get => _zIndex;
        set { if (_zIndex == value) return; _zIndex = value; OnPropertyChanged(); }
    }

    public BitmapSource? Preview
    {
        get => _preview;
        private set { _preview = value; OnPropertyChanged(); }
    }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public void SetData(byte[] data)
    {
        Data = data ?? Array.Empty<byte>();
        Preview = Decode(data);
    }

    public CanvasImage CloneForPaste(double dx, double dy) => new()
    {
        TabId = TabId,
        X = X + dx,
        Y = Y + dy,
        Width = Width,
        Height = Height,
        ZIndex = ZIndex,
        Data = (byte[])Data.Clone(),
        Preview = Preview,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static BitmapSource? Decode(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(data);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
