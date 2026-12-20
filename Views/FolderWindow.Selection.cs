using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskDrawer.Models;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

/// FolderWindow 的框选多选部分：在 ItemList 的空白处按下并拖动，画出一个选框，
/// 与之相交的条目全部选中；按住 Ctrl 则把命中项追加到已有选择后面。
public partial class FolderWindow
{
    private bool _bandActive;
    private bool _bandAdditive;
    private Point _bandOrigin;
    private Point _bandLastPos;
    private Rectangle? _bandRect;
    private List<ItemEntry> _bandBase = new();
    private string? _bandSignature;
    private readonly DispatcherTimer _bandAutoScroll;
    private ScrollViewer? _listScroll;

    /// 当前选中的全部条目（单选模式下就是那一条）。
    private List<ItemEntry> SelectedEntries() =>
        ItemList.SelectedItems?.Cast<ItemEntry>().ToList() ?? new List<ItemEntry>();

    /// 拖出时要带的文件 = 选中集合；集合为空时退回按下处那一条。
    private List<ItemEntry> DragOutEntries(ItemEntry pressed)
    {
        var selected = SelectedEntries();
        return selected.Count == 0 ? new List<ItemEntry> { pressed } : selected;
    }

    // ---------------------------------------------------------------- 开始 / 结束

    /// 空白处按下 → 开始框选；返回 false 表示交给 ListBox 自己处理（点在条目、滚动条或丢失面板上）。
    private bool TryBeginBand(MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 || MissingPanel.Visibility == Visibility.Visible)
        {
            return false;
        }
        if (ItemAt(e.OriginalSource as DependencyObject) != null || IsOverScrollBar(e.OriginalSource as DependencyObject))
        {
            return false;
        }
        _bandActive = true;
        _bandAdditive = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        _bandOrigin = e.GetPosition(BandLayer);
        _bandLastPos = _bandOrigin;
        // 追加模式下保留已有选择作为基础集合
        _bandBase = _bandAdditive ? SelectedEntries() : new List<ItemEntry>();
        _bandSignature = null;
        ItemList.CaptureMouse();
        ItemList.Focus();
        _bandAutoScroll.Start();
        return true;
    }

    /// 鼠标抬起时结束框选；空白处单击（没拖出框）按语义清空或保留选择。
    /// 抬起事件标记为已处理：否则会冒泡给 ListBox，把选择重置成释放点下的那一个条目。
    private void FinishBand(MouseButtonEventArgs e)
    {
        if (!_bandActive)
        {
            return;
        }
        var dragged = BandSize() >= SystemParameters.MinimumHorizontalDragDistance;
        EndBand(releaseCapture: true);
        if (!dragged && !_bandAdditive)
        {
            ItemList.SelectedItems.Clear();
        }
        e.Handled = true;
    }

    /// 结束框选状态，移除选框。
    private void EndBand(bool releaseCapture)
    {
        if (!_bandActive)
        {
            return;
        }
        _bandActive = false;
        _bandAutoScroll.Stop();
        if (_bandRect != null)
        {
            BandLayer.Children.Remove(_bandRect);
            _bandRect = null;
        }
        _bandSignature = null;
        if (releaseCapture && ItemList.IsMouseCaptured)
        {
            ItemList.ReleaseMouseCapture();
        }
    }

    private double BandSize()
    {
        if (_bandRect == null)
        {
            return 0;
        }
        return Math.Max(_bandRect.Width, _bandRect.Height);
    }

    // ---------------------------------------------------------------- 更新选框与命中

    private void UpdateBand(MouseEventArgs e)
    {
        if (!_bandActive)
        {
            return;
        }
        _bandLastPos = e.GetPosition(BandLayer);
        RecomputeBand(_bandLastPos);
        // 起停自动滚动：光标贴近视口上下沿（或越出）时才滚动
        var local = e.GetPosition(ItemList);
        _bandAutoScroll.IsEnabled = local.Y < 28 || local.Y > ItemList.ActualHeight - 28;
    }

    /// 按当前鼠标位置重画选框并重算命中集合。pos 是 BandLayer 坐标。
    private void RecomputeBand(Point pos)
    {
        var width = Math.Max(0, BandLayer.ActualWidth);
        var height = Math.Max(0, BandLayer.ActualHeight);
        // 选框坐标夹在 BandLayer 范围内
        var x1 = Math.Clamp(Math.Min(_bandOrigin.X, pos.X), 0, width);
        var y1 = Math.Clamp(Math.Min(_bandOrigin.Y, pos.Y), 0, height);
        var x2 = Math.Clamp(Math.Max(_bandOrigin.X, pos.X), 0, width);
        var y2 = Math.Clamp(Math.Max(_bandOrigin.Y, pos.Y), 0, height);

        if (_bandRect == null)
        {
            _bandRect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x33, 0x7E, 0xB2, 0xF0)),
                Stroke = new SolidColorBrush(Color.FromArgb(0x99, 0x7E, 0xB2, 0xF0)),
                RadiusX = 2,
                RadiusY = 2,
                IsHitTestVisible = false,
            };
            BandLayer.Children.Add(_bandRect);
        }
        Canvas.SetLeft(_bandRect, x1);
        Canvas.SetTop(_bandRect, y1);
        _bandRect.Width = x2 - x1;
        _bandRect.Height = y2 - y1;

        ApplyBandSelection(new Rect(x1, y1, x2 - x1, y2 - y1));
    }

    /// 选框与每个条目的矩形求交，更新选择；命中集合没变化时不重复设置。
    private void ApplyBandSelection(Rect band)
    {
        var hits = new List<ItemEntry>();
        foreach (var item in _items)
        {
            if (ItemList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)
            {
                continue;
            }
            var topLeft = container.TranslatePoint(new Point(0, 0), BandLayer);
            var rect = new Rect(topLeft, container.RenderSize);
            if (rect.IntersectsWith(band))
            {
                hits.Add(item);
            }
        }

        var selection = _bandAdditive
            ? _bandBase.Concat(hits.Where(h => !_bandBase.Contains(h))).ToList()
            : hits;
        var signature = string.Join("\n", selection.Select(i => i.FullPath));
        // 集合没变就不重复设置；但外部把选择改掉时（数量对不上）下一次移动会纠正回来
        if (signature == _bandSignature && ItemList.SelectedItems.Count == selection.Count)
        {
            return;
        }
        _bandSignature = signature;
        ReplaceSelection(selection);
    }

    /// 用给定集合替换当前选择（保持原有顺序之外不影响别的状态）。
    private void ReplaceSelection(IReadOnlyList<ItemEntry> items)
    {
        ItemList.SelectedItems.Clear();
        foreach (var item in items)
        {
            ItemList.SelectedItems.Add(item);
        }
    }

    // ---------------------------------------------------------------- 自动滚动

    private void BandAutoScrollTick()
    {
        if (!_bandActive)
        {
            _bandAutoScroll.Stop();
            return;
        }
        var viewer = _listScroll ??= FindScrollViewer(ItemList);
        if (viewer == null)
        {
            return;
        }
        // 用真实光标位置判断（鼠标可能已经越出窗口，WPF 事件不会再来）
        var local = CursorIn(ItemList);
        double delta = 0;
        if (local.Y < 28)
        {
            delta = -14;
        }
        else if (local.Y > ItemList.ActualHeight - 28)
        {
            delta = 14;
        }
        if (delta != 0)
        {
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + delta);
        }
        // 滚动改变了条目位置，按最后的鼠标位置重算命中
        RecomputeBand(_bandLastPos);
    }

    /// 真实光标位置换算到指定元素的坐标；换算失败时返回 Point(0,0)。
    private Point CursorIn(UIElement element)
    {
        try
        {
            if (Native.GetCursorPos(out var pt))
            {
                return element.PointFromScreen(new Point(pt.X, pt.Y));
            }
        }
        catch
        {
            // 窗口不可见等情况下换算失败，返回默认点
        }
        return new Point(0, 0);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    /// 命中点是否在滚动条（或滑块）上。
    private static bool IsOverScrollBar(DependencyObject? source)
    {
        var node = source;
        while (node != null)
        {
            if (node is ScrollBar)
            {
                return true;
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }
}
