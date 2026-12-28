using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskDrawer.Models;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

/// A folder panel on the desktop. The window itself is borderless and layered transparent, and stays on the desktop layer (see DesktopLayer).
public partial class FolderWindow : Window, INotifyPropertyChanged
{
    // 与 XAML 保持一致：ListBox 边距 2/0/3/6 加 1px 边框 = 7，四周阴影边距 10×2 = 20；
    // 标题栏 36 加下边距 6、上下边框 2、阴影边距 20 = 64；折叠态 88/102 再加 20（见 CollapsedMargin）
    private const double PadWidth = 27;
    private const double PadHeight = 64;
    private const double CollapsedW = 88;
    private const double CollapsedH = 102;
    // 折叠视图四周的透明边距（XAML 里 CollapsedView 的 Margin），必须算进窗口尺寸，
    // 否则右边和下边的框线会被窗口裁掉
    private const double CollapsedMargin = 10;
    // 与 Windows 对齐：小=32、中=48、大=96（桌面默认三档），特大=256（资源管理器超大图标）
    private static readonly int[] IconSizes = { 32, 48, 96, 256 };
    private static readonly Brush HoverBrush = Frozen("#1FFFFFFF");
    private static readonly Brush AccentBrush = Frozen("#FF7EB2F0");
    private static readonly Brush NormalBorderBrush = Frozen("#30FFFFFF");

    private readonly FolderConfig _cfg;
    private readonly ObservableCollection<ItemEntry> _items = new();
    private readonly DispatcherTimer _ctTimer;
    // 图标 / 列表视图与待办列表各自的悬浮滚动条（滚动时亮出，停止约 1 秒后淡出，见 FloatingScrollbar）
    private readonly FloatingScrollbar _itemScrollbar = new();
    private readonly FloatingScrollbar _todoScrollbar = new();
    private IntPtr _hwnd;
    private HwndSource? _source;
    private FolderWatcher? _watcher;
    private int _refreshToken;
    private bool _refreshPending;
    private bool _shown;
    private bool _closed;
    private bool _boundsApplied;
    private uint _taskbarCreatedMsg;

    private bool _moving;
    private bool _resizing;
    private string _edge = "";
    private Native.POINT _startMouse;
    private Native.RECT _startRect;

    private ItemEntry? _pressedItem;
    private ItemEntry? _collapseOnUp;
    private bool _renameOnUp;
    private ItemEntry? _editingItem;
    private long _editorOpenedAt;
    private bool _dragStarted;
    private string? _dragAnchor;
    private Point _dragOutOrigin;
    private bool _draggingOut;
    private bool _oleDragOver;
    // 拖的是本面板自己的条目、并且落回了本面板：落放已由本面板自己处理（重排图标或移入子文件夹），
    // 不走外部落放，也不在 DoDragDrop 返回 Move 后"补全移动"删原文件（见 Window_Drop）
    private bool _selfDropHandled;

    // Ctrl+X 剪切出去的路径（本面板标成半透明的那些）；Esc 或再次剪切时清空。
    // 移动粘贴在别的抽屉/资源管理器完成后，条目随目录刷新消失，标记自然失效
    private readonly HashSet<string> _cutPaths = new(StringComparer.OrdinalIgnoreCase);

    private bool _transparent;
    private int _openMenus;

    public event PropertyChangedEventHandler? PropertyChanged;

    public FolderWindow(FolderConfig cfg)
    {
        _cfg = cfg;
        Layout = new IconLayout(cfg, () => App.Host.Save());
        InitializeComponent();
        BuildSortLetterGlyph();
        if (RenderCompat.SoftwareRendering)
        {
            // 软渲染机器：分层窗口（AllowsTransparency）整窗由 CPU 逐帧重绘，会明显闪烁。
            // 改走普通窗口路径：不透明直角窗口（穿透模式再用 WS_EX_LAYERED 补回跨进程穿透，
            // 它与窗口区域互斥，所以不用 SetWindowRgn 裁圆角，只放弃圆角观感）
            AllowsTransparency = false;
            Background = Frozen("#FF1C1C1C");
            Chrome.Effect = null;
            Chrome.CornerRadius = new CornerRadius(0);
            CollapsedView.Effect = null;
            CollapsedView.CornerRadius = new CornerRadius(0);
        }
        DataContext = this;
        _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        _ctTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _ctTimer.Tick += (_, _) => ClickThroughTick();
        _bandAutoScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        _bandAutoScroll.Tick += (_, _) => BandAutoScrollTick();
        ItemList.Loaded += ItemList_Loaded;
        TodoList.Loaded += TodoList_Loaded;
        ApplyConfig();
        StartWatcher();
    }

    public FolderConfig Config => _cfg;

    public IntPtr Handle => _hwnd;

    public ObservableCollection<ItemEntry> Items => _items;

    public int IconSize => _cfg.IconSize;

    public double TileWidth => TileWidthFor(_cfg.IconSize);

    // 图标 + 两行 16px 的名称文字 + 上下留白
    public double TileHeight => TileHeightFor(_cfg.IconSize);

    internal static double TileWidthFor(int iconSize) => iconSize + 28;

    internal static double TileHeightFor(int iconSize) => iconSize + 50;

    public double LabelWidth => _cfg.IconSize + 20;

    /// Whether the panel shows entries as a compact single-column list instead of the icon grid.
    public bool IsListView => _cfg.ViewMode == ViewMode.List;

    private readonly IconLabelFont _labelFont = IconLabelFont.SystemIconTitle();

    /// 文件名使用的字体与 Windows 桌面图标标题一致（系统图标标题字体），折行也按它测量。
    public FontFamily LabelFontFamily => _labelFont.FontFamily;

    public double LabelFontSize => _labelFont.SizeDip;

    public FontWeight LabelFontWeight => _labelFont.Weight;

    // Windows 桌面的图标档位（32/48/96/256）是物理像素，不随显示缩放变化；WPF 按 DIP 渲染会乘上
    // 缩放倍数（125% 时 48 DIP 画成 60 物理像素）。除以当前缩放，让图标在屏幕上始终是设定值的
    // 物理像素，与桌面图标一致；图标位图本身也是按物理像素请求的，正好 1:1 不缩放。
    public double IconDisplaySize => _cfg.IconSize / Scale;

    /// Grid placement of the icons (see IconGrid).
    public IconLayout Layout { get; }

    // 图标区的网格面板随 ListBox 模板创建，切换视图时会重建（见 ApplyViewMode），所以缓存要在切换时清空
    private IconGrid? _iconGrid;
    private IconGrid? IconGridPanel => IsListView ? null : (_iconGrid ??= FindVisualChild<IconGrid>(ItemList));

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }
            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    /// The drag-in action in effect: falls back to the global default when the folder has no setting of its own.
    public DropAction DropInAction => _cfg.DropInAction ?? App.Host.Settings.DefaultDropAction;

    /// The drag-out action in effect: falls back to the global default when the folder has no setting of its own.
    public DropAction DragOutAction => _cfg.DragOutAction ?? App.Host.Settings.DefaultDragOutAction;

    private double Scale => _hwnd == IntPtr.Zero ? 1.0 : Native.GetDpiForWindow(_hwnd) / 96.0;

    private static Brush Frozen(string color)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }

    #region 生命周期与窗口层级

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        // 构造函数里的首次图标加载发生在句柄创建前，拿不到真实 DPI；句柄就绪后按实际缩放重提
        var dpi = (double)Native.GetDpiForWindow(_hwnd);
        if (Math.Abs(dpi - _iconDpi) > 0.5)
        {
            _iconDpi = dpi;
            _iconsStale = true;
            RefreshItems();
        }
        // 先按配置摆好窗口，再挂钩子：这些调用会同步触发 WM_WINDOWPOSCHANGED，
        // 若钩子已就位，会把窗口的默认矩形误写回配置
        Native.MakeToolWindow(_hwnd);
        ApplyBounds();
        _boundsApplied = true;
        InstallStyleGuard();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        DesktopLayer.Instance.Register(this);
        // 显示之前就先落到桌面层，避免启动时在其它窗口上方闪一下
        DesktopLayer.Instance.Place(this);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_shown)
        {
            return;
        }
        _shown = true;
        DesktopLayer.Instance.Place(this);
        RefreshItems();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _watcher?.Dispose();
        _watcher = null;
        _ctTimer.Stop();
        _source?.RemoveHook(WndProc);
        _itemScrollbar.Detach();
        _todoScrollbar.Detach();
        _todos?.SaveNow();
        DesktopLayer.Instance.Unregister(this);
        App.Host.Folders.Remove(this);
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_WINDOWPOSCHANGING)
        {
            // 任何想改变层级的操作（激活、SetForegroundWindow…）都被钳回宿主窗口正上方
            var wp = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if ((wp.flags & Native.SWP_NOZORDER) == 0 && (wp.flags & Native.SWP_HIDEWINDOW) == 0)
            {
                var insert = DesktopLayer.Instance.ComputeInsertAfter();
                if (insert != wp.hwndInsertAfter)
                {
                    wp.hwndInsertAfter = insert;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
        }
        else if (msg == Native.WM_WINDOWPOSCHANGED)
        {
            UpdateBounds();
            App.Host.Save();
        }
        else if (msg == Native.WM_SETTINGCHANGE)
        {
            // 系统切换深浅色主题时广播 ImmersiveColorSet；“跟随系统”模式下重新应用主题
            try
            {
                var text = Marshal.PtrToStringAuto(lParam);
                if (text == "ImmersiveColorSet")
                {
                    ThemeService.OnSystemSettingChanged();
                }
            }
            catch
            {
                // lParam 不是字符串时忽略
            }
        }
        else if (msg == Native.WM_DPICHANGED)
        {
            // 拖到不同缩放率的显示器时 Scale 变了：显示尺寸重算（保持物理像素不变），
            // 位图按新 DPI 重新提取（保证 1:1 不重采样）
            var dpi = (double)Native.GetDpiForWindow(_hwnd);
            if (Math.Abs(dpi - _iconDpi) > 0.5)
            {
                _iconDpi = dpi;
                _iconsStale = true;
                RefreshItems();
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconDisplaySize)));
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            // Explorer 重新启动：桌面宿主换了窗口，重新定位
            DesktopLayer.Instance.InvalidateHost();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => DesktopLayer.Instance.Place(this)));
        }
        return IntPtr.Zero;
    }

    private void UpdateBounds()
    {
        if (!_boundsApplied || _hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r))
        {
            return;
        }
        _cfg.X = r.Left;
        _cfg.Y = r.Top;
        if (!_cfg.IsCollapsed)
        {
            _cfg.Width = r.Width;
            _cfg.Height = r.Height;
        }
    }

    private void ApplyBounds()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }
        Native.RECT r;
        if (_cfg.IsCollapsed)
        {
            var s = Scale;
            r = new Native.RECT
            {
                Left = _cfg.X,
                Top = _cfg.Y,
                Right = _cfg.X + (int)Math.Ceiling((CollapsedW + CollapsedMargin * 2) * s),
                Bottom = _cfg.Y + (int)Math.Ceiling((CollapsedH + CollapsedMargin * 2) * s),
            };
        }
        else
        {
            r = new Native.RECT { Left = _cfg.X, Top = _cfg.Y, Right = _cfg.X + _cfg.Width, Bottom = _cfg.Y + _cfg.Height };
            var (minW, minH) = MinSizePx();
            if (r.Width < minW)
            {
                r.Right = r.Left + minW;
            }
            if (r.Height < minH)
            {
                r.Bottom = r.Top + minH;
            }
        }
        ScreenHelper.ClampToScreens(ref r);
        Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private (int Width, int Height) MinSizePx()
    {
        var s = Scale;
        return ((int)Math.Ceiling((PadWidth + TileWidth) * s), (int)Math.Ceiling((PadHeight + TileHeight) * s));
    }

    /// Refreshes the appearance after the configuration changes (name, icon size, display mode, background opacity, collapsed state).
    public void ApplyConfig()
    {
        Title = _cfg.Name;
        TitleText.Text = _cfg.Name;
        CollapsedName.Text = _cfg.Name;
        CollapseGlyph.Text = _cfg.IsCollapsed ? "+" : "—";

        var alpha = (byte)Math.Round(255 * Math.Clamp(_cfg.Opacity, 0.3, 1.0));
        var glassAlpha = (byte)Math.Round(255 * Math.Clamp(_cfg.Opacity, 0.3, 1.0) * 0.65);
        if (RenderCompat.SoftwareRendering)
        {
            // 兼容模式下窗口不透明，半透明底会透出窗口底色而不是壁纸，没有意义；强制不透明
            alpha = 255;
            glassAlpha = 255;
        }
        // 自上而下 #282828 → #181818 的渐变，透明度跟随配置
        var background = new LinearGradientBrush(
            Color.FromArgb(alpha, 0x28, 0x28, 0x28),
            Color.FromArgb(alpha, 0x18, 0x18, 0x18),
            90);
        background.Freeze();
        Chrome.Background = background;
        // 折叠态是玻璃质感：同样跟随背景透明度，但整体更透，能看见下面的壁纸
        var glass = new LinearGradientBrush(
            Color.FromArgb(glassAlpha, 0x50, 0x50, 0x50),
            Color.FromArgb(glassAlpha, 0x18, 0x18, 0x18),
            90);
        glass.Freeze();
        CollapsedView.Background = glass;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconSize)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconDisplaySize)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileWidth)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileHeight)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LabelWidth)));

        var collapsed = _cfg.IsCollapsed;
        Chrome.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        GripLayer.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapsedView.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;

        if (_cfg.Mode == DisplayMode.ClickThrough)
        {
            if (!_ctTimer.IsEnabled)
            {
                _ctTimer.Start();
            }
        }
        else
        {
            _ctTimer.Stop();
            SetTransparent(false);
        }
        ApplyViewMode();
        UpdatePreview();
    }

    private bool? _listViewApplied;
    private bool _todoViewApplied;

    /// Switches the item list between the icon grid, the compact list, and the to-do checklist (see FolderWindow.xaml).
    private void ApplyViewMode()
    {
        var list = IsListView;
        var todo = IsTodoView;
        // 列表视图才显示标题栏的排序按钮；标题右侧留白跟着加宽，避免长标题压到按钮下
        SortButtons.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Margin = new Thickness(34, 0, todo ? 134 : list ? 122 : 98, 0);
        UpdateSortButtons();
        UpdateViewButton();

        UpdateTodoChrome();

        // 待办视图：内容区整体换成待办列表，文件视图的模板保持不动；回到文件视图时重读目录
        if (_todoViewApplied != todo)
        {
            _todoViewApplied = todo;
            TodoView.Visibility = todo ? Visibility.Visible : Visibility.Collapsed;
            ItemList.Visibility = todo ? Visibility.Collapsed : Visibility.Visible;
            if (todo)
            {
                EnterTodoView();
            }
            else
            {
                LeaveTodoView();
                RefreshItems();
                if (IsLoaded)
                {
                    // 以待办视图启动的面板：ItemList 一直是 Collapsed、模板没生成过，Loaded 不会再触发，这里补挂滚动条
                    ItemList.UpdateLayout();
                    _itemScrollbar.Attach(FindScrollViewer(ItemList));
                }
            }
        }
        if (todo)
        {
            return;
        }
        if (_listViewApplied == list)
        {
            return;
        }
        _listViewApplied = list;
        ItemList.ItemsPanel = (ItemsPanelTemplate)FindResource(list ? "ListViewPanel" : "IconViewPanel");
        ItemList.ItemTemplate = (DataTemplate)FindResource(list ? "ListViewItemTemplate" : "IconViewItemTemplate");
        ItemList.ItemContainerStyle = (Style)FindResource(list ? "ListViewItemStyle" : "IconViewItemStyle");
        _iconGrid = null;
        if (IsLoaded)
        {
            ItemList.UpdateLayout();
            (_listScroll ??= FindScrollViewer(ItemList))?.ScrollToTop();
        }
    }

    /// 列表视图标题栏的排序图标按钮：名称按钮升序显示 A、降序显示 Z；时间按钮是时钟，指针升序指 12 点、降序指 6 点。
    /// 选中效果 = 图标变白加粗 + 下方白色小横线；未激活半透明。悬停/按下有加亮反馈。
    private static readonly Brush InactiveSortTextBrush = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SortPressedBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x7E, 0xB2, 0xF0));

    /// 名称排序按钮的字母图标：直接显示字符 A/Z（无描边等特殊效果），升序显示 A、降序显示 Z。
    private System.Windows.Controls.TextBlock? _sortLetterText;

    private void BuildSortLetterGlyph()
    {
        // 字号 14 的 A/Z 略小于时钟圆面（13px）但分量接近；实测字母比圆心偏下，用 1px 位移往上提对齐
        _sortLetterText = new System.Windows.Controls.TextBlock
        {
            Text = "A",
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = InactiveSortTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new System.Windows.Media.TranslateTransform(0, -1),
        };
        SortNameGlyphHost.Children.Add(_sortLetterText);
    }

    private void UpdateSortButtons()
    {
        var nameActive = _cfg.ListSort == ListSortKind.Name && IsListView;
        var timeActive = _cfg.ListSort == ListSortKind.Modified && IsListView;
        var asc = _cfg.ListAscending;
        // 不再用底色区分正/倒序：底色保持透明，方向由 A-Z 图标的字母位置表达（悬停/按压反馈保留）
        SortNameButton.Background = Brushes.Transparent;
        SortTimeButton.Background = Brushes.Transparent;
        SortNameGlyphHost.Visibility = IsListView ? Visibility.Visible : Visibility.Collapsed;
        // 名称按钮：升序显示 A、降序显示 Z（倒序只在名称排序生效时成立，修改时间排序不带动字母变化）
        if (_sortLetterText != null)
        {
            var showZ = nameActive && !asc;
            _sortLetterText.Text = showZ ? "Z" : "A";
            _sortLetterText.Foreground = nameActive ? Brushes.White : InactiveSortTextBrush;
        }
        // 时间按钮：手绘时钟，升序指针指向 12 点、降序指向 6 点
        var clockBrush = timeActive ? Brushes.White : InactiveSortTextBrush;
        SortClockFace.Stroke = clockBrush;
        SortClockHand.Stroke = clockBrush;
        SortClockHand.X2 = 7;
        SortClockHand.Y2 = timeActive && !asc ? 11.5 : 2.5;
        // 选中效果：激活的按钮图标变白、加粗并亮出下方小白线；未激活半透明、无横线
        SortNameActiveMark.Visibility = nameActive ? Visibility.Visible : Visibility.Collapsed;
        SortTimeActiveMark.Visibility = timeActive ? Visibility.Visible : Visibility.Collapsed;
        SortNameButton.ToolTip = asc ? "按名称排序（A → Z）" : "按名称排序（Z → A）";
        SortTimeButton.ToolTip = asc ? "按修改时间正序排序" : "按修改时间倒序排序";
    }

    private void SortButton_MouseEnter(object sender, MouseEventArgs e) => ((Border)sender).Background = SortPressedBrush;

    private void SortButton_MouseLeave(object sender, MouseEventArgs e) => UpdateSortButtons();

    /// 点击排序按钮：换一种排序方式用它的默认方向（名称正序 / 修改时间倒序），再点同一种则翻转方向；
    /// 先给出按压底色，短暂延迟后由 UpdateSortButtons 恢复成新的状态色，形成点击反馈。
    private void SortNameButton_Click(object sender, MouseButtonEventArgs e) => CycleListSort(ListSortKind.Name, (Border)sender, e);

    private void SortTimeButton_Click(object sender, MouseButtonEventArgs e) => CycleListSort(ListSortKind.Modified, (Border)sender, e);

    private void CycleListSort(ListSortKind kind, Border pressed, MouseButtonEventArgs e)
    {
        e.Handled = true;
        pressed.Background = SortPressedBrush;
        if (_cfg.ListSort != kind)
        {
            _cfg.ListSort = kind;
            _cfg.ListAscending = kind == ListSortKind.Name;
        }
        else
        {
            _cfg.ListAscending = !_cfg.ListAscending;
        }
        App.Host.Save();
        RefreshItems();
        var restore = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        restore.Tick += (_, _) =>
        {
            restore.Stop();
            UpdateSortButtons();
        };
        restore.Start();
    }

    /// Called after the name or directory has been changed in the settings.
    public void ReloadFromConfig()
    {
        ApplyConfig();
        StartWatcher();
        RefreshItems();
        ApplyBounds();
    }

    /// Re-reads the directory contents (for example, when the "show hidden files" setting changes).
    public void ReloadItems() => RefreshItems();

    /// Briefly highlights the border to help locate this panel on the desktop.
    public void Flash()
    {
        Chrome.BorderBrush = AccentBrush;
        CollapsedView.BorderBrush = AccentBrush;
        Chrome.BorderThickness = new Thickness(2);
        CollapsedView.BorderThickness = new Thickness(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Chrome.BorderBrush = NormalBorderBrush;
            CollapsedView.BorderBrush = NormalBorderBrush;
            Chrome.BorderThickness = new Thickness(1);
            CollapsedView.BorderThickness = new Thickness(1);
        };
        timer.Start();
    }

    #endregion

    #region 拖动、缩放、折叠

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            // 双击标题栏：直接在资源管理器中打开存储目录。折叠改用右上角的按钮或面板菜单
            if (Directory.Exists(_cfg.Directory))
            {
                ShellService.OpenFolder(_cfg.Directory);
            }
            return;
        }
        BeginDrag(TitleBar, e);
    }

    private void CollapsedView_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            SetCollapsed(false);
            return;
        }
        BeginDrag(CollapsedView, e);
    }

    private void BeginDrag(UIElement captureSource, MouseButtonEventArgs e)
    {
        _moving = true;
        _startMouse = MousePx(e);
        Native.GetWindowRect(_hwnd, out _startRect);
        SnapGuideWindow.Prewarm();
        captureSource.CaptureMouse();
        e.Handled = true;
    }

    private void DragSource_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_moving || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        var cur = MousePx(e);
        var raw = new Native.RECT
        {
            Left = _startRect.Left + (cur.X - _startMouse.X),
            Top = _startRect.Top + (cur.Y - _startMouse.Y),
            Right = _startRect.Left + (cur.X - _startMouse.X) + _startRect.Width,
            Bottom = _startRect.Top + (cur.Y - _startMouse.Y) + _startRect.Height,
        };
        SnapResult? snap = null;
        if (SnapEnabled)
        {
            var (threshold, margin, gutter) = SnapMetrics();
            snap = SnapEngine.Move(raw, SnapTargets(), threshold, margin, gutter);
        }
        var r = snap?.Rect ?? raw;
        Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top,
            0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        UpdateSnapGuides(snap);
    }

    private void DragSource_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_moving)
        {
            return;
        }
        _moving = false;
        Mouse.Capture(null);
        UpdateSnapGuides(null);
        App.Host.Save();
    }

    private void DragSource_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _moving = false;
        _resizing = false;
        UpdateSnapGuides(null);
    }

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _resizing = true;
        _edge = (string)((FrameworkElement)sender).Tag;
        _startMouse = MousePx(e);
        Native.GetWindowRect(_hwnd, out _startRect);
        SnapGuideWindow.Prewarm();
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        var cur = MousePx(e);
        var dx = cur.X - _startMouse.X;
        var dy = cur.Y - _startMouse.Y;
        var r = _startRect;
        if (_edge.Contains('E'))
        {
            r.Right = _startRect.Right + dx;
        }
        if (_edge.Contains('S'))
        {
            r.Bottom = _startRect.Bottom + dy;
        }
        if (_edge.Contains('W'))
        {
            r.Left = _startRect.Left + dx;
        }
        if (_edge.Contains('N'))
        {
            r.Top = _startRect.Top + dy;
        }

        // 拖拽过程自由缩放（连续、不跳格），边会磁吸到其它面板的边/中线；松手不做任何校正
        var (minW, minH) = MinSizePx();
        var w = Math.Max(minW, r.Width);
        var h = Math.Max(minH, r.Height);
        if (_edge.Contains('W'))
        {
            r.Left = r.Right - w;
        }
        else
        {
            r.Right = r.Left + w;
        }
        if (_edge.Contains('N'))
        {
            r.Top = r.Bottom - h;
        }
        else
        {
            r.Bottom = r.Top + h;
        }
        SnapResult? snap = null;
        if (SnapEnabled)
        {
            var (threshold, margin, gutter) = SnapMetrics();
            snap = SnapEngine.Resize(r, _edge, SnapTargets(), threshold, margin, gutter, minW, minH);
            r = snap.Rect;
        }
        Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        UpdateSnapGuides(snap);
    }

    private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing)
        {
            return;
        }
        _resizing = false;
        // 松手不做任何尺寸校正：窗口停在松开时的真实大小（所见即所得、禁止回缩）。
        // 格子会横向拉伸铺满宽度、放不下的图标自动换行（见 IconGrid.ArrangeOverride），无需吸附。
        Mouse.Capture(null);
        UpdateSnapGuides(null);
        App.Host.Save();
    }

    private void Grip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _resizing = false;
        UpdateSnapGuides(null);
    }

    /// Aligns the default size of a new drawer to whole icon columns/rows (nearest).
    internal static (int Width, int Height) SnapSize(int width, int height, double scale, double tileWidth, double tileHeight)
    {
        var cols = Math.Max(1, (int)Math.Round((width - PadWidth * scale) / (tileWidth * scale)));
        var rows = Math.Max(1, (int)Math.Round((height - PadHeight * scale) / (tileHeight * scale)));
        // 多留 1px，避免布局取整后最后一列/行被挤到下一行
        return ((int)Math.Ceiling((PadWidth + cols * tileWidth) * scale) + 1,
            (int)Math.Ceiling((PadHeight + rows * tileHeight) * scale) + 1);
    }

    private void SetCollapsed(bool collapsed)
    {
        _cfg.IsCollapsed = collapsed;
        ApplyConfig();
        ApplyBounds();
        // 只在切换时给即将显示的视图做一次淡入
        var view = collapsed ? (UIElement)CollapsedView : Chrome;
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        App.Host.Save();
    }

    private void CollapseButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SetCollapsed(!_cfg.IsCollapsed);
    }

    /// The "⋯" button on the title bar: pops up the panel menu below the button.
    private void MoreButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMenu(BuildFolderMenu(), MoreButton, PlacementMode.Bottom);
    }

    private void TitleButton_MouseEnter(object sender, MouseEventArgs e) => ((Border)sender).Background = HoverBrush;

    private void TitleButton_MouseLeave(object sender, MouseEventArgs e) => ((Border)sender).Background = Brushes.Transparent;

    /// 视图循环按钮（"⋯"左侧）：点一下按 图标 → 列表 → 待办 的顺序切到下一视图，与右键菜单"视图"子菜单共用 SetViewMode。
    private void ViewButton_Click(object sender, RoutedEventArgs e)
    {
        SetViewMode(_cfg.ViewMode switch
        {
            ViewMode.Icon => ViewMode.List,
            ViewMode.List => ViewMode.Todo,
            _ => ViewMode.Icon,
        });
    }

    /// 循环按钮的图标显示"点一下会去到的视图"（图标视图 → 列表行、列表视图 → 勾选、待办视图 → 格子），
    /// 提示文字同步说明目标视图；ApplyViewMode 每次都会走到这里，菜单里换视图后按钮状态也保持一致。
    private void UpdateViewButton()
    {
        var (glyph, tip) = _cfg.ViewMode switch
        {
            ViewMode.Icon => ((UIElement)ViewListGlyph, "切换到列表视图"),
            ViewMode.List => ((UIElement)ViewTodoGlyph, "切换到待办视图"),
            _ => ((UIElement)ViewIconGlyph, "切换到图标视图"),
        };
        ViewIconGlyph.Visibility = glyph == ViewIconGlyph ? Visibility.Visible : Visibility.Collapsed;
        ViewListGlyph.Visibility = glyph == ViewListGlyph ? Visibility.Visible : Visibility.Collapsed;
        ViewTodoGlyph.Visibility = glyph == ViewTodoGlyph ? Visibility.Visible : Visibility.Collapsed;
        ViewButton.ToolTip = tip;
    }

    /// Screen coordinates of the panel's center; dialogs are centered on the monitor that contains it.
    private Native.POINT PanelCenter()
    {
        if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var r))
        {
            return new Native.POINT(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }
        return new Native.POINT(_cfg.X + _cfg.Width / 2, _cfg.Y + _cfg.Height / 2);
    }

    /// The mouse position converted to screen coordinates in physical pixels; dragging/resizing is computed in pixels throughout and is unaffected by DPI.
    private Native.POINT MousePx(MouseEventArgs e)
    {
        var p = PointToScreen(e.GetPosition(this));
        return new Native.POINT((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    #endregion

    #region 目录内容

    private void StartWatcher()
    {
        _watcher?.Dispose();
        _watcher = new FolderWatcher(_cfg.Directory);
        _watcher.Changed += OnWatcherChanged;
        _watcher.DirectoryGone += OnWatcherChanged;
        _watcher.DirectoryRenamed += OnDirectoryRenamed;
    }

    private void OnWatcherChanged() => Dispatcher.BeginInvoke(new Action(RefreshItems));

    private void OnDirectoryRenamed(string newPath)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _cfg.Directory = newPath;
            App.Host.Save();
            StartWatcher();
            RefreshItems();
        }));
    }

    // 图标位图的 DPI：标成显示器实际缩放后，位图自然尺寸 = 显示盒尺寸，WPF 全程 1:1 不重采样。
    // 换到不同缩放率的显示器后需要重新提取（_iconsStale）；切图标档位同理（旧位图拉伸会发虚）。
    private double _iconDpi = 96;
    private bool _iconsStale;

    private async void RefreshItems()
    {
        if (_closed)
        {
            return;
        }
        // 待办视图不显示目录内容：改去刷新待办列表（目录监视、改目录、重建目录、DPI 变化等调用点都走这里）
        if (IsTodoView)
        {
            ReloadTodos();
            return;
        }
        // 鼠标手势进行中不重建列表：容器整体换血会让别的条目容器滑到光标下，
        // 其 OnMouseEnter 会把选择改成那条（NavigateToItem），打断正在进行的拖出/框选。
        // 注意按下后 Selector 把捕获拿到的是 ListBoxItem，所以要判断 IsMouseCaptureWithin。
        // 手势结束后由 RunPendingRefresh 补一次。
        if (_pressedItem != null || _bandActive || ItemList.IsMouseCaptureWithin || _editingItem != null)
        {
            _refreshPending = true;
            return;
        }
        var token = ++_refreshToken;
        var dir = _cfg.Directory;
        var showHidden = App.Host.Settings.ShowHiddenFiles;
        var labelWidth = LabelWidth;
        var dpi = _iconDpi;
        List<ItemEntry>? fresh;
        try
        {
            fresh = await Task.Run(() =>
            {
                using var label = new IconLabelLayout(labelWidth, dpi, _labelFont);
                return LoadEntries(dir, showHidden, label);
            });
        }
        catch (Exception ex)
        {
            Log.Error("读取目录失败: " + dir, ex);
            fresh = new List<ItemEntry>();
        }
        if (token != _refreshToken)
        {
            return;
        }
        // 列表视图按配置的排序方式（名称/修改时间/自定义拖动顺序）排列；图标视图保持名称顺序喂给 IconLayout
        if (fresh != null)
        {
            OrderEntries(fresh);
        }

        var selectedPaths = SelectedEntries().Select(i => i.FullPath).ToHashSet();
        var old = _items.ToDictionary(i => i.FullPath);
        Layout.Touch();
        _items.Clear();
        MissingPanel.Visibility = fresh == null ? Visibility.Visible : Visibility.Collapsed;
        if (fresh == null)
        {
            MissingText.Text = $"目录不存在：{dir}";
        }
        EmptyHint.Visibility = fresh is { Count: 0 } ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in fresh ?? new List<ItemEntry>())
        {
            if (!_iconsStale && old.TryGetValue(entry.FullPath, out var previous) && previous.LastWriteTick == entry.LastWriteTick)
            {
                entry.Icon = previous.Icon;
            }
            entry.IsCut = _cutPaths.Contains(entry.FullPath);
            _items.Add(entry);
            if (entry.Icon == null)
            {
                var size = _cfg.IconSize;
                IconService.GetIconAsync(entry.FullPath, entry.LastWriteTick, size, _iconDpi, icon =>
                {
                    if (token != _refreshToken)
                    {
                        return;
                    }
                    entry.Icon = icon;
                    var index = _items.IndexOf(entry);
                    if (index >= 0 && index < 4)
                    {
                        UpdatePreview();
                    }
                });
            }
        }
        _iconsStale = false;
        UpdatePreview();

        // 重建列表后恢复之前所有仍然存在的选中项
        if (selectedPaths.Count > 0)
        {
            ReplaceSelection(_items.Where(i => selectedPaths.Contains(i.FullPath)).ToList());
        }
        _refreshPending = false;
    }

    /// Runs the deferred refresh after a gesture ends; if the conditions are still not met, it stays pending until the next gesture ends.
    private void RunPendingRefresh()
    {
        if (_refreshPending && !_bandActive && _pressedItem == null && !ItemList.IsMouseCaptureWithin && _editingItem == null)
        {
            _refreshPending = false;
            RefreshItems();
        }
    }

    /// Enumerates the directory; returns null if the directory does not exist. Called on a background thread.
    private static List<ItemEntry>? LoadEntries(string dir, bool showHidden, IconLabelLayout? label)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }
        var list = new List<ItemEntry>();
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            try
            {
                var attrs = File.GetAttributes(path);
                if (!showHidden && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    continue;
                }
                // 用外壳的显示名，扩展名是否显示跟随资源管理器的设置
                var info = new Native.SHFILEINFO();
                var display = Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_DISPLAYNAME) != IntPtr.Zero
                              && !string.IsNullOrEmpty(info.szDisplayName)
                    ? info.szDisplayName
                    : Path.GetFileName(path);
                var ext = Path.GetExtension(path).ToLowerInvariant();
                list.Add(new ItemEntry(path, display, label?.Wrap(display) ?? display, (attrs & FileAttributes.Directory) != 0, ext == ".lnk", ext == ".url",
                    File.GetLastWriteTimeUtc(path).Ticks));
            }
            catch (Exception ex)
            {
                Log.Error("读取项目失败: " + path, ex);
            }
        }
        list.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }
            return Native.StrCmpLogicalW(a.DisplayName, b.DisplayName);
        });
        return list;
    }

    /// Orders the freshly loaded entries the way list view shows them: by name, by last write time, or by the saved
    /// custom drag order. Folder-first always holds; names not in the custom order (new files) follow it in name order.
    private void OrderEntries(List<ItemEntry>? list)
    {
        if (list == null)
        {
            return;
        }
        var order = _cfg.ListOrder;
        if (_cfg.ListSort == ListSortKind.Custom && order is { Count: > 0 })
        {
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < order.Count; i++)
            {
                rank.TryAdd(order[i], i);
            }
            list.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory)
                {
                    return a.IsDirectory ? -1 : 1;
                }
                var ra = rank.TryGetValue(Path.GetFileName(a.FullPath), out var x) ? x : int.MaxValue;
                var rb = rank.TryGetValue(Path.GetFileName(b.FullPath), out var y) ? y : int.MaxValue;
                if (ra != rb)
                {
                    return ra - rb;
                }
                return Native.StrCmpLogicalW(a.DisplayName, b.DisplayName);
            });
            return;
        }
        list.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }
            if (_cfg.ListSort == ListSortKind.Modified)
            {
                var cmp = a.LastWriteTick.CompareTo(b.LastWriteTick);
                if (cmp != 0)
                {
                    return _cfg.ListAscending ? cmp : -cmp;
                }
            }
            var byName = Native.StrCmpLogicalW(a.DisplayName, b.DisplayName);
            return _cfg.ListAscending ? byName : -byName;
        });
    }

    /// Persists the current list order (used after a drag reorder): the display sequence becomes the custom order.
    private void SaveListOrder()
    {
        _cfg.ListSort = ListSortKind.Custom;
        _cfg.ListOrder = _items.Select(i => Path.GetFileName(i.FullPath)).ToList();
        App.Host.Save();
    }

    // ---------------------------------------------------------------- 列表视图的拖动重排

    /// The index a list-view drop would insert at: before the row whose upper half the cursor is in, else after it.
    private int? ListDropIndex(DragEventArgs e)
    {
        var local = e.GetPosition(ItemList);
        if (local.X < 0 || local.Y < 0 || local.X >= ItemList.ActualWidth || local.Y >= ItemList.ActualHeight)
        {
            return null;
        }
        var index = _items.Count;
        for (var i = 0; i < _items.Count; i++)
        {
            if (ItemList.ItemContainerGenerator.ContainerFromItem(_items[i]) is not ListBoxItem container
                || container.RenderSize.Height <= 0)
            {
                continue;
            }
            var topLeft = container.TranslatePoint(new Point(0, 0), ItemList);
            if (local.Y < topLeft.Y + container.RenderSize.Height / 2)
            {
                index = i;
                break;
            }
        }
        return index;
    }

    /// Draws the insertion line at the given list index (a thin highlight bar between rows).
    private void ShowDropIndex(int index)
    {
        double y = 0;
        if (_items.Count > 0)
        {
            var anchor = Math.Min(index, _items.Count - 1);
            if (ItemList.ItemContainerGenerator.ContainerFromItem(_items[anchor]) is ListBoxItem container
                && container.RenderSize.Height > 0)
            {
                var topLeft = container.TranslatePoint(new Point(0, 0), BandLayer);
                y = index < _items.Count ? topLeft.Y : topLeft.Y + container.RenderSize.Height;
            }
        }
        Canvas.SetLeft(DropCell, 0);
        Canvas.SetTop(DropCell, y - 1);
        DropCell.Width = Math.Max(0, BandLayer.ActualWidth);
        DropCell.Height = 2;
        DropCell.Visibility = Visibility.Visible;
    }

    /// Reorders the list after a self-drop: the dragged entries (in their current display order) move as a block to
    /// the insert index, switching the list to the custom sort.
    private void ReorderList(string[] draggedPaths, int insertIndex)
    {
        // 拖动条目可能在手势中已改名/移动，按现有条目过滤一遍；保持它们当前的显示顺序整体搬移
        var dragged = new HashSet<string>(draggedPaths.Select(p => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            StringComparer.OrdinalIgnoreCase);
        var moving = _items.Where(i => dragged.Contains(i.FullPath)).ToList();
        if (moving.Count == 0)
        {
            return;
        }
        // insertIndex 是相对移除前列表的；换算成"移除后列表里排在这个位置之前有多少个未拖动条目"
        var target = Math.Clamp(_items.Take(insertIndex).Count(i => !dragged.Contains(i.FullPath)), 0, _items.Count - moving.Count);
        foreach (var entry in moving)
        {
            _items.Remove(entry);
        }
        for (var i = 0; i < moving.Count; i++)
        {
            _items.Insert(Math.Min(target + i, _items.Count), moving[i]);
        }
        SaveListOrder();
        // 进入自定义顺序后标题栏的排序按钮回到未激活态
        UpdateSortButtons();
    }

    private void UpdatePreview()
    {
        // 待办视图：折叠预览显示勾选图标 + 进度（文字在 UpdateTodoChrome 里更新），不显示文件图标
        if (IsTodoView)
        {
            PreviewGrid.Children.Clear();
            FolderGlyph.Visibility = Visibility.Collapsed;
            TodoPreview.Visibility = Visibility.Visible;
            return;
        }
        TodoPreview.Visibility = Visibility.Collapsed;
        PreviewGrid.Children.Clear();
        var first = _items.Take(4).ToList();
        FolderGlyph.Visibility = first.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // 图标在 4×4 小格里的 (列, 行, 跨度)：1~3 个时居中摆放，不留空角
        (int Col, int Row, int Span)[] slots = first.Count switch
        {
            1 => new[] { (0, 0, 4) },                          // 单个图标放大后居中
            2 => new[] { (0, 1, 2), (2, 1, 2) },               // 一行两个，垂直居中
            3 => new[] { (0, 0, 2), (2, 0, 2), (1, 2, 2) },    // 上面两个，下面一个居中
            _ => new[] { (0, 0, 2), (2, 0, 2), (0, 2, 2), (2, 2, 2) },
        };
        for (var i = 0; i < first.Count; i++)
        {
            var single = first.Count == 1;
            var image = new Image { Source = first[i].Icon, Stretch = Stretch.Uniform, Margin = single ? default : new Thickness(2) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var cell = new Border
            {
                CornerRadius = new CornerRadius(single ? 10 : 8),
                Background = HoverBrush,
                Margin = single ? new Thickness(12) : new Thickness(2),
                Child = image,
            };
            var (col, row, span) = slots[i];
            Grid.SetColumn(cell, col);
            Grid.SetRow(cell, row);
            Grid.SetColumnSpan(cell, span);
            Grid.SetRowSpan(cell, span);
            PreviewGrid.Children.Add(cell);
        }
    }

    private static ItemEntry? ItemAt(DependencyObject? source)
    {
        var node = source;
        while (node != null)
        {
            if (node is ListBoxItem item)
            {
                return item.DataContext as ItemEntry;
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    /// 点击 / 命中是否落在条目的文件名区域（图标下面的标签，含正在编辑的输入框）。
    private static bool IsInLabelArea(DependencyObject? source)
    {
        var node = source;
        while (node != null)
        {
            if (node is ListBoxItem)
            {
                return false;
            }
            if (node is FrameworkElement { Name: "LabelArea" })
            {
                return true;
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// 点击是否落在当前正在原地重命名的输入框区域里（这类点击交给 TextBox 自己处理）。
    private bool IsInActiveEditor(DependencyObject? source) =>
        _editingItem != null && ItemAt(source) == _editingItem && IsInLabelArea(source);

    private bool _dragCaptureTaken;

    private void ItemList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (IsInActiveEditor(source))
        {
            // 已选中项第一次单击刚进入改名、紧接着的第二击（双击打开）：取消改名并按双击打开，
            // 与 Windows 桌面一致；改名后用户自己双击选词仍交给 TextBox
            if (e.ClickCount >= 2 && _editingItem is { } editing
                && Environment.TickCount64 - _editorOpenedAt <= Native.GetDoubleClickTime())
            {
                CancelInlineRename(editing);
                e.Handled = true;
                OpenItem(editing);
            }
            return;
        }
        if (e.ClickCount >= 2 && ItemAt(source) is { } entry)
        {
            e.Handled = true;
            OpenItem(entry);
            return;
        }
        if (ItemAt(source) is { } pressed && e.ClickCount < 2)
        {
            // 已选中条目上的普通按下（无修饰键）：必须拦下 ListBox 的 mouse-down——
            // Extended 模式下它在 mouse down 就会把多选收成这一条（NotifyListItemClicked → MakeSingleSelection），
            // 多选整体拖拽就只剩按住的那一个。干净单击（松手前没拖动）在 mouse up 收起为单选，
            // 保持资源管理器语义；带 Ctrl/Shift 的按下仍交给 ListBox 自己处理（保持切换/范围语义）。
            if (ItemList.SelectedItems.Contains(pressed)
                && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
            {
                e.Handled = true;
                _collapseOnUp = pressed;
                // 与 Windows 桌面一致：唯一选中项上再左键点一次文件名 → 原地改名
                _renameOnUp = IsInLabelArea(source) && ItemList.SelectedItems.Count == 1;
                ItemList.Focus();
            }
            else
            {
                _collapseOnUp = null;
                _renameOnUp = false;
            }
            _dragStarted = false;
            // 记住按下的条目和位置（拖出阈值从这里算起），并把鼠标捕获抢到 ItemList 上——
            // 否则拖动路径经过的其它条目会收到 MouseEnter 并把选择改成自己（NavigateToItem），
            // Selector 的自动滚动也会沿路导航。用 Send 优先级：必须在下一次鼠标移动之前生效。
            _pressedItem = pressed;
            _dragOutOrigin = e.GetPosition(this);
            Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(TakeDragCapture));
            return;
        }
        // 点在空白处 → 开始框选（点在滚动条上则交给 ListBox 自己处理）
        if (TryBeginBand(e))
        {
            e.Handled = true;
        }
    }

    /// Takes mouse capture onto the ItemList when a drag-out gesture starts, and gives it back when the mouse is released or the gesture is cancelled.
    private void TakeDragCapture()
    {
        if (_closed || _bandActive || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        // Selector 按下时把捕获拿到了条目上；CaptureMouse 在别人持有捕获时会失败，
        // 所以先释放对方再捕获到 ItemList
        (Mouse.Captured as UIElement)?.ReleaseMouseCapture();
        _dragCaptureTaken = ItemList.CaptureMouse();
    }

    private void ReleaseDragCapture()
    {
        if (_dragCaptureTaken)
        {
            _dragCaptureTaken = false;
            if (ItemList.IsMouseCaptured)
            {
                ItemList.ReleaseMouseCapture();
            }
        }
    }

    private void ItemList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInActiveEditor(e.OriginalSource as DependencyObject))
        {
            return;
        }
        // 干净单击已选中项（没拖动、没修饰键）→ 收起为单选；点在文件名上则进入原地重命名；
        // 拖动过就不收，保住多选拖拽
        if (!_dragStarted && _collapseOnUp is { } collapse)
        {
            ReplaceSelection(new List<ItemEntry> { collapse });
            if (_renameOnUp)
            {
                BeginInlineRename(collapse);
            }
        }
        _collapseOnUp = null;
        _renameOnUp = false;
        _dragStarted = false;
        _pressedItem = null;
        FinishBand(e);
        ReleaseDragCapture();
        RunPendingRefresh();
    }

    /// Mouse capture is taken away by the system during a band-select (for example, another window pops up) -> ends the band-select.
    private void ItemList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _collapseOnUp = null;
        _renameOnUp = false;
        _dragStarted = false;
        EndBand(releaseCapture: false);
        RunPendingRefresh();
    }

    private void ItemList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressedItem = null;
            _collapseOnUp = null;
            _renameOnUp = false;
            _dragStarted = false;
            EndBand(releaseCapture: true);
            ReleaseDragCapture();
            RunPendingRefresh();
            return;
        }
        if (_bandActive)
        {
            // 框选进行中：更新选框，绝不触发拖出
            UpdateBand(e);
            e.Handled = true;
            return;
        }
        if (_pressedItem == null)
        {
            return;
        }
        // 拖出手势进行中：标记已处理，阻止 Selector 的拖动选择和自动滚动沿路改选条目
        e.Handled = true;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragOutOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _dragOutOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var entry = _pressedItem;
        _pressedItem = null;
        // 拖动手势成立：单击收起（_collapseOnUp）取消，多选保持到落点
        _dragStarted = true;
        _collapseOnUp = null;
        // 记下按下的那个图标：多选重排时它作为锚点落目标格，其余随它平移
        _dragAnchor = Path.GetFileName(entry.FullPath);
        // 拖出的是当前选中的全部条目；一条都没选中就只拖按下处那一条
        var dragged = DragOutEntries(entry);
        var paths = dragged.Select(i => i.FullPath).ToArray();
        // DoDragDrop 进入模态循环，修饰键用 GetAsyncKeyState 读：开始时一次，返回后一次（光标还在落点上）
        var ctrlAtStart = IsKeyDown(Native.VK_CONTROL);
        var shiftAtStart = IsKeyDown(Native.VK_SHIFT);

        // 拖出方式为“创建快捷方式”且开始时没按修饰键 → 只放开 Link：
        // 资源管理器对来自其它程序的文件默认只做复制，只有 Copy/Move 都不允许时才会创建快捷方式
        var allowed = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        if (DragOutAction == DropAction.Link && !ctrlAtStart && !shiftAtStart)
        {
            allowed = DragDropEffects.Link;
        }

        // 首选落放效果（CFSTR_PREFERREDDROPEFFECT，资源管理器拖拽源同款）：外壳目标（桌面/资源管理器）
        // 读它后会自己执行真正的移动，而不是复制完等我们在下面"补全移动"删原件。复制+补删会让桌面
        // 在极短时间内收到"新增+删除"两个 shell 通知，偶发把"此电脑/回收站"的图标布局也重排掉。
        // 个别不理会首选效果的目标仍只肯复制时，行为退化回原样（复制 + 补删），正确性不受影响。
        var preferred = ctrlAtStart && shiftAtStart ? DragDropEffects.Link
            : ctrlAtStart ? DragDropEffects.Copy
            : DragOutAction switch
            {
                DropAction.Move => DragDropEffects.Move,
                DropAction.Link => DragDropEffects.Link,
                _ => DragDropEffects.Copy,
            };
        var dragData = new DataObject(DataFormats.FileDrop, paths);
        WritePreferredDropEffect(dragData, preferred);

        // OLE 拖放要自己接管鼠标捕获：我们的捕获不归还，DoDragDrop 会立刻中止
        ReleaseDragCapture();
        _draggingOut = true;
        DragDropEffects effect;
        try
        {
            effect = DragDrop.DoDragDrop(ItemList, dragData, allowed);
        }
        finally
        {
            _draggingOut = false;
            _dragAnchor = null;
        }
        ReleaseDragCapture();

        // 外壳目标（桌面/资源管理器）通常已按数据里的首选效果自己执行了移动——原件已不在，
        // 下面的过滤会得到空列表，什么都不做。个别不理会首选效果仍只肯复制的目标，才由这里补全移动。
        // 为防个别目标随意返回 Move，原文件进回收站而不是直接删除。
        var ctrlAfter = IsKeyDown(Native.VK_CONTROL);
        var shiftAfter = IsKeyDown(Native.VK_SHIFT);
        // 拖回自己面板：重排图标或移入子文件夹都由面板自己完成，原文件已处理妥当，不能再删
        var completeToMove = !_selfDropHandled
                             && ((effect & DragDropEffects.Move) != 0
                                 || ((effect & DragDropEffects.Copy) != 0
                                     && DragOutAction == DropAction.Move
                                     && !ctrlAfter && !shiftAfter
                                     && DroppedOnShellFileView()));
        _selfDropHandled = false;
        if (completeToMove)
        {
            // File.Exists 对文件夹恒为 false：只查文件的话，文件夹拖出被目标复制后不会清理原件，
            // 表现为复制而非移动
            var leftovers = dragged.Where(i => File.Exists(i.FullPath) || Directory.Exists(i.FullPath))
                .Select(i => i.FullPath).ToArray();
            if (leftovers.Length > 0)
            {
                try
                {
                    FileOperations.DeleteToRecycleBin(_hwnd, leftovers);
                }
                catch (Exception ex)
                {
                    Log.Error("移动后清理原文件失败", ex);
                }
            }
        }
        // 拖出落点在桌面时补发图标重解析通知（#9）：外壳自己执行的移动偶发让桌面快捷方式
        // 图标缓存陈旧，UPDATEITEM 强制桌面对新位置立即重新取图标。落点不是桌面时无从得知，
        // 只能尽力覆盖最常见场景；源已不在，UPDATEITEM 自身无副作用。
        if ((effect & DragDropEffects.Move) != 0)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            foreach (var src in paths)
            {
                var landing = Path.Combine(desktop, Path.GetFileName(src));
                if (File.Exists(landing) || Directory.Exists(landing))
                {
                    try
                    {
                        Native.SHChangeNotify(Native.SHCNE_UPDATEITEM, Native.SHCNF_PATH | Native.SHCNF_FLUSH, landing);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("拖出后刷新桌面通知失败", ex);
                    }
                }
            }
        }
        RunPendingRefresh();
    }

    private static bool IsKeyDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// 拖拽数据里写入首选落放效果（Win32 DROPEFFECT：1 复制 / 2 移动 / 4 快捷方式，与 DragDropEffects 枚举同值），
    /// 资源管理器一类的 shell 目标读它来决定自己做移动还是复制，从而省掉数据源的补删步骤。
    private static void WritePreferredDropEffect(DataObject data, DragDropEffects effect)
    {
        var stream = new MemoryStream(4);
        stream.Write(BitConverter.GetBytes((int)effect), 0, 4);
        data.SetData("Preferred DropEffect", stream);
    }

    /// Whether the cursor is over a file view of File Explorer or the desktop (walks up the parent windows looking for SHELLDLL_DefView; dragging back onto its own panel does not count).
    private static bool DroppedOnShellFileView()
    {
        if (!Native.GetCursorPos(out var pt))
        {
            return false;
        }
        var window = Native.WindowFromPoint(pt);
        while (window != IntPtr.Zero)
        {
            if (Native.GetClassNameOf(window) == "SHELLDLL_DefView")
            {
                Native.GetWindowThreadProcessId(window, out var pid);
                return pid != (uint)Environment.ProcessId;
            }
            window = Native.GetParent(window);
        }
        return false;
    }

    private void ItemList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource as DependencyObject) is not { } entry)
        {
            return;
        }
        // 右击的是未选中项 → 只选它；是已选中项 → 保持多选
        if (!ItemList.SelectedItems.Contains(entry))
        {
            ItemList.SelectedItem = entry;
        }
        e.Handled = true;
        OpenMenu(BuildItemMenu(entry), ItemList);
    }

    private void OpenItem(ItemEntry entry) => ShellService.Open(entry.FullPath, _cfg.Directory);

    private void ShowInExplorer(ItemEntry entry)
    {
        var path = entry.FullPath;
        if (entry.IsShortcut)
        {
            var target = ShellService.GetShortcutTarget(path);
            if (target != null && (File.Exists(target) || Directory.Exists(target)))
            {
                path = target;
            }
        }
        ShellService.ShowInExplorer(path);
    }

    private void RenameItem(ItemEntry entry)
    {
        var name = InputDialog.Show("重命名", "新名称：", entry.DisplayName, PanelCenter());
        if (name == null || !ValidateName(name))
        {
            return;
        }
        CommitItemRename(entry, name);
    }

    /// Renames the entry on disk; returns false when the typed name is invalid, already taken, or the move failed.
    private bool CommitItemRename(ItemEntry entry, string rawName)
    {
        if (!ValidateName(rawName))
        {
            return false;
        }
        var extension = Path.GetExtension(entry.FullPath);
        var extensionHidden = !entry.DisplayName.Equals(Path.GetFileName(entry.FullPath), StringComparison.OrdinalIgnoreCase);
        var newName = rawName.Trim();
        // 扩展名被隐藏时自动补回，和资源管理器一致
        if (extensionHidden && !Path.HasExtension(newName))
        {
            newName += extension;
        }
        var target = Path.Combine(_cfg.Directory, newName);
        if (string.Equals(target, entry.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (File.Exists(target) || Directory.Exists(target))
        {
            MessageBox.Show("已经存在同名的文件或文件夹。", "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            if (entry.IsDirectory)
            {
                Directory.Move(entry.FullPath, target);
            }
            else
            {
                File.Move(entry.FullPath, target);
            }
            // 手动摆放的位置按文件名保存：改名后把格子挪到新名下
            if (_cfg.IconPositions != null && _cfg.IconPositions.Remove(Path.GetFileName(entry.FullPath), out var cell))
            {
                _cfg.IconPositions[Path.GetFileName(target)] = cell;
            }
            // 自定义列表顺序同样按文件名保存
            if (_cfg.ListOrder != null)
            {
                for (var i = 0; i < _cfg.ListOrder.Count; i++)
                {
                    if (string.Equals(_cfg.ListOrder[i], Path.GetFileName(entry.FullPath), StringComparison.OrdinalIgnoreCase))
                    {
                        _cfg.ListOrder[i] = Path.GetFileName(target);
                        break;
                    }
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("重命名失败: " + entry.FullPath, ex);
            MessageBox.Show("重命名失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void BeginInlineRename(ItemEntry entry) => BeginInlineRename(entry, entry.DisplayName);

    /// Opens the in-place editor under the icon; initial is the text it starts with (kept when retrying after a rejected name).
    private void BeginInlineRename(ItemEntry entry, string initial)
    {
        if (_closed || _editingItem != null)
        {
            return;
        }
        _editingItem = entry;
        _editorOpenedAt = Environment.TickCount64;
        entry.EditName = initial;
        entry.IsEditing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_editingItem != entry)
            {
                return;
            }
            if (ItemList.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem container
                || FindVisualChild<TextBox>(container) is not { } editor)
            {
                return;
            }
            editor.Focus();
            // 与资源管理器一致：默认只选中主文件名、不选中扩展名；文件夹整名选中
            var extension = entry.IsDirectory ? "" : Path.GetExtension(entry.FullPath);
            var length = entry.EditName.Length;
            if (extension.Length > 0 && entry.EditName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                length -= extension.Length;
            }
            editor.Select(0, Math.Max(0, length));
        }));
    }

    private void CancelInlineRename(ItemEntry entry)
    {
        if (_editingItem != entry)
        {
            return;
        }
        _editingItem = null;
        entry.IsEditing = false;
    }

    private void FinishInlineRename(ItemEntry entry, bool commit, bool refocus)
    {
        if (_editingItem != entry)
        {
            return;
        }
        var text = entry.EditName;
        _editingItem = null;
        entry.IsEditing = false;
        if (commit && !CommitItemRename(entry, text))
        {
            // 名称不合法、重名或移动失败：回到编辑状态并保留刚才输入的文字
            BeginInlineRename(entry, text);
            return;
        }
        if (refocus)
        {
            ItemList.Focus();
        }
        RunPendingRefresh();
    }

    private void NameEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ItemEntry entry } || _editingItem != entry)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishInlineRename(entry, commit: true, refocus: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishInlineRename(entry, commit: false, refocus: true);
        }
    }

    private void NameEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: ItemEntry entry } || _editingItem != entry)
        {
            return;
        }
        FinishInlineRename(entry, commit: true, refocus: false);
    }

    private static bool ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show("名称不能为空，也不能包含 \\ / : * ? \" < > | 等字符。", "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private void RenameFolder()
    {
        var name = InputDialog.Show("重命名文件夹", "新名称：", _cfg.Name, PanelCenter());
        if (name == null || !ValidateName(name))
        {
            return;
        }
        _cfg.Name = name.Trim();
        ApplyConfig();
        App.Host.Save();
    }

    private void EditFolder()
    {
        var dialog = FolderEditDialog.ShowEdit(_cfg, PanelCenter());
        if (dialog != null)
        {
            // 目录路径变化时由 ApplyFolderEdit 负责把原目录改名
            App.Host.ApplyFolderEdit(_cfg, dialog.FolderName, dialog.DirectoryPath);
        }
    }

    private void RemoveFromDesktop() => App.Host.RemoveFolder(_cfg);

    private void SetMode(DisplayMode mode)
    {
        _cfg.Mode = mode;
        ApplyConfig();
        App.Host.Save();
    }

    private void SetIconSize(int pixels)
    {
        _cfg.IconSize = pixels;
        ApplyConfig();
        ApplyBounds();
        // 位图按新档位重新提取：继续用旧位图拉伸显示会发虚、出锯齿
        _iconsStale = true;
        RefreshItems();
        App.Host.Save();
    }

    private void SetAutoArrange(bool autoArrange)
    {
        _cfg.AutoArrange = autoArrange;
        Layout.Touch();
        IconGridPanel?.InvalidateMeasure();
        App.Host.Save();
    }

    private void SetViewMode(ViewMode mode)
    {
        if (_cfg.ViewMode == mode)
        {
            return;
        }
        _cfg.ViewMode = mode;
        ApplyViewMode();
        App.Host.Save();
    }

    private void SetOpacity(double opacity)
    {
        _cfg.Opacity = Math.Clamp(opacity, 0.3, 1.0);
        ApplyConfig();
        App.Host.Save();
    }

    private void NewSubfolder()
    {
        var name = InputDialog.Show("新建子文件夹", "名称：", "新建文件夹", PanelCenter());
        if (name == null || !ValidateName(name))
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(ShellService.UniqueSubdirectory(_cfg.Directory, name.Trim()));
        }
        catch (Exception ex)
        {
            Log.Error("新建子文件夹失败", ex);
            MessageBox.Show("新建失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Paste()
    {
        string[]? files = null;
        try
        {
            files = Clipboard.GetDataObject()?.GetData(DataFormats.FileDrop) as string[];
        }
        catch (Exception ex)
        {
            Log.Error("读取剪贴板失败", ex);
        }
        if (files == null || files.Length == 0)
        {
            return;
        }
        // 资源管理器剪切时会在剪贴板里写入 Preferred DropEffect = 2
        var cut = ReadPreferredDropEffect() == 2;
        try
        {
            if (cut)
            {
                // 剪切源已经在接收目录里（同一个抽屉里剪切再粘贴）= 无操作，别让 shell 弹"无法移动"报错
                var movable = files
                    .Where(f => !string.Equals(Path.GetDirectoryName(f), _cfg.Directory, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (movable.Length > 0)
                {
                    FileOperations.Move(_hwnd, movable, _cfg.Directory);
                }
            }
            else
            {
                FileOperations.Copy(_hwnd, files, _cfg.Directory);
            }
        }
        catch (Exception ex)
        {
            Log.Error("粘贴失败", ex);
            MessageBox.Show("粘贴失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static int ReadPreferredDropEffect()
    {
        try
        {
            var data = Clipboard.GetDataObject()?.GetData("Preferred DropEffect");
            var bytes = data switch
            {
                MemoryStream stream => stream.ToArray(),
                byte[] raw => raw,
                _ => null,
            };
            if (bytes is { Length: >= 4 })
            {
                return BitConverter.ToInt32(bytes, 0);
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取剪贴板标记失败", ex);
        }
        return 1;
    }

    /// Ctrl+X：把选中项按"剪切"放上剪贴板（CF_HDROP + Preferred DropEffect=Move，资源管理器同款），
    /// 粘贴方（本程序、资源管理器、其它抽屉）收到后执行移动；条目同时标成半透明。
    private void CutSelection()
    {
        var selected = SelectedEntries();
        if (selected.Count == 0)
        {
            return;
        }
        var paths = selected.Select(i => i.FullPath).ToArray();
        try
        {
            WriteFilesToClipboard(paths, 2 /* DROPEFFECT_MOVE */);
        }
        catch (Exception ex)
        {
            Log.Error("写入剪贴板失败", ex);
            return;
        }
        _cutPaths.Clear();
        foreach (var path in paths)
        {
            _cutPaths.Add(path);
        }
        ApplyCutMarks();
    }

    /// Ctrl+C：把选中项按"复制"放上剪贴板，粘贴方复制。不标半透明（资源管理器同款）；
    /// 剪贴板被替换，原有剪切标记一并取消。
    private void CopySelection()
    {
        var selected = SelectedEntries();
        if (selected.Count == 0)
        {
            return;
        }
        var paths = selected.Select(i => i.FullPath).ToArray();
        try
        {
            WriteFilesToClipboard(paths, 1 /* DROPEFFECT_COPY */);
        }
        catch (Exception ex)
        {
            Log.Error("写入剪贴板失败", ex);
            return;
        }
        if (_cutPaths.Count > 0)
        {
            _cutPaths.Clear();
            ApplyCutMarks();
        }
    }

    /// 文件集合上剪贴板，带 Preferred DropEffect（1 复制 / 2 剪切），资源管理器同款编码。
    private static void WriteFilesToClipboard(string[] paths, int dropEffect)
    {
        var data = new DataObject(DataFormats.FileDrop, paths);
        var effect = new MemoryStream(4);
        effect.Write(BitConverter.GetBytes(dropEffect), 0, 4);
        data.SetData("Preferred DropEffect", effect);
        Clipboard.SetDataObject(data, true);
    }

    /// 把 _cutPaths 映射到当前条目上；目录刷新会重建条目实例，所以每次刷新后也要重新标记。
    private void ApplyCutMarks()
    {
        foreach (var entry in _items)
        {
            entry.IsCut = _cutPaths.Contains(entry.FullPath);
        }
    }

    private void RecreateDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_cfg.Directory);
            StartWatcher();
            RefreshItems();
        }
        catch (Exception ex)
        {
            Log.Error("重建目录失败: " + _cfg.Directory, ex);
            MessageBox.Show("创建目录失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ChangeDir_Click(object sender, RoutedEventArgs e) => EditFolder();

    #endregion

    #region 右键菜单与键盘

    private static MenuItem Mi(string header, Action onClick, string? gesture = null)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture ?? string.Empty };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static MenuItem CheckMi(string header, bool isChecked, Action onClick)
    {
        var item = Mi(header, onClick);
        item.IsCheckable = true;
        item.IsChecked = isChecked;
        return item;
    }

    private static string ActionName(DropAction action) => action switch
    {
        DropAction.Move => "移动",
        DropAction.Copy => "复制",
        DropAction.Link => "创建快捷方式",
        DropAction.Ask => "每次询问",
        _ => action.ToString(),
    };

    private ContextMenu BuildFolderMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Mi("在资源管理器中打开", () => ShellService.OpenFolder(_cfg.Directory)));
        // 新建子文件夹、粘贴只对文件视图有意义
        if (!IsTodoView)
        {
            menu.Items.Add(Mi("新建子文件夹…", NewSubfolder));
            menu.Items.Add(Mi("粘贴", Paste, "Ctrl+V"));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("重命名…", RenameFolder, "F2"));
        menu.Items.Add(Mi("更改目录…", EditFolder));
        menu.Items.Add(new Separator());

        var mode = new MenuItem { Header = "显示模式" };
        mode.Items.Add(CheckMi("悬浮遮挡（拦住下方桌面）", _cfg.Mode == DisplayMode.Normal, () => SetMode(DisplayMode.Normal)));
        mode.Items.Add(CheckMi("鼠标穿透（空白处不拦截）", _cfg.Mode == DisplayMode.ClickThrough, () => SetMode(DisplayMode.ClickThrough)));
        menu.Items.Add(mode);

        var view = new MenuItem { Header = "视图" };
        view.Items.Add(CheckMi("图标", _cfg.ViewMode == ViewMode.Icon, () => SetViewMode(ViewMode.Icon)));
        view.Items.Add(CheckMi("列表", _cfg.ViewMode == ViewMode.List, () => SetViewMode(ViewMode.List)));
        view.Items.Add(CheckMi("待办", _cfg.ViewMode == ViewMode.Todo, () => SetViewMode(ViewMode.Todo)));
        menu.Items.Add(view);

        // 列表视图的排序方式：名称/修改时间一键排；拖动过行之后进入自定义顺序
        var sort = new MenuItem { Header = "排序", IsEnabled = IsListView };
        void SetListSort(ListSortKind kind)
        {
            _cfg.ListSort = kind;
            App.Host.Save();
            RefreshItems();
        }
        sort.Items.Add(CheckMi("按名称", _cfg.ListSort == ListSortKind.Name, () => SetListSort(ListSortKind.Name)));
        sort.Items.Add(CheckMi("按修改时间", _cfg.ListSort == ListSortKind.Modified, () => SetListSort(ListSortKind.Modified)));
        sort.Items.Add(CheckMi("自定义（拖动排序）", _cfg.ListSort == ListSortKind.Custom, () => { }));
        menu.Items.Add(sort);

        // 图标大小和自动排列只作用于图标视图；列表视图的排序方式在“排序”子菜单里
        var size = new MenuItem { Header = "图标大小", IsEnabled = _cfg.ViewMode == ViewMode.Icon };
        var labels = new Dictionary<int, string> { { 32, "小" }, { 48, "中" }, { 96, "大" }, { 256, "特大" } };
        foreach (var pixels in IconSizes)
        {
            size.Items.Add(CheckMi($"{labels[pixels]}（{pixels}px）", _cfg.IconSize == pixels, () => SetIconSize(pixels)));
        }
        menu.Items.Add(size);

        // 自动排列：按名称顺序排满格子；关掉后图标保持拖放后的位置
        var autoArrange = CheckMi("自动排列图标", _cfg.AutoArrange, () => SetAutoArrange(!_cfg.AutoArrange));
        autoArrange.IsEnabled = _cfg.ViewMode == ViewMode.Icon;
        menu.Items.Add(autoArrange);

        // 拖放方式：null = 跟随全局默认；本文件夹的设置优先于设置里的默认值
        var drop = new MenuItem { Header = "拖放方式" };
        void AddDropItem(string label, bool isDropIn, DropAction? value)
        {
            var current = isDropIn ? _cfg.DropInAction : _cfg.DragOutAction;
            drop.Items.Add(CheckMi(label, current == value, () =>
            {
                if (isDropIn)
                {
                    _cfg.DropInAction = value;
                }
                else
                {
                    _cfg.DragOutAction = value;
                }
                App.Host.Save();
                App.Host.RefreshSettingsList();
            }));
        }
        AddDropItem($"拖入：跟随默认（当前为「{ActionName(App.Host.Settings.DefaultDropAction)}」）", true, null);
        AddDropItem("拖入：移动", true, DropAction.Move);
        AddDropItem("拖入：复制", true, DropAction.Copy);
        AddDropItem("拖入：创建快捷方式", true, DropAction.Link);
        AddDropItem("拖入：每次询问", true, DropAction.Ask);
        drop.Items.Add(new Separator());
        AddDropItem($"拖出：跟随默认（当前为「{ActionName(App.Host.Settings.DefaultDragOutAction)}」）", false, null);
        AddDropItem("拖出：移动", false, DropAction.Move);
        AddDropItem("拖出：复制", false, DropAction.Copy);
        AddDropItem("拖出：创建快捷方式", false, DropAction.Link);
        if (!IsTodoView)
        {
            menu.Items.Add(drop);
        }

        var opacity = new MenuItem { Header = "背景透明度" };
        foreach (var percent in new[] { 100, 85, 70, 55, 40 })
        {
            var value = percent / 100.0;
            opacity.Items.Add(CheckMi($"{percent}%", Math.Abs(_cfg.Opacity - value) < 0.005, () => SetOpacity(value)));
        }
        menu.Items.Add(opacity);
        if (IsTodoView)
        {
            // 待办视图专属：清掉已完成项（Ctrl+Z 可撤销）；「隐藏已完成」随面板保存
            menu.Items.Add(Mi("清除已完成", ClearDoneTodos));
            menu.Items.Add(CheckMi("隐藏已完成", _cfg.HideDoneTodos, () => SetHideDoneTodos(!_cfg.HideDoneTodos)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Mi(_cfg.IsCollapsed ? "展开" : "折叠", () => SetCollapsed(!_cfg.IsCollapsed)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("设置…", () => App.Host.ShowSettings()));
        // 「从桌面移除」只把抽屉从桌面撤下（仅移除配置里的入口），源目录和里面的文件原样保留；
        // 「删除抽屉…」是破坏性操作：连同源目录及其全部文件一起永久删除。红字提示 + 弹确认框兜底防误删。
        menu.Items.Add(Mi("从桌面移除", RemoveFromDesktop));
        var deleteFolderItem = Mi("删除抽屉…", DeleteFolder);
        // 用主题令牌而非硬编码红色，深浅色模式下都保持可读的警示色（Theme.DangerForeground 在 Light/Dark 里分别定义）
        deleteFolderItem.SetResourceReference(MenuItem.ForegroundProperty, "Theme.DangerForeground");
        menu.Items.Add(deleteFolderItem);
        return menu;
    }

    private ContextMenu BuildItemMenu(ItemEntry entry)
    {
        var selected = SelectedEntries();
        var single = selected.Count == 1;
        var menu = new ContextMenu();
        menu.Items.Add(Mi("打开", () => OpenItems(selected)));
        if (single && !entry.IsUrl)
        {
            menu.Items.Add(Mi("打开文件所在位置", () => ShowInExplorer(entry)));
        }
        menu.Items.Add(new Separator());
        if (single)
        {
            menu.Items.Add(Mi("重命名…", () => RenameItem(entry), "F2"));
        }
        menu.Items.Add(Mi(selected.Count > 1 ? $"删除 {selected.Count} 项" : "删除", () => DeleteItems(selected), "Del"));
        menu.Items.Add(new Separator());
        if (single)
        {
            menu.Items.Add(Mi("属性", () => ShellService.ShowProperties(_hwnd, entry.FullPath)));
        }
        return menu;
    }

    /// Opens all selected items; asks for confirmation first when there are more than 10, to avoid a mis-click popping up a pile of windows.
    private void OpenItems(IReadOnlyList<ItemEntry> items)
    {
        if (items.Count == 0)
        {
            return;
        }
        if (items.Count > 10)
        {
            var answer = MessageBox.Show($"要打开全部 {items.Count} 个选中项吗？", "桌面抽屉",
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK)
            {
                return;
            }
        }
        foreach (var item in items)
        {
            OpenItem(item);
        }
    }

    /// Deletes all selected items together (passes all paths in a single shell operation, so they can be restored from the Recycle Bin).
    private void DeleteItems(IReadOnlyList<ItemEntry> items)
    {
        if (items.Count == 0)
        {
            return;
        }
        var paths = items.Select(i => i.FullPath).ToArray();
        try
        {
            FileOperations.DeleteToRecycleBin(_hwnd, paths);
        }
        catch (Exception ex)
        {
            Log.Error("删除失败", ex);
            MessageBox.Show("删除失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenMenu(ContextMenu menu, UIElement target, PlacementMode placement = PlacementMode.MousePoint)
    {
        menu.PlacementTarget = target;
        menu.Placement = placement;
        menu.Opened += (_, _) => _openMenus++;
        menu.Closed += (_, _) => _openMenus--;
        menu.IsOpen = true;
    }

    private void Chrome_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }
        OpenMenu(BuildFolderMenu(), Chrome);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox)
        {
            return;
        }
        // 待办视图的按键走自己的处理（Delete / Enter / F2 / Ctrl+Z / Alt+↑↓ / Esc）
        if (IsTodoView)
        {
            TodoPreviewKeyDown(e);
            return;
        }
        var selected = SelectedEntries();
        // 多选时 F2 / 重命名只对唯一的选中项生效
        ItemEntry? single = selected.Count == 1 ? selected[0] : null;
        switch (e.Key)
        {
            case Key.F2 when single != null:
                RenameItem(single);
                e.Handled = true;
                break;
            case Key.F2:
                RenameFolder();
                e.Handled = true;
                break;
            case Key.Delete when selected.Count > 0:
                DeleteItems(selected);
                e.Handled = true;
                break;
            case Key.Enter when selected.Count > 0:
                OpenItems(selected);
                e.Handled = true;
                break;
            case Key.A when Keyboard.Modifiers == ModifierKeys.Control:
                ItemList.SelectAll();
                e.Handled = true;
                break;
            case Key.V when Keyboard.Modifiers == ModifierKeys.Control:
                Paste();
                e.Handled = true;
                break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                CopySelection();
                e.Handled = true;
                break;
            case Key.X when Keyboard.Modifiers == ModifierKeys.Control:
                CutSelection();
                e.Handled = true;
                break;
            case Key.Escape:
                EndBand(releaseCapture: true);
                ItemList.SelectedItems.Clear();
                _cutPaths.Clear();
                ApplyCutMarks();
                break;
        }
    }

    #endregion

    #region 拖放目标

    private static string[]? GetDragPaths(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return null;
        }
        return e.Data.GetData(DataFormats.FileDrop) as string[];
    }

    private static string? GetDragUrl(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.UnicodeText))
        {
            return null;
        }
        var text = e.Data.GetData(DataFormats.UnicodeText) as string;
        if (text != null && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return text.Trim();
        }
        return null;
    }

    private DropAction ResolveDropAction(DragEventArgs e)
    {
        var keys = e.KeyStates;
        const DragDropKeyStates ctrl = DragDropKeyStates.ControlKey;
        const DragDropKeyStates shift = DragDropKeyStates.ShiftKey;
        if ((keys & ctrl) != 0 && (keys & shift) != 0)
        {
            return DropAction.Link;
        }
        if ((keys & ctrl) != 0)
        {
            return DropAction.Copy;
        }
        if ((keys & shift) != 0)
        {
            return DropAction.Move;
        }
        return DropInAction;
    }

    /// Restricts the desired action to the effects allowed by the data source: uses the desired effect if it is allowed (Ask counts as Copy),
    /// otherwise takes the first allowed one in the order Copy -> Move -> Link; returns None if none are allowed,
    /// so that when the data source allows only one effect the target goes along with it.
    private static DragDropEffects EffectFor(DragDropEffects allowed, DropAction action)
    {
        bool Has(DragDropEffects effect) => (allowed & effect) != 0;
        var want = action switch
        {
            DropAction.Link => DragDropEffects.Link,
            DropAction.Move => DragDropEffects.Move,
            _ => DragDropEffects.Copy,
        };
        if (Has(want))
        {
            return want;
        }
        return Has(DragDropEffects.Copy) ? DragDropEffects.Copy
             : Has(DragDropEffects.Move) ? DragDropEffects.Move
             : Has(DragDropEffects.Link) ? DragDropEffects.Link
             : DragDropEffects.None;
    }

    private void UpdateDragFeedback(DragEventArgs e)
    {
        var paths = GetDragPaths(e);
        var (folder, refused) = paths is { Length: > 0 } ? ResolveDropFolder(paths, e) : (null, false);
        if (refused)
        {
            // 目标是被拖条目自己或其后代：拒绝落放，提示与高亮一并收起
            e.Effects = DragDropEffects.None;
            DropCell.Visibility = Visibility.Collapsed;
            DropHint.Visibility = Visibility.Collapsed;
            return;
        }
        var action = ResolveDropAction(e);
        e.Effects = EffectFor(e.AllowedEffects, action);
        if (folder != null)
        {
            // 外部拖拽悬在子文件夹条目上：落点跟着变成该文件夹（与资源管理器一致），高亮其所在格 / 行
            ShowDropHighlight(folder);
        }
        else
        {
            DropCell.Visibility = Visibility.Collapsed;
        }
        var targetName = folder?.DisplayName ?? _cfg.Name;
        DropHintText.Text = action switch
        {
            DropAction.Move => $"移动到「{targetName}」",
            DropAction.Copy => $"复制到「{targetName}」",
            DropAction.Ask => folder != null ? $"松开鼠标后选择放入「{targetName}」的操作" : "松开鼠标后选择操作",
            _ => $"在「{targetName}」中创建快捷方式",
        };
        DropHint.Visibility = Visibility.Visible;
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        // 待办视图不接受拖放：文件落进目录也看不见，容易被误以为成功
        if (IsTodoView)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (_draggingOut)
        {
            UpdateSelfDragOver(e);
        }
        else if (!Directory.Exists(_cfg.Directory) || (GetDragPaths(e) == null && GetDragUrl(e) == null))
        {
            e.Effects = DragDropEffects.None;
        }
        else
        {
            _oleDragOver = true;
            UpdateDragFeedback(e);
        }
        e.Handled = true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        // 待办视图不接受拖放：文件落进目录也看不见，容易被误以为成功
        if (IsTodoView)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (_draggingOut)
        {
            UpdateSelfDragOver(e);
        }
        else if (!_oleDragOver)
        {
            e.Effects = DragDropEffects.None;
        }
        else
        {
            UpdateDragFeedback(e);
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _oleDragOver = false;
        DropHint.Visibility = Visibility.Collapsed;
        DropCell.Visibility = Visibility.Collapsed;
    }

    /// While the panel's own icons are dragged over the panel itself: hovering a subfolder entry means "move into
    /// that folder" (Explorer behavior, the folder's cell is highlighted), hovering any other grid cell means a
    /// rearrange (not with auto-arrange on); everywhere else the drop is refused.
    private void UpdateSelfDragOver(DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        DropCell.Visibility = Visibility.Collapsed;
        if (GetDragPaths(e) is not { Length: > 0 } paths)
        {
            return;
        }
        var (folder, refused) = ResolveDropFolder(paths, e);
        if (folder != null)
        {
            if (!refused)
            {
                // 悬在子文件夹条目上 = 准备移入（与资源管理器一致）：高亮该文件夹所在的格 / 行
                e.Effects = SelfDropEffects(e);
                ShowDropHighlight(folder);
            }
            // 目标是被拖条目自己或其后代文件夹：不接受落放，也不当作重排
            return;
        }
        // 列表视图：空白处悬停 = 准备重排（画插入线）；图标视图靠格子
        if (IsListView)
        {
            if (ListDropIndex(e) is { } index)
            {
                e.Effects = EffectFor(e.AllowedEffects, DropAction.Move);
                ShowDropIndex(index);
            }
            return;
        }
        if (_cfg.AutoArrange || CellUnder(e) is not { } cell)
        {
            return;
        }
        e.Effects = EffectFor(e.AllowedEffects, DropAction.Move);
        ShowDropCell(cell.Col, cell.Row);
    }

    /// The subfolder entry under the cursor during a drag over the item area — the panel's own drag-out coming back,
    /// or an external drag-in — or (null, false) when nothing / no folder is under the cursor.
    /// refused = the target folder is one of the dragged items or sits inside one (nothing can be dropped there).
    private (ItemEntry? Folder, bool Refused) ResolveDropFolder(string[] dragged, DragEventArgs e)
    {
        if (ItemUnderDrag(e) is not { IsDirectory: true } folder)
        {
            return (null, false);
        }
        return (folder, DropsIntoDraggedItems(dragged, folder.FullPath));
    }

    /// The entry under the cursor during a drag: the row under the pointer in list view, the occupant of the
    /// grid cell under the pointer in icon view, or null when blank / outside the item area.
    private ItemEntry? ItemUnderDrag(DragEventArgs e)
    {
        if (IsListView)
        {
            var local = e.GetPosition(ItemList);
            if (local.X < 0 || local.Y < 0 || local.X >= ItemList.ActualWidth || local.Y >= ItemList.ActualHeight)
            {
                return null;
            }
            return ItemAt(ItemList.InputHitTest(local) as DependencyObject);
        }
        return CellUnder(e) is { } cell ? ItemAtCell(cell.Col, cell.Row) : null;
    }

    /// The entry whose icon currently sits on this grid cell (cells are assigned by the layout), or null when blank.
    private ItemEntry? ItemAtCell(int col, int row) =>
        _items.FirstOrDefault(i => i.Col == col && i.Row == row);

    /// 移入子文件夹的动作：无修饰键 = 移动（同一抽屉内），Ctrl = 复制，Shift = 移动，Ctrl+Shift = 快捷方式。
    /// 与外部拖入不同，这里不套用"拖入动作"设置——抽屉内部整理不弹选择菜单。
    private static DropAction ResolveSelfDropAction(DragEventArgs e)
    {
        var keys = e.KeyStates;
        const DragDropKeyStates ctrl = DragDropKeyStates.ControlKey;
        const DragDropKeyStates shift = DragDropKeyStates.ShiftKey;
        if ((keys & ctrl) != 0 && (keys & shift) != 0)
        {
            return DropAction.Link;
        }
        if ((keys & ctrl) != 0)
        {
            return DropAction.Copy;
        }
        return DropAction.Move;
    }

    /// Effects reported back for a self-drop: both ends are this panel, so the drag source's allowed effects
    /// ("拖出即快捷方式" only unlocks Link) do not apply — a drop inside the drawer is always organizing, not dragging out.
    private static DragDropEffects SelfDropEffects(DragEventArgs e) =>
        ResolveSelfDropAction(e) switch
        {
            DropAction.Link => DragDropEffects.Link,
            DropAction.Copy => DragDropEffects.Copy,
            _ => DragDropEffects.Move,
        };

    /// A folder cannot receive a drop when it is one of the dragged items or sits inside one of the dragged folders.
    private static bool DropsIntoDraggedItems(string[] dragged, string targetDir)
    {
        foreach (var path in dragged)
        {
            var dirWithSep = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
            if (string.Equals(path, targetDir, StringComparison.OrdinalIgnoreCase)
                || targetDir.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// The grid cell under the cursor during a drag, or null when the cursor is outside the icon area.
    private (int Col, int Row)? CellUnder(DragEventArgs e)
    {
        var grid = IconGridPanel;
        if (grid == null)
        {
            return null;
        }
        var local = e.GetPosition(ItemList);
        if (local.X < 0 || local.Y < 0 || local.X >= ItemList.ActualWidth || local.Y >= ItemList.ActualHeight)
        {
            return null;
        }
        // 列表滚动过，格子坐标要按内容坐标算；格子横向拉伸铺满视口，按实际格宽换算
        var p = e.GetPosition(grid);
        var col = Math.Clamp((int)(p.X / grid.ActualCellWidth), 0, grid.Columns - 1);
        return (col, Math.Max(0, (int)(p.Y / TileHeight)));
    }

    /// Draws the highlight over a grid cell (BandLayer shares the icon area's coordinates but does not scroll).
    private void ShowDropCell(int col, int row)
    {
        var viewer = _listScroll ??= FindScrollViewer(ItemList);
        var cellWidth = IconGridPanel?.ActualCellWidth ?? TileWidth;
        Canvas.SetLeft(DropCell, col * cellWidth);
        Canvas.SetTop(DropCell, row * TileHeight - (viewer?.VerticalOffset ?? 0));
        DropCell.Width = cellWidth;
        DropCell.Height = TileHeight;
        DropCell.Visibility = Visibility.Visible;
    }

    /// Draws the drop highlight over the entry a drop would land on: its row in list view, its cell in icon view.
    private void ShowDropHighlight(ItemEntry folder)
    {
        if (IsListView)
        {
            ShowDropRow(folder);
        }
        else
        {
            ShowDropCell(folder.Col, folder.Row);
        }
    }

    /// Draws the highlight over a list row; the container's position already includes the scroll offset.
    private void ShowDropRow(ItemEntry entry)
    {
        if (ItemList.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem container || container.RenderSize.Height <= 0)
        {
            DropCell.Visibility = Visibility.Collapsed;
            return;
        }
        var topLeft = container.TranslatePoint(new Point(0, 0), BandLayer);
        Canvas.SetLeft(DropCell, 0);
        Canvas.SetTop(DropCell, topLeft.Y);
        DropCell.Width = Math.Max(0, BandLayer.ActualWidth);
        DropCell.Height = container.RenderSize.Height;
        DropCell.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- 悬浮滚动条的自动隐藏

    /// The overlay scrollbar is transparent and untouchable until the list scrolls; it fades out again after ~1s idle (see FloatingScrollbar).
    private void ItemList_Loaded(object sender, RoutedEventArgs e) => _itemScrollbar.Attach(FindScrollViewer(ItemList));

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _oleDragOver = false;
        DropHint.Visibility = Visibility.Collapsed;
        DropCell.Visibility = Visibility.Collapsed;
        e.Handled = true;
        try
        {
            var paths = GetDragPaths(e);
            if (_draggingOut)
            {
                // 自己的条目落回自己面板：悬在子文件夹条目上 = 移入该文件夹（与资源管理器一致），
                // 其它格子 = 只调整图标位置，不做文件操作。两种落放都由本面板自己完成，绝不能走下面的外部
                // 落放；记下标记：DoDragDrop 返回 Move 之后，"补全移动"那一步会把原文件送进回收站，必须跳过
                if (paths is { Length: > 0 })
                {
                    var (folder, refused) = ResolveDropFolder(paths, e);
                    if (folder != null)
                    {
                        if (!refused)
                        {
                            var action = ResolveSelfDropAction(e);
                            e.Effects = SelfDropEffects(e);
                            PerformDropAction(action, paths, null, folder.FullPath);
                            _selfDropHandled = true;
                        }
                        // 移进被拖条目自己/其后代文件夹：什么都不做
                        return;
                    }
                    if (IsListView)
                    {
                        if (ListDropIndex(e) is { } index)
                        {
                            e.Effects = EffectFor(e.AllowedEffects, DropAction.Move);
                            _selfDropHandled = true;
                            ReorderList(paths, index);
                        }
                        return;
                    }
                    if (!_cfg.AutoArrange && CellUnder(e) is { } cell)
                    {
                        e.Effects = EffectFor(e.AllowedEffects, DropAction.Move);
                        _selfDropHandled = true;
                        // 多选重排以按下的图标为锚点：它落在目标格，其余按原相对位置平移
                        Layout.MoveTo(paths.Select(p => Path.GetFileName(p) ?? p).ToArray(), _dragAnchor, cell.Col, cell.Row);
                        IconGridPanel?.InvalidateMeasure();
                    }
                }
                return;
            }
            if (paths is { Length: > 0 })
            {
                // 悬在子文件夹图标上松手 = 落进该子文件夹（与资源管理器一致）；
                // 目标是被拖条目自己或其后代文件夹则拒绝整个落放
                var (folder, refused) = ResolveDropFolder(paths, e);
                if (refused)
                {
                    e.Effects = DragDropEffects.None;
                    return;
                }
                var action = ResolveDropAction(e);
                // 把真实执行的动作报告给拖出方：它靠返回值判断要不要清理原件，
                // 不设置的话会拿到整个 AllowedEffects，复制会被误判成移动
                e.Effects = EffectFor(e.AllowedEffects, action);
                if (action == DropAction.Ask)
                {
                    // OLE 拖放的 Drop 事件里不能弹菜单（鼠标还被拖着），延后到消息循环空闲时再问
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ShowDropActionMenu(paths, null, folder?.FullPath)));
                    return;
                }
                PerformDropAction(action, paths, null, folder?.FullPath);
                return;
            }
            var url = GetDragUrl(e);
            if (url != null)
            {
                e.Effects = EffectFor(e.AllowedEffects, DropAction.Link);
                if (DropInAction == DropAction.Ask)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ShowDropActionMenu(Array.Empty<string>(), url)));
                    return;
                }
                ShellService.CreateUrlShortcut(url, _cfg.Directory);
            }
        }
        catch (Exception ex)
        {
            Log.Error("处理拖放失败", ex);
            MessageBox.Show("操作没有完成：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// Actually performs the drag-in action; used both after a menu choice and by the context menu request (stage 5).
    /// targetDir overrides the destination (a subfolder receiving a drop from inside this panel); defaults to the panel root.
    public void PerformDropAction(DropAction action, string[] paths, string? url, string? targetDir = null)
    {
        var dir = targetDir ?? _cfg.Directory;
        try
        {
            if (!string.IsNullOrEmpty(url))
            {
                ShellService.CreateUrlShortcut(url, dir);
                return;
            }
            if (paths.Length == 0)
            {
                return;
            }
            switch (action)
            {
                case DropAction.Link:
                    foreach (var path in paths)
                    {
                        ShellService.CreateShortcut(path, dir);
                    }
                    break;
                case DropAction.Move:
                    FileOperations.Move(_hwnd, paths, dir);
                    break;
                default:
                    FileOperations.Copy(_hwnd, paths, dir);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("执行拖放动作失败", ex);
            MessageBox.Show("操作没有完成：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// The pop-up menu for "Ask": lets the user choose what this drag-in does. Also reused by the context menu request (stage 5).
    /// targetDir names a subfolder receiving the drop (aimed at its icon inside the panel); defaults to the panel root.
    public void ShowDropActionMenu(string[] paths, string? url, string? targetDir = null)
    {
        var dir = targetDir ?? _cfg.Directory;
        if (!Directory.Exists(dir))
        {
            return;
        }
        var targetName = targetDir == null
            ? _cfg.Name
            : Path.GetFileName(targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        if (!string.IsNullOrEmpty(url))
        {
            menu.Items.Add(Mi($"在「{targetName}」中创建网页快捷方式", () => PerformDropAction(DropAction.Link, Array.Empty<string>(), url, targetDir)));
        }
        else
        {
            menu.Items.Add(Mi($"移动到「{targetName}」", () => PerformDropAction(DropAction.Move, paths, null, targetDir)));
            menu.Items.Add(Mi($"复制到「{targetName}」", () => PerformDropAction(DropAction.Copy, paths, null, targetDir)));
            menu.Items.Add(Mi($"在「{targetName}」中创建快捷方式", () => PerformDropAction(DropAction.Link, paths, null, targetDir)));
        }
        OpenMenu(menu, ItemList);
    }

    #endregion

    #region 鼠标穿透

    private void ClickThroughTick()
    {
        if (_cfg.Mode != DisplayMode.ClickThrough || _hwnd == IntPtr.Zero)
        {
            return;
        }
        if (_cfg.IsCollapsed)
        {
            // 折叠后的面板本身就是一枚图标，整个可交互
            SetTransparent(false);
            return;
        }
        if (!Native.GetCursorPos(out var pt) || !Native.GetWindowRect(_hwnd, out var r))
        {
            return;
        }
        var inside = pt.X >= r.Left - 1 && pt.X <= r.Right + 1 && pt.Y >= r.Top - 1 && pt.Y <= r.Bottom + 1;
        var passThrough = true;
        if (inside)
        {
            if (_moving || _resizing || _oleDragOver || _draggingOut || _openMenus > 0 || _bandActive)
            {
                passThrough = false;
            }
            else if ((Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) != 0 || (Native.GetAsyncKeyState(Native.VK_RBUTTON) & 0x8000) != 0)
            {
                // 鼠标按着在面板上移动：可能有文件正被拖过，必须保持可接收，否则会落到下面的桌面
                passThrough = false;
            }
            else
            {
                var dip = PointFromScreen(new Point(pt.X, pt.Y));
                // 按住 Ctrl 时不穿透：这样穿透模式下也能按住 Ctrl 从空白处开始框选
                var ctrlHeld = (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0;
                passThrough = !IsInteractiveAt(dip) && !ctrlHeld;
            }
        }
        SetTransparent(passThrough);
        _ctTimer.Interval = inside ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromMilliseconds(100);
    }

    /// Whether a point in window coordinates (DIP) lands on an interactive element: an icon, the title bar, a button, a scrollbar, or a resize handle.
    private bool IsInteractiveAt(Point point)
    {
        var hit = false;
        VisualTreeHelper.HitTest(Root, null, result =>
        {
            if (HasInteractiveAncestor(result.VisualHit))
            {
                hit = true;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(point));
        return hit;
    }

    private static readonly string[] EdgeTags = { "NW", "N", "NE", "W", "E", "SW", "S", "SE" };

    private static bool HasInteractiveAncestor(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is ListBoxItem || node is Button || node is ScrollBar || node is Thumb)
            {
                return true;
            }
            if (node is FrameworkElement element)
            {
                var tag = element.Tag as string;
                if (tag == "Interactive" || (tag != null && EdgeTags.Contains(tag)))
                {
                    return true;
                }
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void SetTransparent(bool on)
    {
        if (_transparent == on || _hwnd == IntPtr.Zero)
        {
            return;
        }
        _transparent = on;
        var ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        ex = on ? ex | Native.WS_EX_TRANSPARENT : ex & ~Native.WS_EX_TRANSPARENT;
        var addedLayered = false;
        if (on && RenderCompat.SoftwareRendering && (ex & Native.WS_EX_LAYERED) == 0)
        {
            // 兼容模式窗口不是分层窗口，WS_EX_TRANSPARENT 只对本线程窗口生效，穿透会失效；
            // 补 WS_EX_LAYERED 并把 alpha 设为 255（保持完全不透明，不进入逐帧软绘的分层合成路径）
            ex |= Native.WS_EX_LAYERED;
            addedLayered = true;
            _forceLayered = true;
        }
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, ex);
        if (addedLayered)
        {
            Native.SetLayeredWindowAttributes(_hwnd, 0, 255, Native.LWA_ALPHA);
        }
        Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }

    // 兼容模式：穿透开启过一次后置位，StyleGuard 据此在原生子类过程里保住 WS_EX_LAYERED
    private bool _forceLayered;
    private Native.WndProcDelegate? _styleGuardProc; // 防委托被 GC 回收
    private IntPtr _origWndProc;

    /// 兼容模式（软渲染）：原生子类化窗口过程。WPF 的 HwndTarget 处理 WM_STYLECHANGING 时会把
    /// WS_EX_LAYERED 清掉（注释原话 "prevents an external program from making us system-layered"），
    /// 而兼容模式的鼠标穿透必须靠 LAYERED 才能跨进程生效；这里拦下该消息不转发给 WPF，
    /// 自己把 LAYERED 位写回。其余消息全部原样转给 WPF。
    private void InstallStyleGuard()
    {
        if (!RenderCompat.SoftwareRendering || _hwnd == IntPtr.Zero || _styleGuardProc != null)
        {
            return;
        }
        _origWndProc = new IntPtr(Native.GetWindowLongPtr(_hwnd, Native.GWLP_WNDPROC));
        _styleGuardProc = (h, m, w, l) =>
        {
            if (m == Native.WM_STYLECHANGING)
            {
                if (w == new IntPtr(Native.GWL_EXSTYLE) && _forceLayered)
                {
                    var ss = Marshal.PtrToStructure<Native.STYLESTRUCT>(l);
                    ss.StyleNew |= (uint)Native.WS_EX_LAYERED;
                    Marshal.StructureToPtr(ss, l, false);
                }
                return IntPtr.Zero;
            }
            return Native.CallWindowProc(_origWndProc, h, m, w, l);
        };
        var ptr = Marshal.GetFunctionPointerForDelegate(_styleGuardProc);
        Native.SetWindowLongPtr(_hwnd, Native.GWLP_WNDPROC, ptr);
    }

    #endregion
}
