using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskDrawer.Services;

/// 对话框和设置窗口的位置控制。
///
/// 这里的窗口都没有 Owner（面板位于桌面层，做 owner 会把对话框也压到下面去），
/// 而 WPF 对没有 Owner 的窗口默认居中到“鼠标所在的显示器”。多显示器时面板在 A 屏、
/// 对话框却弹到 B 屏，所以改成居中到参考点（面板或光标）所在的显示器。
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

    /// 当前光标所在的位置，作为“用户正在哪里操作”的参考点。
    public static Native.POINT CursorPoint()
    {
        return Native.GetCursorPos(out var p) ? p : new Native.POINT(0, 0);
    }
}
