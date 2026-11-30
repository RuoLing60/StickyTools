using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace StickyTools.App.Helpers;

public static class ScreenHelper
{
    public static Rect VirtualScreen => new(
        SystemParameters.VirtualScreenLeft,
        SystemParameters.VirtualScreenTop,
        SystemParameters.VirtualScreenWidth,
        SystemParameters.VirtualScreenHeight);

    public static Rect PrimaryWorkArea => SystemParameters.WorkArea;

    /// <summary>Working area (taskbar excluded) of the monitor currently containing the window.</summary>
    public static Rect WorkAreaFor(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var screen = Forms.Screen.FromHandle(handle);
        var area = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        return new Rect(
            area.Left / dpi.DpiScaleX,
            area.Top / dpi.DpiScaleY,
            area.Width / dpi.DpiScaleX,
            area.Height / dpi.DpiScaleY);
    }

    public static Rect CenterOnPrimary(double width, double height)
    {
        var area = PrimaryWorkArea;
        return new Rect(
            area.Left + Math.Max(0, (area.Width - width) / 2),
            area.Top + Math.Max(0, (area.Height - height) / 2),
            width,
            height);
    }

    public static Rect Clamp(Rect rect)
    {
        var screen = VirtualScreen;
        var margin = 16.0;
        var width = Math.Min(rect.Width, Math.Max(320, screen.Width - margin * 2));
        var height = Math.Min(rect.Height, Math.Max(240, screen.Height - margin * 2));

        var left = rect.Left;
        var top = rect.Top;

        if (width <= screen.Width - margin * 2)
            left = Math.Clamp(left, screen.Left + margin, screen.Right - width - margin);
        else
            left = screen.Left + margin;

        if (height <= screen.Height - margin * 2)
            top = Math.Clamp(top, screen.Top + margin, screen.Bottom - height - margin);
        else
            top = screen.Top + margin;

        return new Rect(left, top, width, height);
    }

    /// <summary>Keep at least a strip of the window reachable after a monitor changed.</summary>
    public static bool IsUsable(Rect rect) =>
        rect.Width >= 200 && rect.Height >= 120 &&
        rect.Right > VirtualScreen.Left + 40 &&
        rect.Bottom > VirtualScreen.Top + 30 &&
        rect.Left < VirtualScreen.Right - 40 &&
        rect.Top < VirtualScreen.Bottom - 30;

    public static Rect Cascade(Rect anchor, double width, double height, int offset)
    {
        var screen = VirtualScreen;
        var left = anchor.Left + 32 + offset * 26;
        var top = anchor.Top + 52 + offset * 26;
        if (left + width > screen.Right - 16) left = screen.Right - width - 16;
        if (top + height > screen.Bottom - 16) top = screen.Bottom - height - 16;
        if (left < screen.Left + 16) left = screen.Left + 16;
        if (top < screen.Top + 16) top = screen.Top + 16;
        return new Rect(left, top, width, height);
    }
}
