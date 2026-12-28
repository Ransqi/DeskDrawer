using System;
using System.Collections.Generic;

namespace DeskDrawer.Models;

/// Display mode of a panel.
public enum DisplayMode
{
    /// Floating overlay: the panel blocks mouse operations on the desktop underneath.
    Normal,

    /// Click-through: the panel stays visible, but its blank areas do not intercept the mouse, so clicks land on the desktop.
    ClickThrough,
}

/// The action performed when files are dragged into a panel; Ask = ask every time, used for drag-in only.
/// Placed last so that the "combo box index = enum value" mapping in the settings window stays unchanged.
public enum DropAction
{
    Move,
    Copy,
    Link,
    Ask,
}

/// UI theme.
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// How the entries of a panel are laid out.
public enum ViewMode
{
    /// Icon grid; icons sit on cells that can be rearranged by dragging.
    Icon,

    /// Compact single-column list in name order, like Explorer's list view.
    List,

    /// To-do checklist kept in "待办.md" inside the panel's directory; the directory's files are not shown.
    Todo,
}

/// How list view orders its entries; Custom keeps the order after dragging rows around.
public enum ListSortKind
{
    Name,
    Modified,
    Custom,
}

/// A grid cell that an icon occupies in a panel (0-based column and row).
public sealed class IconCell
{
    public int Col { get; set; }

    public int Row { get; set; }
}

public sealed class FolderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "新建文件夹";

    /// The real directory bound behind the panel.
    public string Directory { get; set; } = "";

    // 以下均为物理像素坐标，避免混合 DPI 下 WPF 的坐标换算问题
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public bool IsCollapsed { get; set; }
    public DisplayMode Mode { get; set; } = DisplayMode.Normal;
    public ViewMode ViewMode { get; set; } = ViewMode.Icon;
    public int IconSize { get; set; } = 48;

    /// Background opacity, 0.3 ~ 1.0.
    public double Opacity { get; set; } = 0.85;

    /// Drag-in action for this folder; null = fall back to the global default.
    public DropAction? DropInAction { get; set; }

    /// Drag-out action for this folder; null = fall back to the global default (Ask is not supported).
    public DropAction? DragOutAction { get; set; }

    /// Whether icons are auto-arranged in sorted order. Off (the default) = icons stay on the cells they were dragged to.
    public bool AutoArrange { get; set; }

    /// Cells of the icons in the panel, keyed by file name. Icons without an entry take the first free cell.
    public Dictionary<string, IconCell>? IconPositions { get; set; }

    /// Sort order of list view; Custom uses ListOrder.
    public ListSortKind ListSort { get; set; } = ListSortKind.Name;

    /// Sort direction of list view; Name defaults to ascending, Modified to descending (set when the kind changes).
    public bool ListAscending { get; set; } = true;

    /// Custom list order, keyed by file name in display sequence. Names missing here (new files) are appended in name order.
    public List<string>? ListOrder { get; set; }

    /// Whether completed to-dos are hidden while the panel is in the to-do view (ViewMode.Todo).
    public bool HideDoneTodos { get; set; }

    public string ModeText => Mode == DisplayMode.ClickThrough ? "鼠标穿透" : "悬浮遮挡";

    /// Display text of the view mode for the settings list.
    public string ViewModeText => ViewMode switch
    {
        ViewMode.List => "列表",
        ViewMode.Todo => "待办",
        _ => "图标",
    };
}

public sealed class AppSettings
{
    public bool RunAtStartup { get; set; } = true;

    /// Where the directory is placed by default when a new folder is created.
    public string DefaultRoot { get; set; } = "";

    public DropAction DefaultDropAction { get; set; } = DropAction.Move;     // 拖入默认（字段名保留，兼容旧配置）
    public DropAction DefaultDragOutAction { get; set; } = DropAction.Copy;  // 拖出默认
    public DisplayMode DefaultDisplayMode { get; set; } = DisplayMode.Normal;
    public int DefaultIconSize { get; set; } = 48;
    public bool ShowHiddenFiles { get; set; }
    public bool PanelsVisible { get; set; } = true;

    /// Whether panels snap to the edges and center lines of other panels while dragging or resizing (hold Alt to bypass).
    public bool SnapAlign { get; set; } = true;

    /// UI theme: follow system / light / dark.
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// Adds a "DeskDrawer" submenu to the context menus of files, folders, and the blank desktop area.
    public bool AddToContextMenu { get; set; }

    /// Creates a sample folder and shows a balloon tip on first run.
    public bool FirstRunDone { get; set; }
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<FolderConfig> Folders { get; set; } = new();
}
