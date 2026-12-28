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

/// Band-select multi-selection part of FolderWindow: press and drag on the blank area of the ItemList to draw a selection rectangle,
/// and every entry intersecting it gets selected; with Ctrl held, the hit entries are appended to the existing selection.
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

    /// All currently selected entries (in single-selection mode, just that one entry).
    private List<ItemEntry> SelectedEntries() =>
        ItemList.SelectedItems?.Cast<ItemEntry>().ToList() ?? new List<ItemEntry>();

    /// The user clicked the desktop (the desktop became the foreground): clears the selection, consistent with
    /// Explorer where clicking the desktop clears the icon selection. A mouse gesture holding the capture cannot
    /// have happened while a desktop click got through, so it is left untouched. Also clears the to-do rows.
    public void ClearSelection()
    {
        if (_closed || ItemList.IsMouseCaptureWithin)
        {
            return;
        }
        _collapseOnUp = null;
        ItemList.SelectedItems.Clear();
        // TodoList 是单选模式，SelectedItems 集合只读，清空选中要用 SelectedItem
        TodoList.SelectedItem = null;
    }

    /// The files to carry on drag-out = the selected set; falls back to the entry at the press point when the set is empty.
    private List<ItemEntry> DragOutEntries(ItemEntry pressed)
    {
        var selected = SelectedEntries();
        return selected.Count == 0 ? new List<ItemEntry> { pressed } : selected;
    }

    // ---------------------------------------------------------------- 开始 / 结束

    /// A press on the blank area -> starts a band-select; returns false to hand it over to the ListBox itself (the press is on an entry, a scrollbar, or the missing-panel placeholder).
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
        ItemList.BandActive = true;
        ItemList.CaptureMouse();
        ItemList.Focus();
        _bandAutoScroll.Start();
        return true;
    }

    /// Ends the band-select when the mouse button is released; a click on the blank area (no rectangle dragged out) clears or keeps the selection depending on the semantics.
    /// The release event is marked as handled: otherwise it would bubble to the ListBox and reset the selection to the single entry under the release point.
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

    /// Ends the band-select state and removes the selection rectangle.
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
        ItemList.BandActive = false;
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

    /// Redraws the selection rectangle at the current mouse position and recomputes the hit set. pos is in BandLayer coordinates.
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

    /// Intersects the selection rectangle with each entry's rectangle and updates the selection; does not set it again when the hit set is unchanged.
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

    /// Replaces the current selection with the given set (keeps the original order and otherwise affects no other state).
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

    /// Converts the real cursor position to the coordinates of the specified element; returns Point(0,0) if the conversion fails.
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

    /// Whether the hit point is on the scrollbar (or its thumb).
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
