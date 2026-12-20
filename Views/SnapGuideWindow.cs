using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

/// A click-through overlay that draws magnetic alignment guide lines while a panel is dragged or resized.
internal sealed class SnapGuideWindow : Window
{
    private static SnapGuideWindow? _instance;

    private readonly GuideCanvas _canvas = new();

    private SnapGuideWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _canvas;
    }

    private static SnapGuideWindow Instance => _instance ??= new SnapGuideWindow();

    /// Creates the overlay window ahead of time so the first snap does not stall on window creation.
    public static void Prewarm() => _ = new WindowInteropHelper(Instance).EnsureHandle();

    /// Shows the given guides (each needs From < To); hides the overlay when neither axis has a guide.
    public static void ShowGuides(SnapGuide? vertical, SnapGuide? horizontal)
    {
        var instance = Instance;
        var lines = new List<GuideLine>(2);
        if (vertical is { } v && v.From < v.To) { lines.Add(new GuideLine(v, true)); }
        if (horizontal is { } h && h.From < h.To) { lines.Add(new GuideLine(h, false)); }
        if (lines.Count == 0)
        {
            if (instance.IsVisible) { instance.Hide(); }
            return;
        }
        // 桌面宿主找不到时不画：宁可少画，也不冒到普通窗口上面
        var after = DesktopLayer.Instance.ComputeInsertAfter();
        if (after == Native.HWND_BOTTOM)
        {
            if (instance.IsVisible) { instance.Hide(); }
            return;
        }

        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var item in lines)
        {
            // 1 物理像素宽：竖线是 x = Pos、纵向横跨 From..To；横线是 y = Pos、横向横跨 From..To
            var line = item.Guide;
            var l = item.Vertical ? line.Pos : line.From;
            var t = item.Vertical ? line.From : line.Pos;
            var r = item.Vertical ? l + 1 : line.To;
            var b = item.Vertical ? line.To : t + 1;
            left = Math.Min(left, l);
            top = Math.Min(top, t);
            right = Math.Max(right, r);
            bottom = Math.Max(bottom, b);
        }

        instance._canvas.SetLines(lines, left, top);
        if (!instance.IsVisible) { instance.Show(); }
        var hwnd = new WindowInteropHelper(instance).Handle;
        // Show() 会把窗口放到普通窗口之上，但此刻还没渲染过像素；放回「桌面层最上」，
        // 每帧重做，保证被点击过的面板不会盖住参考线
        Native.SetWindowPos(hwnd, after, left, top, right - left, bottom - top,
            Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(hwnd);
        var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT);
        Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }

    private readonly record struct GuideLine(SnapGuide Guide, bool Vertical);

    /// Draws the guide lines in a single visual; physical pixel positions are converted to DIP using the window DPI.
    private sealed class GuideCanvas : FrameworkElement
    {
        private static readonly Brush GuideBrush = Frozen("#FF7EB2F0");

        private readonly List<GuideLine> _lines = new();
        private int _originX;
        private int _originY;

        public GuideCanvas()
        {
            // 1 物理像素宽的线不做抗锯齿，保证 125% 等缩放下仍然清晰
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        }

        public void SetLines(List<GuideLine> lines, int originX, int originY)
        {
            _lines.Clear();
            _lines.AddRange(lines);
            _originX = originX;
            _originY = originY;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var sx = dpi.DpiScaleX;
            var sy = dpi.DpiScaleY;
            foreach (var item in _lines)
            {
                var line = item.Guide;
                if (item.Vertical)
                {
                    dc.DrawRectangle(GuideBrush, null, new Rect(
                        (line.Pos - _originX) / sx, (line.From - _originY) / sy,
                        1 / sx, (line.To - line.From) / sy));
                }
                else
                {
                    dc.DrawRectangle(GuideBrush, null, new Rect(
                        (line.From - _originX) / sx, (line.Pos - _originY) / sy,
                        (line.To - line.From) / sx, 1 / sy));
                }
            }
        }

        private static Brush Frozen(string color)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
            brush.Freeze();
            return brush;
        }
    }
}
