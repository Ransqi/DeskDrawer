using System;

namespace DeskDrawer.Services;

/// 开机自启：写入当前用户的 Run 注册表项，不需要管理员权限。
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskDrawer";

    /// 改名前的注册表值名，启动时顺手清理，避免留下指向旧 exe 的死项。
    private const string LegacyValueName = "DesktopFolders";

    private static string Command => "\"" + Environment.ProcessPath + "\"";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return !string.IsNullOrEmpty(key?.GetValue(ValueName) as string);
        }
        catch (Exception ex)
        {
            Log.Error("读取开机启动项失败", ex);
            return false;
        }
    }

        public static void Set(bool enabled)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled)
                {
                    // 每次启动都重写一遍，应用换了位置后路径能自动修正
                    key.SetValue(ValueName, Command, Microsoft.Win32.RegistryValueKind.String);
                    key.DeleteValue(LegacyValueName, false);
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("设置开机启动失败", ex);
            }
        }

        /// 卸载清理：启动项指向当前 exe 时删除它（指向别的程序时不动）。
        public static void RemoveIfPointingToCurrentExe()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (key == null)
                {
                    return;
                }
                var value = key.GetValue(ValueName) as string;
                var current = Environment.ProcessPath;
                if (value != null && current != null && value.Trim('"').Equals(current, StringComparison.OrdinalIgnoreCase))
                {
                    key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("清理启动项失败", ex);
            }
        }
}
