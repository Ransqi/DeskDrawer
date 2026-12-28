using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DeskDrawer.Views;

/// The floating overlay scrollbar of a panel list (see the FloatingScrollViewer style in FolderWindow.xaml):
/// transparent and untouchable until the list scrolls, shown while scrolling or hovered, faded out again after ~1s idle.
internal sealed class FloatingScrollbar : IDisposable
{
    private readonly DispatcherTimer _hideTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
    private ScrollViewer? _viewer;
    private ScrollBar? _bar;
    private bool _shown;
    private bool _hovered;

    public FloatingScrollbar()
    {
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); FadeOut(); };
    }

    /// Hooks the vertical scrollbar of the viewer; calling it again with the same viewer does nothing.
    public void Attach(ScrollViewer? viewer)
    {
        if (viewer == null || ReferenceEquals(viewer, _viewer))
        {
            return;
        }
        Detach();
        _viewer = viewer;
        viewer.ScrollChanged += OnScrollChanged;
        _bar = viewer.Template?.FindName("PART_VerticalScrollBar", viewer) as ScrollBar;
        if (_bar == null)
        {
            return;
        }
        _bar.Opacity = 0;
        _bar.IsHitTestVisible = false;
        // 光标停在滚动条上时保持常显（模板初始不可命中，只有亮出后才可能触发 MouseEnter）
        _bar.MouseEnter += (_, _) => { _hovered = true; _hideTimer.Stop(); FadeIn(); };
        _bar.MouseLeave += (_, _) => { _hovered = false; _hideTimer.Start(); };
    }

    /// Unhooks the viewer and stops the fade timer.
    public void Detach()
    {
        _hideTimer.Stop();
        if (_viewer != null)
        {
            _viewer.ScrollChanged -= OnScrollChanged;
        }
        _viewer = null;
        _bar = null;
        _shown = false;
        _hovered = false;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0)
        {
            return;
        }
        FadeIn();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void FadeIn()
    {
        if (_bar == null || _bar.Visibility != Visibility.Visible)
        {
            return;
        }
        _shown = true;
        _bar.IsHitTestVisible = true;
        _bar.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
    }

    private void FadeOut()
    {
        if (_bar == null || !_shown || _hovered)
        {
            return;
        }
        _shown = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (!_shown && _bar != null)
            {
                _bar.IsHitTestVisible = false;
            }
        };
        _bar.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public void Dispose() => Detach();
}
