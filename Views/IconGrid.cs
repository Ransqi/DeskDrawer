using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using DeskDrawer.Models;

namespace DeskDrawer.Views;

/// Items panel of a drawer: a grid on which every icon sits on its own cell (column and row stored on the ItemEntry)
/// instead of being flowed in sorted order. The number of columns follows the available width; whenever it changes,
/// or the IconLayout bound in Layout announces a change, the cells are recomputed. The columns are stretched to fill
/// the viewport width, so every window size lays out evenly and resize needs no release-time snapping.
public class IconGrid : Panel
{
    public static readonly DependencyProperty CellWidthProperty = DependencyProperty.Register(
        nameof(CellWidth), typeof(double), typeof(IconGrid),
        new FrameworkPropertyMetadata(76.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty CellHeightProperty = DependencyProperty.Register(
        nameof(CellHeight), typeof(double), typeof(IconGrid),
        new FrameworkPropertyMetadata(98.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
        nameof(Layout), typeof(IconLayout), typeof(IconGrid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// Width of one grid cell in DIP.
    public double CellWidth
    {
        get => (double)GetValue(CellWidthProperty);
        set => SetValue(CellWidthProperty, value);
    }

    /// Height of one grid cell in DIP.
    public double CellHeight
    {
        get => (double)GetValue(CellHeightProperty);
        set => SetValue(CellHeightProperty, value);
    }

    /// Assigns the cells; bound to the window's Layout.
    public IconLayout? Layout
    {
        get => (IconLayout?)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    /// Number of columns that fit the current width.
    public int Columns { get; private set; } = 1;

    /// Width actually given to each column after the cells are stretched to fill the viewport width.
    public double ActualCellWidth { get; private set; } = 76.0;

    private int _laidOutColumns = -1;
    private int _laidOutVersion = -1;
    private int _laidOutCount = -1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var cell = new Size(CellWidth, CellHeight);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(cell);
        }

        var width = availableSize.Width;
        var columns = double.IsInfinity(width) || double.IsNaN(width)
            ? Math.Max(1, InternalChildren.Count)
            : Math.Max(1, (int)(width / CellWidth));
        Columns = columns;

        var entries = InternalChildren.OfType<FrameworkElement>().Select(child => child.DataContext).OfType<ItemEntry>().ToList();
        var layout = Layout;
        if (layout != null && (columns != _laidOutColumns || layout.Version != _laidOutVersion || entries.Count != _laidOutCount))
        {
            _laidOutColumns = columns;
            _laidOutVersion = layout.Version;
            _laidOutCount = entries.Count;
            layout.Arrange(entries, columns);
        }

        var rows = 0;
        foreach (var entry in entries)
        {
            rows = Math.Max(rows, entry.Row + 1);
        }
        // 横向铺满视口：desired 直接取可用宽度（有限的场合），面板在任何窗口宽度下都占满，
        // ArrangeOverride 再把格子均分到这个宽度上
        var desiredWidth = double.IsInfinity(width) ? columns * CellWidth : Math.Max(width, columns * CellWidth);
        return new Size(desiredWidth, Math.Max(1, rows) * CellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // 单元格横向均分铺满视口：任何窗口宽度下图标都均匀布满整行，右侧不留空隙，
        // 拖拽缩放因此不需要任何落定吸附——放不下的图标自动换行即可
        var cellWidth = Columns > 0 && finalSize.Width > 0 ? finalSize.Width / Columns : CellWidth;
        ActualCellWidth = cellWidth;
        foreach (UIElement child in InternalChildren)
        {
            if (child is FrameworkElement { DataContext: ItemEntry entry })
            {
                child.Arrange(new Rect(entry.Col * cellWidth, entry.Row * CellHeight, cellWidth, CellHeight));
            }
        }
        return finalSize;
    }
}
