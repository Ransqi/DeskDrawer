using System;

namespace DeskDrawer.Services;

/// Autostart: writes the current user's Run registry entry; no administrator rights required.
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskDrawer";

    /// The registry value name from before the rename; cleaned up along the way at startup to avoid leaving a dead entry pointing to the old exe.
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

        /// Uninstall cleanup: deletes the autostart entry if it points to the current exe (leaves it alone if it points to another program).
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
