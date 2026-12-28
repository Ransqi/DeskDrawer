using System.Windows;
using System.Windows.Controls;

namespace DeskDrawer.Views;

/// The icon list of a drawer. While a band-select owns the mouse capture, the drag auto-scroll that ListBox runs on
/// its own stays off: its timer navigates to — and single-selects — an item whenever the cursor rests outside the
/// list bounds, which would override the selection the band computes.
public sealed class DrawerListBox : ListBox
{
    /// True while a band-select is running in this list, or while a to-do row is being drag-reordered (both keep the base class's capture-triggered auto-scroll off).
    public bool BandActive { get; set; }

    protected override void OnIsMouseCapturedChanged(DependencyPropertyChangedEventArgs e)
    {
        // 基类在这里创建并启动自动滚动计时器；框选持有捕获期间不启动
        if (BandActive)
        {
            return;
        }
        base.OnIsMouseCapturedChanged(e);
    }
}
