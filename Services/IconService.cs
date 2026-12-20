using System;
using System.Collections.Concurrent;
using System.IO;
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

    public static void GetIconAsync(string path, long lastWriteTick, int size, double dpi, Action<BitmapSource?> callback)
    {
        var key = path + "|" + lastWriteTick + "|" + size + "|" + Math.Round(dpi);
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
                icon = Load(path, size, dpi);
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

    private static BitmapSource? Load(string path, int size, double dpi)
    {
        // 主路径：让 shell 解析真实图标（desktop.ini 自定义图标 / 系统特殊文件夹 / .lnk 目标 + 角标）
        var icon = TryLoadViaItemFactory(path, size, dpi);
        if (icon != null)
        {
            return icon;
        }
        // 回退：SHGetFileInfo + 系统图像列表（老链路，兜底）
        return LoadFromImageList(path, size);
    }

    private static BitmapSource? TryLoadViaItemFactory(string path, int size, double dpi)
    {
        var iid = Native.IID_IShellItemImageFactory;
        var hr = Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        if (hr != 0 || factory == null)
        {
            return null;
        }

        // 文件夹不能带 SIIGBF_ICONONLY（#5）：资源管理器 48px 中等图标视图显示的是
        // "文件夹轮廓 + 内容预览瓦片"的缩略图，ICONONLY 会强制退回无预览的纯色文件夹图标，
        // 看起来就成了"空文件夹图标"，与资源管理器不一致。文件与 .lnk 仍用 ICONONLY
        // （文件按类型图标显示、.lnk 显示目标图标 + 角标，与资源管理器一致且提取更快）。
        // 一律请求 256px 原图：GetImage 直接按小尺寸出图时 shell 用近邻式廉价缩放，
        // 边缘带硬锯齿（实测 48px 请求的位图 alpha 边缘过渡 ~0.2px，桌面 ~3.5px）；
        // 从 256 原图由 WPF HighQuality 缩小到档位尺寸，与资源管理器（jumbo 图标缩小）
        // 视觉一致且平滑。
        var flags = Directory.Exists(path)
            ? Native.SIIGBF_BIGGERSIZEOK
            : Native.SIIGBF_ICONONLY | Native.SIIGBF_BIGGERSIZEOK;
        hr = factory.GetImage(new Native.SIZE(256, 256), flags, out var hbmp);
        if (hr != 0 || hbmp == IntPtr.Zero)
        {
            return null;
        }
        return FromHBitmap(hbmp, dpi);
    }

    /// HBITMAP → Pbgra32 位图。GetImage 返回的是 32bpp（premultiplied alpha）DIB，
    /// CreateBitmapSourceFromHBitmap 会丢弃 alpha 导致半透明边缘发黑，所以用 GetDIBITS 自己读像素；
    /// Pbgra32 同为 premultiplied BGRA 布局，像素可直接按字节拷贝。
    /// HBITMAP 的所有权在本方法内，任何分支都必须 DeleteObject，避免 GDI 句柄泄漏。
    private static BitmapSource? FromHBitmap(IntPtr hbmp, double dpi)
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

            // 部分图标（如外挂 .ico 只有 16/32/64 小帧）shell 拒绝放大到 256，
            // 会把小图案居中贴在大画布上，四周全是透明留白；直接显示图案只占
            // 格子中央一小块。检测 alpha 内容占比，过小则裁掉留白、按内容补成
            // 正方形（留 3% 边距），让图案与其它图标一样撑满显示盒。
            // 内容占比正常（≥72%）的图标不动，保持与桌面完全一致。
            if (hasAlpha)
            {
                var (bx, by, bw, bh) = MeasureAlphaBounds(pixels, width, height);
                if (bw > 0 && bh > 0)
                {
                    var contentSide = Math.Max(bw, bh);
                    var canvasSide = Math.Max(width, height);
                    if (contentSide * 10 < canvasSide * 7)
                    {
                        var target = (int)Math.Round(contentSide * 1.06);
                        if (target > 0)
                        {
                            var trimmed = BuildSquare(pixels, width, bx, by, bw, bh, target);
                            var padded = BitmapSource.Create(target, target, dpi, dpi, PixelFormats.Pbgra32, null, trimmed, target * 4);
                            padded.Freeze();
                            return padded;
                        }
                    }
                }
            }

            // 位图标成显示器实际缩放（125% → 120）。位图是 256px 原图，自然尺寸远大于
            // UI 显示盒，Image 的 HighQuality 缩小负责平滑边缘（桌面图标同款管线）
            var source = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Pbgra32, null, pixels, width * 4);
            source.Freeze();
            return source;
        }
        finally
        {
            Native.DeleteObject(hbmp);
        }
    }

    /// 扫描可见内容（alpha > 100）的包围盒。阈值取高是为了忽略图标自带的
    /// 淡阴影/光晕（alpha 常在 10~60，能铺满画布把包围盒撑大）。
    private static (int x, int y, int w, int h) MeasureAlphaBounds(byte[] pixels, int width, int height)
    {
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                if (pixels[row + x * 4 + 3] > 100)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < 0)
        {
            return (0, 0, 0, 0);
        }
        return (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// 把内容包围盒裁出并居中放到 target×target 的透明画布上。
    private static byte[] BuildSquare(byte[] pixels, int width, int bx, int by, int bw, int bh, int target)
    {
        var result = new byte[target * target * 4];
        var offX = (target - bw) / 2;
        var offY = (target - bh) / 2;
        for (var y = 0; y < bh; y++)
        {
            var srcRow = (by + y) * width * 4 + bx * 4;
            var dstRow = ((offY + y) * target + offX) * 4;
            Buffer.BlockCopy(pixels, srcRow, result, dstRow, bw * 4);
        }
        return result;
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
