using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskDrawer.Services;

/// 给普通窗口加深色标题栏（DWM 层的属性，Win10 1809+ 生效；老版本属性号不同，失败就忽略）。
public static class WindowTheme
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20; // Win10 1809 早期版本是 19
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// 窗口构造后调用一次：创建句柄时按当前主题设置标题栏颜色；主题变化时跟着更新。
    public static void ApplyTitleBar(Window window)
    {
        window.SourceInitialized += (_, _) => SetTitleBar(window);
        void OnThemeChanged() => SetTitleBar(window);
        ThemeService.ThemeChanged += OnThemeChanged;
        window.Closed += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
    }

    private static void SetTitleBar(Window window)
    {
        try
        {
            if (PresentationSource.FromVisual(window) is not HwndSource source)
            {
                return;
            }
            var hwnd = source.Handle;
            var dark = ThemeService.IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref dark, sizeof(int));
            }
        }
        catch
        {
            // DWM 不可用时忽略，标题栏保持系统默认颜色
        }
    }
}
