using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using DeskDrawer.Models;

namespace DeskDrawer.Services;

/// Config reading, writing, and save scheduling. The data directory is determined in this order: --data-dir argument > %APPDATA%\DeskDrawer.
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly DispatcherTimer _saveTimer;

    public ConfigService(string dataDir)
    {
        DataDir = dataDir;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };
    }

    public string DataDir { get; }

    public string ConfigPath => Path.Combine(DataDir, "config.json");

    public AppConfig Config { get; private set; } = new();

    public AppSettings Settings => Config.Settings;

    public bool IsFirstRun { get; private set; }

    /// 本次启动是否新建了 config.json（文件缺失或损坏重建后立即落盘），用于在启动时弹提示告知用户。
    public bool ConfigFileCreated { get; private set; }

    public event Action? Saved;

    public static string ResolveDataDir(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(args[i + 1]);
            }
        }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dataDir = Path.Combine(appData, "DeskDrawer");

        // 从旧版迁移：数据目录曾经叫 %APPDATA%\DesktopFolders，只搬运一次，之后以新目录为准
        var legacyDir = Path.Combine(appData, "DesktopFolders");
        var legacyConfig = Path.Combine(legacyDir, "config.json");
        if (!File.Exists(Path.Combine(dataDir, "config.json")) && File.Exists(legacyConfig))
        {
            try
            {
                Directory.CreateDirectory(dataDir);
                File.Copy(legacyConfig, Path.Combine(dataDir, "config.json"), overwrite: false);
                foreach (var old in Directory.GetFiles(legacyDir, "config.json.bad-*"))
                {
                    File.Copy(old, Path.Combine(dataDir, Path.GetFileName(old)), overwrite: false);
                }
            }
            catch
            {
                // 迁移失败不阻断启动，走全新配置
            }
        }
        return dataDir;
    }

    /// The single-instance identifier for the data directory; only one instance is allowed per data directory.
    public static string InstanceKey(string dataDir)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(dataDir.TrimEnd('\\', '/').ToUpperInvariant()));
        return Convert.ToHexString(hash)[..16];
    }

    public void Load()
    {
        Directory.CreateDirectory(DataDir);
        if (!File.Exists(ConfigPath))
        {
            Config = new AppConfig();
            IsFirstRun = true;
            ConfigFileCreated = true;
        }
        else
        {
            try
            {
                Config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOpts) ?? new AppConfig();
                IsFirstRun = !Config.Settings.FirstRunDone;
            }
            catch (Exception ex)
            {
                Log.Error("配置文件损坏，已备份并重建", ex);
                try
                {
                    File.Copy(ConfigPath, ConfigPath + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                }
                catch
                {
                    // 备份失败也只能重建
                }
                Config = new AppConfig();
                IsFirstRun = true;
                ConfigFileCreated = true;
            }
        }
        FixDefaults();
        if (ConfigFileCreated)
        {
            // 打开时没有可用配置就立即写出文件，再由 AppHost 弹提示告知用户位置
            SaveNow();
        }
    }

    private void FixDefaults()
    {
        Config.Settings ??= new AppSettings();
        Config.Folders ??= new List<FolderConfig>();
        if (string.IsNullOrWhiteSpace(Config.Settings.DefaultRoot))
        {
            Config.Settings.DefaultRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "桌面抽屉");
        }
        foreach (var folder in Config.Folders)
        {
            if (folder.IconSize is not (32 or 48 or 96 or 256))
            {
                folder.IconSize = Config.Settings.DefaultIconSize is 32 or 48 or 96 or 256 ? Config.Settings.DefaultIconSize : 48;
            }
            // 拖出不支持“每次询问”：旧值一律回到跟随默认
            if (folder.DragOutAction == DropAction.Ask)
            {
                folder.DragOutAction = null;
            }
        }
        if (Config.Settings.DefaultDragOutAction == DropAction.Ask)
        {
            Config.Settings.DefaultDragOutAction = DropAction.Copy;
        }
    }

    /// Debounces consecutive changes within 500ms before writing to disk.
    public void SaveDebounced()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try
        {
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOpts));
            if (File.Exists(ConfigPath))
            {
                File.Replace(tmp, ConfigPath, null);
            }
            else
            {
                File.Move(tmp, ConfigPath);
            }
            Saved?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("保存配置失败", ex);
        }
    }
}
