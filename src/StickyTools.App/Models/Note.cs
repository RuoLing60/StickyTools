using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace StickyTools.App.Models;

/// <summary>
/// One sticky note. The same instance is shared by the console card and the note window,
/// so raising property changes keeps both views in sync.
/// </summary>
public sealed class Note : INotifyPropertyChanged
{
    private string _title = string.Empty;
    private string _plainText = string.Empty;
    private byte[] _content = Array.Empty<byte>();
    private bool _hasImage;
    private bool _topmost;
    private bool _isOpen;
    private DateTime _updatedAt = DateTime.UtcNow;
    private BitmapSource? _thumbnail;
    private byte[]? _thumbnailBytes;

    public long Id { get; set; }

    public string Title
    {
        get => _title;
        set
        {
            if (_title == value) return;
            _title = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayTitle));
        }
    }

    public string PlainText
    {
        get => _plainText;
        set
        {
            if (_plainText == value) return;
            _plainText = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreviewText));
        }
    }

    /// <summary>Serialized XamlPackage (FlowDocument + embedded images).</summary>
    public byte[] Content
    {
        get => _content;
        set
        {
            _content = value ?? Array.Empty<byte>();
            OnPropertyChanged();
        }
    }

    public bool HasImage
    {
        get => _hasImage;
        set
        {
            if (_hasImage == value) return;
            _hasImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayTitle));
            OnPropertyChanged(nameof(PreviewText));
        }
    }

    public byte[]? ThumbnailBytes
    {
        get => _thumbnailBytes;
        set
        {
            _thumbnailBytes = value;
            Thumbnail = CreateThumbnail(value);
        }
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        private set
        {
            _thumbnail = value;
            OnPropertyChanged();
        }
    }

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 360;
    public double Height { get; set; } = 340;
    public double Opacity { get; set; } = 1.0;

    // Canvas placement is independent from the floating note window geometry above.
    public long TabId { get; set; } = 1;

    private double _canvasX;
    private double _canvasY;
    private double _canvasWidth = 236;
    private double _canvasHeight = 208;

    public double CanvasX
    {
        get => _canvasX;
        set { if (Math.Abs(_canvasX - value) < 0.01) return; _canvasX = value; OnPropertyChanged(); }
    }

    public double CanvasY
    {
        get => _canvasY;
        set { if (Math.Abs(_canvasY - value) < 0.01) return; _canvasY = value; OnPropertyChanged(); }
    }

    public double CanvasWidth
    {
        get => _canvasWidth;
        set { var next = Math.Max(140, value); if (Math.Abs(_canvasWidth - next) < 0.01) return; _canvasWidth = next; OnPropertyChanged(); }
    }

    public double CanvasHeight
    {
        get => _canvasHeight;
        set { var next = Math.Max(28, value); if (Math.Abs(_canvasHeight - next) < 0.01) return; _canvasHeight = next; OnPropertyChanged(); }
    }

    public int CanvasZ { get; set; }

    public bool Topmost
    {
        get => _topmost;
        set
        {
            if (_topmost == value) return;
            _topmost = value;
            OnPropertyChanged();
        }
    }

    public int SortOrder { get; set; }

    private bool _toolbarHidden;
    public bool ToolbarHidden
    {
        get => _toolbarHidden;
        set
        {
            if (_toolbarHidden == value) return;
            _toolbarHidden = value;
            OnPropertyChanged();
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value) return;
            _isOpen = value;
            OnPropertyChanged();
        }
    }

    private string _color = "Yellow";

    public string Color
    {
        get => _color;
        set
        {
            if (_color == value) return;
            _color = value ?? "Yellow";
            OnPropertyChanged();
        }
    }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set
        {
            if (_updatedAt == value) return;
            _updatedAt = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UpdatedAtLocal));
        }
    }

    public DateTime UpdatedAtLocal => UpdatedAt.ToLocalTime();

    // The console shows only a real user title. Untitled notes keep the title slot
    // empty instead of displaying a placeholder such as "空白便利貼".
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? string.Empty : Title.Trim();

    public string PreviewText
    {
        get
        {
            var collapsed = CollapseWhitespace(PlainText);
            if (collapsed.Length == 0) return string.Empty;
            return collapsed.Length <= 420 ? collapsed : collapsed[..420] + "…";
        }
    }

    private static string CollapseWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        var previousSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousSpace) sb.Append(' ');
                previousSpace = true;
            }
            else
            {
                sb.Append(ch);
                previousSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static BitmapSource? CreateThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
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
