using System;
using System.Windows;
using DeskDrawer.Models;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// Switching of the app theme: replaces the theme color dictionary in Application.Resources (Themes/Light.xaml or Dark.xaml).
/// The control styles (Controls.xaml) reference the Theme.* keys through DynamicResource, so the whole UI recolors as soon as the dictionary is swapped.
public static class ThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ResourceDictionary? _themeDictionary;

    /// The currently configured theme (follow system / light / dark).
    public static AppTheme Current { get; private set; } = AppTheme.System;

    /// Whether dark is actually in effect (decided by the registry when set to follow system).
    public static bool IsDark { get; private set; }

    /// Whether the theme needs to be reapplied when the system theme changes (only responds when set to "follow system").
    public static bool FollowingSystem => Current == AppTheme.System;

    /// Raised when the actual light/dark state changes (windows use it to reapply the dark title bar).
    public static event Action? ThemeChanged;

    /// Applies the theme according to the settings; called at app startup and when the user switches the theme.
    public static void Apply(AppTheme theme)
    {
        Current = theme;
        var dark = theme == AppTheme.Dark || (theme == AppTheme.System && SystemPrefersDark());
        if (dark == IsDark && _themeDictionary != null)
        {
            return;
        }
        ReplaceDictionary(dark);
        var changed = IsDark != dark;
        IsDark = dark;
        if (changed)
        {
            ThemeChanged?.Invoke();
        }
    }

    /// Called after WM_SETTINGCHANGE (ImmersiveColorSet) is received; re-reads the system setting only when set to "follow system".
    public static void OnSystemSettingChanged()
    {
        if (FollowingSystem)
        {
            Apply(AppTheme.System);
        }
    }

    /// Reads the system "app mode" preference: AppsUseLightTheme = 0 means dark.
    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex)
        {
            Log.Error("读取系统主题设置失败", ex);
            return false;
        }
    }

    private static void ReplaceDictionary(bool dark)
    {
        var app = Application.Current;
        if (app == null)
        {
            return;
        }
        if (_themeDictionary != null)
        {
            app.Resources.MergedDictionaries.Remove(_themeDictionary);
        }
        _themeDictionary = new ResourceDictionary
        {
            Source = new Uri(dark ? "pack://application:,,,/Themes/Dark.xaml" : "pack://application:,,,/Themes/Light.xaml"),
        };
        app.Resources.MergedDictionaries.Add(_themeDictionary);
    }
}
