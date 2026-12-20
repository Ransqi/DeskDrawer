using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DeskDrawer.Models;
using DeskDrawer.Services;
using DeskDrawer.Views;

namespace DeskDrawer
{
    /// 应用级的协调者：启动流程、单实例、请求队列、面板与设置窗口的创建。
    public sealed class AppHost
    {
        public ConfigService Config { get; private set; } = null!;
        public TrayIcon? Tray { get; private set; }
        public List<FolderWindow> Folders { get; } = new();
        private SettingsWindow? _settings;
        private Mutex? _mutex;
        private EventWaitHandle? _showEvent;
        private EventWaitHandle? _requestEvent;
        private EventWaitHandle? _exitEvent;
        private RegisteredWaitHandle? _showRegistration;
        private RegisteredWaitHandle? _requestRegistration;
        private RegisteredWaitHandle? _exitRegistration;
        private DispatcherTimer? _queueTimer;

        public AppSettings Settings => Config.Settings;

        private static Dispatcher AppDispatcher => Application.Current.Dispatcher;

        public void Start(string[] args)
        {
            // 参数顺序任意：--autostart、--data-dir 原样保留，其余解析成请求
            var requests = ParseArgs(args, out var autostart, out var cleanup);
            if (autostart.HasValue)
            {
                AutoStartService.Set(autostart.Value);
                Application.Current.Shutdown();
                return;
            }
            // 卸载清理：不启动界面，删掉自己写的右键菜单键和指向自己的启动项
            if (cleanup)
            {
                ContextMenuService.Remove();
                AutoStartService.RemoveIfPointingToCurrentExe();
                Application.Current.Shutdown();
                return;
            }

            var dataDir = ConfigService.ResolveDataDir(args);
            // 单实例：同一个数据目录只允许一个实例
            var key = "Local\\DeskDrawer_" + ConfigService.InstanceKey(dataDir);
            _mutex = new Mutex(true, key, out var createdNew);
            if (!createdNew)
            {
                var exitRequest = requests.FirstOrDefault(r => r.Type == "exit");
                if (exitRequest != null)
                {
                    // 让主实例保存配置后退出，等它退完再走（卸载程序好删文件）
                    try
                    {
                        using var exitEvent = EventWaitHandle.OpenExisting(key + "_Exit");
                        exitEvent.Set();
                    }
                    catch (Exception ex)
                    {
                        Log.Error("通知主实例退出失败", ex);
                    }
                    WaitForMainInstanceExit();
                    Application.Current.Shutdown();
                    return;
                }
                // 把请求写进队列再唤醒主实例；没有请求就是普通的“再次启动”，唤出设置窗口
                foreach (var request in requests)
                {
                    RequestQueue.Enqueue(dataDir, request);
                }
                try
                {
                    // 资源管理器调用我们时它在前台，允许主实例把窗口提到前台来
                    Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                    if (requests.Count > 0)
                    {
                        using var requestEvent = EventWaitHandle.OpenExisting(key + "_Request");
                        requestEvent.Set();
                    }
                    else
                    {
                        using var showEvent = EventWaitHandle.OpenExisting(key + "_Show");
                        showEvent.Set();
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("通知已有实例失败", ex);
                }
                Application.Current.Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, key + "_Show");
            _requestEvent = new EventWaitHandle(false, EventResetMode.AutoReset, key + "_Request");
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, key + "_Exit");
            _showRegistration = ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => AppDispatcher.BeginInvoke(new Action(OnSecondInstance)), null, -1, false);
            _requestRegistration = ThreadPool.RegisterWaitForSingleObject(
                _requestEvent, (_, _) => AppDispatcher.BeginInvoke(new Action(ScheduleProcessQueue)), null, -1, false);
            _exitRegistration = ThreadPool.RegisterWaitForSingleObject(
                _exitEvent, (_, _) => AppDispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown())), null, -1, false);

            Log.Init(dataDir);
            Config = new ConfigService(dataDir);
            Config.Load();
            ThemeService.Apply(Settings.Theme);
            // 配置每次落盘后同步右键菜单（文件夹改名/增删会改变内容签名）
            Config.Saved += () => ContextMenuService.Apply(Settings, Config.Config.Folders, ExePath);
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
            ContextMenuService.Apply(Settings, Config.Config.Folders, ExePath);
            if (firstRun)
            {
                Tray.ShowBalloon("桌面抽屉已启动", "右键托盘图标可以新建文件夹；把桌面图标拖进面板即可收纳。");
            }

            // 冷启动自带的请求：面板都建好了再处理
            if (requests.Count > 0)
            {
                foreach (var request in requests)
                {
                    RequestQueue.Enqueue(dataDir, request);
                }
                ScheduleProcessQueue();
            }
        }

        private static string ExePath => Environment.ProcessPath ?? "";

        /// 解析命令行参数；顺序任意，认识的都收进请求列表。
        private static List<AppRequest> ParseArgs(string[] args, out bool? autostart, out bool cleanup)
        {
            autostart = null;
            cleanup = false;
            var requests = new List<AppRequest>();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                string? Next() => i + 1 < args.Length ? args[++i] : null;
                switch (arg.ToLowerInvariant())
                {
                    case "--autostart":
                    {
                        var value = Next();
                        if (value != null)
                        {
                            autostart = value.Equals("on", StringComparison.OrdinalIgnoreCase) || value == "1"
                                || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        }
                        break;
                    }
                    case "--add-to":
                    {
                        var folderId = Next();
                        var path = Next();
                        if (folderId != null && path != null)
                        {
                            requests.Add(new AppRequest { Type = "addTo", FolderId = folderId, Paths = new[] { path } });
                        }
                        break;
                    }
                    case "--add-folder":
                    {
                        var path = Next();
                        if (path != null)
                        {
                            requests.Add(new AppRequest { Type = "addFolder", Path = path });
                        }
                        break;
                    }
                    case "--open":
                    {
                        var folderId = Next();
                        if (folderId != null)
                        {
                            requests.Add(new AppRequest { Type = "open", FolderId = folderId });
                        }
                        break;
                    }
                    case "--new-folder":
                        requests.Add(new AppRequest { Type = "newFolder" });
                        break;
                    case "--toggle-panels":
                        requests.Add(new AppRequest { Type = "togglePanels" });
                        break;
                    case "--settings":
                        requests.Add(new AppRequest { Type = "settings" });
                        break;
                    case "--menu":
                    {
                        var value = Next();
                        if (value != null)
                        {
                            var on = value.Equals("on", StringComparison.OrdinalIgnoreCase) || value == "1"
                                || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                            requests.Add(new AppRequest { Type = "setMenu", Value = on ? "on" : "off" });
                        }
                        break;
                    }
                    case "--exit":
                        requests.Add(new AppRequest { Type = "exit" });
                        break;
                    case "--uninstall-cleanup":
                        cleanup = true;
                        break;
                }
            }
            return requests;
        }

        /// 收到请求信号后不马上处理：600ms 内没有新请求再执行，把一批请求（资源管理器多选
        /// 会对每个文件各启动一次本程序）合并成一次操作。
        private void ScheduleProcessQueue()
        {
            if (_queueTimer == null)
            {
                _queueTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
                _queueTimer.Tick += (_, _) =>
                {
                    _queueTimer.Stop();
                    ProcessQueue();
                };
            }
            _queueTimer.Stop();
            _queueTimer.Start();
        }

        private void ProcessQueue()
        {
            var requests = RequestQueue.ReadAll(Config.DataDir);
            if (requests.Count == 0)
            {
                return;
            }
            foreach (var (_, request) in requests)
            {
                try
                {
                    HandleRequest(request);
                }
                catch (Exception ex)
                {
                    Log.Error("处理请求失败: " + request.Type, ex);
                }
            }
            foreach (var (file, _) in requests)
            {
                RequestQueue.Delete(file);
            }
        }

        private void HandleRequest(AppRequest request)
        {
            switch (request.Type)
            {
                case "addTo":
                {
                    var folder = FindFolder(request.FolderId);
                    if (folder == null)
                    {
                        Log.Error("右键菜单请求的目标文件夹不存在: " + request.FolderId);
                        return;
                    }
                    var window = Find(folder);
                    if (window == null)
                    {
                        return;
                    }
                    var paths = (request.Paths ?? Array.Empty<string>()).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                    if (paths.Length == 0)
                    {
                        return;
                    }
                    if (!Settings.PanelsVisible)
                    {
                        TogglePanels();
                    }
                    var dir = folder.Directory;
                    switch (folder.DropInAction ?? Settings.DefaultDropAction)
                    {
                        case DropAction.Move:
                            FileOperations.Move(window.Handle, paths, dir);
                            break;
                        case DropAction.Link:
                            foreach (var path in paths)
                            {
                                ShellService.CreateShortcut(path, dir);
                            }
                            break;
                        case DropAction.Ask:
                            window.ShowDropActionMenu(paths, null);
                            break;
                        default:
                            FileOperations.Copy(window.Handle, paths, dir);
                            break;
                    }
                    break;
                }
                case "addFolder":
                {
                    var dir = request.Path;
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    {
                        Log.Error("右键菜单请求的目录不存在: " + dir);
                        return;
                    }
                    dir = Path.GetFullPath(dir);
                    var existing = Config.Config.Folders.FirstOrDefault(f =>
                        string.Equals(f.Directory.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        Find(existing)?.Flash();
                        return;
                    }
                    var cfg = NewFolderConfig(Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar)), dir);
                    Config.Config.Folders.Add(cfg);
                    CreateFolder(cfg);
                    Config.SaveDebounced();
                    break;
                }
                case "open":
                {
                    var folder = FindFolder(request.FolderId);
                    if (folder == null)
                    {
                        Log.Error("右键菜单请求的目标文件夹不存在: " + request.FolderId);
                        return;
                    }
                    ShellService.OpenFolder(folder.Directory);
                    break;
                }
                case "newFolder":
                    NewFolderDialog();
                    break;
                case "togglePanels":
                    TogglePanels();
                    break;
                case "settings":
                    ShowSettings();
                    break;
                case "setMenu":
                {
                    var on = request.Value == "on";
                    if (Settings.AddToContextMenu != on)
                    {
                        Settings.AddToContextMenu = on;
                        ApplyContextMenuSetting();
                        Config.SaveDebounced();
                    }
                    break;
                }
            }
        }

        private FolderConfig? FindFolder(string? id) =>
            id == null ? null : Config.Config.Folders.FirstOrDefault(f => f.Id == id);

        /// 让 --exit 的调用方（卸载程序）等到主实例真正退出。
        private static void WaitForMainInstanceExit()
        {
            try
            {
                var current = Environment.ProcessPath;
                if (current == null)
                {
                    return;
                }
                var name = Path.GetFileNameWithoutExtension(current);
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (process.Id == Environment.ProcessId)
                        {
                            continue;
                        }
                        var path = process.MainModule?.FileName;
                        if (path != null && path.Equals(current, StringComparison.OrdinalIgnoreCase))
                        {
                            process.WaitForExit(8000);
                        }
                    }
                    catch
                    {
                        // 读不到别的进程的模块信息就跳过
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("等待主实例退出失败", ex);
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

        /// 设置窗口开着时刷新它的文件夹列表（文件夹的设置在别处改了之后调用）。
        public void RefreshSettingsList() => _settings?.RefreshList();

        /// 托盘和设置里的“添加到右键菜单”开关统一走这里。
        public void SetContextMenuEnabled(bool enabled)
        {
            if (Settings.AddToContextMenu == enabled)
            {
                return;
            }
            Settings.AddToContextMenu = enabled;
            ApplyContextMenuSetting();
            Config.SaveDebounced();
        }

        /// “添加到右键菜单”开关或文件夹内容变化后应用：写入或删除注册表键，失败只记日志。
        public void ApplyContextMenuSetting()
        {
            ContextMenuService.Apply(Settings, Config.Config.Folders, ExePath);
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
            foreach (var registration in new[] { _showRegistration, _requestRegistration, _exitRegistration })
            {
                registration?.Unregister(null);
            }
            (_showEvent as IDisposable)?.Dispose();
            (_requestEvent as IDisposable)?.Dispose();
            (_exitEvent as IDisposable)?.Dispose();
            // 注意：不要在这里 ReleaseMutex——第二实例创建 Mutex 时并未获得所有权，
            // 对不属于自己的 Mutex 调 ReleaseMutex 会抛异常并弹错误框；进程退出会自动释放
        }
    }
}
