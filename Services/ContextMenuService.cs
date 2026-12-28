using System;
using System.Collections.Generic;
using DeskDrawer.Models;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// Writes "DeskDrawer" into the File Explorer context menu (everything goes under HKCU; no administrator rights required).
///
/// Four independent roots, so each right-click target gets its own entries:
///   *\shell\DeskDrawer                      -> right-click on a file / desktop icon
///   Directory\shell\DeskDrawer              -> right-click on a folder
///   Directory\Background\shell\DeskDrawer   -> right-click on the blank area inside a folder
///   DesktopBackground\shell\DeskDrawer      -> right-click on the blank area of the desktop
/// Windows merges DesktopBackground and Directory\Background for the desktop and keeps the DesktopBackground
/// verb when the same verb key name exists under both, so the desktop only shows its own entry.
/// The two blank-area roots also get "New folder" / "New to-do" entries for creating panels.
///
/// Cascading submenu layout (the documented pattern, verified on Windows 10):
///   <root>                                   MUIVerb = display text, ExtendedSubCommandsKey = path to itself
///     shell\<verb>\command                   the actual commands, enumerated from here
/// The root key's (Default) value must stay UNSET — writing one (even an empty string) makes Explorer
/// treat the container as a verb without a command and hide the whole entry.
/// Verb key names start with a letter (a_, b_, …) so the submenu lists them in that order.
///
/// Visible directly on Windows 10; on Windows 11's new context menu it only appears after clicking "Show more options", which is a system limitation.
public static class ContextMenuService
{
    private const string ClassesPrefix = @"Software\Classes\";
    private const string FilesKey = @"Software\Classes\*\shell\DeskDrawer";
    private const string FoldersKey = @"Software\Classes\Directory\shell\DeskDrawer";
    private const string FolderBackgroundKey = @"Software\Classes\Directory\Background\shell\DeskDrawer";
    private const string DesktopKey = @"Software\Classes\DesktopBackground\shell\DeskDrawer";

    /// Written by versions up to 1.1.0, when files and folders shared one entry; deleted on upgrade and on uninstall.
    private const string LegacyKey = @"Software\Classes\AllFilesystemObjects\shell\DeskDrawer";

    private static readonly string[] AllKeys = { FilesKey, FoldersKey, FolderBackgroundKey, DesktopKey, LegacyKey };

    /// Signature of what was written last time; the registry is left untouched when it has not changed.
    private static string _signature = "\0init";

    /// The right-click target a root is written for; decides which entries it gets.
    private enum MenuKind
    {
        File,
        Folder,
        FolderBackground,
        Desktop,
    }

    /// When the switch is on, writes/rebuilds all four roots according to the current folders; deletes them when it is off. Failures are only logged.
    public static void Apply(AppSettings settings, IReadOnlyList<FolderConfig> folders, string exePath)
    {
        var signature = ComputeSignature(settings, folders, exePath);
        if (signature == _signature)
        {
            return;
        }
        try
        {
            if (!settings.AddToContextMenu)
            {
                DeleteAllRoots();
            }
            else
            {
                // 旧版本留下的键一并清掉
                DeleteTree(LegacyKey);
                WriteRoot(FilesKey, exePath, settings, folders, MenuKind.File);
                WriteRoot(FoldersKey, exePath, settings, folders, MenuKind.Folder);
                WriteRoot(FolderBackgroundKey, exePath, settings, folders, MenuKind.FolderBackground);
                WriteRoot(DesktopKey, exePath, settings, folders, MenuKind.Desktop);
            }
            _signature = signature;
        }
        catch (Exception ex)
        {
            Log.Error("更新右键菜单失败", ex);
        }
    }

    /// Uninstall cleanup: deletes all roots (including the legacy one) and touches nothing else in the registry.
    public static void Remove()
    {
        try
        {
            DeleteAllRoots();
            _signature = "removed";
        }
        catch (Exception ex)
        {
            Log.Error("清理右键菜单失败", ex);
        }
    }

    private static string ComputeSignature(AppSettings settings, IReadOnlyList<FolderConfig> folders, string exePath)
    {
        var parts = new List<string> { settings.AddToContextMenu ? "on" : "off", exePath };
        foreach (var folder in folders)
        {
            parts.Add($"{folder.Id}|{folder.Name}|{folder.ViewMode}|{folder.DropInAction ?? settings.DefaultDropAction}");
        }
        return string.Join("\n", parts);
    }

    private static void DeleteAllRoots()
    {
        foreach (var path in AllKeys)
        {
            DeleteTree(path);
        }
    }

    private static void DeleteTree(string path)
    {
        // 不存在就算了
        Registry.CurrentUser.DeleteSubKeyTree(path, false);
    }

    private static void WriteRoot(string rootPath, string exePath, AppSettings settings, IReadOnlyList<FolderConfig> folders, MenuKind kind)
    {
        // 先整体清掉再重建，被移除的文件夹不会留下旧项
        DeleteTree(rootPath);
        var root = Registry.CurrentUser.CreateSubKey(rootPath, writable: true);
        using (root)
        {
            // 容器键不写 (默认) 值，显示文字放 MUIVerb；ExtendedSubCommandsKey 指向自身，让 Explorer 枚举 shell 子键里的动词
            root.SetValue("MUIVerb", "桌面抽屉");
            root.SetValue("Icon", IconValue(exePath));
            root.SetValue("ExtendedSubCommandsKey", RelativePath(rootPath));

            var shell = root.CreateSubKey("shell");
            using (shell)
            {
                // 选中了文件 / 文件夹：每个抽屉一项，把它收进这个抽屉
                if (kind is MenuKind.File or MenuKind.Folder)
                {
                    for (var i = 0; i < folders.Count; i++)
                    {
                        var folder = folders[i];
                        // 待办视图的面板不收文件：不进「移动到」列表（序号仍按全部面板取，键名保持稳定）
                        if (folder.ViewMode == ViewMode.Todo)
                        {
                            continue;
                        }
                        // 键名带序号，子菜单按设置里文件夹列表的顺序显示
                        using var verb = shell.CreateSubKey($"a{i:D3}_{folder.Id}");
                        verb.SetValue("", VerbText(folder.DropInAction ?? settings.DefaultDropAction, folder.Name));
                        verb.SetValue("Icon", IconValue(exePath));
                        // %1 = 右键的路径；多选时资源管理器会对每个文件各调用一次
                        using var cmd = verb.CreateSubKey("command");
                        cmd.SetValue("", Command(exePath, "--add-to", folder.Id) + " \"%1\"");
                    }
                }

                // 选中的文件夹用 %1；在文件夹空白处右键时 %V 是所在的文件夹
                if (kind is MenuKind.Folder or MenuKind.FolderBackground)
                {
                    using var addThis = shell.CreateSubKey("b_addthis");
                    addThis.SetValue("", "将此文件夹放到桌面");
                    using var atCmd = addThis.CreateSubKey("command");
                    atCmd.SetValue("", Command(exePath, "--add-folder", kind == MenuKind.Folder ? "%1" : "%V"));
                }

                // 只有空白处才新建：和选中的文件 / 文件夹没有关系
                if (kind is MenuKind.FolderBackground or MenuKind.Desktop)
                {
                    using var newFolder = shell.CreateSubKey("c_newfolder");
                    newFolder.SetValue("", "新建文件夹…");
                    using var nfCmd = newFolder.CreateSubKey("command");
                    nfCmd.SetValue("", Command(exePath, "--new-folder"));

                    using var newTodo = shell.CreateSubKey("c_newtodo");
                    newTodo.SetValue("", "新建待办…");
                    using var ntCmd = newTodo.CreateSubKey("command");
                    ntCmd.SetValue("", Command(exePath, "--new-todo"));
                }

                using var toggle = shell.CreateSubKey("d_toggle");
                toggle.SetValue("", "显示 / 隐藏全部面板");
                using var tgCmd = toggle.CreateSubKey("command");
                tgCmd.SetValue("", Command(exePath, "--toggle-panels"));

                using var settingsKey = shell.CreateSubKey("e_settings");
                settingsKey.SetValue("", "桌面抽屉设置");
                using var stCmd = settingsKey.CreateSubKey("command");
                stCmd.SetValue("", Command(exePath, "--settings"));
            }
        }
    }

    /// The verb text in the file context menu; follows the drag-in action in effect for that folder.
    private static string VerbText(DropAction action, string name) => action switch
    {
        DropAction.Move => $"移动到「{name}」",
        DropAction.Copy => $"复制到「{name}」",
        DropAction.Link => $"创建快捷方式到「{name}」",
        DropAction.Ask => $"添加到「{name}」…",
        _ => $"添加到「{name}」",
    };

    /// Icon 值必须是 “exe 路径”,索引 的引号格式："C:\path\DeskDrawer.exe",0。
    /// 裸路径在含空格的目录下 Explorer 解析不了，右键菜单图标会丢失（#7）。
    private static string IconValue(string exePath) => "\"" + exePath + "\",0";

    private static string Command(string exePath, string option, string? argument = null) =>
        argument == null
            ? $"\"{exePath}\" {option}"
            : $"\"{exePath}\" {option} \"{argument}\"";

    /// ExtendedSubCommandsKey is relative to Software\Classes.
    private static string RelativePath(string fullPath) =>
        fullPath.StartsWith(ClassesPrefix, StringComparison.OrdinalIgnoreCase) ? fullPath[ClassesPrefix.Length..] : fullPath;
}
