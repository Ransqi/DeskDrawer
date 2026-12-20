using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DeskDrawer.Services;

/// 监视面板绑定的目录（以及它的父目录，用来感知目录本身被删除或改名），合并抖动后通知刷新。
public sealed class FolderWatcher : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private readonly string _directory;
    private FileSystemWatcher? _inner;
    private FileSystemWatcher? _parent;
    private CancellationTokenSource? _pending;
    private bool _disposed;

    public FolderWatcher(string directory)
    {
        _directory = directory;
        TryStart();
    }

    /// 目录内容有变化（在线程池线程上触发）。
    public event Action? Changed;

    /// 目录本身被删除（在线程池线程上触发）。
    public event Action? DirectoryGone;

    /// 目录本身被改名，参数是新路径（在线程池线程上触发）。
    public event Action<string>? DirectoryRenamed;

    private void TryStart()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        try
        {
            _inner = new FileSystemWatcher(_directory)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
            };
            _inner.Created += (_, _) => Schedule();
            _inner.Deleted += (_, _) => Schedule();
            _inner.Changed += (_, _) => Schedule();
            _inner.Renamed += (_, _) => Schedule();
            _inner.Error += (_, _) => Schedule();
            _inner.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Error("监视目录失败: " + _directory, ex);
        }

        var parent = Path.GetDirectoryName(_directory);
        if (string.IsNullOrEmpty(parent))
        {
            return;
        }
        try
        {
            _parent = new FileSystemWatcher(parent)
            {
                NotifyFilter = NotifyFilters.DirectoryName,
                IncludeSubdirectories = false,
            };
            _parent.Deleted += (_, e) =>
            {
                if (SamePath(e.FullPath, _directory))
                {
                    DirectoryGone?.Invoke();
                }
            };
            _parent.Renamed += (_, e) =>
            {
                if (SamePath(e.OldFullPath, _directory))
                {
                    DirectoryRenamed?.Invoke(e.FullPath);
                }
            };
            _parent.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Error("监视父目录失败: " + parent, ex);
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void Schedule()
    {
        var cts = new CancellationTokenSource();
        var old = Interlocked.Exchange(ref _pending, cts);
        old?.Cancel();
        old?.Dispose();
        _ = Task.Delay(Delay, cts.Token).ContinueWith(
            t =>
            {
                if (!t.IsCanceled)
                {
                    Changed?.Invoke();
                }
            },
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Interlocked.Exchange(ref _pending, null)?.Cancel();
        _inner?.Dispose();
        _parent?.Dispose();
    }
}
