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
    /// Application-level coordinator: startup flow, single instance, request queue, and creation of panels and the settings window.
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
        private EventWaitHandle? _killEvent;
        private RegisteredWaitHandle? _showRegistration;
        private RegisteredWaitHandle? _requestRegistration;
        private RegisteredWaitHandle? _exitRegistration;
        private RegisteredWaitHandle? _killRegistration;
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
            // 自己的「被新实例关闭」开关：按 pid 命名（见 CloseOldInstances），收到就和托盘退出一样保存配置后关闭
            _killEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\DeskDrawer_Kill_" + Environment.ProcessId);
            _killRegistration = ThreadPool.RegisterWaitForSingleObject(
                _killEvent, (_, _) => AppDispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown())), null, -1, false);

            Log.Init(dataDir);
            // 多实例并存会互抢桌面层级、饿死配置的防抖保存：新实例启动时把还在运行的旧实例关掉，谁最后启动谁留下
            CloseOldInstances();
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
            DesktopLayer.Instance.DesktopActivated += ClearAllSelections;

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
                var hint = "右键托盘图标可以新建文件夹；把桌面图标拖进面板即可收纳。";
                if (Config.ConfigFileCreated)
                {
                    hint = "已创建配置文件：" + Config.ConfigPath + Environment.NewLine + hint;
                }
                Tray.ShowBalloon("桌面抽屉已启动", hint);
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

        /// Parses command-line arguments; the order is arbitrary, and every argument that is recognized goes into the request list.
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
                    case "--new-todo":
                        requests.Add(new AppRequest { Type = "newTodo" });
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

        /// Waits up to 600ms after a request signal for more requests, merging a batch (multi-select
        /// in File Explorer launches the app once per file) into a single operation.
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
                case "newTodo":
                    NewTodoDialog();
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

        /// 多实例并存会互抢桌面层级、饿死配置的防抖保存，所以只留最后启动的实例：按进程名找出还在运行的旧实例，
        /// 让它们保存配置后退出。认「按 pid 命名的关闭开关」的实现会优雅退出；更早的版本没有这个开关，等不到就
        /// 强杀（最多丢最后一次防抖保存，配置文件本身是原子替换的）。
        private void CloseOldInstances()
        {
            int sessionId;
            try
            {
                sessionId = Process.GetCurrentProcess().SessionId;
            }
            catch (Exception ex)
            {
                // 读不到会话信息就不做跨实例清理：误杀别的会话的实例比留着打架更糟
                Log.Error("读取当前会话失败，跳过旧实例清理", ex);
                return;
            }
            // 进程名有三种形态：DeskDrawer（安装/开发版）、DesktopFolders（更名前）、
            // DeskDrawer-<版本>-win-x64（zip 便携版）——不能只拿自己的 exe 名找，便携版名里带版本号
            var others = new List<Process>();
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    var name = process.ProcessName;
                    if (process.Id != Environment.ProcessId && process.SessionId == sessionId
                        && (name.Equals("DesktopFolders", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("DeskDrawer", StringComparison.OrdinalIgnoreCase)))
                    {
                        others.Add(process);
                    }
                    else
                    {
                        process.Dispose();
                    }
                }
                catch
                {
                    // 刚退出或读不到信息：不碰它
                    process.Dispose();
                }
            }
            foreach (var process in others)
            {
                var pid = 0;
                try
                {
                    pid = process.Id;
                    process.Refresh();
                    if (process.HasExited)
                    {
                        continue;
                    }
                    var signaled = false;
                    try
                    {
                        using var kill = EventWaitHandle.OpenExisting("Local\\DeskDrawer_Kill_" + pid);
                        kill.Set();
                        signaled = true;
                    }
                    catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
                    {
                        // 打不开开关：多半是还没有这个机制的旧版本
                    }
                    if (signaled && process.WaitForExit(5000))
                    {
                        Log.Info("旧实例已保存配置并退出: pid " + pid);
                        continue;
                    }
                    process.Kill();
                    process.WaitForExit(3000);
                    Log.Info("旧实例未响应，已强制结束: pid " + pid);
                }
                catch (Exception ex)
                {
                    Log.Error("关闭旧实例失败: pid " + pid, ex);
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        /// Lets the caller of --exit (the uninstaller) wait until the main instance has actually exited.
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
            // 默认 420×300 吸附到整格（约 5 列 × 2 行），新抽屉不留右侧空隙
            var (width, height) = FolderWindow.SnapSize(
                (int)Math.Ceiling(420 * scale), (int)Math.Ceiling(300 * scale), scale,
                FolderWindow.TileWidthFor(Settings.DefaultIconSize),
                FolderWindow.TileHeightFor(Settings.DefaultIconSize));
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

        /// Removes the panel without deleting the files in its directory.
        public void RemoveFolder(FolderConfig cfg)
        {
            Config.Config.Folders.Remove(cfg);
            Find(cfg)?.Close();
            Config.SaveDebounced();
        }

        public void NewFolderDialog() => CreatePanelDialog(todo: false);

        /// Shows the "新建待办" dialog and creates a panel that starts in the to-do view.
        public void NewTodoDialog() => CreatePanelDialog(todo: true);

        /// Shared by the two "new" entry points: asks for a name + storage directory, then creates the directory and the panel.
        private void CreatePanelDialog(bool todo)
        {
            var dialog = FolderEditDialog.ShowNew(DialogPlacement.CursorPoint(), todo);
            if (dialog == null)
            {
                return;
            }
            var cfg = NewFolderConfig(dialog.FolderName, dialog.DirectoryPath);
            // 待办面板就是一个普通面板，只是视图不同
            if (todo)
            {
                cfg.ViewMode = ViewMode.Todo;
            }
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

        /// Applies an edit from FolderEditDialog: renames the on-disk directory when the path changed
        /// (so the files stay with the panel), then reloads the panel and saves.
        /// Returns false when the rename failed; the config is left untouched in that case.
        public bool ApplyFolderEdit(FolderConfig cfg, string newName, string newDirectory)
        {
            var oldDirectory = cfg.Directory;
            if (!SameDirectory(oldDirectory, newDirectory)
                && Directory.Exists(oldDirectory)
                && !Directory.Exists(newDirectory))
            {
                try
                {
                    // 目录路径变了：把原目录整个改名（跨父目录时即为移动），内容原样保留
                    Directory.Move(oldDirectory, newDirectory);
                }
                catch (Exception ex)
                {
                    Log.Error("目录改名失败: " + oldDirectory + " -> " + newDirectory, ex);
                    MessageBox.Show("目录改名失败：" + ex.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }
            cfg.Name = newName;
            cfg.Directory = newDirectory;
            Find(cfg)?.ReloadFromConfig();
            Config.SaveDebounced();
            RefreshSettingsList();
            return true;
        }

        /// Compares two directory paths ignoring case and trailing separators.
        private static bool SameDirectory(string a, string b) =>
            string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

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
            // 托盘双击时本进程不在前台，普通的 Show/Activate 会被系统拒绝激活，
            // 窗口显示出来但不带前台焦点，随后被桌面层压住，看起来像“闪一下就最小化”；
            // 这里借前台线程强制把设置窗口顶到前台（含最小化时还原）
            Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_settings).Handle);
        }

        /// Refreshes the settings window's folder list when it is open (called after a folder's settings were changed elsewhere).
        public void RefreshSettingsList() => _settings?.RefreshList();

        /// The "Add to context menu" switches in the tray and in the settings both go through here.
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

        /// Applies after the "Add to context menu" switch or the folders change: writes or deletes the registry keys; failures are only logged.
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

        /// The desktop was clicked (the desktop icon host became the foreground): clears the panels' selection,
        /// consistent with Explorer where a click on the desktop clears the icon selection.
        private void ClearAllSelections()
        {
            // 事件在排队期间前台又变了（用户很快点回了某个面板或别的窗口）：跳过，别误清新选中的条目
            if (Native.GetForegroundWindow() != DesktopLayer.Instance.Host)
            {
                return;
            }
            foreach (var window in Folders.ToList())
            {
                window.ClearSelection();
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
            foreach (var registration in new[] { _showRegistration, _requestRegistration, _exitRegistration, _killRegistration })
            {
                registration?.Unregister(null);
            }
            (_showEvent as IDisposable)?.Dispose();
            (_requestEvent as IDisposable)?.Dispose();
            (_exitEvent as IDisposable)?.Dispose();
            (_killEvent as IDisposable)?.Dispose();
            // 注意：不要在这里 ReleaseMutex——第二实例创建 Mutex 时并未获得所有权，
            // 对不属于自己的 Mutex 调 ReleaseMutex 会抛异常并弹错误框；进程退出会自动释放
        }
    }
}
