using System;
using System.Collections.Generic;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

public partial class FolderWindow
{
    // 与 XAML 里 Chrome / CollapsedView 的 Margin 一致
    private const double ShadowMarginDip = 10;
    // 首尾相接时的可见间隙：两个窗口的阴影边距正好重合
    private const double SnapGutterDip = ShadowMarginDip;

    private bool SnapEnabled => App.Host.Settings.SnapAlign && !IsKeyDown(Native.VK_MENU);

    /// Screen rectangles of the other visible panels that can act as snap targets.
    private List<Native.RECT> SnapTargets()
    {
        var targets = new List<Native.RECT>();
        foreach (var window in App.Host.Folders)
        {
            if (window == this || !window.IsVisible || window.Handle == IntPtr.Zero)
            {
                continue;
            }
            if (Native.GetWindowRect(window.Handle, out var rect))
            {
                targets.Add(rect);
            }
        }
        return targets;
    }

    /// Threshold, shadow margin, and gutter in physical pixels for this panel's DPI.
    private (int Threshold, int Margin, int Gutter) SnapMetrics()
    {
        var scale = Scale;
        return ((int)Math.Round(SnapEngine.ThresholdDip * scale),
            (int)Math.Round(ShadowMarginDip * scale),
            (int)Math.Round(SnapGutterDip * scale));
    }

    private static void UpdateSnapGuides(SnapResult? snap) => SnapGuideWindow.ShowGuides(snap?.Vertical, snap?.Horizontal);
}
