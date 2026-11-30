using System;
using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingImageFormat = System.Drawing.Imaging.ImageFormat;

namespace StickyTools.App.Helpers;

public static class ImageLoader
{
    public static readonly string[] Extensions =
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    public readonly record struct NoteImageLayout(double NoteWidth, double NoteHeight, double ImageWidth, double ImageHeight);

    public static BitmapSource? TryGetClipboardImage()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            var image = TryGetImage(data);
            if (image is not null) return image;

            if (Clipboard.ContainsImage())
            {
                var fallback = Clipboard.GetImage();
                if (fallback is not null)
                {
                    fallback.Freeze();
                    return fallback;
                }
            }
        }
        catch
        {
            // Clipboard can be locked by another process; a retry usually works.
        }

        return null;
    }

    /// <summary>
    /// Decodes an image from any data object. Used by the paste handler so a
    /// LINE/browser PNG becomes the same floating object as an inserted file.
    /// </summary>
    public static BitmapSource? TryGetImage(IDataObject? data)
    {
        if (data is null) return null;
        try
        {
            // LINE and several browsers publish a raw PNG stream instead of
            // the classic Bitmap format. Try those first.
            foreach (var format in new[] { "PNG", "image/png" })
            {
                if (!data.GetDataPresent(format)) continue;
                var raw = data.GetData(format);
                var stream = raw as Stream
                             ?? (raw is byte[] bytes ? new MemoryStream(bytes, false) : null);
                if (stream is null) continue;
                var decoded = Decode(stream);
                if (decoded is not null) return decoded;
            }

            if (data.GetDataPresent(DataFormats.Dib))
            {
                var raw = data.GetData(DataFormats.Dib);
                var stream = raw as Stream
                             ?? (raw is byte[] bytes ? new MemoryStream(bytes, false) : null);
                if (stream is not null)
                {
                    var decoded = DecodeDib(stream);
                    if (decoded is not null) return decoded;
                }
            }

            if (data.GetDataPresent(DataFormats.Bitmap))
            {
                var raw = data.GetData(DataFormats.Bitmap);
                if (raw is BitmapSource source)
                {
                    if (!source.IsFrozen) source.Freeze();
                    return source;
                }
                if (raw is DrawingBitmap drawing)
                    return FromDrawingBitmap(drawing);
            }

            if (data.GetDataPresent(DataFormats.Html) &&
                data.GetData(DataFormats.Html) is string html)
            {
                var embedded = DecodeHtmlImage(html) ?? DecodeHtmlFileImage(html);
                if (embedded is not null) return embedded;
            }

            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files)
                {
                    var image = LoadBitmap(file);
                    if (image is not null) return image;
                }
            }

            // Last-resort probe for proprietary screenshot formats (LINE has used
            // custom format names in different releases). Any stream or byte array
            // is attempted as PNG/BMP first, then as raw CF_DIB.
            foreach (var format in data.GetFormats())
            {
                if (string.Equals(format, DataFormats.Html, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(format, DataFormats.Text, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(format, DataFormats.UnicodeText, StringComparison.OrdinalIgnoreCase))
                    continue;
                object? raw;
                try { raw = data.GetData(format); }
                catch { continue; }
                if (raw is DrawingBitmap bitmap)
                    return FromDrawingBitmap(bitmap);
                if (raw is System.Drawing.Image drawingImage)
                {
                    using var rendered = new DrawingBitmap(drawingImage);
                    return FromDrawingBitmap(rendered);
                }
                if (raw is BitmapSource source)
                {
                    if (!source.IsFrozen) source.Freeze();
                    return source;
                }
                var stream = raw as Stream
                             ?? (raw is byte[] bytes ? new MemoryStream(bytes, false) : null);
                if (stream is null) continue;
                var decoded = Decode(stream) ?? DecodeDib(stream);
                if (decoded is not null) return decoded;
            }
        }
        catch
        {
            // Malformed or locked clipboard payloads simply fall through.
        }

        return null;
    }

    private static BitmapSource? Decode(Stream stream)
    {
        try
        {
            if (stream.CanSeek) stream.Position = 0;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (!frame.IsFrozen) frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeDib(Stream stream)
    {
        try
        {
            if (stream.CanSeek) stream.Position = 0;
            using var source = new MemoryStream();
            stream.CopyTo(source);
            var dib = source.ToArray();
            if (dib.Length < 40) return null;

            // CF_DIB is a raw BITMAPINFOHEADER + pixels. System.Drawing expects a
            // complete .bmp file, so add the 14-byte BITMAPFILEHEADER when LINE or
            // another screenshot tool puts raw DIB data on the clipboard.
            if (dib[0] == (byte)'B' && dib[1] == (byte)'M')
            {
                using var bitmap = new DrawingBitmap(new MemoryStream(dib, false));
                return FromDrawingBitmap(bitmap);
            }

            var headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < 40 || headerSize > dib.Length) return null;
            var bitCount = BitConverter.ToInt16(dib, 14);
            var colorsUsed = BitConverter.ToInt32(dib, 32);
            var paletteEntries = colorsUsed > 0
                ? colorsUsed
                : (bitCount <= 8 ? 1 << bitCount : 0);
            var offBits = 14 + headerSize + paletteEntries * 4;
            if (offBits < 14 || offBits > 14 + dib.Length) offBits = 14 + headerSize;

            using var bmpStream = new MemoryStream(14 + dib.Length);
            using (var writer = new BinaryWriter(bmpStream, Encoding.ASCII, leaveOpen: true))
            {
                writer.Write((byte)'B');
                writer.Write((byte)'M');
                writer.Write(14 + dib.Length);
                writer.Write((short)0);
                writer.Write((short)0);
                writer.Write(offBits);
                writer.Write(dib);
                writer.Flush();
            }
            bmpStream.Position = 0;
            using var wrapped = new DrawingBitmap(bmpStream);
            return FromDrawingBitmap(wrapped);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? FromDrawingBitmap(DrawingBitmap drawing)
    {
        try
        {
            using var memory = new MemoryStream();
            drawing.Save(memory, DrawingImageFormat.Png);
            memory.Position = 0;
            return Decode(memory);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeHtmlImage(string html)
    {
        var match = Regex.Match(html,
            @"data:image/(?:png|jpeg|jpg|gif);base64,([A-Za-z0-9+/=\s]+)",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        try
        {
            var bytes = Convert.FromBase64String(Regex.Replace(match.Groups[1].Value, @"\s+", ""));
            using var memory = new MemoryStream(bytes);
            return Decode(memory);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeHtmlFileImage(string html)
    {
        var match = Regex.Match(html,
            @"<img[^>]+src=[""']file:///([^""']+)[""']",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var path = Uri.UnescapeDataString(match.Groups[1].Value).Replace('/', Path.DirectorySeparatorChar);
        return LoadBitmap(path);
    }

    public static BitmapSource? TryGetDroppedImage(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                if (!IsImageFile(file)) continue;
                var image = LoadBitmap(file);
                if (image is not null) return image;
            }
        }

        if (data.GetDataPresent(DataFormats.Bitmap))
        {
            try
            {
                if (data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
                {
                    if (!bitmap.IsFrozen) bitmap.Freeze();
                    return bitmap;
                }
            }
            catch
            {
                // Ignore unreadable image data.
            }
        }

        return null;
    }

    public static IReadOnlyList<BitmapSource> GetDroppedImages(IDataObject data)
    {
        var result = new List<BitmapSource>();
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                if (!IsImageFile(file)) continue;
                var image = LoadBitmap(file);
                if (image is not null) result.Add(image);
            }
        }
        else if (data.GetDataPresent(DataFormats.Bitmap))
        {
            try
            {
                if (data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
                {
                    if (!bitmap.IsFrozen) bitmap.Freeze();
                    result.Add(bitmap);
                }
            }
            catch
            {
                // Ignore.
            }
        }
        return result;
    }

    public static bool IsImageFile(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static BitmapSource? LoadBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.DecodePixelWidth = 1920;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public static BitmapSource? FromBytes(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static readonly object DownscaleLock = new();
    private static readonly Dictionary<string, WeakReference<BitmapSource>> DownscaleCache = new();

    /// <summary>
    /// Returns a cached, frozen copy of the image whose pixel width is no larger
    /// than <paramref name="maxLogicalWidth"/> (in device pixels). Notes often hold
    /// pasted screenshots that are several thousand pixels wide; scaling such a
    /// source during every rich-text layout is what makes window resizing and image
    /// resizing stutter. Only the display copy is smaller: saving the note still
    /// writes the original full-resolution bitmap.
    /// </summary>
    public static BitmapSource? DownscaleForDisplay(BitmapSource? source, double maxLogicalWidth)
    {
        if (source is null || !source.IsFrozen || source.PixelWidth <= 0) return source;
        try
        {
            var dpiScale = 1.0;
            if (Application.Current?.MainWindow is { } mainWindow)
            {
                var dpi = VisualTreeHelper.GetDpi(mainWindow);
                if (dpi.DpiScaleX > 0) dpiScale = dpi.DpiScaleX;
            }

            var target = (int)Math.Ceiling(Math.Max(maxLogicalWidth, 200) * dpiScale);
            if (target <= 0 || target >= source.PixelWidth) return source;

            var key = $"{source.GetHashCode()}|{target}";
            lock (DownscaleLock)
            {
                if (DownscaleCache.TryGetValue(key, out var cached) &&
                    cached.TryGetTarget(out var existing))
                    return existing;
            }

            var ratio = target / (double)source.PixelWidth;
            var transformed = new TransformedBitmap(source, new ScaleTransform(ratio, ratio));
            transformed.Freeze();
            lock (DownscaleLock)
                DownscaleCache[key] = new WeakReference<BitmapSource>(transformed);
            return transformed;
        }
        catch
        {
            return source;
        }
    }

    public static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static byte[] EncodeThumbnail(BitmapSource source, int maxDimension = 360)
    {
        var scale = Math.Min(1.0, maxDimension / Math.Max(1.0, Math.Max(source.PixelWidth, source.PixelHeight)));
        BitmapSource thumb = source;
        if (scale < 1.0)
        {
            var transformed = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            transformed.Freeze();
            thumb = transformed;
        }
        return EncodePng(thumb);
    }

    public static NoteImageLayout FitNoteSize(BitmapSource image)
    {
        var screen = ScreenHelper.VirtualScreen;
        var maxNoteWidth = Math.Max(360, screen.Width - 80);
        var maxNoteHeight = Math.Max(320, screen.Height - 100);

        var maxImageWidth = Math.Min(560, maxNoteWidth - 96);
        var maxImageHeight = Math.Min(620, maxNoteHeight - 190);
        var imageWidth = Math.Max(1, image.Width);
        var imageHeight = Math.Max(1, image.Height);
        var scale = Math.Min(1.0, Math.Min(maxImageWidth / imageWidth, maxImageHeight / imageHeight));
        imageWidth *= scale;
        imageHeight *= scale;

        var noteWidth = Math.Clamp(imageWidth + 72, 340, maxNoteWidth);
        var noteHeight = Math.Clamp(imageHeight + 150, 300, maxNoteHeight);
        return new NoteImageLayout(noteWidth, noteHeight, imageWidth, imageHeight);
    }

    public static Size ImagePixelSize(BitmapSource image) =>
        new(image.PixelWidth, image.PixelHeight);

    private static BitmapSource? FirstImageFrom(StringCollection files)
    {
        foreach (var file in files)
        {
            if (!IsImageFile(file)) continue;
            var image = LoadBitmap(file);
            if (image is not null) return image;
        }
        return null;
    }
}
