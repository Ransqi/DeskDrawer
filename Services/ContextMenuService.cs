using System;
using System.Collections.Generic;
using DeskDrawer.Models;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// 把“桌面抽屉”写进资源管理器的右键菜单（全部写 HKCU，不需要管理员权限）。
///
/// 两个入口：
///   AllFilesystemObjects\shell\DeskDrawer       → 右键文件 / 文件夹 / 桌面图标
///   Directory\Background\shell\DeskDrawer       → 右键文件夹空白处 / 桌面空白处
/// 主键 SubCommands = 空字符串表示级联菜单，子命令在各自的 shell\<动词>\command 里。
///
/// Windows 10 上直接可见；Windows 11 的新版右键菜单要点“显示更多选项”才能看到，是系统限制。
public static class ContextMenuService
{
    private const string FilesKey = @"Software\Classes\AllFilesystemObjects\shell\DeskDrawer";
    private const string BackgroundKey = @"Software\Classes\Directory\Background\shell\DeskDrawer";

    /// 上次写入的内容签名，没变化就不动注册表。
    private static string _signature = "\0init";

    /// 开关打开时按当前文件夹写入/重建两个键；关闭时删除。失败只记日志。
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

    /// 卸载清理：删除两个键，不碰其它注册表内容。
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
            root.SetValue("", "桌面抽屉");
            root.SetValue("Icon", exePath + ",0");
            root.SetValue("SubCommands", "");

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

    /// 文件右键里的动词文字，跟随该文件夹生效的拖入方式。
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
