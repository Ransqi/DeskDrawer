using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using DeskDrawer.Models;
using DeskDrawer.Services;
using DeskDrawer.Views;

namespace DeskDrawer
{
    /// 应用级的协调者：启动流程、单实例、面板与设置窗口的创建。
    public sealed class AppHost
    {
        public ConfigService Config { get; private set; } = null!;
        public TrayIcon? Tray { get; private set; }
        public List<FolderWindow> Folders { get; } = new();
        private SettingsWindow? _settings;
        private Mutex? _mutex;
        private EventWaitHandle? _showEvent;
        private RegisteredWaitHandle? _showRegistration;

        public AppSettings Settings => Config.Settings;

        public void Start(string[] args)
        {
            // --autostart on|off：只切换开机自启后退出，方便脚本调用
            bool? autostart = null;
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--autostart", StringComparison.OrdinalIgnoreCase))
                {
                    var value = args[i + 1];
                    autostart = value.Equals("on", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
            var dataDir = ConfigService.ResolveDataDir(args);
            if (autostart.HasValue)
            {
                AutoStartService.Set(autostart.Value);
                Application.Current.Shutdown();
                return;
            }

            // 单实例：同一个数据目录只允许一个实例，再次启动时唤出已有实例
            var key = "Local\\DeskDrawer_" + ConfigService.InstanceKey(dataDir);
            _mutex = new Mutex(true, key, out var createdNew);
            if (!createdNew)
            {
                try
                {
                    using var signal = EventWaitHandle.OpenExisting(key + "_Show");
                    signal.Set();
                }
                catch (Exception ex)
                {
                    Log.Error("通知已有实例失败", ex);
                }
                Application.Current.Shutdown();
                return;
            }
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, key + "_Show");
            _showRegistration = ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => Application.Current.Dispatcher.BeginInvoke(new Action(OnSecondInstance)), null, -1, false);

            Log.Init(dataDir);
            Config = new ConfigService(dataDir);
            Config.Load();
            if (Settings.RunAtStartup)
            {
                AutoStartService.Set(true);
            }

            System.Windows.Forms.Application.EnableVisualStyles();
            IconService.Initialize();
            Tray = new TrayIcon(this);
            DesktopLayer.Instance.Start();

            var firstRun = Config.IsFirstRun;
            if (firstRun)
            {
                FirstRun();
            }
            foreach (var cfg in Config.Config.Folders.ToList())
            {
                CreateFolder(cfg);
            }
            ApplyPanelsVisible();
            if (firstRun)
            {
                Tray.ShowBalloon("桌面抽屉已启动", "右键托盘图标可以新建文件夹；把桌面图标拖进面板即可收纳。");
            }
        }

        private void FirstRun()
        {
            var cfg = NewFolderConfig("常用", Path.Combine(Settings.DefaultRoot, "常用"));
            try
            {
                Directory.CreateDirectory(cfg.Directory);
            }
            catch (Exception ex)
            {
                Log.Error("创建默认目录失败", ex);
            }
            Config.Config.Folders.Add(cfg);
            Settings.FirstRunDone = true;
            Config.SaveNow();
        }

        public FolderConfig NewFolderConfig(string name, string directory)
        {
            var scale = ScreenHelper.PrimaryScale;
            var work = ScreenHelper.PrimaryWorkArea;
            var width = (int)Math.Ceiling(420 * scale);
            var height = (int)Math.Ceiling(300 * scale);
            var n = Config.Config.Folders.Count;
            return new FolderConfig
            {
                Name = name,
                Directory = directory,
                Width = width,
                Height = height,
                X = work.Right - width - (int)(40 * scale) - n * (int)(36 * scale),
                Y = work.Top + (int)(40 * scale) + n * (int)(36 * scale),
                IconSize = Settings.DefaultIconSize,
                Mode = Settings.DefaultDisplayMode,
            };
        }

        public FolderWindow CreateFolder(FolderConfig cfg)
        {
            var window = new FolderWindow(cfg);
            Folders.Add(window);
            window.Show();
            return window;
        }

        public FolderWindow? Find(FolderConfig cfg) => Folders.FirstOrDefault(w => w.Config == cfg);

        /// 移除面板，不删除目录里的文件。
        public void RemoveFolder(FolderConfig cfg)
        {
            Config.Config.Folders.Remove(cfg);
            Find(cfg)?.Close();
            Config.SaveDebounced();
        }

        public void NewFolderDialog()
        {
            var dialog = FolderEditDialog.ShowNew(DialogPlacement.CursorPoint());
            if (dialog == null)
            {
                return;
            }
            var cfg = NewFolderConfig(dialog.FolderName, dialog.DirectoryPath);
            try
            {
                Directory.CreateDirectory(cfg.Directory);
            }
            catch (Exception ex)
            {
                Log.Error("创建目录失败: " + cfg.Directory, ex);
                MessageBox.Show("创建目录失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Config.Config.Folders.Add(cfg);
            CreateFolder(cfg);
            Config.SaveDebounced();
        }

        /// 在设置里改了名称或目录后应用。
        public void ApplyFolderEdit(FolderConfig cfg)
        {
            Find(cfg)?.ReloadFromConfig();
            Config.SaveDebounced();
        }

        public void ShowSettings()
        {
            if (_settings == null)
            {
                _settings = new SettingsWindow();
                _settings.Closed += (_, _) => _settings = null;
                _settings.Show();
            }
            else
            {
                _settings.Activate();
            }
        }

        public void TogglePanels()
        {
            Settings.PanelsVisible = !Settings.PanelsVisible;
            ApplyPanelsVisible();
            Config.SaveDebounced();
        }

        public void ApplyPanelsVisible()
        {
            foreach (var window in Folders.ToList())
            {
                if (Settings.PanelsVisible)
                {
                    if (!window.IsVisible)
                    {
                        window.Show();
                    }
                }
                else if (window.IsVisible)
                {
                    window.Hide();
                }
            }
        }

        private void OnSecondInstance()
        {
            if (!Settings.PanelsVisible)
            {
                TogglePanels();
            }
            ShowSettings();
        }

        public void Save() => Config.SaveDebounced();

        public void Shutdown()
        {
            Config?.SaveNow();
            Tray?.Dispose();
            DesktopLayer.Instance.Dispose();
            if (_showRegistration != null)
            {
                _showRegistration.Unregister(null);
            }
        }
    }
}
