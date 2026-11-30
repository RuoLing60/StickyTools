using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using StickyTools.App.Models;

namespace StickyTools.App.Controls;

/// <summary>
/// A lightweight vector drawing layer over the canvas. Every committed action is a JSON
/// snapshot so undo/redo can survive an application restart.
/// </summary>
public sealed class DrawingSurface : Canvas
{
    private DrawingDocument _document = new();
    private Point _start;
    private Point _last;
    private bool _active;
    private bool _changed;
    private DrawingItem? _activeItem;

    public DrawingSurface()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public DrawingDocument Document => _document;
    public string Tool { get; set; } = "pen";
    public Color CurrentColor { get; set; } = Color.FromRgb(0xD9, 0x77, 0x57);
    public double BaseThickness { get; set; } = 3;
    public bool DrawingEnabled { get; set; }

    public event EventHandler? Committed;

    public void SetDocument(DrawingDocument document)
    {
        _document = document ?? new DrawingDocument();
        // Mosaic was removed; drop any legacy mosaic items from persisted documents.
        _document.Items.RemoveAll(i => string.Equals(i.Kind, "mosaic", StringComparison.OrdinalIgnoreCase));
        Redraw();
    }

    public void Redraw()
    {
        Children.Clear();
        foreach (var item in _document.Items)
        {
            var element = CreateElement(item);
            if (element is not null) Children.Add(element);
        }
    }

    private UIElement? CreateElement(DrawingItem item)
    {
        var brush = BrushFrom(item.Color);
        var geometry = CreateGeometry(item);
        if (geometry is null) return null;
        var shape = new Path
        {
            Data = geometry,
            Stroke = brush,
            StrokeThickness = Math.Max(0.5, item.Thickness),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Opacity = item.Opacity,
            IsHitTestVisible = false
        };
        return shape;
    }

    private static Geometry? CreateGeometry(DrawingItem item)
    {
        if (item.Points.Count == 0) return null;
        if (item.Kind is "pen" or "highlighter")
        {
            if (item.Points.Count == 1)
            {
                var p = item.Points[0];
                return new LineGeometry(new Point(p.X, p.Y), new Point(p.X + 0.1, p.Y));
            }
            var figure = new PathFigure { StartPoint = new Point(item.Points[0].X, item.Points[0].Y) };
            for (var i = 1; i < item.Points.Count; i++)
                figure.Segments.Add(new LineSegment(new Point(item.Points[i].X, item.Points[i].Y), true));
            return new PathGeometry(new[] { figure });
        }

        if (item.Points.Count < 2) return null;
        var start = new Point(item.Points[0].X, item.Points[0].Y);
        var end = new Point(item.Points[^1].X, item.Points[^1].Y);
        if (item.Kind == "line") return new LineGeometry(start, end);

        var rect = Normalize(item.Points[0], item.Points[^1]);
        if (item.Kind == "ellipse")
            return new EllipseGeometry(new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2),
                rect.Width / 2, rect.Height / 2);
        return new RectangleGeometry(rect);
    }

    private static Rect Normalize(DrawPoint a, DrawPoint b) =>
        new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static SolidColorBrush BrushFrom(string color)
    {
        try
        {
            var converted = ColorConverter.ConvertFromString(color);
            if (converted is Color c)
            {
                var brush = new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            }
        }
        catch
        {
            // fall through
        }
        return new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!DrawingEnabled) return;
        Focus();
        _start = e.GetPosition(this);
        _last = _start;
        _active = true;
        _changed = false;
        _activeItem = null;

        if (Tool == "eraser")
        {
            _changed = EraseAt(_start);
            if (_changed) Redraw();
        }
        else
        {
            _activeItem = new DrawingItem
            {
                Kind = Tool,
                Color = $"#{CurrentColor.R:X2}{CurrentColor.G:X2}{CurrentColor.B:X2}",
                Thickness = Tool == "highlighter" ? Math.Max(12, BaseThickness * 4.5) : BaseThickness,
                Opacity = Tool == "highlighter" ? 0.34 : 1
            };
            _activeItem.Points.Add(new DrawPoint(_start.X, _start.Y));
            if (Tool is "line" or "rect" or "ellipse")
                _activeItem.Points.Add(new DrawPoint(_start.X, _start.Y));
            _document.Items.Add(_activeItem);
            Redraw();
        }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_active || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(this);
        if (Tool == "eraser")
        {
            if (EraseAt(point))
            {
                _changed = true;
                Redraw();
            }
            _last = point;
            return;
        }

        if (_activeItem is null) return;
        if (_activeItem.Kind is "pen" or "highlighter")
        {
            if ((point - _last).Length < 1.2) return;
            _activeItem.Points.Add(new DrawPoint(point.X, point.Y));
            _last = point;
        }
        else if (_activeItem.Points.Count >= 2)
        {
            _activeItem.Points[^1] = new DrawPoint(point.X, point.Y);
        }
        Redraw();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_active) return;
        _active = false;
        ReleaseMouseCapture();

        if (_activeItem is not null)
        {
            var tooSmall = _activeItem.Kind is "line" or "rect" or "ellipse" &&
                           (_activeItem.Points.Count < 2 ||
                            Math.Abs(_activeItem.Points[0].X - _activeItem.Points[^1].X) < 3 &&
                            Math.Abs(_activeItem.Points[0].Y - _activeItem.Points[^1].Y) < 3);
            if (tooSmall) _document.Items.Remove(_activeItem);
            else _changed = true;
            Redraw();
        }

        if (_changed) Committed?.Invoke(this, EventArgs.Empty);
        _activeItem = null;
        e.Handled = true;
    }

    private bool EraseAt(Point point)
    {
        for (var i = _document.Items.Count - 1; i >= 0; i--)
        {
            var item = _document.Items[i];
            if (!HitTest(item, point)) continue;
            _document.Items.RemoveAt(i);
            return true;
        }
        return false;
    }

    private bool HitTest(DrawingItem item, Point point)
    {
        var tolerance = Math.Max(7, item.Thickness + 7);
        if (item.Kind == "rect" || item.Kind == "ellipse")
        {
            if (item.Points.Count < 2) return false;
            return Normalize(item.Points[0], item.Points[^1]).Contains(point);
        }
        if (item.Kind == "line")
        {
            if (item.Points.Count < 2) return false;
            return DistanceToSegment(point, item.Points[0], item.Points[^1]) <= tolerance;
        }
        if (item.Points.Count == 1)
            return (point - new Point(item.Points[0].X, item.Points[0].Y)).Length <= tolerance;
        for (var i = 1; i < item.Points.Count; i++)
            if (DistanceToSegment(point, item.Points[i - 1], item.Points[i]) <= tolerance) return true;
        return false;
    }

    private static double DistanceToSegment(Point p, DrawPoint a, DrawPoint b)
    {
        var ax = a.X;
        var ay = a.Y;
        var bx = b.X;
        var by = b.Y;
        var dx = bx - ax;
        var dy = by - ay;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001)
            return (p - new Point(ax, ay)).Length;
        var t = ((p.X - ax) * dx + (p.Y - ay) * dy) / (dx * dx + dy * dy);
        t = Math.Clamp(t, 0, 1);
        return (p - new Point(ax + t * dx, ay + t * dy)).Length;
    }
}
