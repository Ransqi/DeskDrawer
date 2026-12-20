using System;
using System.Windows;
using DeskDrawer.Models;
using Microsoft.Win32;

namespace DeskDrawer.Services;

/// 应用主题的切换：替换 Application.Resources 里的主题颜色字典（Themes/Light.xaml 或 Dark.xaml）。
/// 控件样式（Controls.xaml）里全部用 DynamicResource 引用 Theme.* 键，字典一换整个界面跟着变色。
public static class ThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ResourceDictionary? _themeDictionary;

    /// 当前设置的主题（跟随系统 / 浅色 / 深色）。
    public static AppTheme Current { get; private set; } = AppTheme.System;

    /// 实际生效的是不是深色（跟随系统时由注册表决定）。
    public static bool IsDark { get; private set; }

    /// 系统主题变化时是否需要重新应用（只有“跟随系统”时才响应）。
    public static bool FollowingSystem => Current == AppTheme.System;

    /// 实际深浅状态发生变化时触发（窗口用它重新应用深色标题栏）。
    public static event Action? ThemeChanged;

    /// 按设置应用主题；App 启动和用户切换主题时调用。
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

    /// 收到 WM_SETTINGCHANGE (ImmersiveColorSet) 后调用；只在“跟随系统”时重新读取系统设置。
    public static void OnSystemSettingChanged()
    {
        if (FollowingSystem)
        {
            Apply(AppTheme.System);
        }
    }

    /// 读系统的“应用模式”偏好：AppsUseLightTheme = 0 表示深色。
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
