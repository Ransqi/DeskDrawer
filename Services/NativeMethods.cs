using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskDrawer.Services;

public static class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int GWLP_WNDPROC = -4;
    public const int WM_STYLECHANGING = 0x007C;
    public const long WS_EX_TOPMOST = 0x00000008L;
    public const long WS_EX_TRANSPARENT = 0x00000020L;
    public const long WS_EX_LAYERED = 0x00080000L;
    public const uint LWA_ALPHA = 0x2;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_APPWINDOW = 0x00040000L;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_HIDEWINDOW = 0x0080;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public static readonly IntPtr HWND_TOP = new(0);
    public static readonly IntPtr HWND_BOTTOM = new(1);

    public const uint GW_HWNDFIRST = 0;
    public const uint GW_HWNDLAST = 1;
    public const uint GW_HWNDNEXT = 2;
    public const uint GW_HWNDPREV = 3;

    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_WINDOWPOSCHANGED = 0x0047;
    public const int WM_SETTINGCHANGE = 0x001A;
    public const int WM_DPICHANGED = 0x02E0;

    public const uint GA_ROOT = 2;
    public const uint ASFW_ANY = 0xFFFFFFFF;

    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(uint dwFlags);

    public const uint MONITOR_DEFAULTTONULL = 0;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;

    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0;
    public const int OBJID_WINDOW = 0;

    public const uint SHGFI_DISPLAYNAME = 0x0200;
    public const uint SHGFI_SYSICONINDEX = 0x4000;
    public const int SHOP_FILEPATH = 2;

    public static readonly Guid IID_IImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;

        public POINT(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    public delegate void WinEventDelegate(IntPtr hHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT p);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    /// The class name of the window; returns an empty string on failure.
    public static string GetClassNameOf(IntPtr hWnd)
    {
        var sb = new StringBuilder(64);
        return GetClassName(hWnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    public static long GetWindowLongPtr(IntPtr hWnd, int index)
    {
        return IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, index).ToInt64() : GetWindowLong32(hWnd, index);
    }

    public static void SetWindowLongPtr(IntPtr hWnd, int index, long value)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hWnd, index, new IntPtr(value));
        }
        else
        {
            SetWindowLong32(hWnd, index, unchecked((int)value));
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    public static uint GetDpiForMonitorSafe(IntPtr monitor)
    {
        try
        {
            return GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0 ? x : 96u;
        }
        catch (EntryPointNotFoundException)
        {
            return 96u;
        }
    }

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    /// Shows a normal window and activates it.
    public const int SW_RESTORE = 9;

    /// <summary>
    /// Forces a window to the foreground even when the calling process is not the foreground process.
    /// When a background process (e.g. woken by a tray double-click while explorer is in the foreground) calls
    /// SetForegroundWindow, the system silently refuses it and the window opens without activation. Attaching
    /// to the foreground window's input thread makes the system treat the call as coming from the foreground.
    /// </summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            return;
        }
        var foreground = GetForegroundWindow();
        if (foreground == hwnd)
        {
            return;
        }
        var foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
        var thisThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != thisThread && AttachThreadInput(thisThread, foregroundThread, true);
        try
        {
            ShowWindow(hwnd, SW_RESTORE);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(thisThread, foregroundThread, false);
            }
        }
    }

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpProcName);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll")]
    private static extern int SHGetImageList(int iImageList, ref Guid riid, out IntPtr ppv);

    [DllImport("comctl32.dll", EntryPoint = "ImageList_GetIcon")]
    private static extern IntPtr ImageList_GetIconNative(IntPtr himl, int i, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SHObjectProperties(IntPtr hwnd, int shopType, string pszObjectName, string? pszPropertyPage);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string psz1, string psz2);

    public static int GetSystemImageList(int shil, out IntPtr list)
    {
        var iid = IID_IImageList;
        return SHGetImageList(shil, ref iid, out list);
    }

    public static IntPtr ImageList_GetIcon(IntPtr list, int index, uint flags) => ImageList_GetIconNative(list, index, flags);

    public static bool IsTopmost(IntPtr hWnd)
    {
        return (GetWindowLongPtr(hWnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
    }

    /// Removes the taskbar button and turns the window into a tool window (kept out of Alt-Tab), while preventing WPF from creating a hidden owner that would interfere with z-order control.
    public static void MakeToolWindow(IntPtr hWnd)
    {
        var ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hWnd, GWL_EXSTYLE, ex);
        SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    // ---- Shell 图标提取（Issue #5/#9）：IShellItemImageFactory ----
    // SHGetFileInfo 解析不了 desktop.ini 自定义文件夹图标和系统特殊文件夹图标，
    // 改由 IShellItemImageFactory::GetImage 让 shell 自己出图（与资源管理器一致）。
    public const uint SIIGBF_BIGGERSIZEOK = 0x1;   // 允许返回比请求稍大的图标，由 UI 缩小保证清晰
    public const uint SIIGBF_ICONONLY = 0x4;       // 只要图标，不要缩略图

    /// IShellItemImageFactory 的 IID（shobjidl_core.h）
    public static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    /// IShellItemImageFactory：vtable 只有 GetImage 一个方法，声明顺序不能变
    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        /// 成功时返回 HBITMAP（32bpp premultiplied alpha DIB），调用方负责 DeleteObject 释放。
        /// 注意：size 必须按 SIZE 结构体整体传值（原生签名 GetImage(SIZE, SIIGBF, HBITMAP*)）；
        /// 不能拆成两个 int——x64 下 8 字节结构只占一个寄存器，两个 int 占两个寄存器会导致
        /// 后续参数错位，shell 内部把乱值当指针写入直接访问违例崩溃。
        [PreserveSig]
        int GetImage(SIZE size, uint flags, out IntPtr phbm);
    }

    /// SIZE（windef.h）：GetImage 等按值传尺寸用的 8 字节结构
    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx;
        public int cy;
        public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; }
    }

    // ---- GDI：按 Windows 桌面图标标题的字体量文字宽度，复刻桌面文件名的折行位置 ----
    public const int SPI_GETICONTITLELOGFONT = 0x001F;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct LOGFONT
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SystemParametersInfo(int uiAction, int uiParam, ref LOGFONT pvParam, int fWinIni);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontIndirectW")]
    public static extern IntPtr CreateFontIndirect(ref LOGFONT lplf);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetTextExtentPoint32(IntPtr hdc, string lpString, int c, out SIZE lpSize);

    /// 从解析路径创建 IShellItem 并取 IShellItemImageFactory；返回 HRESULT，0 为成功
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    // ---- GDI：读取 HBITMAP 像素（GetImage 返回的位图带 alpha，CreateBitmapSourceFromHBitmap 处理不了）----
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    /// BITMAPINFOHEADER：32bpp BI_RGB 无调色板，只需传 header 本身
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;       // 负数 = top-down（第一行在顶部）
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr hgdiobj, int cb, ref BITMAP lpvObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint startScan, uint scanLines, IntPtr bits, ref BITMAPINFOHEADER bi, uint usage);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    /// 成功后区域归系统所有（不得 DeleteObject）；失败时返回 0，调用方负责 DeleteObject
    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("user32.dll")]
    public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte alpha, uint dwFlags);

    public struct STYLESTRUCT
    {
        public uint StyleOld;
        public uint StyleNew;
    }

    public delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    public static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// 读取 HBITMAP 的宽高（height 已取绝对值）；失败返回 false
    public static bool GetBitmapDimensions(IntPtr hbmp, out int width, out int height)
    {
        width = height = 0;
        var bmp = new BITMAP();
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), ref bmp) == 0)
        {
            return false;
        }
        width = bmp.bmWidth;
        height = Math.Abs(bmp.bmHeight);
        return true;
    }

    /// 以 32bpp top-down BGRA 读出整幅像素；失败返回 null。
    /// GetDIBits 只要求传入一个 DC，用屏幕 DC 的兼容内存 DC 即可（不必选中任何位图）。
    public static byte[]? GetBitmapPixels32(IntPtr hbmp, int width, int height)
    {
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var dc = CreateCompatibleDC(screen);
            if (dc == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var pixels = new byte[checked(width * 4 * height)];
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    // 0 = DIB_RGB_COLORS
                    var ok = GetDIBits(dc, hbmp, 0, (uint)height, handle.AddrOfPinnedObject(), ref bi, 0) != 0;
                    return ok ? pixels : null;
                }
                finally
                {
                    handle.Free();
                }
            }
            finally
            {
                DeleteDC(dc);
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---- Shell 变更通知（Issue #9）：文件操作完成后强制 Explorer 立即重解析图标 ----
    // SHFileOperation 自带的通知偶发不够及时，Explorer 图标缓存陈旧会导致拖出后快捷方式图标丢失。
    public const int SHCNE_UPDATEITEM = 0x2000;   // 单个项变更
    public const int SHCNE_UPDATEDIR = 0x1000;    // 整个目录变更
    public const uint SHCNF_PATH = 0x5;           // dwItem1 是 Unicode 路径（SHCNF_PATHW）
    public const uint SHCNF_FLUSH = 0x1000;       // 立即处理通知，不排队

    // 导出名是 SHChangeNotify，不能用本地方法名 SHChangeNotifyNative 去找入口点（会 EntryPointNotFoundException）
    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void SHChangeNotifyNative(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// 用路径形式（SHCNF_PATH）发一条 shell 变更通知
    public static void SHChangeNotify(int wEventId, uint uFlags, string path)
    {
        var ptr = Marshal.StringToCoTaskMemUni(path);
        try
        {
            SHChangeNotifyNative(wEventId, uFlags, ptr, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }
}
