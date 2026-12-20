using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using DeskDrawer.Views;

namespace DeskDrawer.Services;

/// 让文件夹面板稳定停留在“桌面图标之上、普通窗口之下”的层级。
///
/// 做法参考 Rainmeter：找到承载桌面图标的顶层窗口（SHELLDLL_DefView 所在的 Progman 或 WorkerW），
/// 把面板始终插到它的正上方。无论是点击激活、Win+D 还是点击桌面，都不会把面板顶到其它窗口之上或压到桌面之下。
public sealed class DesktopLayer : IDisposable
{
    private static readonly Lazy<DesktopLayer> LazyInstance = new(() => new DesktopLayer());

    private readonly List<FolderWindow> _windows = new();
    private IntPtr _host;
    private DateTime _nextResolve = DateTime.MinValue;
    private DispatcherTimer? _timer;
    private IntPtr _hook;
    private Native.WinEventDelegate? _hookProc;

    private DesktopLayer()
    {
    }

    public static DesktopLayer Instance => LazyInstance.Value;

    public void Start()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => EnsureLayer();
        _timer.Start();

        // 桌面被激活（点击桌面、Win+D）时宿主窗口可能被抬到面板上方，前台一变化就立刻检查
        _hookProc = (_, _, _, idObject, idChild, _, _) =>
        {
            if (idObject == Native.OBJID_WINDOW && idChild == 0)
            {
                _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(EnsureLayer));
            }
        };
        _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _hookProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    public void Register(FolderWindow window)
    {
        lock (_windows)
        {
            if (!_windows.Contains(window))
            {
                _windows.Add(window);
            }
        }
    }

    public void Unregister(FolderWindow window)
    {
        lock (_windows)
        {
            _windows.Remove(window);
        }
    }

    /// 桌面图标宿主窗口的句柄；找不到时返回 IntPtr.Zero。
    public IntPtr Host
    {
        get
        {
            if (_host != IntPtr.Zero && Native.IsWindow(_host))
            {
                return _host;
            }
            if (DateTime.UtcNow < _nextResolve)
            {
                return IntPtr.Zero;
            }
            _host = ResolveHost();
            _nextResolve = DateTime.UtcNow.AddMilliseconds(500);
            return _host;
        }
    }

    public void InvalidateHost()
    {
        _host = IntPtr.Zero;
        _nextResolve = DateTime.MinValue;
    }

    private static IntPtr ResolveHost()
    {
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero && Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
        {
            return progman;
        }
        var worker = IntPtr.Zero;
        while ((worker = Native.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            if (Native.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                return worker;
            }
        }
        return IntPtr.Zero;
    }

    /// 面板应插入到哪个窗口之后（即位于它的下方）：跳过本进程的窗口，取宿主上方第一个外部窗口。
    public IntPtr ComputeInsertAfter()
    {
        var host = Host;
        if (host == IntPtr.Zero)
        {
            return Native.HWND_BOTTOM;
        }
        var w = Native.GetWindow(host, Native.GW_HWNDPREV);
        while (w != IntPtr.Zero && IsOwn(w))
        {
            w = Native.GetWindow(w, Native.GW_HWNDPREV);
        }
        if (w == IntPtr.Zero || Native.IsTopmost(w))
        {
            // 宿主已是普通窗口里最靠上的（例如 Win+D 之后），此时放到普通窗口的最上层即是紧贴宿主上方
            return Native.HWND_TOP;
        }
        return w;
    }

    /// 把面板放到桌面层。必须在窗口已创建之后调用。
    public void Place(FolderWindow window)
    {
        if (window.Handle == IntPtr.Zero)
        {
            return;
        }
        Native.SetWindowPos(window.Handle, ComputeInsertAfter(), 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    /// 检查所有可见面板是否仍紧贴在宿主上方，不是就整体复位。
    public void EnsureLayer()
    {
        var host = Host;
        if (host == IntPtr.Zero)
        {
            return;
        }

        FolderWindow[] windows;
        lock (_windows)
        {
            windows = _windows.Where(w => w.IsVisible && w.Handle != IntPtr.Zero).ToArray();
        }
        if (windows.Length == 0)
        {
            return;
        }

        var above = new HashSet<IntPtr>();
        for (var w = Native.GetWindow(host, Native.GW_HWNDPREV); w != IntPtr.Zero && IsOwn(w); w = Native.GetWindow(w, Native.GW_HWNDPREV))
        {
            above.Add(w);
        }
        if (windows.All(w => above.Contains(w.Handle)))
        {
            return;
        }

        // 按当前 z 序从下往上重新插入，保持面板之间原有的相对顺序
        foreach (var window in windows.OrderByDescending(w => ZOrderRank(w.Handle)))
        {
            Place(window);
        }
    }

    /// 从 z 序顶端数下来的序号，越小越靠上。
    private static int ZOrderRank(IntPtr hwnd)
    {
        var rank = 0;
        for (var w = Native.GetWindow(IntPtr.Zero, Native.GW_HWNDFIRST); w != IntPtr.Zero; w = Native.GetWindow(w, Native.GW_HWNDNEXT))
        {
            if (w == hwnd)
            {
                return rank;
            }
            rank++;
        }
        return int.MaxValue;
    }

    private static bool IsOwn(IntPtr hwnd)
    {
        return Native.GetWindowThreadProcessId(hwnd, out var pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    public void Dispose()
    {
        _timer?.Stop();
        _timer = null;
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        _hookProc = null;
    }
}
