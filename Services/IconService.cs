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

/// Extracts shell icons for drawer entries (shortcuts show the icon of their target).
/// 主路径走 IShellItemImageFactory::GetImage：由 shell 自己解析 desktop.ini 自定义文件夹图标、
/// 桌面/下载等系统特殊文件夹图标，以及 .lnk 目标图标（自动带快捷方式角标），与资源管理器一致（#5/#9）。
/// 失败时回退到旧的 SHGetFileInfo + 系统图像列表链路（兜底，保证总能出图标）。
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
        // 主路径：让 shell 解析真实图标（desktop.ini 自定义图标 / 系统特殊文件夹 / .lnk 目标 + 角标）
        var icon = TryLoadViaItemFactory(path, size);
        if (icon != null)
        {
            return icon;
        }
        // 回退：SHGetFileInfo + 系统图像列表（老链路，兜底）
        return LoadFromImageList(path, size);
    }

    private static BitmapSource? TryLoadViaItemFactory(string path, int size)
    {
        var iid = Native.IID_IShellItemImageFactory;
        var hr = Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        if (hr != 0 || factory == null)
        {
            return null;
        }

        // ICONONLY：只要图标不要缩略图；BIGGERSIZEOK：允许返回稍大的原图，交给 UI 缩小以保证清晰
        hr = factory.GetImage(new Native.SIZE(size, size), Native.SIIGBF_ICONONLY | Native.SIIGBF_BIGGERSIZEOK, out var hbmp);
        if (hr != 0 || hbmp == IntPtr.Zero)
        {
            return null;
        }
        return FromHBitmap(hbmp);
    }

    /// HBITMAP → Pbgra32 位图。GetImage 返回的是 32bpp（premultiplied alpha）DIB，
    /// CreateBitmapSourceFromHBitmap 会丢弃 alpha 导致半透明边缘发黑，所以用 GetDIBITS 自己读像素；
    /// Pbgra32 同为 premultiplied BGRA 布局，像素可直接按字节拷贝。
    /// HBITMAP 的所有权在本方法内，任何分支都必须 DeleteObject，避免 GDI 句柄泄漏。
    private static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        try
        {
            if (!Native.GetBitmapDimensions(hbmp, out var width, out var height) || width <= 0 || height <= 0)
            {
                return null;
            }
            var pixels = Native.GetBitmapPixels32(hbmp, width, height);
            if (pixels == null)
            {
                return null;
            }

            // alpha 全为 0 说明是 BGRX 不透明位图（alpha 字节无意义），补成不透明；
            // 只要存在非 0 alpha，就按 premultiplied BGRA 直接交给 Pbgra32。
            var hasAlpha = false;
            var hasColor = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
                if (pixels[i - 3] != 0 || pixels[i - 2] != 0 || pixels[i - 1] != 0)
                {
                    hasColor = true;
                }
            }
            if (!hasAlpha && hasColor)
            {
                for (var i = 3; i < pixels.Length; i += 4)
                {
                    pixels[i] = 255;
                }
            }

            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            source.Freeze();
            return source;
        }
        finally
        {
            Native.DeleteObject(hbmp);
        }
    }

    /// 老链路兜底：SHGetFileInfo 拿系统图标索引，再从图像列表取 HICON。
    private static BitmapSource? LoadFromImageList(string path, int size)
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
