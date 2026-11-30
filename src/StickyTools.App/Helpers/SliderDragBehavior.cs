using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace StickyTools.App.Helpers;

/// <summary>
/// Makes a horizontal Slider jump to the clicked position and keep following the
/// mouse until the left button is released. WPF's IsMoveToPointEnabled only
/// performs the jump; it does not continue dragging after the click.
/// </summary>
public static class SliderDragBehavior
{
    private sealed class DragState
    {
        public bool Dragging;
        public DispatcherTimer? Timer;
        public int Ticks;
    }

    private static readonly ConditionalWeakTable<Slider, DragState> States = new();

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SliderDragBehavior), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;

        if ((bool)e.NewValue)
        {
            slider.PreviewMouseLeftButtonDown += OnMouseDown;
            slider.Unloaded += OnUnloaded;
            States.GetOrCreateValue(slider);
        }
        else
        {
            slider.PreviewMouseLeftButtonDown -= OnMouseDown;
            slider.Unloaded -= OnUnloaded;
            if (States.TryGetValue(slider, out var state)) Stop(state);
        }
    }

    private static void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not Slider slider) return;

        var state = States.GetOrCreateValue(slider);
        state.Dragging = true;
        state.Ticks = 0;
        slider.Focus();
        SetValueFromPoint(slider, e.GetPosition(slider));
        slider.CaptureMouse();
        StartTimer(slider, state);
        e.Handled = true;
    }

    private static void StartTimer(Slider slider, DragState state)
    {
        if (state.Timer is not null) return;
        // Polling the mouse while the button is held is more reliable than relying
        // on mouse-move bubbling, because the Slider's Track may take mouse capture.
        state.Timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        state.Timer.Tick += (_, _) =>
        {
            state.Ticks++;
            if (Mouse.LeftButton != MouseButtonState.Pressed)
            {
                Stop(state);
                if (slider.IsMouseCaptured) slider.ReleaseMouseCapture();
                return;
            }
            if (GetCursorPos(out var screenPoint))
            {
                var dpi = VisualTreeHelper.GetDpi(slider);
                var local = slider.PointFromScreen(new Point(
                    screenPoint.X / dpi.DpiScaleX,
                    screenPoint.Y / dpi.DpiScaleY));
                SetValueFromPoint(slider, local);
            }
        };
        state.Timer.Start();
    }

    private static void Stop(DragState state)
    {
        state.Dragging = false;
        state.Timer?.Stop();
        state.Timer = null;
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Slider slider && States.TryGetValue(slider, out var state))
            Stop(state);
    }

    private static void SetValueFromPoint(Slider slider, Point point)
    {
        const double thumbWidth = 16;
        var usableWidth = Math.Max(1, slider.ActualWidth - thumbWidth);
        var x = Math.Clamp(point.X - thumbWidth / 2, 0, usableWidth);
        var ratio = x / usableWidth;
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);
}
