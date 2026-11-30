using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StickyTools.App.Models;
using StickyTools.App.Views;

namespace StickyTools.App.Controls;

public partial class CanvasImageItem : UserControl
{
    private Point _dragStart;
    private bool _dragging;
    private bool _moved;
    private Rect _dragGeometry;
    private Rect? _resizeGeometry;

    public CanvasImageItem(CanvasImage image, ConsoleWindow owner)
    {
        InitializeComponent();
        Image = image;
        Owner = owner;
        DataContext = image;
        SyncPosition();
        image.PropertyChanged += ImageOnPropertyChanged;
        Unloaded += (_, _) => Detach();
    }

    private bool _detached;

    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        Image.PropertyChanged -= ImageOnPropertyChanged;
    }

    public CanvasImage Image { get; }
    public ConsoleWindow Owner { get; }
    public bool IsSelected { get; private set; }

    public void SetSelected(bool selected)
    {
        IsSelected = selected;
        CardBorder.BorderBrush = selected ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        ResizeLayer.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        // Selection no longer owns a fixed z layer; the persisted ZIndex keeps the
        // image in place until an explicit raise moves it to the top.
    }

    /// <summary>Raises this image to the top of the canvas z-order and persists it.</summary>
    public void Raise() => Owner.RaiseImage(Image);

    public void SyncPosition()
    {
        Canvas.SetLeft(this, Image.X);
        Canvas.SetTop(this, Image.Y);
    }

    private void ImageOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasImage.X) or nameof(CanvasImage.Y)) SyncPosition();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        Focus();
        Owner.SelectItem(this, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        _dragStart = e.GetPosition(Owner.BaseCanvas);
        _dragGeometry = new Rect(Image.X, Image.Y, Image.Width, Image.Height);
        _dragging = true;
        _moved = false;
        CaptureMouse();
        // A picture being dragged is the one on top; reordering happens as soon as
        // the press is registered so it cannot be overtaken mid-drag.
        Raise();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Owner.BaseCanvas);
        var dx = point.X - _dragStart.X;
        var dy = point.Y - _dragStart.Y;
        if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
        _moved = true;
        Image.X = Math.Max(0, Image.X + dx);
        Image.Y = Math.Max(0, Image.Y + dy);
        _dragStart = point;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_moved)
        {
            Owner.SaveImageGeometry(Image);
            Owner.CompleteImageGeometry(Image, _dragGeometry);
        }
        e.Handled = true;
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        // Right-clicking an already selected item must not collapse a multi-selection.
        if (!Owner.IsSelected(this))
            Owner.SelectItem(this, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        Raise();
        Owner.ShowImageMenu(this, e.GetPosition(this));
        e.Handled = true;
    }

    private void OnResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!Owner.IsSelectionMode || sender is not Thumb thumb) return;
        _resizeGeometry ??= new Rect(Image.X, Image.Y, Image.Width, Image.Height);
        var zone = thumb.Tag is string text && int.TryParse(text, out var parsed) ? parsed : 3;
        var dx = e.HorizontalChange;
        var dy = e.VerticalChange;
        var x = Image.X;
        var y = Image.Y;
        var width = Image.Width;
        var height = Image.Height;

        if (zone is 0 or 2 or 4) { x += dx; width -= dx; }
        if (zone is 1 or 3 or 5) width += dx;
        if (zone is 0 or 1 or 6) { y += dy; height -= dy; }
        if (zone is 2 or 3 or 7) height += dy;

        const double minWidth = 40;
        const double minHeight = 28;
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

        Image.X = x;
        Image.Y = y;
        Image.Width = Math.Max(minWidth, width);
        Image.Height = Math.Max(minHeight, height);
        e.Handled = true;
    }

    private void OnResizeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        Owner.SaveImageGeometry(Image);
        if (_resizeGeometry is { } before) Owner.CompleteImageGeometry(Image, before);
        _resizeGeometry = null;
        e.Handled = true;
    }
}
