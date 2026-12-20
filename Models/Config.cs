using System;
using System.Collections.Generic;

namespace DeskDrawer.Models;

/// 面板的显示模式。
public enum DisplayMode
{
    /// 悬浮遮挡：面板拦住下方桌面的鼠标操作。
    Normal,

    /// 鼠标穿透：面板可见，但空白处不拦截鼠标，点击落到桌面。
    ClickThrough,
}

/// 把文件拖进面板时执行的动作；Ask = 每次询问，只用于拖入。
/// 放在最后：设置窗口里“下拉框下标 = 枚举值”的对应关系保持不变。
public enum DropAction
{
    Move,
    Copy,
    Link,
    Ask,
}

/// 界面主题。
public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed class FolderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "新建文件夹";

    /// 面板背后绑定的真实目录。
    public string Directory { get; set; } = "";

    // 以下均为物理像素坐标，避免混合 DPI 下 WPF 的坐标换算问题
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public bool IsCollapsed { get; set; }
    public DisplayMode Mode { get; set; } = DisplayMode.Normal;
    public int IconSize { get; set; } = 48;

    /// 背景不透明度 0.3 ~ 1.0。
    public double Opacity { get; set; } = 0.85;

    /// 本文件夹的拖入方式；null = 跟随全局默认。
    public DropAction? DropInAction { get; set; }

    /// 本文件夹的拖出方式；null = 跟随全局默认（不支持 Ask）。
    public DropAction? DragOutAction { get; set; }

    public string ModeText => Mode == DisplayMode.ClickThrough ? "鼠标穿透" : "悬浮遮挡";
}

public sealed class AppSettings
{
    public bool RunAtStartup { get; set; } = true;

    /// 新建文件夹时默认把目录放在哪里。
    public string DefaultRoot { get; set; } = "";

    public DropAction DefaultDropAction { get; set; } = DropAction.Move;     // 拖入默认（字段名保留，兼容旧配置）
    public DropAction DefaultDragOutAction { get; set; } = DropAction.Copy;  // 拖出默认
    public DisplayMode DefaultDisplayMode { get; set; } = DisplayMode.Normal;
    public int DefaultIconSize { get; set; } = 48;
    public bool ShowHiddenFiles { get; set; }
    public bool PanelsVisible { get; set; } = true;

    /// 界面主题：跟随系统 / 浅色 / 深色。
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// 在文件、文件夹和桌面空白处的右键菜单里加入“桌面抽屉”子菜单。
    public bool AddToContextMenu { get; set; }

    /// 首次运行时创建一个示例文件夹并弹出气泡提示。
    public bool FirstRunDone { get; set; }
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<FolderConfig> Folders { get; set; } = new();
}
