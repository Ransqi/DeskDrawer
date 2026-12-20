using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DeskDrawer.Services;

/// Performs move/copy/delete through SHFileOperation, reusing the system progress dialog, duplicate-name confirmation, and Recycle Bin.
public static class FileOperations
{
    private const uint FO_MOVE = 1;
    private const uint FO_COPY = 2;
    private const uint FO_DELETE = 3;

    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    public static bool DeleteToRecycleBin(IntPtr owner, IEnumerable<string> paths)
    {
        // WANTNUKEWARNING：文件太大无法进回收站时仍会询问，不会悄悄永久删除
        return Run(owner, FO_DELETE, paths, null,
            FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING);
    }

    public static bool Move(IntPtr owner, IEnumerable<string> paths, string destDir)
    {
        return Run(owner, FO_MOVE, paths, new[] { destDir }, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR);
    }

    public static bool Copy(IntPtr owner, IEnumerable<string> paths, string destDir)
    {
        return Run(owner, FO_COPY, paths, new[] { destDir }, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR);
    }

    /// Returns false if the user cancelled the operation in a system dialog.
    private static bool Run(IntPtr owner, uint func, IEnumerable<string> fromEnumerable, string[]? to, ushort flags)
    {
        var from = fromEnumerable as IReadOnlyList<string> ?? fromEnumerable.ToArray();
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = func,
            // SHFileOperation 要求列表以双零结尾，这里多补一个 \0，封送时还会再加一个
            pFrom = string.Join("\0", from) + "\0",
            pTo = to == null ? null : string.Join("\0", to) + "\0",
            fFlags = flags,
        };
        var rc = Native.SHFileOperation(ref op);
        if (rc != 0)
        {
            throw new IOException($"Shell 文件操作失败（代码 0x{rc:X8}）");
        }
        if (op.fAnyOperationsAborted)
        {
            return false;
        }

        // 操作成功后主动通知 shell 刷新，避免 Explorer 图标缓存偶发陈旧（#9：拖入拖出后快捷方式图标丢失）。
        // 通知是尽力而为：文件操作已完成，通知失败只记日志，不能向上报“操作没有完成”误导用户。
        try
        {
            NotifyShellChanged(func, from, to);
        }
        catch (Exception ex)
        {
            Log.Error("刷新 shell 通知失败", ex);
        }
        return true;
    }

    /// SHFileOperation 本身会发 shell 通知，但 Explorer 的图标缓存偶发陈旧（尤其 .lnk 的图标来自目标文件）。
    /// 完成后补发 SHChangeNotify 强制 Explorer 立即重解析图标：拖入抽屉再拖出后，桌面快捷方式图标不再偶发丢失。
    private static void NotifyShellChanged(uint func, IReadOnlyList<string> from, string[]? to)
    {
        var notifyFlags = Native.SHCNF_PATH | Native.SHCNF_FLUSH;
        if (func == FO_MOVE)
        {
            // Move 完成后源路径已不存在，UPDATEITEM 对 from 无效；直接刷新目标目录让 Explorer 重解析新位置的图标
            if (to != null)
            {
                foreach (var dir in to)
                {
                    Native.SHChangeNotify(Native.SHCNE_UPDATEDIR, notifyFlags, dir);
                }
            }
            return;
        }

        // Copy / Delete：源路径仍在原地，逐项 UPDATEITEM 让 Explorer 重读图标
        foreach (var path in from)
        {
            Native.SHChangeNotify(Native.SHCNE_UPDATEITEM, notifyFlags, path);
        }
        // Copy 时目标目录也刷一下，让新副本立即以正确图标出现
        if (func == FO_COPY && to != null)
        {
            foreach (var dir in to)
            {
                Native.SHChangeNotify(Native.SHCNE_UPDATEDIR, notifyFlags, dir);
            }
        }
    }
}
