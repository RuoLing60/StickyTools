using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StickyTools.App.Helpers;
using StickyTools.App.Models;

namespace StickyTools.App.Controls;

/// <summary>
/// A picture that floats on top of the note text: drag it anywhere, or stretch it
/// from any corner or edge.
/// </summary>
public partial class NoteImageObject : UserControl
{
    private readonly NoteObject _model;
    private readonly Action<NoteObject> _selected;
    private readonly Action<NoteObject, bool> _changed;
    private readonly Action<NoteObject>? _remove;

    private bool _dragging;
    private Point _dragStart;
    private double _startX;
    private double _startY;
    private bool _moved;

    public NoteImageObject(NoteObject model, Action<NoteObject> selected,
        Action<NoteObject, bool> changed, Action<NoteObject>? remove = null)
    {
        InitializeComponent();
        _model = model;
        _selected = selected;
        _changed = changed;
        _remove = remove;

        BitmapSource? bitmap = null;
        try
        {
            if (model.Data is { Length: > 0 }) bitmap = ImageLoader.FromBytes(model.Data);
        }
        catch
        {
            bitmap = null;
        }
        Picture.Source = bitmap;
        if (bitmap is not null)
        {
            // Keep the cached copy crisp when the object is stretched.
            RenderOptions.SetBitmapScalingMode(Picture, BitmapScalingMode.HighQuality);
        }

        Width = Math.Max(40, model.Width);
        Height = Math.Max(30, model.Height);
        Canvas.SetLeft(this, model.X);
        Canvas.SetTop(this, model.Y);
        SetSelected(false);

        if (_remove is not null)
        {
            var menu = new ContextMenu();
            var removeItem = new MenuItem { Header = "移除圖片" };
            removeItem.Click += (_, _) => _remove(_model);
            menu.Items.Add(removeItem);
            ContextMenu = menu;
            MouseRightButtonDown += (_, _) => _selected(_model);
        }
    }

    public NoteObject Model => _model;

    public void SetSelected(bool selected)
    {
        Handles.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        Frame.BorderBrush = selected
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("TransparentBrush");
        Panel.SetZIndex(this, selected ? 1000 : Math.Clamp(_model.Z, 1, 999));
    }

    public void RefreshImage()
    {
        if (_model.Data is not { Length: > 0 }) return;
        Picture.Source = ImageLoader.FromBytes(_model.Data);
    }

    private void Body_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _selected(_model);
        _dragging = true;
        _moved = false;
        _dragStart = ParentPoint(e);
        _startX = Canvas.GetLeft(this);
        _startY = Canvas.GetTop(this);
        if (double.IsNaN(_startX)) _startX = _model.X;
        if (double.IsNaN(_startY)) _startY = _model.Y;
        CaptureMouse();
        e.Handled = true;
    }

    private void Body_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        // Measure against the canvas, not this control: the control moves under
        // the cursor while dragging, so local coordinates fed the movement back
        // into itself and produced the visible shake.
        var point = ParentPoint(e);
        var dx = point.X - _dragStart.X;
        var dy = point.Y - _dragStart.Y;
        if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
        _moved = true;
        _model.X = Math.Max(0, _startX + dx);
        _model.Y = Math.Max(0, _startY + dy);
        Canvas.SetLeft(this, _model.X);
        Canvas.SetTop(this, _model.Y);
        e.Handled = true;
    }

    private void Body_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_moved) _changed(_model, true);
        e.Handled = true;
    }

    private void Handle_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: string tag } || !int.TryParse(tag, out var zone)) return;
        var dx = e.HorizontalChange;
        var dy = e.VerticalChange;
        var x = _model.X;
        var y = _model.Y;
        var width = _model.Width;
        var height = _model.Height;

        if (zone is 0 or 2 or 4) { x += dx; width -= dx; }
        if (zone is 1 or 3 or 5) width += dx;
        if (zone is 0 or 1 or 6) { y += dy; height -= dy; }
        if (zone is 2 or 3 or 7) height += dy;

        const double minWidth = 40;
        const double minHeight = 30;
        if (width < minWidth)
        {
            if (zone is 0 or 2 or 4) x -= minWidth - width;
            width = minWidth;
        }
        if (height < minHeight)
        {
            if (zone is 0 or 1 or 6) y -= minHeight - height;
            height = minHeight;
        }
        if (x < 0) { width += x; x = 0; }
        if (y < 0) { height += y; y = 0; }

        _model.X = x;
        _model.Y = y;
        _model.Width = Math.Max(minWidth, width);
        _model.Height = Math.Max(minHeight, height);
        Canvas.SetLeft(this, _model.X);
        Canvas.SetTop(this, _model.Y);
        Width = _model.Width;
        Height = _model.Height;
        e.Handled = true;
    }

    private void Handle_DragCompleted(object sender, DragCompletedEventArgs e) => _changed(_model, true);

    private Point ParentPoint(MouseEventArgs e) =>
        e.GetPosition(Parent as UIElement ?? this);
}
