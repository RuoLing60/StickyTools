using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace StickyTools.App.Controls;

/// <summary>
/// Eight handles around an image inside a RichTextBox: four corners plus the middle
/// of every edge, so an image can be stretched from any side. Width and height are
/// independent; aspect ratio is not enforced.
/// </summary>
public sealed class ImageResizeAdorner : Adorner
{
    private const double HandleSize = 13;
    private const double EdgeHandle = 9;

    private readonly VisualCollection _visuals;
    private readonly Thumb[] _thumbs = new Thumb[8];
    private readonly Action _changed;
    private readonly Brush _accent;

    public ImageResizeAdorner(Image image, Action changed, Brush? accent = null) : base(image)
    {
        _changed = changed;
        _accent = accent ?? (Brush)Application.Current.Resources["AccentBrush"];
        IsClipEnabled = false;
        _visuals = new VisualCollection(this);
        var cursors = new[]
        {
            Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.SizeNWSE, Cursors.SizeNESW,
            Cursors.SizeWE, Cursors.SizeWE, Cursors.SizeNS, Cursors.SizeNS,
        };
        for (var i = 0; i < _thumbs.Length; i++)
        {
            var thumb = new Thumb
            {
                Width = i < 4 ? HandleSize : EdgeHandle,
                Height = i < 4 ? HandleSize : EdgeHandle,
                Background = _accent,
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.2),
                Cursor = cursors[i],
            };
            var zone = i;
            thumb.DragDelta += (_, e) => Resize(image, zone, e.HorizontalChange, e.VerticalChange);
            thumb.DragCompleted += (_, _) => _changed();
            _thumbs[i] = thumb;
            _visuals.Add(thumb);
        }
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size ArrangeOverride(Size finalSize)
    {
        var w = AdornedElement.RenderSize.Width;
        var h = AdornedElement.RenderSize.Height;
        var corner = HandleSize;
        var edge = EdgeHandle;
        var positions = new[]
        {
            new Point(0, 0),
            new Point(w - corner, 0),
            new Point(0, h - corner),
            new Point(w - corner, h - corner),
            new Point(0, (h - edge) / 2),
            new Point(w - edge, (h - edge) / 2),
            new Point((w - edge) / 2, 0),
            new Point((w - edge) / 2, h - edge),
        };
        for (var i = 0; i < _thumbs.Length; i++)
        {
            var size = i < 4 ? corner : edge;
            _thumbs[i].Arrange(new Rect(positions[i], new Size(size, size)));
        }
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var rect = new Rect(AdornedElement.RenderSize);
        drawingContext.DrawRectangle(null, new Pen(_accent, 1.4), rect);
    }

    private void Resize(Image image, int zone, double dx, double dy)
    {
        var width = double.IsNaN(image.Width) ? image.ActualWidth : image.Width;
        var height = double.IsNaN(image.Height) ? image.ActualHeight : image.Height;
        switch (zone)
        {
            case 0: width -= dx; height -= dy; break;
            case 1: width += dx; height -= dy; break;
            case 2: width -= dx; height += dy; break;
            case 3: width += dx; height += dy; break;
            case 4: width -= dx; break;
            case 5: width += dx; break;
            case 6: height -= dy; break;
            case 7: height += dy; break;
        }

        image.Stretch = Stretch.Fill;
        image.Width = Math.Max(24, width);
        image.Height = Math.Max(24, height);
        InvalidateArrange();
        _changed();
    }
}
