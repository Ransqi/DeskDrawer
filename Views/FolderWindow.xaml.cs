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
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskDrawer.Models;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

/// 桌面上的一个文件夹面板。窗口本身无边框、分层透明，停留在桌面层（见 DesktopLayer）。
public partial class FolderWindow : Window, INotifyPropertyChanged
{
    // 与 XAML 保持一致：ListBox 边距 6/0/8/6 加 1px 边框 = 16；标题栏 32 加下边距 6 和上下边框 = 40
    private const double PadWidth = 16;
    private const double PadHeight = 40;
    private const double CollapsedW = 104;
    private const double CollapsedH = 126;
    private static readonly int[] IconSizes = { 32, 48, 64, 96 };
    private static readonly Brush HoverBrush = Frozen("#1FFFFFFF");
    private static readonly Brush AccentBrush = Frozen("#FF7EB2F0");
    private static readonly Brush NormalBorderBrush = Frozen("#30FFFFFF");

    private readonly FolderConfig _cfg;
    private readonly ObservableCollection<ItemEntry> _items = new();
    private readonly DispatcherTimer _ctTimer;
    private IntPtr _hwnd;
    private HwndSource? _source;
    private FolderWatcher? _watcher;
    private int _refreshToken;
    private bool _shown;
    private bool _closed;
    private bool _boundsApplied;
    private uint _taskbarCreatedMsg;

    private bool _moving;
    private bool _resizing;
    private string _edge = "";
    private Native.POINT _startMouse;
    private Native.RECT _startRect;

    private ItemEntry? _dragOutItem;
    private Point _dragOutOrigin;
    private bool _draggingOut;
    private bool _oleDragOver;

    private bool _transparent;
    private int _openMenus;

    public event PropertyChangedEventHandler? PropertyChanged;

    public FolderWindow(FolderConfig cfg)
    {
        _cfg = cfg;
        InitializeComponent();
        DataContext = this;
        _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        _ctTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _ctTimer.Tick += (_, _) => ClickThroughTick();
        ApplyConfig();
        StartWatcher();
    }

    public FolderConfig Config => _cfg;

    public IntPtr Handle => _hwnd;

    public ObservableCollection<ItemEntry> Items => _items;

    public int IconSize => _cfg.IconSize;

    public double TileWidth => _cfg.IconSize + 28;

    public double TileHeight => _cfg.IconSize + 38;

    public double LabelWidth => _cfg.IconSize + 20;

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
        // 先按配置摆好窗口，再挂钩子：这些调用会同步触发 WM_WINDOWPOSCHANGED，
        // 若钩子已就位，会把窗口的默认矩形误写回配置
        Native.MakeToolWindow(_hwnd);
        ApplyBounds();
        _boundsApplied = true;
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
            r = new Native.RECT { Left = _cfg.X, Top = _cfg.Y, Right = _cfg.X + (int)Math.Ceiling(CollapsedW * s), Bottom = _cfg.Y + (int)Math.Ceiling(CollapsedH * s) };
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

    /// 配置变化后刷新外观（名称、图标大小、显示模式、背景透明度、折叠状态）。
    public void ApplyConfig()
    {
        Title = _cfg.Name;
        TitleText.Text = _cfg.Name;
        CollapsedName.Text = _cfg.Name;
        CollapseGlyph.Text = _cfg.IsCollapsed ? "+" : "—";

        var alpha = (byte)Math.Round(255 * Math.Clamp(_cfg.Opacity, 0.3, 1.0));
        var background = new SolidColorBrush(Color.FromArgb(alpha, 0x1C, 0x1C, 0x1C));
        background.Freeze();
        Chrome.Background = background;
        CollapsedView.Background = background;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconSize)));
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
        UpdatePreview();
    }

    /// 在设置里改了名称或目录之后调用。
    public void ReloadFromConfig()
    {
        ApplyConfig();
        StartWatcher();
        RefreshItems();
        ApplyBounds();
    }

    /// 重新读取目录内容（例如“显示隐藏文件”的设置变了）。
    public void ReloadItems() => RefreshItems();

    /// 短暂高亮边框，用来在桌面上找到这个面板。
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
            SetCollapsed(!_cfg.IsCollapsed);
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
        Native.SetWindowPos(_hwnd, IntPtr.Zero, _startRect.Left + (cur.X - _startMouse.X), _startRect.Top + (cur.Y - _startMouse.Y),
            0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void DragSource_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_moving)
        {
            return;
        }
        _moving = false;
        Mouse.Capture(null);
        App.Host.Save();
    }

    private void DragSource_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _moving = false;
        _resizing = false;
    }

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _resizing = true;
        _edge = (string)((FrameworkElement)sender).Tag;
        _startMouse = MousePx(e);
        Native.GetWindowRect(_hwnd, out _startRect);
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

        var (w, h) = SnapSize(Math.Max(1, r.Width), Math.Max(1, r.Height));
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
        Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing)
        {
            return;
        }
        _resizing = false;
        Mouse.Capture(null);
        App.Host.Save();
    }

    /// 把尺寸对齐到整数个图标列/行，拖起来像安卓桌面那样一格一格地“收紧”。
    private (int Width, int Height) SnapSize(int width, int height)
    {
        var s = Scale;
        var cols = Math.Max(1, (int)Math.Round((width - PadWidth * s) / (TileWidth * s)));
        var rows = Math.Max(1, (int)Math.Round((height - PadHeight * s) / (TileHeight * s)));
        // 多留 1px，避免布局取整后最后一列被挤到下一行
        return ((int)Math.Ceiling((PadWidth + cols * TileWidth) * s) + 1,
            (int)Math.Ceiling((PadHeight + rows * TileHeight) * s) + 1);
    }

    private void SetCollapsed(bool collapsed)
    {
        _cfg.IsCollapsed = collapsed;
        ApplyConfig();
        ApplyBounds();
        App.Host.Save();
    }

    private void CollapseButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SetCollapsed(!_cfg.IsCollapsed);
    }

    private void CollapseButton_MouseEnter(object sender, MouseEventArgs e) => CollapseButton.Background = HoverBrush;

    private void CollapseButton_MouseLeave(object sender, MouseEventArgs e) => CollapseButton.Background = Brushes.Transparent;

    /// 面板中心的屏幕坐标，对话框在它所在的显示器上居中。
    private Native.POINT PanelCenter()
    {
        if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var r))
        {
            return new Native.POINT(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }
        return new Native.POINT(_cfg.X + _cfg.Width / 2, _cfg.Y + _cfg.Height / 2);
    }

    /// 鼠标位置换算成物理像素的屏幕坐标，拖动/缩放全程用像素计算，不受 DPI 影响。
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

    private async void RefreshItems()
    {
        if (_closed)
        {
            return;
        }
        var token = ++_refreshToken;
        var dir = _cfg.Directory;
        List<ItemEntry>? fresh;
        try
        {
            fresh = await Task.Run(() => LoadEntries(dir, App.Host.Settings.ShowHiddenFiles));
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

        var selectedPath = (ItemList.SelectedItem as ItemEntry)?.FullPath;
        var old = _items.ToDictionary(i => i.FullPath);
        _items.Clear();
        MissingPanel.Visibility = fresh == null ? Visibility.Visible : Visibility.Collapsed;
        if (fresh == null)
        {
            MissingText.Text = $"目录不存在：{dir}";
        }
        EmptyHint.Visibility = fresh is { Count: 0 } ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in fresh ?? new List<ItemEntry>())
        {
            if (old.TryGetValue(entry.FullPath, out var previous) && previous.LastWriteTick == entry.LastWriteTick)
            {
                entry.Icon = previous.Icon;
            }
            _items.Add(entry);
            if (entry.Icon == null)
            {
                var size = _cfg.IconSize;
                IconService.GetIconAsync(entry.FullPath, entry.LastWriteTick, size, icon =>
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
        UpdatePreview();

        if (selectedPath != null)
        {
            var again = _items.FirstOrDefault(i => i.FullPath == selectedPath);
            if (again != null)
            {
                ItemList.SelectedItem = again;
            }
        }
    }

    /// 枚举目录；目录不存在时返回 null。在后台线程调用。
    private static List<ItemEntry>? LoadEntries(string dir, bool showHidden)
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
                list.Add(new ItemEntry(path, display, (attrs & FileAttributes.Directory) != 0, ext == ".lnk", ext == ".url",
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

    private void UpdatePreview()
    {
        PreviewGrid.Children.Clear();
        var first = _items.Take(4).ToList();
        FolderGlyph.Visibility = first.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in first)
        {
            var image = new Image { Source = entry.Icon, Stretch = Stretch.Uniform, Margin = new Thickness(3) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var cell = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = HoverBrush,
                Margin = new Thickness(3),
                Child = image,
            };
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

    private void ItemList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 && ItemAt(e.OriginalSource as DependencyObject) is { } entry)
        {
            e.Handled = true;
            OpenItem(entry);
        }
    }

    private void ItemList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _dragOutItem = null;

    private void ItemList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragOutItem = null;
            return;
        }
        if (_dragOutItem == null)
        {
            _dragOutItem = ItemAt(e.OriginalSource as DependencyObject);
            _dragOutOrigin = e.GetPosition(this);
            return;
        }
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragOutOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _dragOutOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var entry = _dragOutItem;
        _dragOutItem = null;
        if (entry == null)
        {
            return;
        }
        ItemList.SelectedItem = entry;
        _draggingOut = true;
        DragDropEffects effect;
        try
        {
            effect = DragDrop.DoDragDrop(ItemList, new DataObject(DataFormats.FileDrop, new[] { entry.FullPath }),
                DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        finally
        {
            _draggingOut = false;
        }

        // 资源管理器这类外部目标对来自其它程序的文件只负责“复制”，移动时要由数据源删除原文件。
        // 目标自己已经删掉原文件时（例如另一个面板、回收站）这里什么都不用做。
        // 为防个别目标随意返回 Move，原文件进回收站而不是直接删除。
        if ((effect & DragDropEffects.Move) != 0 && File.Exists(entry.FullPath))
        {
            try
            {
                FileOperations.DeleteToRecycleBin(_hwnd, new[] { entry.FullPath });
            }
            catch (Exception ex)
            {
                Log.Error("移动后清理原文件失败: " + entry.FullPath, ex);
            }
        }
    }

    private void ItemList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource as DependencyObject) is not { } entry)
        {
            return;
        }
        ItemList.SelectedItem = entry;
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
        var extension = Path.GetExtension(entry.FullPath);
        var extensionHidden = !entry.DisplayName.Equals(Path.GetFileName(entry.FullPath), StringComparison.OrdinalIgnoreCase);
        var name = InputDialog.Show("重命名", "新名称：", entry.DisplayName, PanelCenter());
        if (name == null || !ValidateName(name))
        {
            return;
        }
        var newName = name.Trim();
        // 扩展名被隐藏时自动补回，和资源管理器一致
        if (extensionHidden && !Path.HasExtension(newName))
        {
            newName += extension;
        }
        var target = Path.Combine(_cfg.Directory, newName);
        if (string.Equals(target, entry.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (File.Exists(target) || Directory.Exists(target))
        {
            MessageBox.Show("已经存在同名的文件或文件夹。", "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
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
        }
        catch (Exception ex)
        {
            Log.Error("重命名失败: " + entry.FullPath, ex);
            MessageBox.Show("重命名失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteItem(ItemEntry entry)
    {
        try
        {
            FileOperations.DeleteToRecycleBin(_hwnd, new[] { entry.FullPath });
        }
        catch (Exception ex)
        {
            Log.Error("删除失败: " + entry.FullPath, ex);
            MessageBox.Show("删除失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        if (FolderEditDialog.ShowEdit(_cfg, PanelCenter()) != null)
        {
            ReloadFromConfig();
            App.Host.Save();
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
                FileOperations.Move(_hwnd, files, _cfg.Directory);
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

    private ContextMenu BuildFolderMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Mi("在资源管理器中打开", () => ShellService.OpenFolder(_cfg.Directory)));
        menu.Items.Add(Mi("新建子文件夹…", NewSubfolder));
        menu.Items.Add(Mi("粘贴", Paste, "Ctrl+V"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("重命名…", RenameFolder, "F2"));
        menu.Items.Add(Mi("更改目录…", EditFolder));
        menu.Items.Add(new Separator());

        var mode = new MenuItem { Header = "显示模式" };
        mode.Items.Add(CheckMi("悬浮遮挡（拦住下方桌面）", _cfg.Mode == DisplayMode.Normal, () => SetMode(DisplayMode.Normal)));
        mode.Items.Add(CheckMi("鼠标穿透（空白处不拦截）", _cfg.Mode == DisplayMode.ClickThrough, () => SetMode(DisplayMode.ClickThrough)));
        menu.Items.Add(mode);

        var size = new MenuItem { Header = "图标大小" };
        var labels = new Dictionary<int, string> { { 32, "小" }, { 48, "中" }, { 64, "大" }, { 96, "特大" } };
        foreach (var pixels in IconSizes)
        {
            size.Items.Add(CheckMi($"{labels[pixels]}（{pixels}px）", _cfg.IconSize == pixels, () => SetIconSize(pixels)));
        }
        menu.Items.Add(size);

        menu.Items.Add(new Separator());
        menu.Items.Add(Mi(_cfg.IsCollapsed ? "展开" : "折叠", () => SetCollapsed(!_cfg.IsCollapsed)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("设置…", () => App.Host.ShowSettings()));
        menu.Items.Add(Mi("从桌面移除", RemoveFromDesktop));
        return menu;
    }

    private ContextMenu BuildItemMenu(ItemEntry entry)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Mi("打开", () => OpenItem(entry)));
        if (!entry.IsUrl)
        {
            menu.Items.Add(Mi("打开文件所在位置", () => ShowInExplorer(entry)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("重命名…", () => RenameItem(entry), "F2"));
        menu.Items.Add(Mi("删除", () => DeleteItem(entry), "Del"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("属性", () => ShellService.ShowProperties(_hwnd, entry.FullPath)));
        return menu;
    }

    private void OpenMenu(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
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
        var selected = ItemList.SelectedItem as ItemEntry;
        switch (e.Key)
        {
            case Key.F2 when selected != null:
                RenameItem(selected);
                e.Handled = true;
                break;
            case Key.F2:
                RenameFolder();
                e.Handled = true;
                break;
            case Key.Delete when selected != null:
                DeleteItem(selected);
                e.Handled = true;
                break;
            case Key.Enter when selected != null:
                OpenItem(selected);
                e.Handled = true;
                break;
            case Key.V when Keyboard.Modifiers == ModifierKeys.Control:
                Paste();
                e.Handled = true;
                break;
            case Key.Escape:
                ItemList.SelectedItem = null;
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

    private static DropAction ResolveDropAction(DragEventArgs e)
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
        return App.Host.Settings.DefaultDropAction;
    }

    /// 把期望的动作限制在数据源允许的效果范围内。
    private static DragDropEffects EffectFor(DragDropEffects allowed, DropAction action)
    {
        bool Has(DragDropEffects effect) => (allowed & effect) != 0;
        return action switch
        {
            DropAction.Link when Has(DragDropEffects.Link) => DragDropEffects.Link,
            DropAction.Move when Has(DragDropEffects.Move) => DragDropEffects.Move,
            _ => Has(DragDropEffects.Copy) ? DragDropEffects.Copy : Has(DragDropEffects.Move) ? DragDropEffects.Move : DragDropEffects.None,
        };
    }

    private void UpdateDragFeedback(DragEventArgs e)
    {
        var action = ResolveDropAction(e);
        e.Effects = EffectFor(e.AllowedEffects, action);
        DropHintText.Text = action switch
        {
            DropAction.Move => $"移动到「{_cfg.Name}」",
            DropAction.Copy => $"复制到「{_cfg.Name}」",
            _ => $"在「{_cfg.Name}」中创建快捷方式",
        };
        DropHint.Visibility = Visibility.Visible;
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (_draggingOut || !Directory.Exists(_cfg.Directory) || (GetDragPaths(e) == null && GetDragUrl(e) == null))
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
        if (_draggingOut || !_oleDragOver)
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
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _oleDragOver = false;
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        var dir = _cfg.Directory;
        try
        {
            var paths = GetDragPaths(e);
            if (paths is { Length: > 0 })
            {
                var action = ResolveDropAction(e);
                if (action == DropAction.Link)
                {
                    foreach (var path in paths)
                    {
                        ShellService.CreateShortcut(path, dir);
                    }
                }
                else if (action == DropAction.Move)
                {
                    FileOperations.Move(_hwnd, paths, dir);
                }
                else
                {
                    FileOperations.Copy(_hwnd, paths, dir);
                }
                return;
            }
            var url = GetDragUrl(e);
            if (url != null)
            {
                ShellService.CreateUrlShortcut(url, dir);
            }
        }
        catch (Exception ex)
        {
            Log.Error("处理拖放失败", ex);
            MessageBox.Show("操作没有完成：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
            if (_moving || _resizing || _oleDragOver || _draggingOut || _openMenus > 0)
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
                passThrough = !IsInteractiveAt(dip);
            }
        }
        SetTransparent(passThrough);
        _ctTimer.Interval = inside ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromMilliseconds(100);
    }

    /// 窗口坐标（DIP）处是否落在可交互元素上：图标、标题栏、按钮、滚动条、缩放手柄。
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
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, ex);
        Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }

    #endregion
}
