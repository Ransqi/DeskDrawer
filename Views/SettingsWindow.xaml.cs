using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using DeskDrawer.Models;
using DeskDrawer.Services;
using Microsoft.Win32;

namespace DeskDrawer.Views;

public partial class SettingsWindow : Window
{
    private static readonly int[] IconSizes = { 32, 48, 96, 256 };
    private bool _loading = true;

    public SettingsWindow()
    {
        InitializeComponent();
        // 居中到光标所在的显示器：用户从托盘或哪个屏幕唤出设置，窗口就出现在哪里。
        // 宽高是 XAML 固定值，可以在 Show 之前就定位，避免先在默认位置闪一下再跳过来
        DialogPlacement.CenterOnBeforeShow(this, DialogPlacement.CursorPoint());
        WindowTheme.ApplyTitleBar(this);
        TxtConfigPath.Text = App.Host.Config.ConfigPath;
        // 页脚版本号运行时读程序集版本（csproj 的 Version），发版不用再手改 XAML
        var version = typeof(SettingsWindow).Assembly.GetName().Version!;
        TxtVersion.Text = $"桌面抽屉 v{version.Major}.{version.Minor}.{version.Build}";
        LoadValues();
        RefreshList();
        _loading = false;
        // 小屏幕适配：默认高度放不下时把窗口压进工作区，底部按钮仍要完整可见
        Loaded += (_, _) => ClampHeightToWorkArea();
    }

    private static AppSettings Settings => App.Host.Settings;

    /// <summary>
    /// 窗口高度超过所在显示器工作区时向下压：列表是唯一的可伸缩区域，会自动吸收差值；
    /// 只有屏幕小到连「固定内容 + 列表保底值」都放不下时，按钮才可能被挤出可视区。
    /// </summary>
    private void ClampHeightToWorkArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var rect))
        {
            return;
        }
        var center = new Native.POINT((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        var monitor = Native.MonitorFromPoint(center, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref info))
        {
            return;
        }
        // 工作区是物理像素，换算成 WPF 的设备无关单位
        var scale = ScreenHelper.GetScale(center);
        var maxOuter = (info.rcWork.Bottom - info.rcWork.Top) / scale;
        // 按钮完整可见所需的最小外框高度 = 当前窗口总高 - 列表实际高 + 列表保底高（外边距在算式两边相消）
        var outerFloor = ActualHeight - FolderList.ActualHeight + FolderList.MinHeight;
        var target = Math.Max(Math.Min(Height, maxOuter), Math.Min(outerFloor, maxOuter));
        if (target < Height)
        {
            Height = target;
            // 同步下调 MinHeight，避免最小值把窗口重新顶出工作区
            MinHeight = Math.Min(MinHeight, target);
        }
    }

    private void LoadValues()
    {
        ChkStartup.IsChecked = Settings.RunAtStartup;
        CmbTheme.ItemsSource = new[] { "跟随系统", "浅色", "深色" };
        CmbTheme.SelectedIndex = (int)Settings.Theme;
        CmbDrop.ItemsSource = new[] { "移动", "复制", "创建快捷方式", "每次询问" };
        CmbDrop.SelectedIndex = (int)Settings.DefaultDropAction;
        CmbDragOut.ItemsSource = new[] { "移动", "复制", "创建快捷方式" };
        CmbDragOut.SelectedIndex = (int)Settings.DefaultDragOutAction;
        TxtDefaultRoot.Text = Settings.DefaultRoot;
        CmbMode.ItemsSource = new[] { "悬浮遮挡", "鼠标穿透" };
        CmbMode.SelectedIndex = (int)Settings.DefaultDisplayMode;
        CmbIcon.ItemsSource = new[] { "小（32px）", "中（48px）", "大（96px）", "特大（256px）" };
        var iconIndex = Array.IndexOf(IconSizes, Settings.DefaultIconSize);
        CmbIcon.SelectedIndex = iconIndex < 0 ? 1 : iconIndex;
        ChkContextMenu.IsChecked = Settings.AddToContextMenu;
        ChkHidden.IsChecked = Settings.ShowHiddenFiles;
        ChkSnap.IsChecked = Settings.SnapAlign;
    }

    /// Refreshes the folder list (called after a folder is created, removed, or has its settings changed elsewhere).
    public void RefreshList()
    {
        FolderList.ItemsSource = null;
        FolderList.ItemsSource = App.Host.Config.Config.Folders.ToList();
    }

    /// The theme changed while the settings window is open (switched by the user or by the system); refreshes the dynamic parts other than the colors shown by the list.
    public void OnThemeChanged() => RefreshList();

    // 设置窗口是无模态窗口（Show 而非 ShowDialog），IsCancel 只对模态对话框生效，
    // 所以必须显式调用 Close()
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ChkStartup_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var enabled = ChkStartup.IsChecked == true;
        AutoStartService.Set(enabled);
        Settings.RunAtStartup = enabled;
        App.Host.Save();
    }

    private void CmbTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbTheme.SelectedIndex < 0)
        {
            return;
        }
        Settings.Theme = (AppTheme)CmbTheme.SelectedIndex;
        ThemeService.Apply(Settings.Theme);
        App.Host.Save();
    }

    private void ChkContextMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        Settings.AddToContextMenu = ChkContextMenu.IsChecked == true;
        App.Host.ApplyContextMenuSetting();
        App.Host.Save();
    }

    private void TxtDefaultRoot_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var path = TxtDefaultRoot.Text.Trim();
        if (!Path.IsPathRooted(path))
        {
            TxtDefaultRoot.Text = Settings.DefaultRoot;
            return;
        }
        Settings.DefaultRoot = path;
        App.Host.Save();
    }

    private void BrowseRoot_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择默认目录" };
        if (Directory.Exists(Settings.DefaultRoot))
        {
            dialog.InitialDirectory = Settings.DefaultRoot;
        }
        if (dialog.ShowDialog(this) == true)
        {
            TxtDefaultRoot.Text = dialog.FolderName;
            Settings.DefaultRoot = dialog.FolderName;
            App.Host.Save();
        }
    }

    private void CmbDrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbDrop.SelectedIndex < 0)
        {
            return;
        }
        Settings.DefaultDropAction = (DropAction)CmbDrop.SelectedIndex;
        App.Host.Save();
    }

    private void CmbDragOut_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbDragOut.SelectedIndex < 0)
        {
            return;
        }
        Settings.DefaultDragOutAction = (DropAction)CmbDragOut.SelectedIndex;
        App.Host.Save();
    }

    private void CmbMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbMode.SelectedIndex < 0)
        {
            return;
        }
        Settings.DefaultDisplayMode = (DisplayMode)CmbMode.SelectedIndex;
        App.Host.Save();
    }

    private void CmbIcon_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbIcon.SelectedIndex < 0)
        {
            return;
        }
        Settings.DefaultIconSize = IconSizes[CmbIcon.SelectedIndex];
        App.Host.Save();
    }

    private void ChkHidden_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        Settings.ShowHiddenFiles = ChkHidden.IsChecked == true;
        App.Host.Save();
        foreach (var window in App.Host.Folders)
        {
            window.ReloadItems();
        }
    }

    private void ChkSnap_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        Settings.SnapAlign = ChkSnap.IsChecked == true;
        App.Host.Save();
    }

    private FolderConfig? SelectedFolder => FolderList.SelectedItem as FolderConfig;

    private void FolderList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 只响应行内双击；点在空白处时 DataContext 不是文件夹配置
        if (((FrameworkElement)e.OriginalSource).DataContext is FolderConfig cfg)
        {
            ShellService.OpenFolder(cfg.Directory);
        }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        App.Host.NewFolderDialog();
        RefreshList();
    }

    private void NewTodo_Click(object sender, RoutedEventArgs e)
    {
        App.Host.NewTodoDialog();
        RefreshList();
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        var cfg = SelectedFolder;
        var dialog = cfg == null ? null : FolderEditDialog.ShowEdit(cfg, DialogPlacement.CursorPoint());
        if (dialog == null)
        {
            return;
        }
        if (App.Host.ApplyFolderEdit(cfg!, dialog.FolderName, dialog.DirectoryPath))
        {
            RefreshList();
        }
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFolder is { } cfg)
        {
            App.Host.Find(cfg)?.Flash();
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var cfg = SelectedFolder;
        if (cfg == null)
        {
            return;
        }
        var answer = MessageBox.Show(this,
            $"从桌面移除「{cfg.Name}」？\n\n只是移除面板，目录里的文件会原样保留。",
            "桌面抽屉", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }
        App.Host.RemoveFolder(cfg);
        RefreshList();
    }

    private void OpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(App.Host.Config.DataDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("打开配置目录失败", ex);
        }
    }
}
