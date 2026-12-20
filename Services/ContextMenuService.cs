using System;
using System.Collections.Generic;
using DeskDrawer.Models;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// Writes "DeskDrawer" into the File Explorer context menu (everything goes under HKCU; no administrator rights required).
///
/// Two entry points:
///   AllFilesystemObjects\shell\DeskDrawer       -> right-click on a file / folder / desktop icon
///   Directory\Background\shell\DeskDrawer       -> right-click on empty space inside a folder / on the desktop
///
/// Cascading submenu layout (the documented pattern, verified on Windows 10):
///   <root>                                   MUIVerb = display text, ExtendedSubCommandsKey = path to itself
///     shell\<verb>\command                   the actual commands, enumerated from here
/// The root key's (Default) value must stay UNSET — writing one (even an empty string) makes Explorer
/// treat the container as a verb without a command and hide the whole entry.
///
/// Visible directly on Windows 10; on Windows 11's new context menu it only appears after clicking "Show more options", which is a system limitation.
public static class ContextMenuService
{
    private const string FilesKey = @"Software\Classes\AllFilesystemObjects\shell\DeskDrawer";
    private const string BackgroundKey = @"Software\Classes\Directory\Background\shell\DeskDrawer";
    private const string ClassesPrefix = @"Software\Classes\";

    /// Signature of what was written last time; the registry is left untouched when it has not changed.
    private static string _signature = "\0init";

    /// When the switch is on, writes/rebuilds both keys according to the current folders; deletes them when it is off. Failures are only logged.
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
                DeleteBothRoots();
            }
            else
            {
                WriteRoot(FilesKey, exePath, settings, folders, backgroundMode: false);
                WriteRoot(BackgroundKey, exePath, settings, folders, backgroundMode: true);
            }
            _signature = signature;
        }
        catch (Exception ex)
        {
            Log.Error("更新右键菜单失败", ex);
        }
    }

    /// Uninstall cleanup: deletes both keys and touches nothing else in the registry.
    public static void Remove()
    {
        try
        {
            DeleteBothRoots();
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
            parts.Add($"{folder.Id}|{folder.Name}|{folder.DropInAction ?? settings.DefaultDropAction}");
        }
        return string.Join("\n", parts);
    }

    private static void DeleteBothRoots()
    {
        DeleteTree(FilesKey);
        DeleteTree(BackgroundKey);
    }

    private static void DeleteTree(string path)
    {
        // 不存在就算了
        Registry.CurrentUser.DeleteSubKeyTree(path, false);
    }

    private static void WriteRoot(string rootPath, string exePath, AppSettings settings, IReadOnlyList<FolderConfig> folders, bool backgroundMode)
    {
        // 先整体清掉再重建，被移除的文件夹不会留下旧项
        DeleteTree(rootPath);
        var root = Registry.CurrentUser.CreateSubKey(rootPath, writable: true);
        using (root)
        {
            // 容器键不写 (默认) 值，显示文字放 MUIVerb；ExtendedSubCommandsKey 指向自身，让 Explorer 枚举 shell 子键里的动词
            root.SetValue("MUIVerb", "桌面抽屉");
            root.SetValue("Icon", exePath + ",0");
            root.SetValue("ExtendedSubCommandsKey", rootPath.StartsWith(ClassesPrefix, StringComparison.OrdinalIgnoreCase) ? rootPath[ClassesPrefix.Length..] : rootPath);

            var shell = root.CreateSubKey("shell");
            using (shell)
            {
                // 每个文件夹一个动词：文件右键是“添加到”，空白处右键是“打开”
                foreach (var folder in folders)
                {
                    var verb = backgroundMode ? "open_" + folder.Id : "to_" + folder.Id;
                    using var key = shell.CreateSubKey(verb);
                    key.SetValue("", backgroundMode
                        ? $"打开「{folder.Name}」"
                        : VerbText(folder.DropInAction ?? settings.DefaultDropAction, folder.Name));
                    key.SetValue("Icon", exePath + ",0");
                    var command = backgroundMode
                        ? Command(exePath, "--open", folder.Id)
                        // %1 = 右键的文件路径；多选时资源管理器会对每个文件各调用一次
                        : Command(exePath, "--add-to", folder.Id) + " \"%1\"";
                    using var cmd = key.CreateSubKey("command");
                    cmd.SetValue("", command);
                }

                // 直接创建：不弹对话框，用默认名称和默认目录立即建一个抽屉
                using var newDrawer = shell.CreateSubKey("newdrawer");
                newDrawer.SetValue("", "新建桌面抽屉");
                using var ndCmd = newDrawer.CreateSubKey("command");
                ndCmd.SetValue("", Command(exePath, "--new-drawer"));

                using var newFolder = shell.CreateSubKey("newfolder");
                newFolder.SetValue("", "新建文件夹…");
                using var nfCmd = newFolder.CreateSubKey("command");
                nfCmd.SetValue("", Command(exePath, "--new-folder"));

                using var toggle = shell.CreateSubKey("toggle");
                toggle.SetValue("", "显示 / 隐藏全部面板");
                using var tgCmd = toggle.CreateSubKey("command");
                tgCmd.SetValue("", Command(exePath, "--toggle-panels"));

                using var settingsKey = shell.CreateSubKey("settings");
                settingsKey.SetValue("", "桌面抽屉设置");
                using var stCmd = settingsKey.CreateSubKey("command");
                stCmd.SetValue("", Command(exePath, "--settings"));

                if (backgroundMode)
                {
                    using var addThis = shell.CreateSubKey("addthis");
                    addThis.SetValue("", "将此文件夹放到桌面");
                    using var atCmd = addThis.CreateSubKey("command");
                    atCmd.SetValue("", Command(exePath, "--add-folder", "%V"));
                }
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

    private static string Command(string exePath, string option, string? argument = null) =>
        argument == null
            ? $"\"{exePath}\" {option}"
            : $"\"{exePath}\" {option} \"{argument}\"";
}
