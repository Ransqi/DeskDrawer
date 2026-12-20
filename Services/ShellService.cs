using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// Shell-related actions: launching items, locating them, properties, and shortcuts.
public static class ShellService
{
    private const uint STGM_READ = 0x00000000;
    private const uint SLR_NO_UI = 0x0001;

    public static void Open(string path, string workingDirectory)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = workingDirectory });
        }
        catch (Exception ex)
        {
            Log.Error("打开失败: " + path, ex);
            System.Windows.MessageBox.Show($"无法打开「{Path.GetFileName(path)}」：{ex.Message}", "桌面抽屉",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    public static void OpenFolder(string directory) => Open(directory, directory);

    /// Opens the parent directory in File Explorer and selects the item.
    public static void ShowInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("定位失败: " + path, ex);
        }
    }

    public static void ShowProperties(IntPtr owner, string path)
    {
        try
        {
            Native.SHObjectProperties(owner, Native.SHOP_FILEPATH, path, null);
        }
        catch (Exception ex)
        {
            Log.Error("打开属性失败: " + path, ex);
        }
    }

    /// Resolves the target a .lnk points to; returns null when it cannot be resolved.
    public static string? GetShortcutTarget(string shortcutPath)
    {
        try
        {
            var link = (IShellLinkW)new CShellLink();
            try
            {
                ((IPersistFile)link).Load(shortcutPath, STGM_READ);
                link.Resolve(IntPtr.Zero, SLR_NO_UI);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                var target = sb.ToString();
                return target.Length == 0 ? null : target;
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
        catch (Exception ex)
        {
            Log.Error("解析快捷方式失败: " + shortcutPath, ex);
            return null;
        }
    }

    /// Reads the address stored in a .url (internet shortcut) file.
    public static string? GetUrlTarget(string urlPath)
    {
        try
        {
            foreach (var line in File.ReadLines(urlPath))
            {
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    return line[4..].Trim();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取网址快捷方式失败: " + urlPath, ex);
        }
        return null;
    }

    public static string CreateShortcut(string target, string destDir)
    {
        var path = UniquePath(destDir, Path.GetFileNameWithoutExtension(target), ".lnk");
        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(target);
            var workingDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(workingDir))
            {
                link.SetWorkingDirectory(workingDir);
            }
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
        return path;
    }

    public static string CreateUrlShortcut(string url, string destDir)
    {
        var name = "网址";
        try
        {
            var host = new Uri(url).Host;
            if (!string.IsNullOrEmpty(host))
            {
                name = host;
            }
        }
        catch (UriFormatException)
        {
            // 保留默认名称
        }
        var path = UniquePath(destDir, name, ".url");
        File.WriteAllText(path, "[InternetShortcut]\r\nURL=" + url + "\r\n", new UTF8Encoding(false));
        return path;
    }

    /// Uses name.ext if it does not exist; otherwise tries name (2).ext, name (3).ext ... in turn.
    public static string UniquePath(string directory, string baseName, string extension)
    {
        var candidate = Path.Combine(directory, baseName + extension);
        for (var n = 2; File.Exists(candidate) || Directory.Exists(candidate); n++)
        {
            candidate = Path.Combine(directory, $"{baseName} ({n}){extension}");
        }
        return candidate;
    }

    /// The first name in the directory that does not conflict: "New folder", "New folder (2)" ...
    public static string UniqueSubdirectory(string directory, string baseName)
    {
        var candidate = Path.Combine(directory, baseName);
        for (var n = 2; Directory.Exists(candidate) || File.Exists(candidate); n++)
        {
            candidate = Path.Combine(directory, $"{baseName} ({n})");
        }
        return candidate;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);

        void GetIDList(out IntPtr ppidl);

        void SetIDList(IntPtr pidl);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

        void GetHotkey(out short pwHotkey);

        void SetHotkey(short wHotkey);

        void GetShowCmd(out int piShowCmd);

        void SetShowCmd(int iShowCmd);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);

        void Resolve(IntPtr hwnd, uint fFlags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);

        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);

        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);

        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
