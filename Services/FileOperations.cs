using System;
using System.Collections.Generic;
using System.IO;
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
    private static bool Run(IntPtr owner, uint func, IEnumerable<string> from, string[]? to, ushort flags)
    {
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
        return !op.fAnyOperationsAborted;
    }
}
