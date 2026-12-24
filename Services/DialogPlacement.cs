using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskDrawer.Services;

/// Position control for dialogs and the settings window.
///
/// None of the windows here have an Owner (panels live on the desktop layer, and using one as the owner would push the dialog down there too),
/// and WPF by default centers a window without an Owner on "the monitor the mouse is on". With multiple monitors the panel may be on screen A
/// while the dialog pops up on screen B, so dialogs are centered on the monitor that contains the reference point (the panel or the cursor) instead.
internal static class DialogPlacement
{
    public static void CenterOn(Window window, Native.POINT reference)
    {
        var hwnd = IntPtr.Zero;
        var work = ScreenHelper.PrimaryWorkArea;
        window.SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(window).Handle;
            var monitor = Native.MonitorFromPoint(reference, Native.MONITOR_DEFAULTTONEAREST);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (Native.GetMonitorInfo(monitor, ref info))
            {
                work = info.rcWork;
            }
        };
        // 等第一次渲染完成再定位：SizeToContent 的窗口此时才有最终尺寸
        window.ContentRendered += (_, _) =>
        {
            if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var rect))
            {
                return;
            }
            var x = work.Left + Math.Max(0, (work.Width - rect.Width) / 2);
            var y = work.Top + Math.Max(0, (work.Height - rect.Height) / 2);
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        };
    }

    /// <summary>
    /// Positions a window centered on the monitor that contains the reference point, before it is shown.
    /// Use this for windows with a fixed XAML Width/Height: CenterOn can only reposition after the first
    /// render, so the window would flash at its default position for a moment before jumping into place.
    /// </summary>
    public static void CenterOnBeforeShow(Window window, Native.POINT reference)
    {
        var monitor = Native.MonitorFromPoint(reference, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref info))
        {
            return;
        }
        // 工作区是物理像素，换算成 WPF 的设备无关单位
        var scale = ScreenHelper.GetScale(reference);
        var workLeft = info.rcWork.Left / scale;
        var workTop = info.rcWork.Top / scale;
        var workWidth = (info.rcWork.Right - info.rcWork.Left) / scale;
        var workHeight = (info.rcWork.Bottom - info.rcWork.Top) / scale;
        window.Left = workLeft + Math.Max(0, (workWidth - window.Width) / 2);
        window.Top = workTop + Math.Max(0, (workHeight - window.Height) / 2);
    }

    /// The current cursor position, used as the reference point for where the user is working.
    public static Native.POINT CursorPoint()
    {
        return Native.GetCursorPos(out var p) ? p : new Native.POINT(0, 0);
    }
}
