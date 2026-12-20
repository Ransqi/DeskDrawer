using System;
using System.Runtime.InteropServices;

namespace DeskDrawer.Services;

internal static class ScreenHelper
{
    private static int MonitorInfoSize => Marshal.SizeOf<Native.MONITORINFO>();

    public static Native.RECT PrimaryWorkArea
    {
        get
        {
            var monitor = Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY);
            var info = new Native.MONITORINFO { cbSize = MonitorInfoSize };
            Native.GetMonitorInfo(monitor, ref info);
            return info.rcWork;
        }
    }

    public static double PrimaryScale => GetScale(new Native.POINT(0, 0));

    public static double GetScale(Native.POINT p)
    {
        var monitor = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
        return Native.GetDpiForMonitorSafe(monitor) / 96.0;
    }

    /// Fits a rectangle into the work area of the nearest monitor: the position stays in bounds and the size does not exceed the work area.
    public static void ClampToScreens(ref Native.RECT r)
    {
        var center = new Native.POINT(r.Left + r.Width / 2, r.Top + r.Height / 2);
        var monitor = Native.MonitorFromPoint(center, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = MonitorInfoSize };
        if (!Native.GetMonitorInfo(monitor, ref info))
        {
            return;
        }
        var work = info.rcWork;
        var width = Math.Min(r.Width, work.Width);
        var height = Math.Min(r.Height, work.Height);
        var left = Math.Min(Math.Max(r.Left, work.Left), Math.Max(work.Left, work.Right - width));
        var top = Math.Min(Math.Max(r.Top, work.Top), Math.Max(work.Top, work.Bottom - height));
        r = new Native.RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }
}
