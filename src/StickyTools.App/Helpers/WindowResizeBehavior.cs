using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// Gives a transparent, borderless window draggable resize edges and corners without
/// relying on WindowChrome (which is incompatible with AllowsTransparency).
/// </summary>
public static class WindowResizeBehavior
{
    private const double Edge = 9;

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(WindowResizeBehavior),
        new PropertyMetadata(false, OnEnabledChanged));

    /// <summary>
    /// Distance in DIPs between the window rectangle and the visible rounded border.
    /// The hit area follows the border the user can see instead of the invisible
    /// transparent shadow margin.
    /// </summary>
    public static readonly DependencyProperty InsetProperty = DependencyProperty.RegisterAttached(
        "Inset", typeof(double), typeof(WindowResizeBehavior),
        new PropertyMetadata(0.0));

    /// <summary>Set while the window is maximised so the edges stop resizing it.</summary>
    public static readonly DependencyProperty SuspendedProperty = DependencyProperty.RegisterAttached(
        "Suspended", typeof(bool), typeof(WindowResizeBehavior),
        new PropertyMetadata(false));

    private enum ResizeEdge
    {
        None,
        Left,
        Right,
        Top,
        Bottom,
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private sealed class State
    {
        public Window? Window;
        public ResizeEdge Mode;
        public Point StartCursor;
        public double StartLeft;
        public double StartTop;
        public double StartWidth;
        public double StartHeight;
        public double DpiX = 1;
        public double DpiY = 1;
        public bool Dragging;
        public ResizeEdge HoveredEdge = ResizeEdge.None;
        public bool OwnsOverride;
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(WindowResizeBehavior), new PropertyMetadata(null));

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetInset(DependencyObject element, double value) => element.SetValue(InsetProperty, value);

    public static double GetInset(DependencyObject element) => (double)element.GetValue(InsetProperty);

    public static void SetSuspended(DependencyObject element, bool value) => element.SetValue(SuspendedProperty, value);

    public static bool GetSuspended(DependencyObject element) => (bool)element.GetValue(SuspendedProperty);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window || e.NewValue is not true) return;
        if (window.GetValue(StateProperty) is State) return;

        var state = new State { Window = window };
        window.SetValue(StateProperty, state);
        window.Loaded += OnLoaded;
        window.Closed += OnClosed;
        // Tunnelling: child controls (RichTextBox, buttons, table cells) handle the
        // bubbling MouseMove themselves, which used to leave the edge cursor stale.
        window.PreviewMouseMove += OnMouseMove;
        window.MouseLeave += OnMouseLeave;
        window.PreviewMouseLeftButtonDown += OnMouseDown;
        window.PreviewMouseLeftButtonUp += OnMouseUp;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window && window.GetValue(StateProperty) is State state)
            UpdateDpi(state);
    }

    private static void OnClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        window.Loaded -= OnLoaded;
        window.Closed -= OnClosed;
        window.PreviewMouseMove -= OnMouseMove;
        window.MouseLeave -= OnMouseLeave;
        window.PreviewMouseLeftButtonDown -= OnMouseDown;
        window.PreviewMouseLeftButtonUp -= OnMouseUp;
    }

    private static void UpdateDpi(State state)
    {
        if (state.Window is null) return;
        var dpi = VisualTreeHelper.GetDpi(state.Window);
        state.DpiX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        state.DpiY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;
    }

    private static ResizeEdge HitTest(Window window, Point position)
    {
        var inset = Math.Max(0, GetInset(window));
        var leftEdge = inset;
        var topEdge = inset;
        var rightEdge = window.ActualWidth - inset;
        var bottomEdge = window.ActualHeight - inset;
        var left = position.X <= leftEdge + Edge && position.X >= leftEdge - Edge;
        var right = position.X >= rightEdge - Edge && position.X <= rightEdge + Edge;
        var top = position.Y <= topEdge + Edge && position.Y >= topEdge - Edge;
        var bottom = position.Y >= bottomEdge - Edge && position.Y <= bottomEdge + Edge;
        if (left && top) return ResizeEdge.TopLeft;
        if (right && top) return ResizeEdge.TopRight;
        if (left && bottom) return ResizeEdge.BottomLeft;
        if (right && bottom) return ResizeEdge.BottomRight;
        if (left) return ResizeEdge.Left;
        if (right) return ResizeEdge.Right;
        if (top) return ResizeEdge.Top;
        if (bottom) return ResizeEdge.Bottom;
        return ResizeEdge.None;
    }

    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Window window || window.GetValue(StateProperty) is not State state) return;
        if (window.WindowState == WindowState.Maximized || GetSuspended(window))
        {
            SetOverride(state, ResizeEdge.None);
            return;
        }
        if (state.Dragging)
        {
            HandleMove(window, state);
            Mouse.OverrideCursor = CursorFor(state.Mode);
            state.OwnsOverride = true;
            e.Handled = true;
            return;
        }
        var mode = HitTest(window, e.GetPosition(window));
        // Setting the same cursor on every mouse move can make the system reload the
        // cursor on each message, so only apply it when the edge actually changes.
        if (mode == state.HoveredEdge) return;
        state.HoveredEdge = mode;
        SetOverride(state, mode);
    }

    private static void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not Window window || window.GetValue(StateProperty) is not State state) return;
        if (state.Dragging) return;
        state.HoveredEdge = ResizeEdge.None;
        SetOverride(state, ResizeEdge.None);
    }

    private static void SetOverride(State state, ResizeEdge mode)
    {
        if (mode == ResizeEdge.None)
        {
            if (!state.OwnsOverride) return;
            state.OwnsOverride = false;
            Mouse.OverrideCursor = null;
            return;
        }
        state.OwnsOverride = true;
        Mouse.OverrideCursor = CursorFor(mode);
    }

    private static void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Window window || window.GetValue(StateProperty) is not State state) return;
        if (window.WindowState == WindowState.Maximized || GetSuspended(window)) return;
        var mode = HitTest(window, e.GetPosition(window));
        if (mode == ResizeEdge.None) return;

        state.Mode = mode;
        state.Dragging = true;
        UpdateDpi(state);
        GetCursorPos(out var point);
        state.StartCursor = new Point(point.X, point.Y);
        state.StartLeft = window.Left;
        state.StartTop = window.Top;
        state.StartWidth = window.ActualWidth;
        state.StartHeight = window.ActualHeight;

        SetOverride(state, mode);
        NotifyInteraction(window, true);
        window.CaptureMouse();
        e.Handled = true;
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Window window || window.GetValue(StateProperty) is not State state) return;
        if (!state.Dragging) return;
        state.Dragging = false;
        state.Mode = ResizeEdge.None;
        window.ReleaseMouseCapture();
        SetOverride(state, ResizeEdge.None);
        NotifyInteraction(window, false);
    }

    /// <summary>
    /// Lets the window defer expensive work (drop shadows, layout saves) while the
    /// user is dragging a window edge, without referencing the window type here.
    /// </summary>
    private static void NotifyInteraction(Window window, bool begin)
    {
        var method = window.GetType().GetMethod(begin ? "BeginInteraction" : "EndInteraction",
            BindingFlags.Instance | BindingFlags.Public);
        method?.Invoke(window, null);
    }

    private static void HandleMove(Window window, State state)
    {
        GetCursorPos(out var point);
        var dx = (point.X - state.StartCursor.X) / state.DpiX;
        var dy = (point.Y - state.StartCursor.Y) / state.DpiY;
        var left = state.StartLeft;
        var top = state.StartTop;
        var width = state.StartWidth;
        var height = state.StartHeight;
        var minWidth = Math.Max(220, window.MinWidth);
        var minHeight = Math.Max(160, window.MinHeight);

        if (state.Mode is ResizeEdge.Left or ResizeEdge.TopLeft or ResizeEdge.BottomLeft)
        {
            left = Math.Min(state.StartLeft + dx, state.StartLeft + state.StartWidth - minWidth);
            width = state.StartWidth + (state.StartLeft - left);
        }
        if (state.Mode is ResizeEdge.Right or ResizeEdge.TopRight or ResizeEdge.BottomRight)
            width = Math.Max(minWidth, state.StartWidth + dx);
        if (state.Mode is ResizeEdge.Top or ResizeEdge.TopLeft or ResizeEdge.TopRight)
        {
            top = Math.Min(state.StartTop + dy, state.StartTop + state.StartHeight - minHeight);
            height = state.StartHeight + (state.StartTop - top);
        }
        if (state.Mode is ResizeEdge.Bottom or ResizeEdge.BottomLeft or ResizeEdge.BottomRight)
            height = Math.Max(minHeight, state.StartHeight + dy);

        window.Left = left;
        window.Top = top;
        window.Width = width;
        window.Height = height;
    }

    private static Cursor CursorFor(ResizeEdge mode) => mode switch
    {
        ResizeEdge.Left or ResizeEdge.Right => Cursors.SizeWE,
        ResizeEdge.Top or ResizeEdge.Bottom => Cursors.SizeNS,
        ResizeEdge.TopLeft or ResizeEdge.BottomRight => Cursors.SizeNWSE,
        ResizeEdge.TopRight or ResizeEdge.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Arrow
    };

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
