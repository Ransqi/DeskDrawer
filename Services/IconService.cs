using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskDrawer.Services;

/// Extracts shell icons from the system image list (shortcuts show the icon of their target).
public static class IconService
{
    private const int SHIL_EXTRALARGE = 2;   // 48px
    private const int SHIL_JUMBO = 4;        // 256px
    private const uint ILD_TRANSPARENT = 0x1;

    private static readonly ConcurrentDictionary<string, BitmapSource?> Cache = new();
    private static readonly SemaphoreSlim Gate = new(2);
    private static IntPtr _list48, _list256;

    /// Pre-fetches the system image list on the UI thread (STA) so that background threads can reuse it directly afterwards.
    public static void Initialize()
    {
        GetImageList(SHIL_EXTRALARGE);
        GetImageList(SHIL_JUMBO);
    }

    public static void GetIconAsync(string path, long lastWriteTick, int size, Action<BitmapSource?> callback)
    {
        var key = path + "|" + lastWriteTick + "|" + size;
        if (Cache.TryGetValue(key, out var hit))
        {
            Post(callback, hit);
            return;
        }

        Task.Run(() =>
        {
            BitmapSource? icon;
            try
            {
                icon = Load(path, size);
            }
            catch (Exception ex)
            {
                Log.Error("加载图标失败: " + path, ex);
                icon = null;
            }
            if (icon != null)
            {
                Cache[key] = icon;
            }
            Post(callback, icon);
        });
    }

    private static void Post(Action<BitmapSource?> callback, BitmapSource? icon)
    {
        var app = Application.Current;
        if (app == null)
        {
            return;
        }
        app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => callback(icon)));
    }

    private static BitmapSource? Load(string path, int size)
    {
        var list = GetImageList(size <= 48 ? SHIL_EXTRALARGE : SHIL_JUMBO);
        if (list == IntPtr.Zero)
        {
            return null;
        }

        var info = new Native.SHFILEINFO();
        var res = Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_SYSICONINDEX);
        if (res == IntPtr.Zero || info.iIcon < 0)
        {
            return null;
        }

        Gate.Wait();
        try
        {
            // 图像列表不是线程安全的，取图标时串行化
            var hIcon = Native.ImageList_GetIcon(list, info.iIcon, ILD_TRANSPARENT);
            if (hIcon == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                Native.DestroyIcon(hIcon);
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static IntPtr GetImageList(int shil)
    {
        lock (Cache)
        {
            var cached = shil == SHIL_JUMBO ? _list256 : _list48;
            if (cached != IntPtr.Zero)
            {
                return cached;
            }
            var hr = Native.GetSystemImageList(shil, out var list);
            if (hr != 0 || list == IntPtr.Zero)
            {
                Log.Error($"SHGetImageList({shil}) 失败，hr=0x{hr:X8} threadApartment={Thread.CurrentThread.GetApartmentState()}");
                return IntPtr.Zero;
            }
            if (shil == SHIL_JUMBO)
            {
                _list256 = list;
            }
            else
            {
                _list48 = list;
            }
            return list;
        }
    }
}
