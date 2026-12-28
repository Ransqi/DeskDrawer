using System;
using System.Windows;
using WinForms = System.Windows.Forms;

namespace DeskDrawer.Services;

/// Tray icon and context menu.
public sealed class TrayIcon : IDisposable
{
    private const string TipText = "桌面抽屉";
    private readonly WinForms.NotifyIcon _notifyIcon;

    public TrayIcon(AppHost host)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("新建文件夹…", null, (_, _) => host.NewFolderDialog());
        menu.Items.Add("新建待办…", null, (_, _) => host.NewTodoDialog());
        menu.Items.Add("显示 / 隐藏全部面板", null, (_, _) => host.TogglePanels());

        var contextMenu = new WinForms.ToolStripMenuItem("添加到右键菜单")
        {
            CheckOnClick = true,
            Checked = host.Settings.AddToContextMenu,
            ToolTipText = "在文件、文件夹和桌面空白处的右键菜单里加入「桌面抽屉」",
        };
        contextMenu.Click += (_, _) => host.SetContextMenuEnabled(contextMenu.Checked);
        menu.Items.Add(contextMenu);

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
