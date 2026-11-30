using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace StickyTools.App.Controls;

/// <summary>
/// A deliberately simple opacity slider: the whole 22px-high strip is a hit target.
/// Clicking anywhere jumps the value and keeps following the mouse until release.
/// </summary>
public sealed class OpacityBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(OpacityBar),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged, CoerceValue));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(OpacityBar),
        new FrameworkPropertyMetadata(Brushes.Tomato, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Lowest value the user can drag to. The console keeps 30% so the
    /// window never becomes invisible and unclickable.</summary>
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(OpacityBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, null, CoerceMinimum));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(OpacityBar),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE7, 0xDC, 0xCB)), FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _dragging;

    public OpacityBar()
    {
        Height = 22;
        MinWidth = 60;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush Accent
    {
        get => (Brush)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public event EventHandler? ValueChanged;

    private static object CoerceMinimum(DependencyObject d, object baseValue) =>
        Math.Clamp((double)baseValue, 0.0, 0.95);

    private static object CoerceValue(DependencyObject d, object baseValue) =>
        Math.Clamp((double)baseValue, ((OpacityBar)d).Minimum, 1.0);

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((OpacityBar)d).ValueChanged?.Invoke(d, EventArgs.Empty);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 || height <= 0) return;

        // Entire strip is hittable, including above/below the thin track.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        const double thumb = 14;
        var trackHeight = 4.0;
        var usable = Math.Max(1, width - thumb);
        var centerY = height / 2;
        var trackRect = new Rect(thumb / 2, centerY - trackHeight / 2, Math.Max(1, width - thumb), trackHeight);

        var trackBrush = TrackBrush ?? Brushes.LightGray;
        dc.DrawRoundedRectangle(trackBrush, null, trackRect, 2, 2);

        var ratio = Math.Clamp(Value, 0, 1);
        var fillWidth = Math.Max(0, usable * ratio);
        if (fillWidth > 0)
        {
            var fillRect = new Rect(trackRect.Left, trackRect.Top, fillWidth, trackRect.Height);
            dc.DrawRoundedRectangle(Accent ?? Brushes.Tomato, null, fillRect, 2, 2);
        }

        var thumbX = trackRect.Left + usable * ratio;
        var thumbCenter = new Point(thumbX, centerY);
        // The thumb is drawn with the accent colour so it stays visible on the
        // 曜石黑 paper as well; a white ring separates it from the track.
        dc.DrawEllipse(Accent ?? Brushes.Tomato, new Pen(Brushes.White, 1.6), thumbCenter, thumb / 2, thumb / 2);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ChangedButton != MouseButton.Left) return;
        _dragging = true;
        CaptureMouse();
        SetFromPoint(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }
        SetFromPoint(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        SetFromPoint(e.GetPosition(this).X);
        EndDrag();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    private void EndDrag()
    {
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void SetFromPoint(double x)
    {
        const double thumb = 14;
        var usable = Math.Max(1, ActualWidth - thumb);
        var ratio = Math.Clamp((x - thumb / 2) / usable, Minimum, 1.0);
        Value = ratio;
    }
}
