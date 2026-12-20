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

/// 把文件拖进面板时的默认动作。
public enum DropAction
{
    Move,
    Copy,
    Link,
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

    public string ModeText => Mode == DisplayMode.ClickThrough ? "鼠标穿透" : "悬浮遮挡";
}

public sealed class AppSettings
{
    public bool RunAtStartup { get; set; } = true;

    /// 新建文件夹时默认把目录放在哪里。
    public string DefaultRoot { get; set; } = "";

    public DropAction DefaultDropAction { get; set; } = DropAction.Move;
    public DisplayMode DefaultDisplayMode { get; set; } = DisplayMode.Normal;
    public int DefaultIconSize { get; set; } = 48;
    public bool ShowHiddenFiles { get; set; }
    public bool PanelsVisible { get; set; } = true;

    /// 首次运行时创建一个示例文件夹并弹出气泡提示。
    public bool FirstRunDone { get; set; }
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<FolderConfig> Folders { get; set; } = new();
}
