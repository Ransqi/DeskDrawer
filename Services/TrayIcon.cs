using System;
using System.Windows;
using WinForms = System.Windows.Forms;

namespace DeskDrawer.Services;

/// 托盘图标与右键菜单。
public sealed class TrayIcon : IDisposable
{
    private const string TipText = "桌面抽屉";
    private readonly WinForms.NotifyIcon _notifyIcon;

    public TrayIcon(AppHost host)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("新建文件夹…", null, (_, _) => host.NewFolderDialog());
        menu.Items.Add("显示 / 隐藏全部面板", null, (_, _) => host.TogglePanels());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("设置…", null, (_, _) => host.ShowSettings());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Application.Current.Shutdown());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = TipText,
            ContextMenuStrip = menu,
            Visible = true,
        };
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
        if (stream != null)
        {
            _notifyIcon.Icon = new System.Drawing.Icon(stream, 32, 32);
        }
        _notifyIcon.DoubleClick += (_, _) => host.ShowSettings();
    }

    public void ShowBalloon(string title, string text)
    {
        _notifyIcon.BalloonTipTitle = title;
        _notifyIcon.BalloonTipText = text;
        _notifyIcon.ShowBalloonTip(6000);
    }

    public void Dispose()
    {
        // 先隐藏再释放，否则托盘里会留下一个“幽灵”图标
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
