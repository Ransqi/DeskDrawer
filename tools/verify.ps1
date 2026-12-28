# 桌面抽屉的自动化验证脚本（PowerShell 5.1）
#
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify.ps1
#       powershell ... -File tools\verify.ps1 -Tests zorder,hit,watch
#
# 测试实例通过 --data-dir 使用 tools\out\data 下的独立配置，不会碰 %APPDATA% 里的正式配置。
# 截图只截取面板/对话框所在区域，输出到 tools\out\。
# 涉及鼠标和键盘的测试用 SendInput 注入真实输入。每次点击前都会确认：光标确实落到了目标位置，
# 并且目标位置上就是测试面板；发按键前确认测试面板是前台窗口。任一条件不满足就跳过，绝不盲点。
# 每段操作结束后把光标放回原处。
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\bin\Debug\net10.0-windows\DeskDrawer.exe'),
    [string]$Tests = 'zorder,hit,watch,launch,launchfile,delete,collapse,missing,rename,labelrename,menu,move,resize,snap,multiselect,deskclear,dragout,dragsettings,ctxmenu,arrange,listview,viewbutton,todo,theme,settings,manage,autostart',
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
# param 里的 [string] 类型约束会一直生效，拆分结果必须放到另一个变量里
$TestNames = @($Tests -split '[,\s]+' | Where-Object { $_ })
$Out = Join-Path $PSScriptRoot 'out'
$DataRoot = Join-Path $Out 'data'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -ItemType Directory -Force -Path $Out | Out-Null

# 用户自己的旧版实例可能正在运行（进程名 DesktopFolders 或 DeskDrawer）：测试只新增一个进程，绝不碰它。
# 启动项的两个值名都可能属于用户：测试开始前先备份，结束后恢复原样。
$script:ForeignIds = @()
$script:RunBackup = @{}
function Get-AppProcesses { return @(Get-Process DeskDrawer, DesktopFolders -ErrorAction SilentlyContinue) }
function Backup-RunValues {
    $script:RunBackup = @{}
    foreach ($name in 'DeskDrawer', 'DesktopFolders') {
        $script:RunBackup[$name] = (Get-ItemProperty $RunKey -ErrorAction SilentlyContinue).$name
    }
}
function Restore-RunValues {
    foreach ($name in 'DeskDrawer', 'DesktopFolders') {
        $orig = $script:RunBackup[$name]
        Remove-ItemProperty -Path $RunKey -Name $name -ErrorAction SilentlyContinue
        if ($orig) { New-ItemProperty -Path $RunKey -Name $name -Value $orig -PropertyType String -ErrorAction SilentlyContinue | Out-Null }
    }
}
Backup-RunValues

# 用户自己的右键菜单键（旧版的、新版的都可能有）：测试实例会覆盖它们，结束后原样恢复。
# 路径里的 * 对 PowerShell 是通配符，读写这类键一律用 -LiteralPath
$script:MenuKeys = @(
    'Software\Classes\AllFilesystemObjects\shell\DeskDrawer',
    'Software\Classes\*\shell\DeskDrawer',
    'Software\Classes\Directory\shell\DeskDrawer',
    'Software\Classes\Directory\Background\shell\DeskDrawer',
    'Software\Classes\DesktopBackground\shell\DeskDrawer'
)
$script:RegBackupDir = Join-Path $env:TEMP ("deskdrawer-verify-reg-" + [Guid]::NewGuid().ToString('N'))
$script:RegBackupOk = @{}
# 测试前不存在的两个父键，结束时把测试留下的空壳也清掉
$script:HadStarKey = Test-Path -LiteralPath 'HKCU:\Software\Classes\*'
$script:HadDesktopBgKey = Test-Path -LiteralPath 'HKCU:\Software\Classes\DesktopBackground'
function Backup-ContextMenuKeys {
    New-Item -ItemType Directory -Force -Path $script:RegBackupDir | Out-Null
    for ($i = 0; $i -lt $script:MenuKeys.Count; $i++) {
        $key = $script:MenuKeys[$i]
        $script:RegBackupOk[$key] = $false
        if (Test-Path -LiteralPath ("HKCU:" + $key)) {
            $file = Join-Path $script:RegBackupDir ('{0}.reg' -f $i)
            & reg.exe export ("HKCU\" + $key) $file /y | Out-Null
            $script:RegBackupOk[$key] = ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $file))
        }
    }
}
function Remove-EmptyParent([string]$parent) {
    # $parent 形如 'HKCU:\X\Y'：它自己没有值、只剩一个空的 shell 子键时整个删掉
    $key = Get-Item -LiteralPath $parent -ErrorAction SilentlyContinue
    if (-not $key -or $key.ValueCount -ne 0 -or $key.SubKeyCount -ne 1) { return }
    $shellKey = Get-Item -LiteralPath ($parent + '\shell') -ErrorAction SilentlyContinue
    if ($shellKey -and $shellKey.ValueCount -eq 0 -and $shellKey.SubKeyCount -eq 0) {
        Remove-Item -LiteralPath $parent -Recurse -Force -ErrorAction SilentlyContinue
    }
}
function Restore-ContextMenuKeys {
    foreach ($key in $script:MenuKeys) {
        Remove-Item -LiteralPath ("HKCU:" + $key) -Recurse -Force -ErrorAction SilentlyContinue
    }
    for ($i = 0; $i -lt $script:MenuKeys.Count; $i++) {
        if ($script:RegBackupOk[$script:MenuKeys[$i]]) {
            & reg.exe import (Join-Path $script:RegBackupDir ('{0}.reg' -f $i)) | Out-Null
        }
    }
    if (-not $script:HadStarKey) { Remove-EmptyParent 'HKCU:\Software\Classes\*' }
    if (-not $script:HadDesktopBgKey) { Remove-EmptyParent 'HKCU:\Software\Classes\DesktopBackground' }
    Remove-Item -LiteralPath $script:RegBackupDir -Recurse -Force -ErrorAction SilentlyContinue
}
Backup-ContextMenuKeys

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class W {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; public int Width { get { return Right - Left; } } public int Height { get { return Bottom - Top; } } }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] public struct INPUTK { [FieldOffset(0)] public uint type; [FieldOffset(8)] public ushort wVk; [FieldOffset(10)] public ushort wScan; [FieldOffset(12)] public uint dwFlags; }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUTK[] inputs, int size);

    public const uint MouseMove = 0x0001, MouseLeftDown = 0x0002, MouseLeftUp = 0x0004, MouseRightDown = 0x0008, MouseRightUp = 0x0010;
    public const ushort VkF2 = 0x71, VkEnter = 0x0D, VkEscape = 0x1B, VkDelete = 0x2E, VkA = 0x41, VkControl = 0x11, VkZ = 0x5A;

    // 只按下 / 只抬起一个键（用来按住 Ctrl 之类的修饰键）
    public static uint SendKeyDown(ushort vk) {
        var d = new INPUTK(); d.type = 1; d.wVk = vk;
        return SendInput(1, new INPUTK[] { d }, Marshal.SizeOf(typeof(INPUTK)));
    }
    public static uint SendKeyUp(ushort vk) {
        var u = new INPUTK(); u.type = 1; u.wVk = vk; u.dwFlags = 2;
        return SendInput(1, new INPUTK[] { u }, Marshal.SizeOf(typeof(INPUTK)));
    }

    // 组合键：按住 Ctrl 再按一次 vk（Ctrl+A 之类）
    public static uint SendChord(ushort vk) {
        var ctlDown = new INPUTK(); ctlDown.type = 1; ctlDown.wVk = VkControl;
        var keyDown = new INPUTK(); keyDown.type = 1; keyDown.wVk = vk;
        var keyUp = new INPUTK(); keyUp.type = 1; keyUp.wVk = vk; keyUp.dwFlags = 2;
        var ctlUp = new INPUTK(); ctlUp.type = 1; ctlUp.wVk = VkControl; ctlUp.dwFlags = 2;
        return SendInput(4, new INPUTK[] { ctlDown, keyDown, keyUp, ctlUp }, Marshal.SizeOf(typeof(INPUTK)));
    }

    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string TitleOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static uint PidOf(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
    public static List<IntPtr> WindowsOf(uint pid) {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static List<IntPtr> AllWindows() {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { if (IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static IntPtr FindByTitle(uint pid, string title) { foreach (var h in WindowsOf(pid)) if (TitleOf(h) == title) return h; return IntPtr.Zero; }
    public static IntPtr DesktopHost() {
        var progman = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
        if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return progman;
        var w = IntPtr.Zero;
        while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            if (FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return w;
        return IntPtr.Zero;
    }
    public static IntPtr Below(IntPtr h) { return GetWindow(h, 2); }
    public static IntPtr Above(IntPtr h) { return GetWindow(h, 3); }
    public static bool IsTransparent(IntPtr h) { return (GetWindowLong(h, -20) & 0x20) != 0; }
    public static bool IsToolWindow(IntPtr h) { return (GetWindowLong(h, -20) & 0x80) != 0; }
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    // DWM 已隐藏（cloaked）的窗口：挂起的 UWP 应用框架窗口、文本输入宿主的整屏核心窗口等，
    // IsWindowVisible 仍为真，但用户看不见、也不挡鼠标
    public static bool IsCloaked(IntPtr h) { int c; return DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0; }
    // 分层窗口（WS_EX_LAYERED）：NVIDIA GeForce Overlay 之类的覆盖层，可能整片透明、点不到；
    // 是否真挡住交给采样点的命中检查去判，不按矩形算障碍物
    public static bool IsLayered(IntPtr h) { return (GetWindowLong(h, -20) & 0x80000) != 0; }

    // 把光标绝对定位到虚拟屏幕坐标 (x,y)，可同时附带按键动作。
    // 多显示器时虚拟屏幕可能从负坐标开始，必须带 VIRTUALDESK 标志，否则会被映射到主显示器上
    public static uint SendMouse(int x, int y, uint flags) {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        var input = new INPUT();
        input.type = 0;
        input.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
        input.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        input.mi.dwFlags = 0x8000 | 0x4000 | MouseMove | flags;
        return SendInput(1, new INPUT[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }

    // 按一次键（按下并抬起）
    public static uint SendKey(ushort vk) {
        var down = new INPUTK(); down.type = 1; down.wVk = vk;
        var up = new INPUTK(); up.type = 1; up.wVk = vk; up.dwFlags = 2;
        return SendInput(2, new INPUTK[] { down, up }, Marshal.SizeOf(typeof(INPUTK)));
    }

    // 以 Unicode 方式逐字输入
    public static uint SendText(string text) {
        uint sent = 0;
        foreach (char ch in text) {
            var down = new INPUTK(); down.type = 1; down.wScan = ch; down.dwFlags = 4;
            var up = new INPUTK(); up.type = 1; up.wScan = ch; up.dwFlags = 4 | 2;
            sent += SendInput(2, new INPUTK[] { down, up }, Marshal.SizeOf(typeof(INPUTK)));
        }
        return sent;
    }
}
'@
# 不弹任何界面地按“类键”构造默认右键菜单，返回顶层菜单项的文字（全部读 HKCU 下的键）
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class ShellMenu {
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryContextMenuFn(IntPtr self, IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
    [StructLayout(LayoutKind.Sequential)]
    public struct DEFCONTEXTMENU {
        public IntPtr hwnd; public IntPtr pcmcb; public IntPtr pidlFolder; public IntPtr psv;
        public uint cidl; public IntPtr apidl; public IntPtr punkAssociationInfo; public uint cKeys; public IntPtr aKeys;
    }
    [DllImport("shell32.dll")] static extern int SHCreateDefaultContextMenu(ref DEFCONTEXTMENU pdcm, ref Guid riid, out IntPtr ppv);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegOpenKeyEx(UIntPtr hKey, string subKey, int options, int samDesired, out IntPtr result);
    [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuStringW(IntPtr h, int id, StringBuilder sb, int max, uint flags);

    public static string[] TopLevel(string[] classKeys) {
        var handles = new IntPtr[classKeys.Length];
        try {
            for (int i = 0; i < classKeys.Length; i++) {
                Marshal.ThrowExceptionForHR(RegOpenKeyEx(new UIntPtr(0x80000001u), classKeys[i], 0, 0x20019, out handles[i]));
            }
            var pinned = GCHandle.Alloc(handles, GCHandleType.Pinned);
            try {
                var dcm = new DEFCONTEXTMENU();
                dcm.cKeys = (uint)classKeys.Length;
                dcm.aKeys = pinned.AddrOfPinnedObject();
                Guid iid = new Guid("000214E4-0000-0000-C000-000000000046");
                IntPtr cm;
                Marshal.ThrowExceptionForHR(SHCreateDefaultContextMenu(ref dcm, ref iid, out cm));
                try {
                    IntPtr menu = CreatePopupMenu();
                    try {
                        var qcm = (QueryContextMenuFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(cm), 3 * IntPtr.Size), typeof(QueryContextMenuFn));
                        Marshal.ThrowExceptionForHR(qcm(cm, menu, 0, 1, 0x7fff, 0));
                        var names = new List<string>();
                        int n = GetMenuItemCount(menu);
                        for (int i = 0; i < n; i++) {
                            var sb = new StringBuilder(256);
                            GetMenuStringW(menu, i, sb, 256, 0x400);
                            names.Add(sb.ToString());
                        }
                        return names.ToArray();
                    }
                    finally { DestroyMenu(menu); }
                }
                finally { Marshal.Release(cm); }
            }
            finally { pinned.Free(); }
        }
        finally {
            for (int i = 0; i < handles.Length; i++) { if (handles[i] != IntPtr.Zero) { RegCloseKey(handles[i]); } }
        }
    }
}
'@
# 每显示器 DPI 感知（-4 = PER_MONITOR_AWARE_V2）：多台显示器缩放比例不同时，坐标才是真实像素
if (-not [W]::SetProcessDpiAwarenessContext([IntPtr](-4))) { [void][W]::SetProcessDPIAware() }

$script:Fail = 0
$script:Proc = $null
$script:Skipped = $false

function Check([bool]$cond, [string]$msg) {
    if ($cond) { Write-Host "PASS  $msg" -ForegroundColor Green }
    else { $script:Fail++; Write-Host "FAIL  $msg" -ForegroundColor Red }
}
function Info([string]$msg) { Write-Host "      $msg" -ForegroundColor DarkGray }
function Pt([int]$x, [int]$y) { return New-Object W+POINT -ArgumentList $x, $y }
function Rect-Of([IntPtr]$h) { $r = New-Object W+RECT; [void][W]::GetWindowRect($h, [ref]$r); return $r }
function Panel([string]$title) { return [W]::FindByTitle([uint32]$script:Proc.Id, $title) }
function Scale-Of([IntPtr]$h) { if ($h -eq [IntPtr]::Zero) { return 1.0 }; return [W]::GetDpiForWindow($h) / 96.0 }
# 面板句柄取不到（窗口刚被销毁/重建等瞬态）时置 Skipped，避免后续 Rect/Scale 全 0 导致 0/0 转 int 崩溃
function Require-Panel([string]$title) {
    $h = Panel $title
    if ($h -eq [IntPtr]::Zero) { Info "SKIP  找不到面板「$title」（句柄瞬态失效）"; $script:Skipped = $true }
    return $h
}

# ---- UI 自动化辅助 ----
function Find-Elements([IntPtr]$root, [System.Windows.Automation.ControlType]$type) {
    $el = [System.Windows.Automation.AutomationElement]::FromHandle($root)
    if (-not $el) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    $all = $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $list = @(); foreach ($e in $all) { $list += $e }
    # 直接输出数组让管道展开，调用方用 @(...) 或 foreach 接
    return $list
}
function Find-ByPrefix([IntPtr]$root, [System.Windows.Automation.ControlType]$type, [string]$prefix) {
    foreach ($e in (Find-Elements $root $type)) { if ($e.Current.Name -like "$prefix*") { return $e } }
    return $null
}
function Item-Names([IntPtr]$h) {
    $names = @(); foreach ($e in (Find-Elements $h ([System.Windows.Automation.ControlType]::ListItem))) { $names += $e.Current.Name }
    return ,$names
}
# 按 AutomationId（WPF 里等于 x:Name）和控件类型找元素
function Find-ById([IntPtr]$root, [System.Windows.Automation.ControlType]$type, [string]$id) {
    $el = [System.Windows.Automation.AutomationElement]::FromHandle($root)
    if (-not $el) { return $null }
    $cond1 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    $cond2 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $cond = New-Object System.Windows.Automation.AndCondition($cond1, $cond2)
    return $el.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}
# 截图只取窗口自身的内容（PrintWindow + PW_RENDERFULLCONTENT）：不受其它窗口遮挡影响，也不会拍到桌面上的其它东西
function Save-Shot([IntPtr]$h, [string]$name) {
    $r = Rect-Of $h
    $bmp = New-Object System.Drawing.Bitmap -ArgumentList $r.Width, $r.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [W]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc)
    if (-not $ok) { $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size -ArgumentList $r.Width, $r.Height)) }
    $path = Join-Path $Out "$name.png"
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Info "截图: $path"
}

# ---- 真实输入辅助 ----
function Invoke-WithMouse([scriptblock]$body) {
    $orig = New-Object W+POINT; [void][W]::GetCursorPos([ref]$orig)
    try { & $body }
    finally { [void][W]::SendMouse($orig.X, $orig.Y, 0) }
}
# 把光标移到目标点，并确认：光标确实到了那里（坐标换算没问题），而且那里确实是测试面板（没有被其它窗口遮挡）
function Aim([IntPtr]$panel, [int]$x, [int]$y) {
    $script:Skipped = $true
    $sent = [W]::SendMouse($x, $y, 0)
    Start-Sleep -Milliseconds 120
    $now = New-Object W+POINT
    [void][W]::GetCursorPos([ref]$now)
    if ($sent -eq 0 -or [Math]::Abs($now.X - $x) -gt 3 -or [Math]::Abs($now.Y - $y) -gt 3) {
        Info ("SKIP  光标没有落到目标位置（SendInput={0}，目标 ({1},{2})，实际 ({3},{4})）" -f $sent, $x, $y, $now.X, $now.Y)
        return $false
    }
    $under = [W]::WindowFromPoint((Pt $x $y))
    if ($under -ne $panel) {
        Info "SKIP  面板被其它窗口遮挡（命中 class=$([W]::ClassOf($under)) title='$([W]::TitleOf($under))'）"
        return $false
    }
    $script:Skipped = $false
    return $true
}
function Click-At([int]$x, [int]$y) {
    [void][W]::SendMouse($x, $y, [W]::MouseLeftDown); Start-Sleep -Milliseconds 30
    [void][W]::SendMouse($x, $y, [W]::MouseLeftUp)
}
function DoubleClick-At([int]$x, [int]$y) {
    Click-At $x $y; Start-Sleep -Milliseconds 80
    Click-At $x $y
}
# 可靠的双击：用 SendMessage 发 WM_LBUTTONDBLCLK（SendInput 的成对点击 WPF 不识别为双击）。参数是屏幕坐标
function DoubleClick-Send([IntPtr]$h, [int]$x, [int]$y) {
    $p = Pt $x $y
    [void][W]::ScreenToClient($h, [ref]$p)
    $lp = [IntPtr]([int64](($p.Y -band 0xFFFF) -shl 16) -bor [int64]($p.X -band 0xFFFF))
    $mk = [IntPtr]1
    [void][W]::SendMessage($h, 0x0200, [IntPtr]::Zero, $lp)   # WM_MOUSEMOVE
    [void][W]::SendMessage($h, 0x0201, $mk, $lp)              # WM_LBUTTONDOWN
    [void][W]::SendMessage($h, 0x0202, [IntPtr]::Zero, $lp)   # WM_LBUTTONUP
    [void][W]::SendMessage($h, 0x0203, $mk, $lp)              # WM_LBUTTONDBLCLK
    [void][W]::SendMessage($h, 0x0202, [IntPtr]::Zero, $lp)   # WM_LBUTTONUP
}
function Drag-Mouse([int]$sx, [int]$sy, [int]$ex, [int]$ey) {
    [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 60
    for ($i = 1; $i -le 8; $i++) {
        [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 8)), ($sy + [int](($ey - $sy) * $i / 8)), 0)
        Start-Sleep -Milliseconds 25
    }
    [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
}
# 按下并插值移动到终点但不抬起，调用方检查完按住时的状态后再调 Drag-End
function Drag-Begin([int]$sx, [int]$sy, [int]$ex, [int]$ey) {
    [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 60
    for ($i = 1; $i -le 8; $i++) {
        [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 8)), ($sy + [int](($ey - $sy) * $i / 8)), 0)
        Start-Sleep -Milliseconds 25
    }
    Start-Sleep -Milliseconds 300
}
function Drag-End([int]$ex, [int]$ey) {
    [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
    Start-Sleep -Milliseconds 250
}
# 只有指定窗口是前台窗口时才发按键
function Send-KeyTo([IntPtr]$window, [int]$vk) {
    if ([W]::GetForegroundWindow() -ne $window) {
        $script:Skipped = $true
        Info 'SKIP  目标窗口不是前台窗口，不发按键'
        return $false
    }
    [void][W]::SendKey($vk)
    return $true
}
# 只有指定窗口是前台窗口时才发组合键（Ctrl+vk）
function Send-ChordTo([IntPtr]$window, [int]$vk) {
    if ([W]::GetForegroundWindow() -ne $window) {
        $script:Skipped = $true
        Info 'SKIP  目标窗口不是前台窗口，不发按键'
        return $false
    }
    [void][W]::SendChord($vk)
    return $true
}
function Window-ByTitle([string]$title) { return [W]::FindByTitle([uint32]$script:Proc.Id, $title) }
# 把面板挪到一个当前不被任何可见窗口挡住的位置，避开用户正在用的窗口和其它测试面板。
# ProbeDipX/ProbeDipY：面板内额外的采样点（DIP），默认是标题栏中段；采样点下方必须是桌面才落子。
# 只挪测试实例自己的窗口；找不到空闲位置就保持原位（后续由 Aim/SKIP 保护）
function Move-PanelToFreeSpot([IntPtr]$panel, [int]$ProbeDipX = 150, [int]$ProbeDipY = 28) {
    if ($panel -eq [IntPtr]::Zero) { $script:Skipped = $true; return $false }
    $vx = [W]::GetSystemMetrics(76); $vy = [W]::GetSystemMetrics(77)
    $vw = [W]::GetSystemMetrics(78); $vh = [W]::GetSystemMetrics(79)
    $r = Rect-Of $panel; $s = Scale-Of $panel
    if ($s -le 0) { $script:Skipped = $true; return $false }
    # 障碍物 = 除桌面宿主和面板自身之外的所有可见顶层窗口（含我们自己的其它面板）。
    # DWM 已隐藏的窗口（挂起的 UWP 应用框架窗口、文本输入宿主的整屏核心窗口）用户看不见也挡不住鼠标；
    # DeskDrawer 以外进程的分层窗口（NVIDIA GeForce Overlay 之类的覆盖层）可能整片透明。这两类都不按矩形算——
    # 否则这些整屏大小的矩形会让任何位置都判为被占；真挡住了会有下面的采样点命中检查兜底。
    # DeskDrawer 面板（本进程的、或别的实例的）即使是分层 / 穿透状态也照旧算：按住 Ctrl 时它不穿透，两个面板不能叠在一起
    $obstacles = @()
    foreach ($h in [W]::AllWindows()) {
        if ($h -eq $panel) { continue }
        if ([W]::ClassOf($h) -in @('Progman', 'WorkerW')) { continue }
        if ([W]::IsCloaked($h)) { continue }
        $owner = [W]::PidOf($h)
        if ($owner -ne [uint32]$script:Proc.Id -and [W]::IsLayered($h) -and (Get-Process -Id $owner -ErrorAction SilentlyContinue).ProcessName -ne 'DeskDrawer') { continue }
        $obstacles += (Rect-Of $h)
    }
    $wd = [int]($r.Width / $s); $ht = [int]($r.Height / $s)
    $samples = @(@(150, 28), @(($wd - 60), 28), @([int]($wd / 2), [int]($ht / 2)), @(($wd - 30), ($ht - 20)), @($ProbeDipX, $ProbeDipY))
    for ($y = $vy + 40; $y -lt $vy + $vh - $r.Height - 40; $y += 60) {
        for ($x = $vx + 40; $x -lt $vx + $vw - $r.Width - 40; $x += 80) {
            # 候选矩形不能和任何障碍物相交
            $cr = @{ L = $x; T = $y; R = $x + $r.Width; B = $y + $r.Height }
            # 必须完整落在某台真实显示器内：桌面图标列表（SysListView32）的窗口矩形
            # 覆盖整个虚拟屏边界框，多显示器时虚拟屏的“死角”（无显示器的区域）也会被
            # 下面的采样当成桌面，但物理鼠标到不了那里，光标会被钳在屏幕边缘
            $onMonitor = $false
            foreach ($m in [System.Windows.Forms.Screen]::AllScreens) {
                $b = $m.Bounds
                if ($cr.L -ge $b.Left -and $cr.T -ge $b.Top -and $cr.R -le $b.Right -and $cr.B -le $b.Bottom) { $onMonitor = $true; break }
            }
            if (-not $onMonitor) { continue }
            $clear = $true
            foreach ($o in $obstacles) {
                if (-not ($cr.L -gt $o.Right -or $cr.R -lt $o.Left -or $cr.T -gt $o.Bottom -or $cr.B -lt $o.Top)) { $clear = $false; break }
            }
            if (-not $clear) { continue }
            # 采样点下方都得是桌面
            foreach ($p in $samples) {
                $hit = [W]::WindowFromPoint((Pt ($x + [int]($p[0] * $s)) ($y + [int]($p[1] * $s))))
                if ([W]::ClassOf($hit) -notin @('Progman', 'WorkerW', 'SysListView32', 'SHELLDLL_DefView')) { $clear = $false; break }
            }
            if ($clear) {
                [void][W]::SetWindowPos($panel, [IntPtr]::Zero, $x, $y, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010)
                Start-Sleep -Milliseconds 500
                return $true
            }
        }
    }
    return $false
}
# 等待应用新出现的一个可见顶层窗口（例如菜单弹窗），返回它的句柄
function Wait-Popup([IntPtr[]]$before, [int]$ms = 4000) {
    $deadline = (Get-Date).AddMilliseconds($ms)
    do {
        foreach ($h in [W]::WindowsOf([uint32]$script:Proc.Id)) {
            if ($before -notcontains $h) { Start-Sleep -Milliseconds 300; return $h }
        }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    return [IntPtr]::Zero
}
function Top-Windows { return @([W]::WindowsOf([uint32]$script:Proc.Id)) }
# 在弹窗里按名称找菜单项
function Find-MenuItem([IntPtr]$popup, [string]$name) {
    return Find-ByPrefix $popup ([System.Windows.Automation.ControlType]::MenuItem) $name
}
# 点击会立刻返回的菜单项
function Invoke-MenuItem([IntPtr]$popup, [string]$name) {
    $item = Find-MenuItem $popup $name
    if (-not $item) { return $false }
    $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    return $true
}
# 点击会弹出模式对话框的菜单项：Invoke 在对话框关闭前不会返回，所以放到另一个线程上执行
function Invoke-MenuItemAsync([IntPtr]$popup, [string]$name) {
    $item = Find-MenuItem $popup $name
    if (-not $item) { return $false }
    $ps = [powershell]::Create()
    $ps.AddScript({ param($el) $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }).AddArgument($item) | Out-Null
    $script:AsyncInvoke = $ps
    $script:AsyncHandle = $ps.BeginInvoke()
    return $true
}
function Wait-AsyncInvoke {
    if ($script:AsyncHandle) { $null = $script:AsyncInvoke.EndInvoke($script:AsyncHandle); $script:AsyncInvoke.Dispose(); $script:AsyncHandle = $null }
}
# 真实右键面板标题栏，返回弹出的菜单窗口句柄
function Open-TitleMenu([IntPtr]$panel) {
    $before = Top-Windows
    $s = Scale-Of $panel; $r = Rect-Of $panel
    $x = $r.Left + [int](150 * $s); $y = $r.Top + [int](28 * $s)
    Invoke-WithMouse {
        if (-not (Aim $panel $x $y)) { return }
        [void][W]::SendMouse($x, $y, [W]::MouseRightDown); Start-Sleep -Milliseconds 30
        [void][W]::SendMouse($x, $y, [W]::MouseRightUp)
    }
    if ($script:Skipped) { return [IntPtr]::Zero }
    return (Wait-Popup $before)
}
# 展开“图标大小/显示模式”这类子菜单并点击其中一项
function Invoke-SubMenuItem([IntPtr]$menu, [string]$parent, [string]$name) {
    $item = Find-MenuItem $menu $parent
    if (-not $item) { return $false }
    $before = Top-Windows
    $item.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $sub = Wait-Popup $before
    if ($sub -eq [IntPtr]::Zero) { return $false }
    $ok = Invoke-MenuItem $sub $name
    # 子菜单关掉后父菜单一般也会收起；没收到就按 Esc 收起
    if ([W]::IsWindow($menu) -and [W]::IsWindowVisible($menu)) {
        if ([W]::PidOf([W]::GetForegroundWindow()) -eq [uint32]$script:Proc.Id) { [void][W]::SendKey([W]::VkEscape) }
    }
    return $ok
}
function Wait-Window([string]$title, [int]$ms = 5000) {
    $deadline = (Get-Date).AddMilliseconds($ms)
    do {
        $h = Window-ByTitle $title
        if ($h -ne [IntPtr]::Zero) { return $h }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    return [IntPtr]::Zero
}
# 返回面板组最底层那个窗口下方的窗口（应当是桌面宿主）。
# 用户旧实例的面板也贴在桌面宿主上方，向下走时按进程名跳过所有应用进程的窗口（不只测试进程的 pid）
function Below-Group([IntPtr]$panel) {
    $app = @{}
    foreach ($p in (Get-AppProcesses)) { $app[[uint32]$p.Id] = $true }
    $w = $panel
    while ($w -ne [IntPtr]::Zero -and $app.ContainsKey([W]::PidOf($w))) { $w = [W]::Below($w) }
    return $w
}

# ---- 测试数据与应用生命周期 ----
function New-TestData {
    if (Test-Path $DataRoot) { Remove-Item $DataRoot -Recurse -Force }
    $dirA = Join-Path $DataRoot 'A'; $dirB = Join-Path $DataRoot 'B'; $dirC = Join-Path $DataRoot 'C'
    foreach ($d in $dirA, $dirB, $dirC) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
    New-Item -ItemType Directory -Force -Path (Join-Path $dirA '子文件夹') | Out-Null
    Set-Content -Path (Join-Path $dirA 'hello.txt') -Value 'hello'
    foreach ($n in 'b1', 'b2', 'b3') { Set-Content -Path (Join-Path $dirB "$n.txt") -Value $n }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($d in $dirA, $dirC) {
        $lnk = $shell.CreateShortcut((Join-Path $d '记事本.lnk')); $lnk.TargetPath = "$env:SystemRoot\System32\notepad.exe"; $lnk.Save()
    }
    $lnk = $shell.CreateShortcut((Join-Path $dirA '计算器.lnk')); $lnk.TargetPath = "$env:SystemRoot\System32\calc.exe"; $lnk.Save()
    $config = [ordered]@{
        version = 1
        settings = [ordered]@{ runAtStartup = $false; defaultRoot = $DataRoot; defaultDropAction = 'Move'; defaultDragOutAction = 'Copy'; defaultDisplayMode = 'Normal'; defaultIconSize = 48; showHiddenFiles = $false; panelsVisible = $true; snapAlign = $false; theme = 'System'; addToContextMenu = $true; firstRunDone = $true }
        folders = @(
            [ordered]@{ id = 'a'; name = '测试A'; directory = $dirA; x = 60; y = 60; width = 420; height = 300; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 },
            [ordered]@{ id = 'b'; name = '测试B'; directory = $dirB; x = 520; y = 60; width = 420; height = 300; isCollapsed = $false; mode = 'ClickThrough'; iconSize = 48; opacity = 0.85 },
            [ordered]@{ id = 'c'; name = '启动测试'; directory = $dirC; x = 980; y = 60; width = 220; height = 190; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 }
        )
    }
    $config | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $DataRoot 'config.json') -Encoding UTF8
}

function Start-App {
    # 记录已经在运行的应用进程（用户旧实例）：它们不属于测试，测试结束后也不去动它们
    $script:ForeignIds = @(Get-AppProcesses | Where-Object { -not $script:Proc -or $_.Id -ne $script:Proc.Id } | Select-Object -ExpandProperty Id)
    if ($script:ForeignIds.Count -gt 0) { Info "检测到已在运行的应用进程（外来实例）：$($script:ForeignIds -join ',')" }
    $p = Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" -PassThru
    $deadline = (Get-Date).AddSeconds(20)
    do {
        Start-Sleep -Milliseconds 250
        $p.Refresh()
        if ($p.HasExited) { throw "应用启动后立即退出，退出代码 $($p.ExitCode)。查看 $DataRoot\log.txt" }
    } while (([W]::FindByTitle([uint32]$p.Id, '测试A') -eq [IntPtr]::Zero -or [W]::FindByTitle([uint32]$p.Id, '启动测试') -eq [IntPtr]::Zero) -and (Get-Date) -lt $deadline)
    Start-Sleep -Milliseconds 1500
    return $p
}

function Stop-App {
    if ($script:Proc -and -not $script:Proc.HasExited) {
        Stop-Process -Id $script:Proc.Id -Force
        Info "已结束测试实例"
        Start-Sleep -Milliseconds 500
    }
}

# 等待新的记事本进程出现并关闭它，返回是否出现
function Wait-NotepadAndClose([int[]]$before) {
    $launched = @()
    $deadline = (Get-Date).AddSeconds(8)
    do {
        Start-Sleep -Milliseconds 300
        $launched = @(Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id })
    } while ($launched.Count -eq 0 -and (Get-Date) -lt $deadline)
    foreach ($p in $launched) {
        if (-not $p.HasExited) {
            $null = $p.CloseMainWindow(); Start-Sleep -Milliseconds 400
            if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
        }
    }
    return ($launched.Count -gt 0)
}

# ---------------------------------------------------------------- 测试：桌面层级
function Test-ZOrder {
    $host0 = [W]::DesktopHost()
    Info ("桌面宿主窗口: 0x{0:X} class={1}" -f [int64]$host0, [W]::ClassOf($host0))
    Check ($host0 -ne [IntPtr]::Zero) '找到桌面图标宿主窗口（Progman/WorkerW）'

    foreach ($name in '测试A', '测试B', '启动测试') {
        $h = Panel $name
        Check ($h -ne [IntPtr]::Zero) "面板「$name」已创建"
        if ($h -eq [IntPtr]::Zero) { continue }
        $r = Rect-Of $h
        Info ("  hwnd=0x{0:X} rect=({1},{2}) {3}x{4} dpi={5} toolwindow={6}" -f [int64]$h, $r.Left, $r.Top, $r.Width, $r.Height, [W]::GetDpiForWindow($h), [W]::IsToolWindow($h))
    }

    $a = Panel '测试A'
    $below = Below-Group $a
    Check ($below -eq $host0) ("面板组紧贴桌面宿主上方（实际下方是 class={0}）" -f [W]::ClassOf($below))
    $aboveTop = [W]::Above((Panel '启动测试'))
    Info ("面板组上方: class={0} title='{1}'" -f [W]::ClassOf($aboveTop), [W]::TitleOf($aboveTop))

    # 外部强制把面板提到最上层，应被钳回
    [void][W]::BringWindowToTop($a)
    Start-Sleep -Milliseconds 400
    $below = Below-Group $a
    Check ($below -eq $host0) ("BringWindowToTop 之后仍在桌面宿主上方（实际下方是 class={0}）" -f [W]::ClassOf($below))

    # 模拟 Win+D / 点击桌面：把宿主抬到最上层，面板应自动复位到宿主上方
    $flags = 0x0001 -bor 0x0002 -bor 0x0010   # NOSIZE|NOMOVE|NOACTIVATE
    [void][W]::SetWindowPos($host0, [IntPtr]::Zero, 0, 0, 0, 0, $flags)
    Start-Sleep -Milliseconds 900
    $below = Below-Group $a
    $ok = $below -eq $host0
    [void][W]::SetWindowPos($host0, [IntPtr]1, 0, 0, 0, 0, $flags)
    Start-Sleep -Milliseconds 500
    Check $ok '宿主被抬升后面板自动复位到宿主上方'
    $below = Below-Group $a
    Check ($below -eq $host0) ("宿主归位后面板仍在宿主上方（实际下方是 class={0}）" -f [W]::ClassOf($below))

    Save-Shot $a 'zorder-A'
}

# ---------------------------------------------------------------- 测试：鼠标穿透
function Test-Hit {
    $a = Panel '测试A'; $b = Panel '测试B'
    # 穿透测试的判定点是右下角的空白处，探测点也用那里，保证挪完之后那里露出的是桌面
    $rb0 = Rect-Of $b; $s0 = Scale-Of $b
    Move-PanelToFreeSpot $b ([int](($rb0.Width / $s0) - 30)) ([int](($rb0.Height / $s0) - 30)) | Out-Null
    $rb = Rect-Of $b
    $s = Scale-Of $b
    Check (-not [W]::IsTransparent($a)) '遮挡模式的面板不透明（拦截鼠标）'

    # 会短暂移动鼠标：空白点（右下角）、第一个图标的中心、标题栏。
    # 窗口四周有 10px（DIP）阴影边距。空白点取距窗口边缘 40 DIP：20 DIP 处在光标首次进入面板时落在可交互区域
    # （悬浮滚动条的命中区），面板不穿透，会让这个测试被当成"被遮挡"而跳过；40 DIP 处实测稳定穿透
    $blank = Pt ($rb.Right - [int](40 * $s)) ($rb.Bottom - [int](40 * $s))
    $icon = Pt ($rb.Left + [int](55 * $s)) ($rb.Top + [int](82 * $s))
    $title = Pt ($rb.Left + [int](70 * $s)) ($rb.Top + [int](26 * $s))
    Invoke-WithMouse {
        [void][W]::SendMouse($blank.X, $blank.Y, 0); Start-Sleep -Milliseconds 350
        $hitBlank = [W]::WindowFromPoint($blank)
        # 这个测试要求面板下方露出来的是桌面；被别的窗口挡住就跳过
        if ([W]::ClassOf($hitBlank) -notin @('SysListView32', 'SHELLDLL_DefView', 'Progman', 'WorkerW')) {
            $script:Skipped = $true
            Info "SKIP  面板下方不是桌面而是 class=$([W]::ClassOf($hitBlank)) title='$([W]::TitleOf($hitBlank))'（被其它窗口挡住），跳过穿透测试"
            return
        }
        Check ([W]::IsTransparent($b)) '穿透模式：光标在空白处时面板对鼠标透明'
        Check ([W]::PidOf($hitBlank) -ne [uint32]$script:Proc.Id) ("穿透模式：空白处的点击落到桌面（实际命中 pid={0} class={1}）" -f [W]::PidOf($hitBlank), [W]::ClassOf($hitBlank))

        [void][W]::SendMouse($icon.X, $icon.Y, 0); Start-Sleep -Milliseconds 350
        $hitIcon = [W]::WindowFromPoint($icon)
        Check (-not [W]::IsTransparent($b)) '穿透模式：光标移到图标上时面板恢复接收鼠标'
        Check ([W]::PidOf($hitIcon) -eq [uint32]$script:Proc.Id) ("穿透模式：图标处的点击命中面板（实际命中 class={0}）" -f [W]::ClassOf($hitIcon))

        [void][W]::SendMouse($title.X, $title.Y, 0); Start-Sleep -Milliseconds 350
        Check (-not [W]::IsTransparent($b)) '穿透模式：标题栏保持可交互'
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $after = New-Object W+POINT; [void][W]::GetCursorPos([ref]$after)
    $inside = ($after.X -ge $rb.Left -and $after.X -le $rb.Right -and $after.Y -ge $rb.Top -and $after.Y -le $rb.Bottom)
    if (-not $inside) { Check ([W]::IsTransparent($b)) '穿透模式：光标离开面板后恢复透明' }
}

# ---------------------------------------------------------------- 测试：目录刷新
function Test-Watch {
    $a = Panel '测试A'
    $names = Item-Names $a
    Info "初始条目: $($names -join ', ')"
    # 显示名跟随资源管理器的“隐藏已知扩展名”设置，所以按前缀匹配
    Check ($names.Count -eq 4 -and @($names | Where-Object { $_ -like 'hello*' }).Count -eq 1) '面板显示目录中的 4 个条目（含快捷方式、文件夹）'
    Set-Content -Path (Join-Path $DataRoot 'A\新增文件.txt') -Value 'new'
    Start-Sleep -Milliseconds 1500
    $names = Item-Names $a
    Check (@($names | Where-Object { $_ -like '新增文件*' }).Count -eq 1) '目录里新增文件后面板自动出现该条目'
    Remove-Item (Join-Path $DataRoot 'A\新增文件.txt') -Force
    Rename-Item (Join-Path $DataRoot 'A\hello.txt') '改名后.txt'
    Start-Sleep -Milliseconds 1500
    $names = Item-Names $a
    Check (@($names | Where-Object { $_ -like '改名后*' }).Count -eq 1 -and
           @($names | Where-Object { $_ -like 'hello*' }).Count -eq 0 -and
           @($names | Where-Object { $_ -like '新增文件*' }).Count -eq 0) '目录里删除、改名后面板同步更新'
    Save-Shot $a 'watch-A'
}

# ---------------------------------------------------------------- 测试：双击启动快捷方式
function Test-Launch {
    $c = Panel '启动测试'
    Move-PanelToFreeSpot $c | Out-Null
    $names = Item-Names $c
    Check ($names.Count -eq 1 -and $names[0] -eq '记事本') '快捷方式在面板中显示（名称不带 .lnk）'
    $before = @(Get-Process notepad -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    $el = Find-ByPrefix $c ([System.Windows.Automation.ControlType]::ListItem) '记事本'
    if (-not $el) { Check $false '找到“记事本”条目'; return }
    $r = $el.Current.BoundingRectangle
    $x = [int]($r.Left + $r.Width / 2); $y = [int]($r.Top + [Math]::Min($r.Height / 2, 40 * (Scale-Of $c)))
    Invoke-WithMouse {
        if (-not (Aim $c $x $y)) { return }
        DoubleClick-At $x $y
    }
    if ($script:Skipped) { return }
    Check (Wait-NotepadAndClose $before) '双击面板里的快捷方式直接启动了目标程序（记事本）'
}

# ---------------------------------------------------------------- 测试：双击启动普通文件（走文件关联）
function Test-LaunchFile {
    # 从注册表里找出 .txt 的默认处理程序；识别不出来、或者它已经在运行（避免影响你打开着的文件）就跳过
    $progId = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.txt\UserChoice' -ErrorAction SilentlyContinue).ProgId
    $cmd = $null
    if ($progId) { $cmd = (Get-ItemProperty "Registry::HKEY_CLASSES_ROOT\$progId\shell\open\command" -ErrorAction SilentlyContinue).'(default)' }
    if (-not $cmd -or $cmd -notmatch '^"([^"]+)"') {
        Info "SKIP  识别不出 .txt 的默认打开方式（ProgId=$progId，command=$cmd）"
        return
    }
    $handler = $matches[1]
    $procName = [IO.Path]::GetFileNameWithoutExtension($handler)
    if (@(Get-Process -Name $procName -ErrorAction SilentlyContinue).Count -gt 0) {
        Info "SKIP  .txt 的默认程序 $procName 已经在运行，为避免影响你打开着的文件，不做文件关联启动测试"
        return
    }
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $el = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) '改名后'
    if (-not $el) { $el = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'hello' }
    if (-not $el) { Check $false '找到 .txt 文件条目'; return }
    $r = $el.Current.BoundingRectangle
    $x = [int]($r.Left + $r.Width / 2); $y = [int]($r.Top + [Math]::Min($r.Height / 2, 40 * (Scale-Of $a)))
    Invoke-WithMouse {
        if (-not (Aim $a $x $y)) { return }
        DoubleClick-At $x $y
    }
    if ($script:Skipped) { return }
    $launched = @()
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 300
        $launched = @(Get-Process -Name $procName -ErrorAction SilentlyContinue)
    } while ($launched.Count -eq 0 -and (Get-Date) -lt $deadline)
    Check ($launched.Count -gt 0) "双击面板里的 txt 文件通过文件关联打开了默认程序（$procName）"
    foreach ($p in $launched) {
        if (-not $p.HasExited) {
            $null = $p.CloseMainWindow(); Start-Sleep -Milliseconds 500
            if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
        }
    }
}

# ---------------------------------------------------------------- 测试：Delete 键删除
function Test-Delete {
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $target = Join-Path $DataRoot 'A\计算器.lnk'
    $el = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) '计算器'
    if (-not $el) { Check $false '找到“计算器”条目'; return }
    $r = $el.Current.BoundingRectangle
    $x = [int]($r.Left + $r.Width / 2); $y = [int]($r.Top + [Math]::Min($r.Height / 2, 40 * (Scale-Of $a)))
    Invoke-WithMouse {
        if (-not (Aim $a $x $y)) { return }
        Click-At $x $y
        Start-Sleep -Milliseconds 300
        [void](Send-KeyTo $a ([W]::VkDelete))
    }
    if ($script:Skipped) { return }
    $deadline = (Get-Date).AddSeconds(6)
    do { Start-Sleep -Milliseconds 300 } while ((Test-Path $target) -and (Get-Date) -lt $deadline)
    Check (-not (Test-Path $target)) '选中条目后按 Delete 键，文件被移除（进回收站）'
    Start-Sleep -Milliseconds 800
    Check ($null -eq (Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) '计算器')) '删除后面板里的条目消失'
}

# ---------------------------------------------------------------- 测试：折叠 / 展开
function Test-Collapse {
    $a = Require-Panel '测试A'
    if ($script:Skipped) { return }
    Move-PanelToFreeSpot $a | Out-Null
    $r0 = Rect-Of $a; $s = Scale-Of $a
    # 折叠态尺寸（DIP），必须和 Views/FolderWindow.xaml.cs 的 CollapsedW / CollapsedH / CollapsedMargin 一致
    $cw = 88; $ch = 102; $cm = 10

    # 1) 双击标题栏：在资源管理器中打开存储目录，面板本身不折叠
    $x = $r0.Left + [int](150 * $s); $y = $r0.Top + [int](28 * $s)
    $shell = New-Object -ComObject Shell.Application
    $known = @($shell.Windows() | ForEach-Object { [int64]$_.HWND })
    Invoke-WithMouse {
        if (-not (Aim $a $x $y)) { return }
        DoubleClick-Send $a $x $y
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 700
    $r1 = Rect-Of $a
    Check ($r1.Width -eq $r0.Width -and $r1.Height -eq $r0.Height) '双击标题栏不再折叠面板'
    # LocationURL 对中文路径返回未转义的形式，而 [Uri].AbsoluteUri 是百分号编码：两边都反转义后再比
    $expected = [Uri]::UnescapeDataString(([Uri](Join-Path $DataRoot 'A')).AbsoluteUri)
    $opened = $null
    $deadline = (Get-Date).AddSeconds(8)
    while ($null -eq $opened -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 300
        foreach ($w in @($shell.Windows())) {
            if ($known -contains [int64]$w.HWND) { continue }
            $url = ''
            try { $url = [string]$w.LocationURL } catch { $url = '' }
            if ($url.Length -eq 0) { continue }
            if ([Uri]::UnescapeDataString($url).TrimEnd('/') -eq $expected.TrimEnd('/')) { $opened = $w; break }
        }
    }
    Check ($null -ne $opened) "双击标题栏在资源管理器中打开了存储目录（等待的地址 $expected）"
    if ($null -ne $opened) { $opened.Quit(); Start-Sleep -Milliseconds 500 }

    # 2) 点右上角的折叠按钮 → 折叠成紧凑的小图标（窗口 = 图标 + 四周阴影边距）
    $x2 = $r1.Right - [int](29 * $s); $y2 = $r1.Top + [int](29 * $s)
    Invoke-WithMouse {
        if (-not (Aim $a $x2 $y2)) { return }
        Click-At $x2 $y2
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 700
    $r2 = Rect-Of $a
    $ew = [int][Math]::Ceiling(($cw + 2 * $cm) * $s); $eh = [int][Math]::Ceiling(($ch + 2 * $cm) * $s)
    Info ("展开 {0}x{1} -> 折叠 {2}x{3}" -f $r0.Width, $r0.Height, $r2.Width, $r2.Height)
    Check ($r2.Width -eq $ew -and $r2.Height -eq $eh) "折叠后是紧凑的小图标（期望 ${ew}x${eh}，实际 $($r2.Width)x$($r2.Height)）"
    Save-Shot $a 'collapse'

    # 3) 双击折叠后的小图标 → 恢复
    $x3 = $r2.Left + [int](54 * $s); $y3 = $r2.Top + [int](61 * $s)
    Invoke-WithMouse {
        if (-not (Aim $a $x3 $y3)) { return }
        DoubleClick-Send $a $x3 $y3
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 700
    $r3 = Rect-Of $a
    Check ($r3.Width -eq $r0.Width -and $r3.Height -eq $r0.Height) '双击折叠图标恢复为原来的尺寸'
}

# ---------------------------------------------------------------- 测试：目录丢失
function Test-Missing {
    $b = Panel '测试B'
    Remove-Item (Join-Path $DataRoot 'B') -Recurse -Force
    $deadline = (Get-Date).AddSeconds(6)
    do { Start-Sleep -Milliseconds 300 } while ($null -eq (Find-ByPrefix $b ([System.Windows.Automation.ControlType]::Text) '目录不存在') -and (Get-Date) -lt $deadline)
    Check ($null -ne (Find-ByPrefix $b ([System.Windows.Automation.ControlType]::Text) '目录不存在')) '绑定目录被删除后面板显示“目录不存在”提示'
    Save-Shot $b 'missing'
    $btn = Find-ByPrefix $b ([System.Windows.Automation.ControlType]::Button) '重新创建目录'
    if ($btn) {
        $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1500
    }
    Check (Test-Path (Join-Path $DataRoot 'B')) '点击“重新创建目录”能重建目录'
    Check ($null -eq (Find-ByPrefix $b ([System.Windows.Automation.ControlType]::Text) '目录不存在')) '重建后提示消失'
    Save-Shot $b 'missing-recovered'
}

# ---------------------------------------------------------------- 测试：F2 重命名
function Test-Rename {
    $a = Require-Panel '测试A'
    if ($script:Skipped) { return }
    Move-PanelToFreeSpot $a | Out-Null
    $r0 = Rect-Of $a; $s = Scale-Of $a
    function Rename-Panel([IntPtr]$panel, [string]$newName) {
        $x = $r0.Left + [int](150 * $s); $y = $r0.Top + [int](28 * $s)
        Invoke-WithMouse {
            if (-not (Aim $panel $x $y)) { return }
            Click-At $x $y
            Start-Sleep -Milliseconds 300
            [void](Send-KeyTo $panel ([W]::VkF2))
        }
        if ($script:Skipped) { return [IntPtr]::Zero }
        $dlg = Wait-Window '重命名文件夹' 4000
        if ($dlg -eq [IntPtr]::Zero) { return [IntPtr]::Zero }
        Start-Sleep -Milliseconds 400
        if ([W]::GetForegroundWindow() -ne $dlg) { $script:Skipped = $true; Info 'SKIP  对话框不是前台窗口，不输入文字'; return $dlg }
        [void][W]::SendText($newName)
        Start-Sleep -Milliseconds 200
        [void][W]::SendKey([W]::VkEnter)
        return $dlg
    }
    $dlg = Rename-Panel $a '测试A改'
    if ($script:Skipped) { Info 'SKIP  面板被遮挡，没发 F2'; return }
    Check ($dlg -ne [IntPtr]::Zero) '按 F2 弹出“重命名文件夹”对话框'
    if ($dlg -eq [IntPtr]::Zero) { return }
    Save-Shot $dlg 'rename-dialog'
    Start-Sleep -Milliseconds 800
    Check ($null -ne (Window-ByTitle '测试A改')) '输入新名称并回车后面板改名'
    # 改回原名，方便其它测试
    $dlg2 = Rename-Panel $a '测试A'
    if ($script:Skipped) { Info 'SKIP  第二次重命名被遮挡'; return }
    Start-Sleep -Milliseconds 800
    Check ($null -ne (Window-ByTitle '测试A')) '再次重命名生效'
}

# ---------------------------------------------------------------- 测试：左键点击文件名原地重命名
function Test-LabelRename {
    $a = Require-Panel '测试A'
    if ($script:Skipped) { return }
    Move-PanelToFreeSpot $a | Out-Null
    $dirA = Join-Path $DataRoot 'A'
    $orig = 'long click rename test file.zzz'
    $origPath = Join-Path $dirA $orig
    Set-Content -Path $origPath -Value 'rename-test'
    Start-Sleep -Milliseconds 1200
    $el = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'long click'
    if (-not $el) { Check $false '新建的长文件名条目出现在面板中'; Remove-Item $origPath -Force -ErrorAction SilentlyContinue; return }

    function Label-Point($element) {
        # 标签在格子下方：格子高 98 DIP，标签区中心约在 73 DIP（见 FolderWindow.xaml 的模板布局）
        $r = $element.Current.BoundingRectangle
        return @([int]($r.Left + $r.Width / 2), [int]($r.Top + $r.Height * 0.745))
    }
    function Edit-Count([IntPtr]$panel) {
        return @(@(Find-Elements $panel ([System.Windows.Automation.ControlType]::Edit)) | Where-Object { -not $_.Current.IsOffscreen }).Count
    }
    function Selected-Count([IntPtr]$panel) {
        $list = Find-ById $panel ([System.Windows.Automation.ControlType]::List) 'ItemList'
        if (-not $list) { return -1 }
        try { return $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Count }
        catch { return -1 }
    }
    function Click-AtPoint([IntPtr]$panel, [int]$x, [int]$y) {
        Invoke-WithMouse {
            if (-not (Aim $panel $x $y)) { return }
            Click-At $x $y
        }
    }
    function Find-BlankPoint([IntPtr]$panel) {
        # 在列表内容区里找一个不属于任何条目的点（避开标题栏、阴影边距和右侧滚动条）
        $rp = Rect-Of $panel; $sp = Scale-Of $panel
        $rects = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::ListItem) | ForEach-Object { $_.Current.BoundingRectangle })
        for ($dy = $rp.Height / $sp - 45; $dy -ge 55; $dy -= 12) {
            for ($dx = 24; $dx -le $rp.Width / $sp - 30; $dx += 12) {
                $x = [int]($rp.Left + $dx * $sp); $y = [int]($rp.Top + $dy * $sp)
                $inside = $false
                foreach ($rc in $rects) {
                    if ($x -ge $rc.Left - 2 -and $x -le $rc.Right + 2 -and $y -ge $rc.Top - 2 -and $y -le $rc.Bottom + 2) { $inside = $true; break }
                }
                if (-not $inside) { return @($x, $y) }
            }
        }
        return $null
    }
    function Click-Blank([IntPtr]$panel) {
        $pt = Find-BlankPoint $panel
        if (-not $pt) { $script:Skipped = $true; Info 'SKIP  面板里找不到空白点'; return }
        Click-AtPoint $panel $pt[0] $pt[1]
    }

    # 1) 未选中条目：第一次左键点文件名只选中，不进入改名
    Click-Blank $a
    if ($script:Skipped) { Info 'SKIP  面板被遮挡，无法点击空白处'; return }
    Start-Sleep -Milliseconds 300
    $pt = Label-Point $el
    Click-AtPoint $a $pt[0] $pt[1]
    if ($script:Skipped) { Info 'SKIP  面板被遮挡，没点文件名'; return }
    Start-Sleep -Milliseconds 600
    Check ((Selected-Count $a) -eq 1) '第一次左键点未选中条目的文件名：只选中'
    Check ((Edit-Count $a) -eq 0) '第一次左键点未选中条目的文件名：不出现输入框'
    Check (Test-Path $origPath) '第一次点击后磁盘文件名未变'

    # 2) 已选中条目：再点一次文件名出现原地输入框，默认只选中主文件名；Ctrl+A 输入新名回车提交
    Start-Sleep -Milliseconds 550
    $pt = Label-Point $el
    Click-AtPoint $a $pt[0] $pt[1]
    if ($script:Skipped) { Info 'SKIP  面板被遮挡，第二次点击被跳过'; Remove-Item $origPath -Force -ErrorAction SilentlyContinue; return }
    Start-Sleep -Milliseconds 600
    $edits = @(Find-Elements $a ([System.Windows.Automation.ControlType]::Edit))
    Check (@($edits | Where-Object { -not $_.Current.IsOffscreen }).Count -ge 1) '再左键点一次已选中条目的文件名：出现原地重命名输入框'
    if ($edits.Count -ge 1) {
        $value = $edits[0].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        Info "输入框初始文字：$value"
        Check ($value -like 'long click rename test file*') '输入框里是当前文件名'
    }
    Save-Shot $a 'labelrename-editor'
    Check ([W]::GetForegroundWindow() -eq $a) '点击文件名后面板是前台窗口'
    if ([W]::GetForegroundWindow() -eq $a) {
        # 直接输入主文件名：默认只选中了主文件名（不含扩展名），输入会替换选中部分并保留扩展名
        [void][W]::SendText('short renamed file')
        Start-Sleep -Milliseconds 200
        [void][W]::SendKey([W]::VkEnter)
        Start-Sleep -Milliseconds 1200
        Check (Test-Path (Join-Path $dirA 'short renamed file.zzz')) '输入新名称回车后磁盘上的文件被改名'
        Check (-not (Test-Path $origPath)) '原文件名不再存在'
        Check ($null -eq (Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'long click')) '面板里旧名称条目消失'
        Check ($null -ne (Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'short renamed')) '面板里出现改名后的条目'
        Check ((Edit-Count $a) -eq 0) '提交后原地输入框关闭'
        Save-Shot $a 'labelrename-committed'
    }

    # 3) Esc 取消：文件名保持原样
    $el2 = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'short renamed'
    if ($el2) {
        Click-Blank $a
        Start-Sleep -Milliseconds 300
        $pt = Label-Point $el2
        Click-AtPoint $a $pt[0] $pt[1]
        if (-not $script:Skipped) {
            Start-Sleep -Milliseconds 650
            $pt = Label-Point $el2
            Click-AtPoint $a $pt[0] $pt[1]
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 600
                Check ((Edit-Count $a) -ge 1) '再次点已选中条目的文件名：输入框出现'
                if ([W]::GetForegroundWindow() -eq $a) { [void][W]::SendKey([W]::VkEscape) }
                Start-Sleep -Milliseconds 500
                Check ((Edit-Count $a) -eq 0) '按 Esc 关闭输入框'
                Check (Test-Path (Join-Path $dirA 'short renamed file.zzz')) '按 Esc 取消后磁盘文件名保持'
            }
        }
    }

    # 4) 失焦确认：改字后直接点空白处 → 提交改名（与资源管理器一致）
    $el3 = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'short renamed'
    if ($el3) {
        Click-Blank $a
        Start-Sleep -Milliseconds 300
        $pt = Label-Point $el3
        Click-AtPoint $a $pt[0] $pt[1]
        if (-not $script:Skipped) {
            Start-Sleep -Milliseconds 650
            $pt = Label-Point $el3
            Click-AtPoint $a $pt[0] $pt[1]
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 600
                if ((Edit-Count $a) -ge 1 -and [W]::GetForegroundWindow() -eq $a) {
                    [void][W]::SendChord([W]::VkA)
                    Start-Sleep -Milliseconds 150
                    [void][W]::SendText('blur commit file.zzz')
                    Start-Sleep -Milliseconds 200
                    Click-Blank $a
                    Start-Sleep -Milliseconds 1300
                    Check (Test-Path (Join-Path $dirA 'blur commit file.zzz')) '输入名称后点击别处（失焦）自动提交改名'
                    Check (-not (Test-Path (Join-Path $dirA 'short renamed file.zzz'))) '失焦提交后旧名称消失'
                    Check ($null -ne (Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) 'blur commit')) '面板里出现失焦提交后的条目'
                }
            }
        }
    }

    # 5) 双击已选中条目的文件名仍按双击打开处理，不会停在改名框（与 Windows 桌面一致）
    $lnk = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) '记事本'
    if ($lnk) {
        Click-Blank $a
        if (-not $script:Skipped) {
            Start-Sleep -Milliseconds 300
            $pt = Label-Point $lnk
            Click-AtPoint $a $pt[0] $pt[1]
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 700
                $before = @(Get-Process notepad -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
                Invoke-WithMouse {
                    if (-not (Aim $a $pt[0] $pt[1])) { return }
                    DoubleClick-At $pt[0] $pt[1]
                }
                if (-not $script:Skipped) {
                    Start-Sleep -Milliseconds 1000
                    Check ((Edit-Count $a) -eq 0) '双击已选中条目的文件名不会停在输入框'
                    Check (Wait-NotepadAndClose $before) '双击已选中条目的文件名直接打开（不会误进入改名）'
                }
            }
        }
    }

    # 清理测试文件
    foreach ($name in 'long click rename test file.zzz', 'short renamed file.zzz', 'blur commit file.zzz') {
        $path = Join-Path $dirA $name
        if (Test-Path $path) { Remove-Item $path -Force -ErrorAction SilentlyContinue }
    }
    Start-Sleep -Milliseconds 900
}

# ---------------------------------------------------------------- 测试：拖动标题栏
function Test-Move {
    $a = Require-Panel '测试A'
    if ($script:Skipped) { return }
    Move-PanelToFreeSpot $a | Out-Null
    $r0 = Rect-Of $a; $s = Scale-Of $a
    $sx = $r0.Left + [int](30 * $s); $sy = $r0.Top + [int](28 * $s)
    $ex = $r0.Left + [int](72 * $s); $ey = $r0.Top + [int](32 * $s)
    Invoke-WithMouse {
        if (-not (Aim $a $sx $sy)) { return }
        Drag-Mouse $sx $sy $ex $ey
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 900
    $r1 = Rect-Of $a
    $dx = $ex - $sx; $dy = $ey - $sy
    Info "拖动前 ($($r0.Left),$($r0.Top)) -> 拖动后 ($($r1.Left),$($r1.Top))，预期偏移 ($dx,$dy)"
    Check ([Math]::Abs(($r1.Left - $r0.Left) - $dx) -le 2 -and [Math]::Abs(($r1.Top - $r0.Top) - $dy) -le 2) '拖动标题栏能移动面板，位移与鼠标一致'
    $cfg = Get-Content (Join-Path $DataRoot 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $fa = $cfg.folders | Where-Object { $_.id -eq 'a' }
    Check ($fa.x -eq $r1.Left -and $fa.y -eq $r1.Top) "新位置已写入配置（x=$($fa.x), y=$($fa.y)）"
}

# ---------------------------------------------------------------- 测试：缩放与重排
function Test-Resize {
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $s = Scale-Of $a
    # 先从外部缩小：只够 1 列
    $r0 = Rect-Of $a
    [void][W]::SetWindowPos($a, [IntPtr]::Zero, $r0.Left, $r0.Top, 200, 300, 0x0002 -bor 0x0004 -bor 0x0010)
    Start-Sleep -Milliseconds 700
    $names = Item-Names $a
    Check ($names.Count -ge 3) '缩小面板后条目仍全部保留（换行排列）'
    Save-Shot $a 'resize-small'

    # 用鼠标拖右下角手柄把面板拉大
    $r1 = Rect-Of $a
    # 瞄准点在面板内侧 13 DIP：手柄带是 10~16 DIP（阴影边距 10 + 手柄 6），又避开了 14px 圆角的透明区域
    $sx = $r1.Right - [int](13 * $s); $sy = $r1.Bottom - [int](13 * $s); $ex = $r1.Right + 120; $ey = $r1.Bottom + 60
    Invoke-WithMouse {
        if (-not (Aim $a $sx $sy)) { return }
        Drag-Mouse $sx $sy $ex $ey
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 900
    $r2 = Rect-Of $a
    Info ("拖手柄缩放: {0}x{1} -> {2}x{3}（缩放 {4}）" -f $r1.Width, $r1.Height, $r2.Width, $r2.Height, $s)
    Check ($r2.Width -gt $r1.Width + 60 -and $r2.Height -gt $r1.Height + 20) '拖右下角手柄能放大面板'
    # 缩放所见即所得：松手后宽高就是鼠标拖出来的宽高，不做任何回缩校正
    $dx = $ex - $sx; $dy = $ey - $sy
    $ew = $r1.Width + $dx; $eh = $r1.Height + $dy
    Check ([Math]::Abs($r2.Width - $ew) -le 2 -and [Math]::Abs($r2.Height - $eh) -le 2) "松手后宽高等于鼠标拖出来的宽高（实际 $($r2.Width)x$($r2.Height)，预期 ${ew}x${eh}）"
    Save-Shot $a 'resize-large'
}

# ---------------------------------------------------------------- 测试：抽屉磁吸对齐
# 在设置窗口里切换磁吸开关；返回切换后配置里的值是否符合预期
function Set-SnapSetting([bool]$on) {
    if (((Read-Config).settings.snapAlign) -eq $on) { return $true }
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" | Out-Null
    $settings = Wait-Window '桌面抽屉 — 设置' 8000
    if ($settings -eq [IntPtr]::Zero) { return $false }
    Start-Sleep -Milliseconds 800
    $chk = Find-ById $settings ([System.Windows.Automation.ControlType]::CheckBox) 'ChkSnap'
    if (-not $chk) {
        [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        return $false
    }
    $chk.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 900
    [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
    return (((Read-Config).settings.snapAlign) -eq $on)
}

function Test-Snap {
    $setOk = Set-SnapSetting $true
    Check $setOk '设置窗口里切换磁吸开关并保存（配置 snapAlign = true）'
    if (-not $setOk) { Set-SnapSetting $false | Out-Null; return }
    $a = Panel '测试A'; $b = Panel '测试B'; $c = Panel '启动测试'
    $cOrig = Rect-Of $c
    try {
        Move-PanelToFreeSpot $a | Out-Null
        $ra = Rect-Of $a; $s = Scale-Of $a
        $m = [int][Math]::Round(10 * $s)
        $near = [int][Math]::Max(1, [Math]::Round(4 * $s))
        $nearY = [int][Math]::Max(1, [Math]::Round(3 * $s))
        $offsetX = [int][Math]::Round(150 * $s)
        $offsetY = [int][Math]::Round(40 * $s)

        # 让 B 和 A 一样大（前面的缩放测试可能改过 A 的尺寸），后面的同侧底边对齐才成立
        [void][W]::SetWindowPos($b, [IntPtr]::Zero, 0, 0, $ra.Width, $ra.Height, 0x0002 -bor 0x0004 -bor 0x0010)
        Start-Sleep -Milliseconds 500
        # 把 B 摆到 A 右侧（放不下就摆左侧）+ 下移 40px；C 挪到 3000px 外，避免成为干扰目标
        $rb0 = Rect-Of $b
        $mon = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        foreach ($scr in [System.Windows.Forms.Screen]::AllScreens) {
            $bb = $scr.Bounds
            if ($ra.Left -ge $bb.Left -and $ra.Right -le $bb.Right -and $ra.Top -ge $bb.Top -and $ra.Bottom -le $bb.Bottom) { $mon = $bb; break }
        }
        $side = 'right'
        if ($ra.Right + $offsetX + $rb0.Width -gt $mon.Right - 20 -or $ra.Top + $offsetY + $rb0.Height -gt $mon.Bottom - 20) { $side = 'left' }
        if ($side -eq 'right') {
            [void][W]::SetWindowPos($b, [IntPtr]::Zero, $ra.Right + $offsetX, $ra.Top + $offsetY, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010)
        }
        else {
            $bx = $ra.Left - $offsetX - $rb0.Width
            if ($bx -lt $mon.Left -or ($ra.Left + [int](30 * $s) - $offsetX - $m - $near) -lt $mon.Left) {
                Info 'SKIP  面板旁没有足够空间摆放吸附目标'
                return
            }
            [void][W]::SetWindowPos($b, [IntPtr]::Zero, $bx, $ra.Top + $offsetY, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010)
        }
        [void][W]::SetWindowPos($c, [IntPtr]::Zero, $ra.Right + 3000, $ra.Top + 3000, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010)
        Start-Sleep -Milliseconds 700
        $rb = Rect-Of $b

        # 1) 拖动首尾相接：A 紧贴 B（A.Right = B.Left + m），只吸 x 轴
        $sx = $ra.Left + [int](30 * $s); $sy = $ra.Top + [int](28 * $s)
        if ($side -eq 'right') { $dx = $offsetX + $m - $near } else { $dx = -$offsetX - $m - $near }
        $before = Top-Windows
        $script:During = $null; $script:Guides = @(); $script:AfterUp = $null
        Invoke-WithMouse {
            if (-not (Aim $a $sx $sy)) { return }
            Drag-Begin $sx $sy ($sx + $dx) $sy
            $script:During = Rect-Of $a
            $script:Guides = @(Top-Windows | Where-Object { $before -notcontains $_ })
            Drag-End ($sx + $dx) $sy
        }
        if ($script:Skipped) { Info 'SKIP  面板被遮挡，跳过拖动吸附'; return }
        Start-Sleep -Milliseconds 500
        $script:AfterUp = Rect-Of $a
        $d = $script:During
        $mid = if ($side -eq 'right') { $rb.Left + [int][Math]::Floor($m / 2) } else { $rb.Right - [int][Math]::Floor($m / 2) }
        if ($side -eq 'right') {
            Check ($d.Right -eq ($rb.Left + $m)) "拖动首尾相接：按住时 A.Right = B.Left + $m（实际 $($d.Right) vs $($rb.Left + $m)）"
            Check ($d.Left -eq ($rb.Left + $m - $ra.Width)) "拖动首尾相接：A 左缘随宽度整体平移（$($d.Left)）"
        }
        else {
            Check ($d.Left -eq ($rb.Right - $m)) "拖动首尾相接：按住时 A.Left = B.Right - $m（实际 $($d.Left) vs $($rb.Right - $m)）"
            Check ($d.Right -eq ($rb.Right - $m + $ra.Width)) "拖动首尾相接：A 右缘随宽度整体平移（$($d.Right)）"
        }
        Check ($d.Top -eq $ra.Top -and $d.Width -eq $ra.Width -and $d.Height -eq $ra.Height) "拖动吸附只影响 x 轴，纵向位置和宽高不变（Top=$($d.Top) $($d.Width)x$($d.Height)）"
        $newWins = @($script:Guides)
        Check ($newWins.Count -eq 1) "拖动吸附时出现一个参考线窗口（实际 $($newWins.Count) 个）"
        if ($newWins.Count -ge 1) {
            $g = $newWins[0]
            Check ([W]::IsToolWindow($g) -and [W]::IsTransparent($g)) '参考线窗口是工具窗口且鼠标穿透'
            $gr = Rect-Of $g
            Check ($gr.Left -le $mid -and $gr.Right -gt $mid -and $gr.Top -lt $gr.Bottom) "参考线窗口覆盖间隙中点 x=$mid（参考线窗口 $($gr.Left)..$($gr.Right)）"
            $expTop = [Math]::Min($ra.Top, $rb.Top) + $m
            $expBottom = [Math]::Max($ra.Top + $ra.Height, $rb.Bottom) - $m
            Check ($gr.Top -eq $expTop -and $gr.Bottom -eq $expBottom) "参考线纵跨两个面板的可见范围（$($gr.Top)..$($gr.Bottom)，预期 $expTop..$expBottom）"
        }
        Check ($script:AfterUp.Left -eq $d.Left -and $script:AfterUp.Top -eq $d.Top -and $script:AfterUp.Right -eq $d.Right -and $script:AfterUp.Bottom -eq $d.Bottom) '抬起后位置不变（松手零校正）'
        if ($newWins.Count -ge 1) { Check (-not [W]::IsWindowVisible($newWins[0])) '抬起后参考线窗口隐藏' }
        Save-Shot $a 'snap-drag'
        $ra = $script:AfterUp

        # 2) 拖动同侧边：A 往下拖，使原始位置离 B.Top 差 3px，按住时吸到 B.Top
        $sx = $ra.Left + [int](30 * $s); $sy = $ra.Top + [int](28 * $s)
        $dy = ($rb.Top - $ra.Top) - $nearY
        $script:During = $null; $script:AfterUp = $null
        Invoke-WithMouse {
            if (-not (Aim $a $sx $sy)) { return }
            Drag-Begin $sx $sy $sx ($sy + $dy)
            $script:During = Rect-Of $a
            Drag-End $sx ($sy + $dy)
        }
        if ($script:Skipped) { Info 'SKIP  面板被遮挡，跳过拖动同侧边吸附'; return }
        Start-Sleep -Milliseconds 400
        $script:AfterUp = Rect-Of $a
        Check ($script:During.Top -eq $rb.Top) "拖动同侧边：按住时 A.Top = B.Top（实际 $($script:During.Top) vs $($rb.Top)）"
        Check ($script:AfterUp.Top -eq $rb.Top) "拖动同侧边：抬起后 A.Top 仍是 B.Top（$($script:AfterUp.Top)）"
        $ra = $script:AfterUp

        # 3) 缩放首尾相接：外部把 A 缩窄，拖靠近 B 的那条竖边，按住时与抬起后都吸附
        #    B 在右时缩窄右边并拖 E 手柄；B 在左时镜像：从左侧缩窄并拖 W 手柄
        #    不能带 SWP_NOMOVE：从左侧缩窄时左边缘要跟着右移，否则只是宽度变窄、左边缘留在原地，后面的吸附永远够不着
        $minW = [int][Math]::Ceiling(103 * $s)   # PadWidth 27 + (48 + 28) DIP
        $narrow = [int][Math]::Min([Math]::Round(120 * $s), $ra.Width - $minW - [int](8 * $s))
        $minH = [int][Math]::Ceiling(162 * $s)   # PadHeight 64 + (48 + 50) DIP
        $narrowX = if ($side -eq 'right') { $ra.Left } else { $ra.Left + $narrow }
        [void][W]::SetWindowPos($a, [IntPtr]::Zero, $narrowX, $ra.Top, $ra.Width - $narrow, $ra.Height, 0x0004 -bor 0x0010)
        Start-Sleep -Milliseconds 700
        $rBefore = Rect-Of $a
        $sy = $rBefore.Top + [int]($rBefore.Height / 2)
        if ($side -eq 'right') {
            $sx = $rBefore.Right - [int](13 * $s)
            $dxE = $narrow - $nearY
        }
        else {
            $sx = $rBefore.Left + [int](13 * $s)
            $dxE = -($narrow - $nearY)
        }
        $script:During = $null; $script:AfterUp = $null
        Invoke-WithMouse {
            if (-not (Aim $a $sx $sy)) { return }
            Drag-Begin $sx $sy ($sx + $dxE) $sy
            $script:During = Rect-Of $a
            Drag-End ($sx + $dxE) $sy
        }
        if ($script:Skipped) { Info 'SKIP  面板被遮挡，跳过缩放吸附'; return }
        Start-Sleep -Milliseconds 400
        $script:AfterUp = Rect-Of $a
        if ($side -eq 'right') {
            Check ($script:During.Right -eq ($rb.Left + $m)) "缩放首尾相接：按住时 A.Right = B.Left + $m（实际 $($script:During.Right)）"
            Check ($script:AfterUp.Right -eq ($rb.Left + $m)) "缩放首尾相接：抬起后 A.Right 不变（$($script:AfterUp.Right)）"
            Check ($script:AfterUp.Left -eq $rBefore.Left -and $script:AfterUp.Height -eq $rBefore.Height) "缩放吸附只动被拖的边，Left/Height 不变（Left=$($script:AfterUp.Left) Height=$($script:AfterUp.Height)）"
        }
        else {
            Check ($script:During.Left -eq ($rb.Right - $m)) "缩放首尾相接：按住时 A.Left = B.Right - $m（实际 $($script:During.Left)）"
            Check ($script:AfterUp.Left -eq ($rb.Right - $m)) "缩放首尾相接：抬起后 A.Left 不变（$($script:AfterUp.Left)）"
            Check ($script:AfterUp.Right -eq $rBefore.Right -and $script:AfterUp.Height -eq $rBefore.Height) "缩放吸附只动被拖的边，Right/Height 不变（Right=$($script:AfterUp.Right) Height=$($script:AfterUp.Height)）"
        }
        $ra = $script:AfterUp

        # 4) 缩放同侧边：外部把 A 降低，拖 S 手柄靠近 B.Bottom，吸到底边
        $lower = [int][Math]::Min([Math]::Round(100 * $s), $ra.Height - $minH - [int](8 * $s))
        [void][W]::SetWindowPos($a, [IntPtr]::Zero, $ra.Left, $ra.Top, $ra.Width, $ra.Height - $lower, 0x0002 -bor 0x0004 -bor 0x0010)
        Start-Sleep -Milliseconds 700
        $rBefore = Rect-Of $a
        $sx = $rBefore.Left + [int]($rBefore.Width / 2); $sy = $rBefore.Bottom - [int](13 * $s)
        $dyS = $lower - $nearY
        $script:During = $null; $script:AfterUp = $null
        Invoke-WithMouse {
            if (-not (Aim $a $sx $sy)) { return }
            Drag-Begin $sx $sy $sx ($sy + $dyS)
            $script:During = Rect-Of $a
            Drag-End $sx ($sy + $dyS)
        }
        if ($script:Skipped) { Info 'SKIP  面板被遮挡，跳过缩放同侧边吸附'; return }
        Start-Sleep -Milliseconds 400
        $script:AfterUp = Rect-Of $a
        Check ($script:During.Bottom -eq $rb.Bottom) "缩放同侧边：按住时 A.Bottom = B.Bottom（实际 $($script:During.Bottom) vs $($rb.Bottom)）"
        Check ($script:AfterUp.Bottom -eq $rb.Bottom -and $script:AfterUp.Top -eq $rBefore.Top) "缩放同侧边：抬起后 A.Bottom 不变、Top 不变（$($script:AfterUp.Bottom) / $($script:AfterUp.Top)）"
        Save-Shot $a 'snap-resize'
        $ra = $script:AfterUp

        # 5) 按住 Alt 临时关闭：重复缩放首尾相接，不吸附也不出现参考线窗口
        $narrowX = if ($side -eq 'right') { $ra.Left } else { $ra.Left + $narrow }
        [void][W]::SetWindowPos($a, [IntPtr]::Zero, $narrowX, $ra.Top, $ra.Width - $narrow, $ra.Height, 0x0004 -bor 0x0010)
        Start-Sleep -Milliseconds 700
        $rBefore = Rect-Of $a
        $sy = $rBefore.Top + [int]($rBefore.Height / 2)
        if ($side -eq 'right') { $sx = $rBefore.Right - [int](13 * $s); $dxA = $narrow - $nearY }
        else { $sx = $rBefore.Left + [int](13 * $s); $dxA = -($narrow - $nearY) }
        $before = Top-Windows
        $script:During = $null; $script:Guides = @(); $script:AfterUp = $null
        try {
            [void][W]::SendKeyDown(0x12)
            Start-Sleep -Milliseconds 150
            Invoke-WithMouse {
                if (-not (Aim $a $sx $sy)) { return }
                Drag-Begin $sx $sy ($sx + $dxA) $sy
                $script:During = Rect-Of $a
                $script:Guides = @(Top-Windows | Where-Object { $before -notcontains $_ })
                Drag-End ($sx + $dxA) $sy
            }
        }
        finally {
            [void][W]::SendKeyUp(0x12)
        }
        if ($script:Skipped) { Info 'SKIP  面板被遮挡，跳过 Alt 关闭吸附'; return }
        Start-Sleep -Milliseconds 400
        $script:AfterUp = Rect-Of $a
        if ($side -eq 'right') {
            $rawEdge = $rb.Left + $m - $nearY
            Check ($script:During.Right -eq $rawEdge -and $script:AfterUp.Right -eq $rawEdge) "按住 Alt：不吸附，A.Right 停在原始值 $rawEdge（实际 $($script:AfterUp.Right)）"
            Check ($script:AfterUp.Left -eq $rBefore.Left -and $script:AfterUp.Height -eq $rBefore.Height) '按住 Alt：对侧边不动、松手零校正'
        }
        else {
            $rawEdge = $rb.Right - $m + $nearY
            Check ($script:During.Left -eq $rawEdge -and $script:AfterUp.Left -eq $rawEdge) "按住 Alt：不吸附，A.Left 停在原始值 $rawEdge（实际 $($script:AfterUp.Left)）"
            Check ($script:AfterUp.Right -eq $rBefore.Right -and $script:AfterUp.Height -eq $rBefore.Height) '按住 Alt：对侧边不动、松手零校正'
        }
        Check (@($script:Guides).Count -eq 0) "按住 Alt：不出现参考线窗口（实际 $(@($script:Guides).Count) 个）"
    }
    finally {
        Set-SnapSetting $false | Out-Null
        if ($c -ne [IntPtr]::Zero) { [void][W]::SetWindowPos($c, [IntPtr]::Zero, $cOrig.Left, $cOrig.Top, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010) }
    }
}

# ---------------------------------------------------------------- 测试：框选多选
function Test-MultiSelect {
    $a = Panel '测试A'; $b = Panel '测试B'
    Move-PanelToFreeSpot $a | Out-Null

    function Selected-Count([IntPtr]$panel) {
        $list = Find-ById $panel ([System.Windows.Automation.ControlType]::List) 'ItemList'
        if (-not $list) { return -1 }
        try { return $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Count }
        catch { return -1 }
    }

    # 在 A 里放 6 个文件，等面板刷新
    for ($i = 1; $i -le 6; $i++) { Set-Content -Path (Join-Path $DataRoot "A\选择$i.txt") -Value 'x' }
    Start-Sleep -Milliseconds 2000

    $s = Scale-Of $a; $r = Rect-Of $a
    $items = @(Find-Elements $a ([System.Windows.Automation.ControlType]::ListItem))
    Check ($items.Count -ge 6) "面板 A 有 $($items.Count) 个条目（含新放的 6 个文件）"
    if ($items.Count -lt 3) { return }

    # 面板默认 420x300 物理像素，高分屏下显示区域只有一两行条目，没有底部空白；
    # 按 DIP×缩放 把面板拉大（500x700 DIP），让视口底部留出空白区域给框选起点
    [void][W]::SetWindowPos($a, [IntPtr]::Zero, $r.Left, $r.Top, [int](500 * $s), [int](700 * $s), 0x0004 -bor 0x0010)
    Start-Sleep -Milliseconds 900
    $r = Rect-Of $a
    $items = @(Find-Elements $a ([System.Windows.Automation.ControlType]::ListItem))

    # 1) 空白处按下 → 拖动框住条目 → 按住时截图 → 松开。
    #    起点在视口底部空白，终点越过第一行条目上方，选框盖住整个条目区。
    #    前面测试留下的格子位置可能让最底行贴近视口底部，
    #    所以起点从最靠下条目的底边再往下取，确保落在真正的空白处
    $rects = @(); foreach ($it in $items[0..2]) { $rects += $it.Current.BoundingRectangle }
    $minTop = ($rects | ForEach-Object { $_.Top } | Measure-Object -Minimum).Minimum
    $maxX = ($rects | ForEach-Object { $_.Right } | Measure-Object -Maximum).Maximum
    $maxBottom = ($items | ForEach-Object { $_.Current.BoundingRectangle.Bottom } | Measure-Object -Maximum).Maximum
    $sx = $r.Left + [int](30 * $s)
    $sy = [int]$maxBottom + [int](20 * $s)
    if ($sy -gt $r.Bottom - [int](30 * $s)) { $sy = $r.Bottom - [int](30 * $s) }
    $ex = [int]$maxX + 20; $ey = [int]$minTop - 20
    Invoke-WithMouse {
        if (-not (Aim $a $sx $sy)) { return }
        [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
        for ($i = 1; $i -le 8; $i++) {
            [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 8)), ($sy + [int](($ey - $sy) * $i / 8)), 0)
            Start-Sleep -Milliseconds 40
        }
        # 停留在列表上沿以外 1.5 秒：ListBox 自带的拖动自动滚动计时器（SystemIdle 优先级、约 400ms 一次）会把
        # 选择改成单独一条（修复前此断言为概率性失败，塌缩窗口约 46ms / 周期约 400ms；修复后必然 PASS）
        Start-Sleep -Milliseconds 1500
        Save-Shot $a 'multiselect-band'
        [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $count = Selected-Count $a
    Check ($count -ge 3) "空白处拖动框选，选中 $count 个条目（≥3）"
    if ($count -lt 3) {
        # 诊断：列出实际选中的条目名称，并在 2 秒后复读一次（区分瞬时 UIA 读数与应用状态）
        $list = Find-ById $a ([System.Windows.Automation.ControlType]::List) 'ItemList'
        if ($list) {
            try {
                $sel = $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                Info ("  选中详情: " + (($sel | ForEach-Object { $_.Current.Name }) -join ','))
            } catch { Info "  选中详情读取失败: $($_.Exception.Message)" }
        }
        Start-Sleep -Milliseconds 2000
        Info ("  2 秒后复读: 选中 " + (Selected-Count $a) + " 个条目")
    }
    Save-Shot $a 'multiselect-selected'

    # 2) 点击标题栏让面板拿到焦点 → Ctrl+A 全选 → Delete 删除，三步紧凑连做，减少前台易主的机会
    Invoke-WithMouse {
        if (-not (Aim $a ($r.Left + [int](70 * $s)) ($r.Top + [int](26 * $s)))) { return }
        Click-At ($r.Left + [int](70 * $s)) ($r.Top + [int](26 * $s))
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 250
    if (-not (Send-ChordTo $a ([W]::VkA))) { return }
    Start-Sleep -Milliseconds 250
    $count = Selected-Count $a
    Check ($count -eq $items.Count) "Ctrl+A 全选：选中 $count / $($items.Count)"

    # 3) Delete 全部删除（进回收站）
    if (-not (Send-KeyTo $a ([W]::VkDelete))) { return }
    $deadline = (Get-Date).AddSeconds(6)
    do { Start-Sleep -Milliseconds 300 } while (@(Get-ChildItem (Join-Path $DataRoot 'A') -ErrorAction SilentlyContinue).Count -gt 0 -and (Get-Date) -lt $deadline)
    $left = @(Get-ChildItem (Join-Path $DataRoot 'A') -ErrorAction SilentlyContinue)
    Check ($left.Count -eq 0) "Delete 把选中的条目全部删除（目录剩余 $($left.Count) 个）"
    # 把 hello.txt 造回来，后面的 ctxmenu 测试要用
    Set-Content -Path (Join-Path $DataRoot 'A\hello.txt') -Value 'hello'

    # 4) 穿透面板 B：按住 Ctrl 从空白处框选（Ctrl 按住时面板不穿透，所以能 Aim）。
    #    B 挪到空闲位置要在 A 拉大之后做，否则 A 变大后会压到 B 下面
    foreach ($n in '穿透1', '穿透2', '穿透3') { Set-Content -Path (Join-Path $DataRoot "B\$n.txt") -Value 'x' }
    Start-Sleep -Milliseconds 1500
    Move-PanelToFreeSpot $b | Out-Null
    $rb0 = Rect-Of $b; $sb0 = Scale-Of $b
    [void][W]::SetWindowPos($b, [IntPtr]::Zero, $rb0.Left, $rb0.Top, [int](500 * $sb0), [int](420 * $sb0), 0x0004 -bor 0x0010)
    Start-Sleep -Milliseconds 900
    $rb = Rect-Of $b; $sb = Scale-Of $b
    $bsx = $rb.Left + [int](30 * $sb); $bsy = $rb.Bottom - [int](30 * $sb)
    $bex = $rb.Left + [int](200 * $sb); $bey = $rb.Top + [int](140 * $sb)
    Invoke-WithMouse {
        # 先按下 Ctrl 并等穿透定时器把面板变成可接收，再瞄准
        [void][W]::SendKeyDown([W]::VkControl); Start-Sleep -Milliseconds 400
        if (-not (Aim $b $bsx $bsy)) { [void][W]::SendKeyUp([W]::VkControl); return }
        [void][W]::SendMouse($bsx, $bsy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
        for ($i = 1; $i -le 8; $i++) {
            [void][W]::SendMouse(($bsx + [int](($bex - $bsx) * $i / 8)), ($bsy + [int](($bey - $bsy) * $i / 8)), 0)
            Start-Sleep -Milliseconds 40
        }
        Start-Sleep -Milliseconds 250
        [void][W]::SendMouse($bex, $bey, [W]::MouseLeftUp)
        Start-Sleep -Milliseconds 150
        [void][W]::SendKeyUp([W]::VkControl)
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $afterBand = Selected-Count $b
    Check ($afterBand -ge 1) "穿透面板按住 Ctrl 从空白处框选，选中 $afterBand 个条目"

    # 不按 Ctrl 在空白处单击：点击穿到桌面。桌面被点击（成为前台）后，抽屉的选中
    # 也随之清空——与资源管理器一致，点击桌面清掉面板选择（issue #3）
    Invoke-WithMouse {
        [void][W]::SendMouse($bsx, $bsy, 0); Start-Sleep -Milliseconds 450
        $hit = [W]::WindowFromPoint((Pt $bsx $bsy))
        if ([W]::ClassOf($hit) -notin @('SysListView32', 'SHELLDLL_DefView', 'Progman', 'WorkerW')) {
            $script:Skipped = $true
            Info "SKIP  空白处没有恢复穿透（命中 class=$([W]::ClassOf($hit))）"
            return
        }
        Click-At $bsx $bsy
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $count = Selected-Count $b
    Check ($count -eq 0) "空白处单击穿透到桌面，面板选中随桌面点击清空（剩 $count 个）"
}

# ---------------------------------------------------------------- 测试：桌面点击清除选中（issue #3）
function Test-DeskClear {
    $a = Panel '测试A'; $c = Panel '启动测试'
    Move-PanelToFreeSpot $a | Out-Null

    function Selected-Count([IntPtr]$panel) {
        $list = Find-ById $panel ([System.Windows.Automation.ControlType]::List) 'ItemList'
        if (-not $list) { return -1 }
        try { return $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Count }
        catch { return -1 }
    }

    $items = @(Find-Elements $a ([System.Windows.Automation.ControlType]::ListItem))
    if ($items.Count -lt 1) { Info 'SKIP  面板里没有条目可点'; return }

    # 1) 真实点击面板里的第一个条目：条目被选中，面板成为前台
    $ir = $items[0].Current.BoundingRectangle
    $ix = [int](($ir.Left + $ir.Right) / 2); $iy = [int](($ir.Top + $ir.Bottom) / 2)
    Invoke-WithMouse {
        if (-not (Aim $a $ix $iy)) { return }
        Click-At $ix $iy
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $count = Selected-Count $a
    Check ($count -eq 1) "左键点击条目后选中 $count 个"
    Check ([W]::GetForegroundWindow() -eq $a) '点击条目后面板成为前台窗口（清除依赖的前台切换）'

    # 2) 面板正下方找一个空闲桌面点，真实左键点击桌面 → 抽屉选中应被清空
    $r = Rect-Of $a
    $maxY = 0
    foreach ($m in [System.Windows.Forms.Screen]::AllScreens) {
        $b = $m.Bounds
        if ($r.Bottom -ge $b.Top -and $r.Bottom -le $b.Bottom) { $maxY = $b.Bottom - 24; break }
    }
    $dx = 0; $dy = 0
    foreach ($x in @(($r.Left + [int]($r.Width / 2)), ($r.Left + 40), ($r.Right - 40))) {
        for ($y = $r.Bottom + 24; $y -le $maxY; $y += 24) {
            $hit = [W]::WindowFromPoint((Pt $x $y))
            if ([W]::ClassOf($hit) -in @('Progman', 'WorkerW', 'SysListView32', 'SHELLDLL_DefView')) { $dx = $x; $dy = $y; break }
        }
        if ($dx -ne 0) { break }
    }
    if ($dx -eq 0) { Info 'SKIP  面板下方没有空闲桌面点'; return }
    Invoke-WithMouse {
        [void][W]::SendMouse($dx, $dy, 0); Start-Sleep -Milliseconds 120
        $now = New-Object W+POINT; [void][W]::GetCursorPos([ref]$now)
        if ([Math]::Abs($now.X - $dx) -gt 3 -or [Math]::Abs($now.Y - $dy) -gt 3) {
            $script:Skipped = $true
            Info "SKIP  光标没有落到桌面点（目标 ($dx,$dy)，实际 ($($now.X),$($now.Y))）"
            return
        }
        Click-At $dx $dy
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 600
    $count = Selected-Count $a
    Check ($count -eq 0) "左键点击桌面后抽屉选中被清空（剩 $count 个）"
    Check ([W]::GetForegroundWindow() -eq [W]::DesktopHost()) '点击桌面后桌面宿主成为前台窗口'
    Save-Shot $a 'deskclear-cleared'

    # 3) 负例：再选中一个条目，然后点击另一个面板（前台切到别的窗口而非桌面）→ 选中保持
    Move-PanelToFreeSpot $c | Out-Null
    Invoke-WithMouse {
        if (-not (Aim $a $ix $iy)) { return }
        Click-At $ix $iy
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 400
    $count = Selected-Count $a
    if ($count -ne 1) { Info "SKIP  再次点击条目没有选中（选中 $count 个）"; return }
    $rc = Rect-Of $c; $sc = Scale-Of $c
    Invoke-WithMouse {
        if (-not (Aim $c ($rc.Left + [int](150 * $sc)) ($rc.Top + [int](26 * $sc)))) { return }
        Click-At ($rc.Left + [int](150 * $sc)) ($rc.Top + [int](26 * $sc))
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 500
    $count = Selected-Count $a
    Check ($count -eq 1) "点击其它面板（前台切换到非桌面窗口）不清空选中（仍 $count 个）"
}

# ---------------------------------------------------------------- 测试：拖出（面板 → 面板的真实 OLE 拖动）
function Test-DragOut {
    $a = Panel '测试A'; $b = Panel '测试B'
    Move-PanelToFreeSpot $a | Out-Null
    Move-PanelToFreeSpot $b | Out-Null
    Set-Content -Path (Join-Path $DataRoot 'A\拖动1.txt') -Value 'd1'
    Set-Content -Path (Join-Path $DataRoot 'A\拖动2.txt') -Value 'd2'
    Start-Sleep -Milliseconds 1500
    $cfgPath = Join-Path $DataRoot 'config.json'
    function Folder-B {
        return ((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).folders | Where-Object { $_.id -eq 'b' })
    }
    # 拖落点：B 的空白处。B 是穿透面板，空白处 WindowFromPoint 会跳过它，所以只校验光标到位
    $rb = Rect-Of $b; $sb = Scale-Of $b
    $ex = $rb.Left + [int](200 * $sb); $ey = $rb.Bottom - [int](40 * $sb)
    function Drag-ToB([string]$name) {
        $el = Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) $name
        if (-not $el) { Check $false "找到「$name」条目"; return $false }
        $ra = $el.Current.BoundingRectangle
        $sx = [int]($ra.Left + $ra.Width / 2); $sy = [int]($ra.Top + $ra.Height / 2)
        Invoke-WithMouse {
            if (-not (Aim $a $sx $sy)) { return }
            [void][W]::SendMouse($ex, $ey, 0); Start-Sleep -Milliseconds 250
            $now = New-Object W+POINT; [void][W]::GetCursorPos([ref]$now)
            if ([Math]::Abs($now.X - $ex) -gt 3 -or [Math]::Abs($now.Y - $ey) -gt 3) {
                $script:Skipped = $true
                Info 'SKIP  光标没有落到目标位置'
                return
            }
            [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
            for ($i = 1; $i -le 10; $i++) {
                [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 10)), ($sy + [int](($ey - $sy) * $i / 10)), 0)
                Start-Sleep -Milliseconds 60
            }
            Start-Sleep -Milliseconds 400
            [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
        }
        if ($script:Skipped) { return $false }
        Start-Sleep -Milliseconds 900
        return $true
    }

    # 1) 拖“拖动1”到 B（B 的拖入方式是默认“移动”）：文件出现在 B、从 A 消失
    if (-not (Drag-ToB '拖动1')) { return }
    Check ((Test-Path (Join-Path $DataRoot 'B\拖动1.txt')) -and -not (Test-Path (Join-Path $DataRoot 'A\拖动1.txt'))) '拖到 B（默认移动）：文件出现在 B、从 A 消失'

    # 2) B 的拖入方式改为“复制”，再拖“拖动2”：两边都有（目标面板的决定优先）
    $menu = Open-TitleMenu $b
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '拖放方式' '拖入：复制') '菜单：拖放方式 → 拖入：复制'
    Start-Sleep -Milliseconds 900
    Check ((Folder-B).dropInAction -eq 'Copy') '配置里 folders[b].dropInAction = Copy'
    if (-not (Drag-ToB '拖动2')) { return }
    Check ((Test-Path (Join-Path $DataRoot 'B\拖动2.txt')) -and (Test-Path (Join-Path $DataRoot 'A\拖动2.txt'))) '拖到 B（改复制）：两边都有文件'

    # 3) 改回“跟随默认”，配置回到 null
    $menu = Open-TitleMenu $b
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '拖放方式' '拖入：跟随默认') '菜单：拖放方式 → 拖入：跟随默认'
    Start-Sleep -Milliseconds 900
    Check ($null -eq (Folder-B).dropInAction) '配置里 folders[b].dropInAction 回到 null'
}

# ---------------------------------------------------------------- 测试：拖放方式的设置入口
function Test-DragSettings {
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $cfgPath = Join-Path $DataRoot 'config.json'
    function Folder-A {
        return ((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).folders | Where-Object { $_.id -eq 'a' })
    }

    # 面板菜单：拖出：移动 → 跟随默认
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '拖放方式' '拖出：移动') '菜单：拖放方式 → 拖出：移动'
    Start-Sleep -Milliseconds 900
    Check ((Folder-A).dragOutAction -eq 'Move') '配置里 folders[a].dragOutAction = Move'
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '拖放方式' '拖出：跟随默认') '菜单：拖放方式 → 拖出：跟随默认'
    Start-Sleep -Milliseconds 900
    Check ($null -eq (Folder-A).dragOutAction) '配置里 folders[a].dragOutAction 回到 null'

    # 设置窗口：拖出方式下拉 → 移动 → 复制
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" | Out-Null
    $settings = Wait-Window '桌面抽屉 — 设置' 8000
    Check ($settings -ne [IntPtr]::Zero) '打开设置窗口'
    if ($settings -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 800
    $combo = Find-ById $settings ([System.Windows.Automation.ControlType]::ComboBox) 'CmbDragOut'
    if (-not $combo) { Check $false '找到拖出方式下拉框'; [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); return }
    function Select-Combo([string]$name) {
        $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 450
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $item = $null
        foreach ($e in $combo.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
            if ($e.Current.Name -eq $name) { $item = $e; break }
        }
        if (-not $item) { Info "SKIP  下拉里没有「$name」"; return $false }
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 600
        return $true
    }
    if (Select-Combo '移动') {
        Check ((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).settings.defaultDragOutAction -eq 'Move') '设置里拖出方式改移动：defaultDragOutAction = Move'
    }
    if (Select-Combo '复制') {
        Check ((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).settings.defaultDragOutAction -eq 'Copy') '设置里拖出方式改回复制：defaultDragOutAction = Copy'
    }
    [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
}

# ---------------------------------------------------------------- 测试：右键菜单集成
function Test-CtxMenu {
    $filesKey = 'Software\Classes\*\shell\DeskDrawer'
    $foldersKey = 'Software\Classes\Directory\shell\DeskDrawer'
    $folderBgKey = 'Software\Classes\Directory\Background\shell\DeskDrawer'
    $desktopKey = 'Software\Classes\DesktopBackground\shell\DeskDrawer'
    $legacyKey = 'Software\Classes\AllFilesystemObjects\shell\DeskDrawer'
    $cfgPath = Join-Path $DataRoot 'config.json'
    # 路径里有 *：PowerShell 的 Test-Path / Get-Item 会把它当通配符，必须用 -LiteralPath
    function Reg-Exists([string]$p) { return (Test-Path -LiteralPath ("HKCU:" + $p)) }
    function Reg-Value([string]$p, [string]$name) {
        $k = Get-Item -LiteralPath ("HKCU:" + $p) -ErrorAction SilentlyContinue
        if ($k) { return $k.GetValue($name) }
        return $null
    }
    # 某个根键下 shell 子键里的动词名（排好序，逗号连接）
    function Verb-List([string]$p) {
        $k = Get-Item -LiteralPath ("HKCU:" + $p + '\shell') -ErrorAction SilentlyContinue
        if ($k) { return (@($k.GetSubKeyNames() | Sort-Object) -join ',') }
        return ''
    }
    function Folder-By-Id([string]$id) {
        return ((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).folders | Where-Object { $_.id -eq $id })
    }
    function Start-SideInstance([string[]]$reqArgs) {
        & $Exe --data-dir "`"$DataRoot`"" @reqArgs | Out-Null
    }

    # 自己造测试文件（前面的 watch 测试可能已把 hello.txt 改名，不依赖别的测试留下的状态）
    Set-Content -Path (Join-Path $DataRoot 'A\hello.txt') -Value 'hello'
    Start-Sleep -Milliseconds 1500

    # 0) 旧版本留下的根键：升级后的第一次启动要清掉它，并写入四个新的根键
    New-Item -Path ("HKCU:" + $legacyKey) -Force | Out-Null
    Set-ItemProperty -Path ("HKCU:" + $legacyKey) -Name 'MUIVerb' -Value 'old'
    Stop-App
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 1500
    Check (-not (Reg-Exists $legacyKey)) '旧版本写在 AllFilesystemObjects 下的根键已清除'
    Check ((Reg-Exists $filesKey) -and (Reg-Exists $foldersKey) -and (Reg-Exists $folderBgKey) -and (Reg-Exists $desktopKey)) '四个根键（文件 / 文件夹 / 文件夹空白处 / 桌面空白处）已写入 HKCU'

    # 1) 每个根键的级联标记
    $expectedSub = @{ $filesKey = '*\shell\DeskDrawer'; $foldersKey = 'Directory\shell\DeskDrawer'; $folderBgKey = 'Directory\Background\shell\DeskDrawer'; $desktopKey = 'DesktopBackground\shell\DeskDrawer' }
    foreach ($root in $filesKey, $foldersKey, $folderBgKey, $desktopKey) {
        $verb = Reg-Value $root 'MUIVerb'; $sub = Reg-Value $root 'ExtendedSubCommandsKey'; $def = Reg-Value $root ''
        Check ($verb -eq '桌面抽屉' -and $sub -eq $expectedSub[$root] -and $null -eq $def) ("根键 {0}：MUIVerb=「{1}」、ExtendedSubCommandsKey={2}、默认值未设置" -f ($root -replace '^Software\\Classes\\', ''), $verb, $sub)
    }

    # 2) 四种右键对象各自的菜单项（差异显示）
    Check ((Verb-List $filesKey) -eq 'a000_a,a001_b,a002_c,d_toggle,e_settings') "文件右键：每个抽屉一项 + 显示/隐藏 + 设置（实际 $(Verb-List $filesKey)）"
    Check ((Verb-List $foldersKey) -eq 'a000_a,a001_b,a002_c,b_addthis,d_toggle,e_settings') "文件夹右键：每个抽屉一项 + 将此文件夹放到桌面 + 显示/隐藏 + 设置（实际 $(Verb-List $foldersKey)）"
    Check ((Verb-List $folderBgKey) -eq 'b_addthis,c_newfolder,c_newtodo,d_toggle,e_settings') "文件夹空白处：将此文件夹放到桌面 + 新建文件夹 + 新建待办 + 显示/隐藏 + 设置（实际 $(Verb-List $folderBgKey)）"
    Check ((Verb-List $desktopKey) -eq 'c_newfolder,c_newtodo,d_toggle,e_settings') "桌面空白处：新建文件夹 + 新建待办 + 显示/隐藏 + 设置（实际 $(Verb-List $desktopKey)）"

    # 3) 命令行
    $cmd = Reg-Value ($filesKey + '\shell\a000_a\command') ''
    Check ($cmd -like '*--add-to "a" "%1"*') "文件右键的抽屉项：--add-to `"a`" `"%1`"（$cmd）"
    Check ((Reg-Value ($filesKey + '\shell\a000_a') '') -eq '移动到「测试A」') '抽屉项的文字跟随拖入方式（默认是移动）'
    $cmd = Reg-Value ($foldersKey + '\shell\a000_a\command') ''
    Check ($cmd -like '*--add-to "a" "%1"*') "文件夹右键的抽屉项同样是 --add-to（$cmd）"
    Check ((Reg-Value ($foldersKey + '\shell\b_addthis\command') '') -like '*--add-folder "%1"*') '文件夹右键：将此文件夹放到桌面用 %1'
    Check ((Reg-Value ($folderBgKey + '\shell\b_addthis\command') '') -like '*--add-folder "%V"*') '文件夹空白处：将此文件夹放到桌面用 %V'
    Check ((Reg-Value ($folderBgKey + '\shell\c_newfolder\command') '') -like '*--new-folder*') '文件夹空白处：新建文件夹…'
    Check ((Reg-Value ($desktopKey + '\shell\c_newfolder\command') '') -like '*--new-folder*') '桌面空白处：新建文件夹…'
    Check ((Reg-Value ($folderBgKey + '\shell\c_newtodo\command') '') -like '*--new-todo*') '文件夹空白处：新建待办…'
    Check ((Reg-Value ($desktopKey + '\shell\c_newtodo\command') '') -like '*--new-todo*') '桌面空白处：新建待办…'
    Check ((Reg-Value ($desktopKey + '\shell\d_toggle\command') '') -like '*--toggle-panels*') '桌面空白处：显示 / 隐藏全部面板'
    Check ((Reg-Value ($desktopKey + '\shell\e_settings\command') '') -like '*--settings*') '桌面空白处：桌面抽屉设置'

    # 4) 不弹界面地构造系统菜单：每种右键对象只有一个「桌面抽屉」入口；旧键下不再有
    $desk = @([ShellMenu]::TopLevel([string[]]@('Software\Classes\DesktopBackground', 'Software\Classes\Directory\Background')))
    Check (@($desk | Where-Object { $_ -eq '桌面抽屉' }).Count -eq 1) ("桌面空白处的菜单里只有一个「桌面抽屉」入口（实际顶层：{0}）" -f ($desk -join ' | '))
    $folderBg = @([ShellMenu]::TopLevel([string[]]@('Software\Classes\Directory\Background')))
    Check (@($folderBg | Where-Object { $_ -eq '桌面抽屉' }).Count -eq 1) '文件夹空白处的菜单里有一个「桌面抽屉」入口'
    $file = @([ShellMenu]::TopLevel([string[]]@('Software\Classes\*')))
    Check (@($file | Where-Object { $_ -eq '桌面抽屉' }).Count -eq 1) '文件的右键菜单里有一个「桌面抽屉」入口'
    $dir = @([ShellMenu]::TopLevel([string[]]@('Software\Classes\Directory')))
    Check (@($dir | Where-Object { $_ -eq '桌面抽屉' }).Count -eq 1) '文件夹的右键菜单里有一个「桌面抽屉」入口'
    $legacy = @([ShellMenu]::TopLevel([string[]]@('Software\Classes\AllFilesystemObjects')))
    Check (@($legacy | Where-Object { $_ -eq '桌面抽屉' }).Count -eq 0) '旧的 AllFilesystemObjects 下已经没有「桌面抽屉」'

    # 5) --add-to b：第二个实例入队即退，主实例合并处理（b 的拖入方式默认是移动）
    Start-SideInstance @('--add-to', 'b', (Join-Path $DataRoot 'A\hello.txt'))
    Start-Sleep -Milliseconds 2500
    Check ((Test-Path (Join-Path $DataRoot 'B\hello.txt')) -and -not (Test-Path (Join-Path $DataRoot 'A\hello.txt'))) '--add-to b：hello.txt 被移动到 B 目录'
    $b = Panel '测试B'
    Check ($null -ne (Find-ByPrefix $b ([System.Windows.Automation.ControlType]::ListItem) 'hello')) '面板 B 里出现该条目'

    # 6) --add-folder D：出现标题为 D 的新面板，配置里多一项
    New-Item -ItemType Directory -Force -Path (Join-Path $DataRoot 'D') | Out-Null
    Start-SideInstance @('--add-folder', (Join-Path $DataRoot 'D'))
    Start-Sleep -Milliseconds 2500
    Check ((Window-ByTitle 'D') -ne [IntPtr]::Zero) '--add-folder：桌面上出现标题为 D 的新面板'
    Check (@((Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json).folders | Where-Object { $_.name -eq 'D' }).Count -eq 1) '配置里多了文件夹 D'

    # 7) --toggle-panels：全部隐藏 → 再来一次恢复
    Start-SideInstance @('--toggle-panels')
    Start-Sleep -Milliseconds 1200
    $hiddenOk = $true
    foreach ($name in '测试A', '测试B', '启动测试') {
        $p = Panel $name
        if ($p -ne [IntPtr]::Zero -and [W]::IsWindowVisible($p)) { $hiddenOk = $false }
    }
    Check $hiddenOk '--toggle-panels：全部面板隐藏'
    Start-SideInstance @('--toggle-panels')
    Start-Sleep -Milliseconds 1200
    $shownOk = $true
    foreach ($name in '测试A', '测试B', '启动测试') {
        $p = Panel $name
        if ($p -ne [IntPtr]::Zero -and -not [W]::IsWindowVisible($p)) { $shownOk = $false }
    }
    Check $shownOk '再次 toggle：面板恢复显示'

    # 8) --new-folder：弹出新建对话框（PostMessage 关闭，避免真建目录）
    Start-SideInstance @('--new-folder')
    $dlg = Wait-Window '新建文件夹' 5000
    Check ($dlg -ne [IntPtr]::Zero) '--new-folder 弹出新建文件夹对话框'
    if ($dlg -ne [IntPtr]::Zero) { [void][W]::PostMessage($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    Start-Sleep -Milliseconds 700

    # 8b) --new-todo：弹出新建待办对话框（同样 PostMessage 关闭）
    Start-SideInstance @('--new-todo')
    $dlg = Wait-Window '新建待办' 5000
    Check ($dlg -ne [IntPtr]::Zero) '--new-todo 弹出新建待办对话框'
    if ($dlg -ne [IntPtr]::Zero) { [void][W]::PostMessage($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    Start-Sleep -Milliseconds 700

    # 9) --exit：测试实例自己退出
    Start-SideInstance @('--exit')
    Start-Sleep -Milliseconds 1500
    $gone = $null -eq (Get-Process DeskDrawer -ErrorAction SilentlyContinue | Where-Object { $_.Id -eq $script:Proc.Id })
    Check $gone '--exit 让测试实例退出'
    if (-not $gone) { Stop-App }

    # 10) 关掉开关后重启：五个根键（含旧版键）全部被删除
    $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $cfg.settings.addToContextMenu = $false
    $cfg | ConvertTo-Json -Depth 6 | Set-Content $cfgPath -Encoding UTF8
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 1200
    Check (@($script:MenuKeys | Where-Object { Reg-Exists $_ }).Count -eq 0) '关掉开关后五个右键菜单根键全部被删除'
}

# ---------------------------------------------------------------- 测试：图标任意摆放
# 建一个独立的面板 E（4 个文件），用真实鼠标把图标拖到别的格子：位置要记住、文件不能动；再验证交换、新文件落第一个空格、自动排列开关、重启后保持
function Test-Arrange {
    $dirE = Join-Path $DataRoot 'E'
    if (Test-Path $dirE) { Remove-Item $dirE -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dirE | Out-Null
    foreach ($n in 'a1', 'a2', 'a3', 'a4') { Set-Content -Path (Join-Path $dirE "$n.txt") -Value $n }
    # 引号必须按参数逐个包：整段包成一个字符串会被 PowerShell 并成一个参数，--data-dir 会把后面的 --add-folder 一起吞进路径
    & $Exe --data-dir "`"$DataRoot`"" --add-folder "`"$dirE`"" | Out-Null
    $e = Wait-Window 'E' 10000
    Check ($e -ne [IntPtr]::Zero) '--add-folder E：出现标题为 E 的面板'
    if ($e -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 2500
    Move-PanelToFreeSpot $e | Out-Null
    $s = Scale-Of $e; $r = Rect-Of $e
    function Folder-E { return @((Read-Config).folders | Where-Object { $_.directory -like '*\E' })[0] }
    function Cell-Of([string]$name) {
        $p = (Folder-E).iconPositions.$name
        if ($p) { return "($($p.col),$($p.row))" }
        return '(无)'
    }
    function Item-Top([string]$name) {
        $item = Find-ByPrefix $e ([System.Windows.Automation.ControlType]::ListItem) $name
        if (-not $item) { return -1 }
        return [int]$item.Current.BoundingRectangle.Top
    }
    # 格子中心的屏幕坐标。图标区原点在窗口左上角的 (17, 47) DIP：阴影 10 + 边框 1 + 列表左边距 6；阴影 10 + 边框 1 + 标题栏 36。格子 76x98
    function Cell-Point([int]$col, [int]$row) {
        return (Pt ($r.Left + [int]((17 + $col * 76 + 38) * $s)) ($r.Top + [int]((47 + $row * 98 + 49) * $s)))
    }
    # 用真实鼠标把条目拖到屏幕坐标 ($ex, $ey)，节奏沿用 Test-DragOut（OLE 拖动需要足够的时间）
    function Drag-ItemTo([string]$name, [int]$ex, [int]$ey) {
        $el = Find-ByPrefix $e ([System.Windows.Automation.ControlType]::ListItem) $name
        if (-not $el) { Check $false "面板 E 里找到「$name」条目"; return $false }
        $ra = $el.Current.BoundingRectangle
        $sx = [int]($ra.Left + $ra.Width / 2); $sy = [int]($ra.Top + $ra.Height / 2)
        Invoke-WithMouse {
            if (-not (Aim $e $sx $sy)) { return }
            [void][W]::SendMouse($ex, $ey, 0); Start-Sleep -Milliseconds 250
            $now = New-Object W+POINT; [void][W]::GetCursorPos([ref]$now)
            if ([Math]::Abs($now.X - $ex) -gt 3 -or [Math]::Abs($now.Y - $ey) -gt 3) { $script:Skipped = $true; Info 'SKIP  光标没有落到目标位置'; return }
            [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
            for ($i = 1; $i -le 10; $i++) {
                [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 10)), ($sy + [int](($ey - $sy) * $i / 10)), 0)
                Start-Sleep -Milliseconds 60
            }
            Start-Sleep -Milliseconds 400
            [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
        }
        if ($script:Skipped) { return $false }
        Start-Sleep -Milliseconds 1200
        return $true
    }

    # 1) 初始：按名称顺序排满格子，位置写入配置；默认不是自动排列
    Check ((Folder-E).autoArrange -eq $false) '默认不强制自动排列（autoArrange = false）'
    Check ((Cell-Of 'a1.txt') -eq '(0,0)' -and (Cell-Of 'a2.txt') -eq '(1,0)' -and (Cell-Of 'a3.txt') -eq '(2,0)' -and (Cell-Of 'a4.txt') -eq '(3,0)') "初始按名称顺序排格子（a1$(Cell-Of 'a1.txt') a2$(Cell-Of 'a2.txt') a3$(Cell-Of 'a3.txt') a4$(Cell-Of 'a4.txt')）"
    Save-Shot $e 'arrange-before'

    # 2) 把 a1 拖到空格子 (1,1)：只改位置，文件不动
    $to = Cell-Point 1 1
    if (-not (Drag-ItemTo 'a1' $to.X $to.Y)) { return }
    Check (Test-Path (Join-Path $dirE 'a1.txt')) '拖动后文件还在原目录（只是调整位置，不是移动文件）'
    Check ((Cell-Of 'a1.txt') -eq '(1,1)') "a1 被拖到 (1,1) 并记住（实际 $(Cell-Of 'a1.txt')）"

    # 3) 拖到已有图标的格子上 = 交换位置：a2 (1,0) 拖到 a1 所在的格子
    $el = Find-ByPrefix $e ([System.Windows.Automation.ControlType]::ListItem) 'a1'
    if (-not $el) { Check $false '拖动后仍能找到 a1 条目'; return }
    $ra = $el.Current.BoundingRectangle
    $to = Pt ([int]($ra.Left + $ra.Width / 2)) ([int]($ra.Top + $ra.Height / 2))
    if (-not (Drag-ItemTo 'a2' $to.X $to.Y)) { return }
    Check ((Cell-Of 'a2.txt') -eq '(1,1)' -and (Cell-Of 'a1.txt') -eq '(1,0)') "拖到已占用的格子会和对方交换位置（a2$(Cell-Of 'a2.txt') a1$(Cell-Of 'a1.txt')）"

    # 4) 新文件落在第一个空格子：a0.txt 应到 (0,0)
    Set-Content -Path (Join-Path $dirE 'a0.txt') -Value 'a0'
    Start-Sleep -Milliseconds 2000
    Check ((Cell-Of 'a0.txt') -eq '(0,0)') "新文件落在第一个空格子 (0,0)（实际 $(Cell-Of 'a0.txt')）"

    # 5) 自动排列：按名称顺序重排；关掉后回到手动摆放的位置
    $menu = Open-TitleMenu $e
    if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-MenuItem $menu '自动排列图标') '面板菜单里有“自动排列图标”'
    Start-Sleep -Milliseconds 1000
    Check ((Folder-E).autoArrange -eq $true) '自动排列已打开并保存'
    # 自动排列不写配置（保存的手动位置要保留），所以视觉顺序用 UIA 的实际条目矩形核对：
    # 按读取顺序（先上后左）排一遍，名称序必须是 a0..a4。列数随面板宽度而定，不断言固定行号
    $items = @(Find-Elements $e ([System.Windows.Automation.ControlType]::ListItem))
    $sorted = @($items | Sort-Object { [int]$_.Current.BoundingRectangle.Top }, { [int]$_.Current.BoundingRectangle.Left })
    $got = @($sorted | ForEach-Object { $_.Current.Name })
    $orderOk = $got.Count -eq 5
    for ($k = 0; $k -lt 5 -and $orderOk; $k++) {
        if (-not $got[$k]) { $orderOk = $false; break }
        if (-not $got[$k].StartsWith("a$k")) { $orderOk = $false }
    }
    Check $orderOk "自动排列：条目按名称顺序铺格（实际 $($got -join ',')）"
    # a4 是第 5 个：行号 = 4/列数，列数由 UIA 坐标的去重左边数得出
    $cols = @($items | ForEach-Object { $_.Current.BoundingRectangle.Left } | Sort-Object -Unique).Count
    if ($cols -lt 1) { $cols = 1 }
    Check ([Math]::Abs((Item-Top 'a4') - (Item-Top 'a1') - [Math]::Floor(4 / $cols) * 98 * $s) -le 4) "自动排列：a4 与 a1 的行距符合列数（列数 $cols，a1.top=$(Item-Top 'a1') a4.top=$(Item-Top 'a4')）"
    Save-Shot $e 'arrange-auto'
    $menu = Open-TitleMenu $e
    if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-MenuItem $menu '自动排列图标') '面板菜单：关闭自动排列'
    Start-Sleep -Milliseconds 1000
    Check ((Folder-E).autoArrange -eq $false) '自动排列已关闭'
    Check ([Math]::Abs((Item-Top 'a4') - (Item-Top 'a1')) -le 4) '关闭自动排列后图标回到手动摆放的位置（a4 和 a1 同一行）'
    Check ((Cell-Of 'a2.txt') -eq '(1,1)' -and (Cell-Of 'a0.txt') -eq '(0,0)') "手动摆放的位置在开关前后保持不变（a2$(Cell-Of 'a2.txt') a0$(Cell-Of 'a0.txt')）"

    # 6) 重启后位置还在
    Stop-App
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 1500
    Check ((Cell-Of 'a2.txt') -eq '(1,1)' -and (Cell-Of 'a0.txt') -eq '(0,0)' -and (Cell-Of 'a1.txt') -eq '(1,0)') '重启应用后手动摆放的位置保持不变'

    # 7) 面板拖窄：放不下的图标临时挪位，但保存的格子不变；拖宽后回到原位
    $e = Wait-Window 'E' 8000
    if ($e -eq [IntPtr]::Zero) { Check $false '重启后面板 E 还在'; return }
    Move-PanelToFreeSpot $e | Out-Null
    $s = Scale-Of $e; $r = Rect-Of $e
    $wide = $r.Width
    # 宽度对齐到 3 列（和 SnapSize 同一个公式：36 + 列数 × 76）
    $narrow = [int][Math]::Ceiling((36 + 3 * 76) * $s) + 1
    [void][W]::SetWindowPos($e, [IntPtr]::Zero, $r.Left, $r.Top, $narrow, $r.Height, 0x0002 -bor 0x0010)
    Start-Sleep -Milliseconds 1200
    Check ((Cell-Of 'a4.txt') -eq '(3,0)') "面板拖窄后 a4 保存的格子仍是 (3,0)（实际 $(Cell-Of 'a4.txt')）"
    Check ([Math]::Abs((Item-Top 'a4') - (Item-Top 'a3') - 98 * $s) -le 4) "面板拖窄后放不下的 a4 临时挪到下一行（a3.top=$(Item-Top 'a3') a4.top=$(Item-Top 'a4')）"
    [void][W]::SetWindowPos($e, [IntPtr]::Zero, $r.Left, $r.Top, $wide, $r.Height, 0x0002 -bor 0x0010)
    Start-Sleep -Milliseconds 1200
    Check ([Math]::Abs((Item-Top 'a4') - (Item-Top 'a3')) -le 4) '面板拖宽后 a4 回到原来的位置（和 a3 同一行）'

    # 8) 图标放大再缩小：位置同样不被改写
    $menu = Open-TitleMenu $e
    if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '图标大小' '特大') '菜单：图标大小 → 特大'
    Start-Sleep -Milliseconds 1500
    Check ((Cell-Of 'a4.txt') -eq '(3,0)' -and (Cell-Of 'a2.txt') -eq '(1,1)') "图标放大后保存的格子不变（a4$(Cell-Of 'a4.txt') a2$(Cell-Of 'a2.txt')）"
    $menu = Open-TitleMenu $e
    if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '图标大小' '中') '菜单：图标大小 → 中'
    Start-Sleep -Milliseconds 1500
    Check ([Math]::Abs((Item-Top 'a4') - (Item-Top 'a3')) -le 4) '图标大小切回来之后 a4 回到原来的位置（和 a3 同一行）'
    Check ((Cell-Of 'a0.txt') -eq '(0,0)' -and (Cell-Of 'a1.txt') -eq '(1,0)' -and (Cell-Of 'a2.txt') -eq '(1,1)') '图标大小来回切换后手动摆放的位置都不变'
}

# ---------------------------------------------------------------- 测试：列表视图
function Test-ListView {
    $dir = Join-Path $DataRoot 'List'
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path (Join-Path $dir '子文件夹') | Out-Null
    foreach ($n in 'l1', 'l2', 'l3') { Set-Content -Path (Join-Path $dir "$n.txt") -Value $n }
    (Get-Item (Join-Path $dir 'l2.txt')).LastWriteTime = [datetime]'2024-03-05 09:07:00'
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut((Join-Path $dir '记事本.lnk')); $lnk.TargetPath = "$env:SystemRoot\System32\notepad.exe"; $lnk.Save()
    & $Exe --data-dir "`"$DataRoot`"" --add-folder "`"$dir`"" | Out-Null
    $p = Wait-Window 'List' 10000
    Check ($p -ne [IntPtr]::Zero) '--add-folder List：出现标题为 List 的面板'
    if ($p -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 2500
    $s = Scale-Of $p
    function Folder-List { return @((Read-Config).folders | Where-Object { $_.directory -like '*\List' })[0] }
    function Set-ListViewMode([string]$mode) {
        # 应用已停止时直接改配置文件里的 viewMode，用来验证指定视图启动后的渲染
        $cfg = Read-Config
        $f = @($cfg.folders | Where-Object { $_.directory -like '*\List' })[0]
        $f | Add-Member -NotePropertyName viewMode -NotePropertyValue $mode -Force
        $cfg | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $DataRoot 'config.json') -Encoding UTF8
    }
    function List-Items([IntPtr]$panel) { return @(Find-Elements $panel ([System.Windows.Automation.ControlType]::ListItem)) }
    function List-Sorted([IntPtr]$panel) {
        $items = @(List-Items $panel)
        return @($items | Sort-Object { [int]$_.Current.BoundingRectangle.Top })
    }
    function Row-Layout-Ok([IntPtr]$panel, [string]$label, [int]$min = 4) {
        $items = @(List-Items $panel)
        if ($items.Count -lt $min) { Check $false "${label}：找到 $min 个条目（实际 $($items.Count)）"; return $false }
        $rs = @($items | ForEach-Object { $_.Current.BoundingRectangle })
        $lefts = @($rs | ForEach-Object { [Math]::Round($_.Left) } | Sort-Object -Unique)
        $sorted = @($rs | Sort-Object Top)
        $gaps = @()
        for ($i = 1; $i -lt $sorted.Count; $i++) { $gaps += [int]($sorted[$i].Top - $sorted[$i - 1].Top) }
        $gapOk = $true
        foreach ($g in $gaps) { if ([Math]::Abs($g - [int](36 * $s)) -gt 2) { $gapOk = $false } }
        $ok = ($lefts.Count -eq 1) -and $gapOk
        Check $ok "${label}：条目排成单列行（左侧位置数 $($lefts.Count)，行距 $($gaps -join ',')）"
        return $ok
    }
    function Click-Row([IntPtr]$panel, $element) {
        $rc = $element.Current.BoundingRectangle
        $x = [int]($rc.Left + $rc.Width * 0.5); $y = [int]($rc.Top + $rc.Height / 2)
        Invoke-WithMouse {
            if (-not (Aim $panel $x $y)) { return }
            Click-At $x $y
        }
    }
    function Check-List-Order([IntPtr]$panel, [string]$label) {
        $names = @(List-Sorted $panel | ForEach-Object { $_.Current.Name })
        Check ($names.Count -ge 5 -and $names[0] -like '子文件夹*' -and $names[1] -like 'l1*' -and $names[2] -like 'l2*' -and $names[3] -like 'l3*') "${label}：列表按名称排序且文件夹在前（$($names -join ',')）"
    }
    function Check-Icon-Grid([IntPtr]$panel, [string]$label) {
        # 图标视图一行多列（至少有两个不同的左边位置）；列数随面板宽度而定，不断言固定行号
        $items = @(List-Items $panel)
        $lefts = @($items | ForEach-Object { [Math]::Round($_.Current.BoundingRectangle.Left) } | Sort-Object -Unique)
        $tops = @($items | ForEach-Object { [int]$_.Current.BoundingRectangle.Top } | Sort-Object -Unique)
        Check ($lefts.Count -gt 1) "${label}：条目恢复图标网格排列（列数 $($lefts.Count)，行数 $($tops.Count)）"
    }
    function Time-Texts([IntPtr]$panel) {
        return @(Find-Elements $panel ([System.Windows.Automation.ControlType]::Text) |
            ForEach-Object { $_.Current.Name } |
            Where-Object { $_ -match '^\d{4}/\d{2}/\d{2} \d{2}:\d{2}$' })
    }
    function Check-Modified-Times([IntPtr]$panel, [string]$label) {
        $times = @(Time-Texts $panel)
        $items = @(List-Items $panel)
        Check ($times.Count -ge $items.Count) "${label}：每个条目都显示修改时间（$($times.Count) / $($items.Count)）"
        Check ($times -contains '2024/03/05 09:07') "${label}：显示条目的本地修改时间（2024/03/05 09:07）"
    }

    # 1) 默认图标视图
    $cfg0 = Folder-List
    Check ($null -eq $cfg0.viewMode -or $cfg0.viewMode -eq 'Icon') '新建面板默认是图标视图'

    $script:Skipped = $false
    $free = Move-PanelToFreeSpot $p
    if ($free -and -not $script:Skipped) {
        # ---- 桌面有空闲位置：走真实鼠标交互（菜单切换、改名、双击、拖拽、重启） ----
        $menu = Open-TitleMenu $p
        if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
        Check (Invoke-SubMenuItem $menu '视图' '列表') '菜单：视图 → 列表'
        Start-Sleep -Milliseconds 1000
        Check ((Folder-List).viewMode -eq 'List') "视图切换为列表并保存（实际 $((Folder-List).viewMode)）"
        Save-Shot $p 'listview'
        $rowOk = Row-Layout-Ok $p '列表视图'
        if (-not $rowOk) { return }
        Check-List-Order $p '列表视图'
        Check-Modified-Times $p '列表视图'

        # 行内原地改名：第一次点击只选中，再点进入输入框，输入新名回车提交（与图标视图一致）
        $el = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) 'l1'
        if ($el) {
            Click-Row $p $el
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 500
                $list = Find-ById $p ([System.Windows.Automation.ControlType]::List) 'ItemList'
                $sel = $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                Check ($sel.Count -eq 1 -and $sel[0].Current.Name -like 'l1*') '列表视图：点一下条目只选中'
                $edits = @(Find-Elements $p ([System.Windows.Automation.ControlType]::Edit) | Where-Object { -not $_.Current.IsOffscreen })
                Check ($edits.Count -eq 0) '列表视图：第一次点击不出现输入框'
                Start-Sleep -Milliseconds 550
                Click-Row $p $el
                if (-not $script:Skipped) {
                    Start-Sleep -Milliseconds 600
                    $edits = @(Find-Elements $p ([System.Windows.Automation.ControlType]::Edit) | Where-Object { -not $_.Current.IsOffscreen })
                    Check ($edits.Count -ge 1) '列表视图：再点一次已选中条目出现原地改名输入框'
                    if ($edits.Count -ge 1 -and [W]::GetForegroundWindow() -eq $p) {
                        [void][W]::SendText('renamed row')
                        Start-Sleep -Milliseconds 200
                        [void][W]::SendKey([W]::VkEnter)
                        Start-Sleep -Milliseconds 1200
                        Check (Test-Path (Join-Path $dir 'renamed row.txt')) '列表视图：输入新名称回车后磁盘文件被改名'
                        Check ($null -ne (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) 'renamed row')) '列表视图：改名后条目立即更新'
                    }
                }
            }
        }

        # 双击行打开（记事本快捷方式）
        $lnkEl = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '记事本'
        if ($lnkEl) {
            $before = @(Get-Process notepad -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
            $rc = $lnkEl.Current.BoundingRectangle
            $x = [int]($rc.Left + $rc.Width * 0.5); $y = [int]($rc.Top + $rc.Height / 2)
            Invoke-WithMouse {
                if (-not (Aim $p $x $y)) { return }
                DoubleClick-At $x $y
            }
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 500
                Check (Wait-NotepadAndClose $before) '列表视图：双击行直接打开'
            }
        }

        # 把 l3 行拖到“子文件夹”行上 = 移入该子文件夹
        $from = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) 'l3'
        $to = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '子文件夹'
        if ($from -and $to) {
            $rf = $from.Current.BoundingRectangle; $rt = $to.Current.BoundingRectangle
            $sx = [int]($rf.Left + $rf.Width / 2); $sy = [int]($rf.Top + $rf.Height / 2)
            $ex = [int]($rt.Left + $rt.Width / 2); $ey = [int]($rt.Top + $rt.Height / 2)
            Invoke-WithMouse {
                if (-not (Aim $p $sx $sy)) { return }
                [void][W]::SendMouse($ex, $ey, 0); Start-Sleep -Milliseconds 250
                $now = New-Object W+POINT; [void][W]::GetCursorPos([ref]$now)
                if ([Math]::Abs($now.X - $ex) -gt 3 -or [Math]::Abs($now.Y - $ey) -gt 3) { $script:Skipped = $true; Info 'SKIP  光标没有落到目标位置'; return }
                [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
                for ($i = 1; $i -le 10; $i++) {
                    [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 10)), ($sy + [int](($ey - $sy) * $i / 10)), 0)
                    Start-Sleep -Milliseconds 60
                }
                Start-Sleep -Milliseconds 400
                [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
            }
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 1500
                Check (Test-Path (Join-Path $dir '子文件夹\l3.txt')) '列表视图：把条目拖到子文件夹行上会移入该子文件夹'
                Check ($null -eq (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) 'l3')) '列表视图：移入后根目录条目消失'
            }
        }

        # 重启后仍是列表视图
        Stop-App
        $script:Proc = Start-App
        Start-Sleep -Milliseconds 1800
        $p = Wait-Window 'List' 8000
        Check ($p -ne [IntPtr]::Zero) '重启后列表面板仍在'
        if ($p -eq [IntPtr]::Zero) { return }
        Move-PanelToFreeSpot $p | Out-Null
        Check ((Folder-List).viewMode -eq 'List') '重启后视图模式仍是列表'
        $rowOk = Row-Layout-Ok $p '重启后的列表视图'
        Save-Shot $p 'listview-restart'

        # 切回图标视图：配置保存，条目恢复网格排列（同一行）
        $menu = Open-TitleMenu $p
        if ($script:Skipped -or $menu -eq [IntPtr]::Zero) { return }
        Check (Invoke-SubMenuItem $menu '视图' '图标') '菜单：视图 → 图标'
        Start-Sleep -Milliseconds 1000
        Check ((Folder-List).viewMode -eq 'Icon') "视图切回图标并保存（实际 $((Folder-List).viewMode)）"
        Check-Icon-Grid $p '切回图标视图'
        Save-Shot $p 'listview-back-to-icon'
        return
    }

    # ---- 桌面被其它窗口占满（真实鼠标测试会 SKIP）：改用配置预置验证列表视图的启动渲染与持久化 ----
    Info 'SKIP  桌面没有空闲位置（面板被遮挡），跳过真实鼠标交互；改用配置预置验证列表视图'
    Stop-App
    Set-ListViewMode 'List'
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 2000
    $p = Wait-Window 'List' 8000
    Check ($p -ne [IntPtr]::Zero) '重启后列表面板仍在'
    if ($p -eq [IntPtr]::Zero) { return }
    $s = Scale-Of $p
    Check ((Folder-List).viewMode -eq 'List') '列表视图模式写入配置并读回'
    Save-Shot $p 'listview'
    $rowOk = Row-Layout-Ok $p '列表视图（配置为 List 启动）'
    if ($rowOk) {
        Check-List-Order $p '列表视图（配置为 List 启动）'
    }
    Check-Modified-Times $p '列表视图（配置为 List 启动）'
    # 列表模板的条目容器支持 UIA 选择（SelectionItemPattern）
    $el = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) 'l1'
    if ($el) {
        try {
            $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 300
            $list = Find-ById $p ([System.Windows.Automation.ControlType]::List) 'ItemList'
            $sel = $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            Check ($sel.Count -eq 1 -and $sel[0].Current.Name -like 'l1*') '列表视图：条目容器可正常选中'
            Save-Shot $p 'listview-selected'
        }
        catch {
            Check $false "列表视图：条目容器可正常选中（$($_.Exception.Message)）"
        }
    }
    # 配置改回图标视图并重启：条目恢复网格排列
    Stop-App
    Set-ListViewMode 'Icon'
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 2000
    $p = Wait-Window 'List' 8000
    Check ($p -ne [IntPtr]::Zero) '再次重启后图标视图下面板仍在'
    if ($p -eq [IntPtr]::Zero) { return }
    Check ((Folder-List).viewMode -eq 'Icon') '图标视图模式写入配置并读回'
    Check-Icon-Grid $p '重启后的图标视图'
    Check ((@(Time-Texts $p)).Count -eq 0) '图标视图不显示修改时间列'
    Save-Shot $p 'listview-back-to-icon'
}

# ---------------------------------------------------------------- 测试：视图循环按钮
# 标题栏"⋯"左侧的循环按钮：真实鼠标点击按 图标 → 列表 → 待办 → 图标 顺序切换，
# 每步核对配置落盘 + 内容区渲染；列表视图下用排序字母"A"文本核对 排序按钮 < 循环按钮 < ⋯ 的左右次序。
function Test-ViewButton {
    $dir = Join-Path $DataRoot 'ViewCycle'
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    foreach ($n in 'v1', 'v2', 'v3', 'v4') { Set-Content -Path (Join-Path $dir "$n.txt") -Value $n }
    # 预写两条待办：切到待办视图时有行可渲染（否则空列表连复选框都没有）
    [IO.File]::WriteAllText((Join-Path $dir '待办.md'), "- [ ] 买牛奶`r`n- [x] 交报告`r`n", (New-Object System.Text.UTF8Encoding($false)))
    & $Exe --data-dir "`"$DataRoot`"" --add-folder "`"$dir`"" | Out-Null
    $p = Wait-Window 'ViewCycle' 10000
    Check ($p -ne [IntPtr]::Zero) '--add-folder ViewCycle：出现标题为 ViewCycle 的面板'
    if ($p -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 1500
    function Cycle-Panel { return @((Read-Config).folders | Where-Object { $_.directory -like '*\ViewCycle' })[0] }
    # 只按 AutomationId（WPF 里等于 x:Name）找元素，不限控件类型
    function Find-Named([IntPtr]$root, [string]$id) {
        $el = [System.Windows.Automation.AutomationElement]::FromHandle($root)
        if (-not $el) { return $null }
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        return $el.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    }
    # 标题栏的 ⋯ 文本（MoreButton 里唯一带自动化 Peer 的元素），作 ⋯ 按钮的定位锚点
    function More-Text([IntPtr]$panel) {
        return @(Find-Elements $panel ([System.Windows.Automation.ControlType]::Text) | Where-Object { $_.Current.Name -eq '⋯' })[0]
    }
    function Click-Named([IntPtr]$panel, [string]$id, [string]$label) {
        $b = Find-Named $panel $id
        if (-not $b) { Check $false "${label}：UIA 找到 $id"; return $false }
        $rc = $b.Current.BoundingRectangle
        if ($rc.IsEmpty) { Check $false "${label}：$id 有有效矩形"; return $false }
        $x = [int]($rc.Left + $rc.Width / 2); $y = [int]($rc.Top + $rc.Height / 2)
        # 优先真实鼠标（在面板当前位置点，Aim 确认按钮没被别的窗口遮挡）；
        # 按钮被遮挡时退到 UIA InvokePattern 直接触发 Click（按钮有自动化 Peer）。
        # 成败用脚本块返回值带回：Invoke-WithMouse 是子作用域，里面给 $ok 赋值带不到外面
        $mode = Invoke-WithMouse { if (Aim $panel $x $y) { Click-At $x $y; return 'mouse' } }
        if ("$mode" -eq 'mouse') { Start-Sleep -Milliseconds 1600; return 'mouse' }
        Info "$label：按钮被遮挡，退到 UIA Invoke（真实鼠标路径未覆盖）"
        $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1600
        return 'invoke'
    }
    function Row-Single-Column([IntPtr]$panel, [string]$label) {
        $items = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::ListItem))
        if ($items.Count -lt 4) { Check $false "${label}：找到 4 个条目（实际 $($items.Count)）"; return }
        $lefts = @($items | ForEach-Object { [Math]::Round($_.Current.BoundingRectangle.Left) } | Sort-Object -Unique)
        Check ($lefts.Count -eq 1) "${label}：条目排成单列行（列数 $($lefts.Count)）"
    }
    function Grid-Multi-Column([IntPtr]$panel, [string]$label) {
        $items = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::ListItem))
        if ($items.Count -lt 4) { Check $false "${label}：找到 4 个条目（实际 $($items.Count)）"; return }
        $lefts = @($items | ForEach-Object { [Math]::Round($_.Current.BoundingRectangle.Left) } | Sort-Object -Unique)
        Check ($lefts.Count -gt 1) "${label}：条目排成图标网格（列数 $($lefts.Count)）"
    }
    function In-Todo-View([IntPtr]$panel, [string]$label) {
        $checks = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::CheckBox))
        $edits = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::Edit) | Where-Object { $_.Current.AutomationId -eq 'TodoInput' })
        Check ($checks.Count -gt 0 -and $edits.Count -eq 1) "${label}：内容区是待办列表（勾选框 $($checks.Count) 个，新增框 $($edits.Count) 个）"
    }

    # 0) 初始图标视图：循环按钮在 ⋯ 左侧、同一行
    $vb = Find-Named $p 'ViewButton'
    $mt = More-Text $p
    Check ($null -ne $vb) '标题栏有视图循环按钮（UIA 按 x:Name 可见）'
    Check ($null -ne $mt) '标题栏能定位到 ⋯ 文本锚点'
    if ($null -eq $vb -or $null -eq $mt) { return }
    $rv = $vb.Current.BoundingRectangle; $rm = $mt.Current.BoundingRectangle
    Check ($rv.Right -le $rm.Left + 2) "循环按钮在 ⋯ 左侧（view.right=$([int]$rv.Right) moreText.left=$([int]$rm.Left)）"
    Check ([Math]::Abs(($rv.Top + $rv.Height / 2) - ($rm.Top + $rm.Height / 2)) -le 3) '循环按钮与 ⋯ 垂直居中对齐'
    Save-Shot $p 'viewbutton-icon'

    # 桌面挤不下空闲位置也能测：Click-Named 优先在面板当前位置走真实鼠标，按钮被遮挡才退到 UIA Invoke
    # 1) 点一下：图标 → 列表，排序按钮出现在循环按钮左侧（整体左移）
    $mode1 = Click-Named $p 'ViewButton' '第 1 击'
    if (-not $mode1) { return }
    Check ((Cycle-Panel).viewMode -eq 'List') "第 1 击切到列表视图并保存（实际 $((Cycle-Panel).viewMode)）"
    Row-Single-Column $p '列表视图'
    # 排序名称按钮的字母 A（SortButtons 里唯一带 Peer 的文本）右缘应仍在循环按钮左缘左边
    $at = @(Find-Elements $p ([System.Windows.Automation.ControlType]::Text) | Where-Object { $_.Current.Name -eq 'A' })[0]
    $vb2 = Find-Named $p 'ViewButton'; $mt2 = More-Text $p
    if ($null -eq $at -or $null -eq $vb2 -or $null -eq $mt2) { Check $false '列表视图：排序字母、循环按钮、⋯ 文本都可见'; return }
    Check ($at.Current.BoundingRectangle.Right -le $vb2.Current.BoundingRectangle.Left + 2 -and
           $vb2.Current.BoundingRectangle.Right -le $mt2.Current.BoundingRectangle.Left + 2) '排序按钮左移到循环按钮左侧（字母右缘 ≤ 循环按钮左缘 ≤ ⋯ 左缘）'
    Save-Shot $p 'viewbutton-list'

    # 2) 再点：列表 → 待办
    if (-not (Click-Named $p 'ViewButton' '第 2 击')) { return }
    Check ((Cycle-Panel).viewMode -eq 'Todo') "第 2 击切到待办视图并保存（实际 $((Cycle-Panel).viewMode)）"
    In-Todo-View $p '待办视图'
    Save-Shot $p 'viewbutton-todo'

    # 3) 再点：待办 → 图标，一轮闭环
    if (-not (Click-Named $p 'ViewButton' '第 3 击')) { return }
    Check ((Cycle-Panel).viewMode -eq 'Icon') "第 3 击回到图标视图并保存（实际 $((Cycle-Panel).viewMode)）"
    Grid-Multi-Column $p '回到图标视图'
    Save-Shot $p 'viewbutton-back-to-icon'
}

# ---------------------------------------------------------------- 测试：待办视图
# 预置 待办.md + 一个待办面板：第一段纯 UIA 核对渲染、勾选写回、外部修改同步、重启保持与视图渲染切换；
# 桌面有空闲位置时第二段用真实鼠标键盘覆盖新增、原地编辑、删除撤销、拖动排序、菜单切视图、清除已完成；
# 第三段覆盖 --new-todo 入口（纯 UIA）。测试面板保留，不做清理。
function Test-Todo {
    $dir = Join-Path $DataRoot 'Todo'
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $md = Join-Path $dir '待办.md'
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    function Write-Todo([string]$text) { [IO.File]::WriteAllText($md, $text, $utf8) }
    function Read-Todo { return [IO.File]::ReadAllText($md, $utf8) }
    function Md-Lines { return @((Read-Todo) -split "`r`n" | Where-Object { $_ }) }
    function Todo-Rows([IntPtr]$panel) {
        $rows = @(Find-Elements $panel ([System.Windows.Automation.ControlType]::ListItem))
        return @($rows | Sort-Object { $_.Current.BoundingRectangle.Top })
    }
    function Row-Names([IntPtr]$panel) {
        return @(Todo-Rows $panel | ForEach-Object { $_.Current.Name })
    }
    function Todo-Folder { return @((Read-Config).folders | Where-Object { $_.id -eq 'todo' })[0] }
    function Progress-Text([IntPtr]$panel) {
        $t = Find-ById $panel ([System.Windows.Automation.ControlType]::Text) 'TodoProgress'
        if ($t) { return $t.Current.Name }
        return ''
    }
    function Check-Box-Of($row) {
        $cond1 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
        $cond2 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'TodoCheck')
        $cond = New-Object System.Windows.Automation.AndCondition($cond1, $cond2)
        return $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    }
    function Click-Row([IntPtr]$panel, $element) {
        $rc = $element.Current.BoundingRectangle
        $x = [int]($rc.Left + $rc.Width * 0.5); $y = [int]($rc.Top + $rc.Height / 2)
        Invoke-WithMouse {
            if (-not (Aim $panel $x $y)) { return }
            Click-At $x $y
        }
    }
    function Set-TodoViewMode([string]$mode) {
        # 应用已停止时直接改配置文件里的 viewMode，用来验证指定视图启动后的渲染
        $cfg = Read-Config
        $f = @($cfg.folders | Where-Object { $_.id -eq 'todo' })[0]
        $f | Add-Member -NotePropertyName viewMode -NotePropertyValue $mode -Force
        $cfg | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $DataRoot 'config.json') -Encoding UTF8
    }

    # ===== 第一段：配置预置 + 纯 UIA 读（不注入鼠标，任何机器都能跑） =====

    # 1) 预写 待办.md：两未完成、一已完成；给 交报告 预建工作空间文件夹（带标记文件），改名时验证是搬移不是重建
    Write-Todo "- [ ] 买牛奶`r`n- [x] 交报告`r`n- [ ] 写周报`r`n"
    New-Item -ItemType Directory -Force -Path (Join-Path $dir '交报告') | Out-Null
    Set-Content -Path (Join-Path $dir '交报告\标记.txt') -Value 'ws' -Encoding Ascii

    # 2) 停应用，往配置里追加一个待办面板，再启动
    Stop-App
    $cfg = Read-Config
    # 面板高 360：5 行（每行 34）连同标题栏和底部输入框都放得下，列表不用滚动——拖动排序一步要求首末两行同时可见
    $cfg.folders += [ordered]@{ id = 'todo'; name = '待办测试'; directory = $dir; x = 60; y = 420; width = 420; height = 360; isCollapsed = $false; mode = 'Normal'; viewMode = 'Todo'; iconSize = 48; opacity = 0.85 }
    $cfg | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $DataRoot 'config.json') -Encoding UTF8
    $script:Proc = Start-App
    $p = Wait-Window '待办测试' 8000
    Check ($p -ne [IntPtr]::Zero) '配置预置的待办面板启动后出现'
    if ($p -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 1500
    Save-Shot $p 'todo'

    # 3) 渲染：三行、行文字、标题栏进度、不显示 待办.md、有新增输入框
    $names = @(Row-Names $p)
    Check ($names.Count -eq 3) "待办面板显示 3 行（实际 $($names.Count) 行）"
    Check ($names[0] -eq '买牛奶' -and $names[1] -eq '交报告' -and $names[2] -eq '写周报') "行文字依次是 买牛奶 / 交报告 / 写周报（$($names -join ',')）"
    Check ((Progress-Text $p) -eq '1/3') "标题栏进度是 1/3（实际 $(Progress-Text $p)）"
    # 显示名跟随资源管理器的「隐藏已知类型扩展名」设置（可能是「待办」或「待办.md」），一律按前缀「待办」匹配文件条目
    Check ($null -eq (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '待办')) '待办视图不显示 待办.md 文件条目'
    Check ($null -ne (Find-ById $p ([System.Windows.Automation.ControlType]::Edit) 'TodoInput')) '底部有新增待办输入框（TodoInput）'
    # 工作空间：加载已有 待办.md 不批量建文件夹；每行都有一个「打开工作空间」按钮
    Check (-not (Test-Path (Join-Path $dir '买牛奶'))) '启动加载已有 待办.md 不批量创建工作空间文件夹（买牛奶）'
    $wsButtons = @(Find-Elements $p ([System.Windows.Automation.ControlType]::Button) | Where-Object { $_.Current.Name -eq '打开工作空间' })
    Check ($wsButtons.Count -eq 3) "每行都有工作空间按钮（实际 $($wsButtons.Count) 个）"

    # 4) 勾选写回：点第 1 行的复选框，待办.md 与进度都要跟着变
    $rows = @(Todo-Rows $p)
    $box = $null
    if ($rows.Count -ge 1) { $box = Check-Box-Of $rows[0] }
    if ($box) {
        $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        Start-Sleep -Milliseconds 1500
        $lines = @(Md-Lines)
        Check ($lines[0] -eq '- [x] 买牛奶') "勾选第 1 行后待办.md 首行变为 - [x] 买牛奶（$($lines[0])）"
        Check ((Progress-Text $p) -eq '2/3') "勾选后进度是 2/3（实际 $(Progress-Text $p)）"
        $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        Start-Sleep -Milliseconds 1500
        Check ((@(Md-Lines))[0] -eq '- [ ] 买牛奶') '再点一次后首行回到 - [ ] 买牛奶'
    } else {
        Check $false '第 1 行里有复选框（TodoCheck）'
    }

    # 5) 外部修改同步：直接改 待办.md，面板要跟着多出一行
    Write-Todo "- [ ] 买牛奶`r`n- [x] 交报告`r`n- [ ] 写周报`r`n- [ ] 外部添加`r`n"
    Start-Sleep -Milliseconds 2500
    $names = @(Row-Names $p)
    Check ($names.Count -eq 4 -and $names[3] -eq '外部添加') "外部修改 待办.md 后面板同步出第 4 行（$($names -join ',')）"

    # 6) 重启保持
    Start-Sleep -Milliseconds 1500
    Stop-App
    $script:Proc = Start-App
    $p = Wait-Window '待办测试' 8000
    Check ($p -ne [IntPtr]::Zero) '重启后待办面板仍在'
    if ($p -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 1500
    Check ((Todo-Folder).viewMode -eq 'Todo') '重启后 viewMode 仍是 Todo'
    $names = @(Row-Names $p)
    Check ($names.Count -eq 4 -and $names[0] -eq '买牛奶' -and $names[3] -eq '外部添加') "重启后仍是 4 行且顺序不变（$($names -join ',')）"

    # 7) 配置改成图标视图重启：待办.md 变成普通文件条目；再改回待办视图重启：行恢复
    Stop-App
    Set-TodoViewMode 'Icon'
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 2000
    $p = Wait-Window '待办测试' 8000
    Check ($p -ne [IntPtr]::Zero) '改成图标视图重启后面板仍在'
    if ($p -eq [IntPtr]::Zero) { return }
    $mdItem = $null
    for ($i = 0; $i -lt 10 -and $null -eq $mdItem; $i++) {
        $mdItem = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '待办'
        if ($null -eq $mdItem) { Start-Sleep -Milliseconds 500 }
    }
    Check ($null -ne $mdItem) '图标视图下 待办.md 以文件条目显示'
    Stop-App
    Set-TodoViewMode 'Todo'
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 2000
    $p = Wait-Window '待办测试' 8000
    Check ($p -ne [IntPtr]::Zero) '改回待办视图重启后面板仍在'
    if ($p -eq [IntPtr]::Zero) { return }
    $names = @(Row-Names $p)
    Check ($names.Count -eq 4 -and $null -eq (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '待办')) "改回待办视图后 4 行恢复、待办.md 条目消失（$($names -join ',')）"

    # ===== 第二段：真实鼠标键盘（桌面有空闲位置才做，绝不盲点） =====
    $script:Skipped = $false
    $free = Move-PanelToFreeSpot $p
    if ($free -and -not $script:Skipped) {
        # 8) 新增：点底部输入框，输入文字回车
        $todoInput = Find-ById $p ([System.Windows.Automation.ControlType]::Edit) 'TodoInput'
        if ($todoInput) {
            $rc = $todoInput.Current.BoundingRectangle
            $x = [int]($rc.Left + $rc.Width / 2); $y = [int]($rc.Top + $rc.Height / 2)
            Invoke-WithMouse {
                if (-not (Aim $p $x $y)) { return }
                Click-At $x $y
            }
            if (-not $script:Skipped -and [W]::GetForegroundWindow() -eq $p) {
                [void][W]::SendText('打电话')
                Start-Sleep -Milliseconds 200
                [void][W]::SendKey([W]::VkEnter)
                Start-Sleep -Milliseconds 1500
                $names = @(Row-Names $p)
                Check ($names.Count -ge 1 -and $names[-1] -eq '打电话') "输入框新增：面板末行是 打电话（$($names -join ',')）"
                $lines = @(Md-Lines)
                Check ($lines[-1] -eq '- [ ] 打电话') "待办.md 末行是 - [ ] 打电话（$($lines[-1])）"
                Check (Test-Path (Join-Path $dir '打电话')) '新增待办自动创建同名工作空间文件夹（打电话）'
                Save-Shot $p 'todo-added'
            }
        } else {
            Check $false '面板里有新增待办输入框（TodoInput）'
        }

        # 9) 原地编辑：点两次选中行出现输入框，全选输入新文字回车（完成状态保留）
        $el = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '交报告'
        if ($el) {
            Click-Row $p $el
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 550
                Click-Row $p $el
                if (-not $script:Skipped) {
                    Start-Sleep -Milliseconds 600
                    $edits = @(Find-Elements $p ([System.Windows.Automation.ControlType]::Edit) | Where-Object { -not $_.Current.IsOffscreen -and $_.Current.AutomationId -eq 'TodoEditor' })
                    Check ($edits.Count -ge 1) '再点一次已选中行出现行内编辑框（TodoEditor）'
                    if ($edits.Count -ge 1 -and (Send-ChordTo $p ([W]::VkA))) {
                        [void][W]::SendText('交周报')
                        Start-Sleep -Milliseconds 200
                        [void][W]::SendKey([W]::VkEnter)
                        Start-Sleep -Milliseconds 1500
                        Check ((Read-Todo) -match '- \[x\] 交周报') '提交后待办.md 是 - [x] 交周报（完成状态保留）'
                        Check ($null -ne (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '交周报')) '编辑后面板里有名为 交周报 的行'
                        Check ((Test-Path (Join-Path $dir '交周报')) -and -not (Test-Path (Join-Path $dir '交报告'))) '改名同步搬工作空间文件夹：交报告 → 交周报'
                        Check ((Get-Content (Join-Path $dir '交周报\标记.txt') -ErrorAction SilentlyContinue) -eq 'ws') '搬过去的文件夹保留原内容（标记.txt）'
                    }
                }
            }
        }

        # 10) 删除与撤销：Delete 删掉「外部添加」，Ctrl+Z 撤回来
        $el = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '外部添加'
        if ($el) {
            Click-Row $p $el
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 400
                if (Send-KeyTo $p ([W]::VkDelete)) {
                    Start-Sleep -Milliseconds 1500
                    Check (-not ((Read-Todo) -match '外部添加')) 'Delete 删除选中行：待办.md 里没有 外部添加 了'
                    if (Send-ChordTo $p ([W]::VkZ)) {
                        Start-Sleep -Milliseconds 1500
                        Check ((Read-Todo) -match '外部添加') 'Ctrl+Z 撤销后 外部添加 恢复'
                        Check (Test-Path (Join-Path $dir '外部添加')) '撤销后补建工作空间文件夹（外部添加，原本没有文件夹）'
                    }
                }
            }
        }

        # 11) 拖动排序：把第 1 行拖到最后一行的下半部分。
        # 首末两行都必须在面板内可见：列表一旦滚动，被滚出视口的行 UIA 仍会给出矩形（落在标题栏上），按在那里点到的是标题栏
        $rows = @(Todo-Rows $p)
        $pr = Rect-Of $p
        $rf0 = if ($rows.Count -ge 1) { $rows[0].Current.BoundingRectangle } else { $null }
        $rl0 = if ($rows.Count -ge 1) { $rows[-1].Current.BoundingRectangle } else { $null }
        $rowsVisible = $rows.Count -ge 2 -and $rf0.Top -ge $pr.Top -and $rl0.Bottom -le $pr.Bottom
        Check $rowsVisible "拖动排序前首行、末行都在面板内可见（首行 top=$($rf0.Top)，末行 bottom=$($rl0.Bottom)，面板 $($pr.Top)~$($pr.Bottom)）"
        if ($rowsVisible) {
            $beforeLines = @(Md-Lines)
            $rf = $rows[0].Current.BoundingRectangle; $rt = $rows[-1].Current.BoundingRectangle
            $sx = [int]($rf.Left + $rf.Width / 2); $sy = [int]($rf.Top + $rf.Height / 2)
            $ex = [int]($rt.Left + $rt.Width / 2); $ey = [int]($rt.Top + $rt.Height * 0.75)
            Invoke-WithMouse {
                if (-not (Aim $p $sx $sy)) { return }
                [void][W]::SendMouse($ex, $ey, 0); Start-Sleep -Milliseconds 250
                $now = New-Object W+POINT; [void][W]::GetCursorPos([ref]$now)
                if ([Math]::Abs($now.X - $ex) -gt 3 -or [Math]::Abs($now.Y - $ey) -gt 3) { $script:Skipped = $true; Info 'SKIP  光标没有落到目标位置'; return }
                [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 150
                for ($i = 1; $i -le 10; $i++) {
                    [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 10)), ($sy + [int](($ey - $sy) * $i / 10)), 0)
                    Start-Sleep -Milliseconds 60
                }
                Start-Sleep -Milliseconds 400
                [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
            }
            if (-not $script:Skipped) {
                Start-Sleep -Milliseconds 1500
                $lines = @(Md-Lines)
                Check ($lines[0] -eq $beforeLines[1] -and $lines[-1] -eq $beforeLines[0]) "拖动排序：第 1 行换到末尾、原来的第 2 行到最前（$($lines -join ' | ')）"
            }
        }

        # 12) 菜单切视图：视图 ▸ 图标 → 视图 ▸ 待办；13) 清除已完成
        if (-not $script:Skipped) {
            $menu = Open-TitleMenu $p
            if (-not $script:Skipped -and $menu -ne [IntPtr]::Zero) {
                Check (Invoke-SubMenuItem $menu '视图' '图标') '菜单：视图 → 图标'
                # 配置落盘是 500ms 防抖，本机还有别的实例在跑时会互抢桌面层级饿死防抖（见第三段）：轮询 UI 与落盘，最多 15 秒
                $iconOk = $false
                for ($i = 0; $i -lt 50 -and -not $iconOk; $i++) {
                    Start-Sleep -Milliseconds 300
                    $iconOk = ((Todo-Folder).viewMode -eq 'Icon') -and ($null -ne (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '待办'))
                }
                Check $iconOk '切到图标视图：viewMode=Icon 且出现 待办.md 条目'
                $menu = Open-TitleMenu $p
                if (-not $script:Skipped -and $menu -ne [IntPtr]::Zero) {
                    Check (Invoke-SubMenuItem $menu '视图' '待办') '菜单：视图 → 待办'
                    # 此时清单有 5 行：预置 3 行 + 外部同步的「外部添加」+ 新增的「打电话」
                    $todoOk = $false
                    for ($i = 0; $i -lt 50 -and -not $todoOk; $i++) {
                        Start-Sleep -Milliseconds 300
                        $todoOk = ((Todo-Folder).viewMode -eq 'Todo') -and (@(Row-Names $p).Count -eq 5)
                    }
                    Check $todoOk "切回待办视图：viewMode=Todo 且 5 行恢复（$(@(Row-Names $p) -join ',')）"
                    $menu = Open-TitleMenu $p
                    if (-not $script:Skipped -and $menu -ne [IntPtr]::Zero) {
                        Check (Invoke-MenuItem $menu '清除已完成') '菜单：清除已完成'
                        Start-Sleep -Milliseconds 1500
                        Check (-not ((Read-Todo) -match '- \[x\]')) '清除已完成：待办.md 里没有 - [x] 了'
                        Check ($null -eq (Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '交周报')) '清除已完成：面板里没有 交周报 行'
                        Check (-not (Test-Path (Join-Path $dir '交周报'))) '清除已完成：交周报 的工作空间文件夹同步移入回收站'
                        Check (Test-Path (Join-Path $dir '打电话')) '清除已完成：未完成项的工作空间保留（打电话）'
                    }
                }
            }
        }

        # 14) 工作空间按钮：删掉文件夹后 UIA Invoke 行里的「打开工作空间」——文件夹补建 + 资源管理器窗口打开（用完关掉）
        $row = Find-ByPrefix $p ([System.Windows.Automation.ControlType]::ListItem) '打电话'
        if ($row) {
            $btnCond1 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
            $btnCond2 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '打开工作空间')
            $wsBtn = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition($btnCond1, $btnCond2)))
            Check ($null -ne $wsBtn) '打电话 行里有工作空间按钮（打开工作空间）'
            if ($null -ne $wsBtn -and -not $script:Skipped) {
                Remove-Item (Join-Path $dir '打电话') -Recurse -Force
                $wsBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $explorer = $null
                $deadline = (Get-Date).AddSeconds(6)
                do {
                    Start-Sleep -Milliseconds 300
                    $explorer = @([W]::AllWindows()) | Where-Object { ([W]::ClassOf($_) -eq 'CabinetWClass') -and ([W]::TitleOf($_) -eq '打电话') } | Select-Object -First 1
                } while (-not $explorer -and (Get-Date) -lt $deadline)
                Check ($null -ne $explorer) '点工作空间按钮弹出同名文件夹的资源管理器窗口'
                Check (Test-Path (Join-Path $dir '打电话')) '点工作空间按钮时缺失的文件夹被补建（打电话）'
                if ($explorer) {
                    [void][W]::PostMessage($explorer, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
                }
            }
        }
    } else {
        Info 'SKIP  桌面没有空闲位置（面板被遮挡），跳过待办视图的真实鼠标键盘交互'
    }

    # ===== 第三段：--new-todo 入口（纯 UIA，不注入鼠标） =====
    $before = Top-Windows
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`" --new-todo" | Out-Null
    $dlg = Wait-Window '新建待办' 5000
    Check ($dlg -ne [IntPtr]::Zero) '--new-todo 弹出新建待办对话框'
    if ($dlg -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 600
    $value = [System.Windows.Automation.ValuePattern]::Pattern
    $edits = @(Find-Elements $dlg ([System.Windows.Automation.ControlType]::Edit))
    Check ($edits.Count -eq 2) "新建待办对话框里有名称、存储目录两个输入框（实际 $($edits.Count) 个）"
    $okBtn = $null
    if ($edits.Count -ge 2) {
        $edits[0].GetCurrentPattern($value).SetValue('入口待办')
        Start-Sleep -Milliseconds 400
        $dirText = $edits[1].GetCurrentPattern($value).Current.Value
        Check ($dirText -eq (Join-Path $DataRoot '入口待办')) "输入名称后存储目录自动跟随（$dirText）"
        $okBtn = Find-ByPrefix $dlg ([System.Windows.Automation.ControlType]::Button) '确定'
    }
    if ($edits.Count -lt 2 -or -not $okBtn) {
        # 任何一步找不到元素就关掉对话框收场
        [void][W]::PostMessage($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        return
    }
    $okBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 1500
    $panel = Window-ByTitle '入口待办'
    Check ($panel -ne [IntPtr]::Zero) '确定后出现标题为 入口待办 的新面板'
    Check (Test-Path (Join-Path $DataRoot '入口待办')) '对应的存储目录已创建'
    # 配置落盘是 500ms 防抖；本机还有别的 DeskDrawer 实例在跑时，两个实例会互抢桌面层级、不断重置防抖，所以最多等 15 秒
    $newFolder = $null
    for ($i = 0; $i -lt 50 -and $null -eq $newFolder; $i++) {
        Start-Sleep -Milliseconds 300
        $newFolder = @((Read-Config).folders | Where-Object { $_.name -eq '入口待办' })[0]
    }
    Check ($null -ne $newFolder -and $newFolder.viewMode -eq 'Todo') '配置里新面板的 viewMode 是 Todo'
    Check (-not (Test-Path (Join-Path $DataRoot '入口待办\待办.md'))) '还没有条目时不会创建 待办.md'
    if ($panel -ne [IntPtr]::Zero) { Save-Shot $panel 'todo-new' }
}

# ---------------------------------------------------------------- 测试：单实例与设置窗口
function Test-Settings {
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" | Out-Null
    $w = Wait-Window '桌面抽屉 — 设置' 8000
    Check ($w -ne [IntPtr]::Zero) '再次启动程序时，已有实例弹出设置窗口（单实例）'
    if ($w -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 1200
    Save-Shot $w 'settings'
    [void][W]::PostMessage($w, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 700
    Check ((Window-ByTitle '桌面抽屉 — 设置') -eq [IntPtr]::Zero) '设置窗口可以关闭'
    # 新实例启动会自动关闭旧实例：启动前不管有几个外来实例，现在都只剩测试实例这 1 个
    Check (@(Get-AppProcesses).Count -eq 1) "始终只有一个应用进程（新实例自动关闭旧实例，实际 $(@(Get-AppProcesses).Count) 个）"
}

# ---------------------------------------------------------------- 测试：开机自启
function Test-Autostart {
    Stop-App
    $cfgPath = Join-Path $DataRoot 'config.json'
    $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $cfg.settings.runAtStartup = $true
    $cfg | ConvertTo-Json -Depth 6 | Set-Content $cfgPath -Encoding UTF8
    $script:Proc = Start-App
    Start-Sleep -Milliseconds 800
    $value = (Get-ItemProperty $RunKey -ErrorAction SilentlyContinue).DeskDrawer
    $expected = '"' + [IO.Path]::GetFullPath($Exe) + '"'
    Check ($value -eq $expected) "设置开启时，启动项指向当前程序：$value"

    Start-Process -FilePath $Exe -ArgumentList '--autostart off' -Wait
    Start-Sleep -Milliseconds 300
    $value2 = (Get-ItemProperty $RunKey -ErrorAction SilentlyContinue).DeskDrawer
    Check (-not $value2) '命令行 --autostart off 能移除启动项'
}

# ---------------------------------------------------------------- 测试：右键菜单
function Test-Menu {
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $cfgPath = Join-Path $DataRoot 'config.json'
    function Folder-A {
        $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
        return ($cfg.folders | Where-Object { $_.id -eq 'a' })
    }

    # 1) 新建子文件夹…
    $menu = Open-TitleMenu $a
    if ($script:Skipped) { Info 'SKIP  面板被遮挡，右键菜单没弹出'; return }
    Check ($menu -ne [IntPtr]::Zero) '右键标题栏弹出菜单'
    if ($menu -eq [IntPtr]::Zero) { return }
    Save-Shot $menu 'menu-folder'
    Check (Invoke-MenuItemAsync $menu '新建子文件夹') '菜单里有“新建子文件夹…”'
    $dlg = Wait-Window '新建子文件夹' 4000
    Check ($dlg -ne [IntPtr]::Zero) '点击后弹出命名对话框'
    if ($dlg -eq [IntPtr]::Zero) { Wait-AsyncInvoke; return }
    Start-Sleep -Milliseconds 400
    if ([W]::GetForegroundWindow() -ne $dlg) { $script:Skipped = $true; Info 'SKIP  对话框不是前台窗口，不输入文字'; Wait-AsyncInvoke; return }
    [void][W]::SendText('菜单新建'); Start-Sleep -Milliseconds 200; [void][W]::SendKey([W]::VkEnter)
    Wait-AsyncInvoke
    Start-Sleep -Milliseconds 1200
    Check (Test-Path (Join-Path $DataRoot 'A\菜单新建')) '输入名称回车后在目录里创建了子文件夹'
    Check ($null -ne (Find-ByPrefix $a ([System.Windows.Automation.ControlType]::ListItem) '菜单新建')) '新子文件夹出现在面板里'

    # 2) 图标大小 → 大
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '图标大小' '大') '菜单：图标大小 → 大'
    Start-Sleep -Milliseconds 1000
    Check ((Folder-A).iconSize -eq 96) "图标大小切换为 96 并保存（实际 $((Folder-A).iconSize)）"
    Save-Shot $a 'menu-icon64'
    # 切回中号，免得影响后面的缩放测试
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '图标大小' '中') '菜单：图标大小 → 中（切回）'
    Start-Sleep -Milliseconds 900
    Check ((Folder-A).iconSize -eq 48) '图标大小切回 48'

    # 3) 显示模式 → 鼠标穿透，再切回悬浮遮挡
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '显示模式' '鼠标穿透') '菜单：显示模式 → 鼠标穿透'
    Start-Sleep -Milliseconds 900
    Check ((Folder-A).mode -eq 'ClickThrough') "显示模式切换为鼠标穿透并保存（实际 $((Folder-A).mode)）"
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-SubMenuItem $menu '显示模式' '悬浮遮挡') '菜单：显示模式 → 悬浮遮挡'
    Start-Sleep -Milliseconds 900
    Check ((Folder-A).mode -eq 'Normal') '显示模式切回悬浮遮挡'

    # 4) 更改目录…（只确认对话框能打开，然后取消）
    $menu = Open-TitleMenu $a
    if ($menu -eq [IntPtr]::Zero) { return }
    Check (Invoke-MenuItemAsync $menu '更改目录') '菜单里有“更改目录…”'
    $dlg = Wait-Window '文件夹设置' 4000
    Check ($dlg -ne [IntPtr]::Zero) '点击后弹出文件夹设置对话框'
    if ($dlg -ne [IntPtr]::Zero) {
        Start-Sleep -Milliseconds 500
        # 对话框可能被前台窗口挡住；只有它自己是前台窗口时才截图、才发 Esc
        if ([W]::GetForegroundWindow() -eq $dlg) {
            Save-Shot $dlg 'folder-edit-dialog'
            [void](Send-KeyTo $dlg ([W]::VkEscape))
        }
        else {
            [void][W]::PostMessage($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
            Info '对话框不是前台窗口（被其它窗口挡住），未截图，直接关闭'
        }
    }
    Wait-AsyncInvoke
    Start-Sleep -Milliseconds 500
}

# ---------------------------------------------------------------- 测试：设置窗口里的管理流程（纯 UI 自动化，不注入鼠标键盘）
function Invoke-Async($element) {
    $ps = [powershell]::Create()
    $ps.AddScript({ param($el) $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }).AddArgument($element) | Out-Null
    return @{ Ps = $ps; Handle = $ps.BeginInvoke() }
}
function Wait-Async($inv) {
    if ($inv) { $null = $inv.Ps.EndInvoke($inv.Handle); $inv.Ps.Dispose() }
}
function Read-Config { return (Get-Content (Join-Path $DataRoot 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json) }

# ---------------------------------------------------------------- 测试：主题切换（UI 自动化，不注入鼠标）
function Test-Theme {
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" | Out-Null
    $settings = Wait-Window '桌面抽屉 — 设置' 8000
    Check ($settings -ne [IntPtr]::Zero) '打开设置窗口'
    if ($settings -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 800
    Save-Shot $settings 'settings-light'

    # 在下拉里按名称选中一项。
    # 注意：弹窗 hwnd 的 UIA 树里 ListItem 不暴露 SelectionItemPattern，必须从 ComboBox 元素的子树里找
    function Select-ComboItem([System.Windows.Automation.AutomationElement]$combo, [string]$name) {
        $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 450
        $item = $null
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $all = $combo.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
        foreach ($e in $all) {
            if ($e.Current.Name -eq $name) { $item = $e; break }
        }
        if (-not $item) { Info "SKIP  下拉里没有「$name」"; return $false }
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 600
        return $true
    }

    $combo = Find-ById $settings ([System.Windows.Automation.ControlType]::ComboBox) 'CmbTheme'
    if (-not $combo) { Check $false '找到主题下拉框'; [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); return }

    # 切到深色 → 截图 + 断言配置
    if (-not (Select-ComboItem $combo '深色')) { [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); return }
    Save-Shot $settings 'settings-dark'
    Check ((Read-Config).settings.theme -eq 'Dark') '切到深色后配置里 theme = Dark'

    # 深色下的面板右键菜单（先把面板挪到空闲位置，避开用户正在用的窗口）
    $a = Panel '测试A'
    Move-PanelToFreeSpot $a | Out-Null
    $menu = Open-TitleMenu $a
    if ($menu -ne [IntPtr]::Zero) {
        Save-Shot $menu 'menu-dark'
        if ([W]::PidOf([W]::GetForegroundWindow()) -eq [uint32]$script:Proc.Id) { [void][W]::SendKey([W]::VkEscape) }
    }
    else { Info 'SKIP  深色菜单截图被遮挡' }
    Start-Sleep -Milliseconds 400

    # 切到浅色 → 菜单再截一张
    if (-not (Select-ComboItem $combo '浅色')) { [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); return }
    Check ((Read-Config).settings.theme -eq 'Light') '切到浅色后配置里 theme = Light'
    $menu = Open-TitleMenu $a
    if ($menu -ne [IntPtr]::Zero) {
        Save-Shot $menu 'menu-light'
        if ([W]::PidOf([W]::GetForegroundWindow()) -eq [uint32]$script:Proc.Id) { [void][W]::SendKey([W]::VkEscape) }
    }
    else { Info 'SKIP  浅色菜单截图被遮挡' }
    Start-Sleep -Milliseconds 400

    # 恢复跟随系统
    if (-not (Select-ComboItem $combo '跟随系统')) { [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); return }
    Check ((Read-Config).settings.theme -eq 'System') '主题恢复为跟随系统'

    [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
}

function Test-Manage {
    Start-Process -FilePath $Exe -ArgumentList "--data-dir `"$DataRoot`"" | Out-Null
    $settings = Wait-Window '桌面抽屉 — 设置' 8000
    Check ($settings -ne [IntPtr]::Zero) '打开设置窗口'
    if ($settings -eq [IntPtr]::Zero) { return }
    Start-Sleep -Milliseconds 800
    $value = [System.Windows.Automation.ValuePattern]::Pattern

    # 新建文件夹：输入名称后目录自动跟随
    $newBtn = Find-ByPrefix $settings ([System.Windows.Automation.ControlType]::Button) '新建'
    if (-not $newBtn) { Check $false '设置窗口里有“新建…”按钮'; return }
    $inv = Invoke-Async $newBtn
    $dlg = Wait-Window '新建文件夹' 5000
    Check ($dlg -ne [IntPtr]::Zero) '“新建…”打开了新建文件夹对话框'
    if ($dlg -eq [IntPtr]::Zero) { Wait-Async $inv; return }
    Start-Sleep -Milliseconds 600
    $edits = @(Find-Elements $dlg ([System.Windows.Automation.ControlType]::Edit))
    Check ($edits.Count -eq 2) "对话框里有名称、存储目录两个输入框（实际 $($edits.Count) 个）"
    if ($edits.Count -lt 2) {
        # 诊断：把对话框里的自动化元素都列出来
        $all = [System.Windows.Automation.AutomationElement]::FromHandle($dlg).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($e in $all) { Info ("  {0} name=[{1}] id=[{2}] class=[{3}]" -f $e.Current.ControlType.ProgrammaticName, $e.Current.Name, $e.Current.AutomationId, $e.Current.ClassName) }
        Save-Shot $dlg 'new-folder-dialog'
        [void][W]::PostMessage($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); Wait-Async $inv; return
    }
    $edits[0].GetCurrentPattern($value).SetValue('UIA新建')
    Start-Sleep -Milliseconds 400
    $dir = $edits[1].GetCurrentPattern($value).Current.Value
    Check ($dir -eq (Join-Path $DataRoot 'UIA新建')) "输入名称后存储目录自动跟随名称（$dir）"
    # 再改两次名称：目录必须一直跟着（回归：以前只有第一次改动会跟随）
    $edits[0].GetCurrentPattern($value).SetValue('UIA')
    Start-Sleep -Milliseconds 400
    $dir = $edits[1].GetCurrentPattern($value).Current.Value
    Check ($dir -eq (Join-Path $DataRoot 'UIA')) "第二次修改名称后存储目录仍然跟随（$dir）"
    $edits[0].GetCurrentPattern($value).SetValue('UIA新建')
    Start-Sleep -Milliseconds 400
    $dir = $edits[1].GetCurrentPattern($value).Current.Value
    Check ($dir -eq (Join-Path $DataRoot 'UIA新建')) "第三次修改名称后存储目录仍然跟随（$dir）"
    # 用户直接改了存储目录框：之后名称再变，目录不再跟着动
    $manual = Join-Path $DataRoot '手动目录'
    $edits[1].GetCurrentPattern($value).SetValue($manual)
    Start-Sleep -Milliseconds 400
    $edits[0].GetCurrentPattern($value).SetValue('UIA改名')
    Start-Sleep -Milliseconds 400
    $dir = $edits[1].GetCurrentPattern($value).Current.Value
    Check ($dir -eq $manual) "手动修改过存储目录后，名称变化不再带动目录（$dir）"
    # 改回名称；目录框已经被手动改过，需要手动指回要创建的目录
    $edits[0].GetCurrentPattern($value).SetValue('UIA新建')
    $edits[1].GetCurrentPattern($value).SetValue((Join-Path $DataRoot 'UIA新建'))
    Start-Sleep -Milliseconds 300
    $okBtn = Find-ByPrefix $dlg ([System.Windows.Automation.ControlType]::Button) '确定'
    if ($okBtn) { $okBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Wait-Async $inv
    Start-Sleep -Milliseconds 1500
    $panel = Window-ByTitle 'UIA新建'
    Check ($panel -ne [IntPtr]::Zero) '确定后桌面上出现了新的文件夹面板'
    Check (Test-Path (Join-Path $DataRoot 'UIA新建')) '对应的存储目录已创建'
    Check (@((Read-Config).folders | Where-Object { $_.name -eq 'UIA新建' }).Count -eq 1) '新文件夹已写入配置'
    if ($panel -ne [IntPtr]::Zero) { Save-Shot $panel 'new-panel' }

    # 从桌面移除：会弹确认框；移除后目录要保留
    Start-Sleep -Milliseconds 800
    # GridView 列表的行在 UI 自动化里是 DataItem，普通列表才是 ListItem
    $row = Find-ByPrefix $settings ([System.Windows.Automation.ControlType]::ListItem) 'UIA新建'
    if (-not $row) { $row = Find-ByPrefix $settings ([System.Windows.Automation.ControlType]::DataItem) 'UIA新建' }
    if ($row) { $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    $removeBtn = Find-ByPrefix $settings ([System.Windows.Automation.ControlType]::Button) '从桌面移除'
    if (-not $removeBtn -or -not $row) { Check $false '设置列表里能选中新建的文件夹并找到“从桌面移除”'; return }
    $before = Top-Windows
    $inv = Invoke-Async $removeBtn
    $msg = Wait-Popup $before
    Check ($msg -ne [IntPtr]::Zero) '点击“从桌面移除”弹出确认框'
    if ($msg -eq [IntPtr]::Zero) { Wait-Async $inv; return }
    Check ([W]::ClassOf($msg) -eq '#32770' -and [W]::TitleOf($msg) -eq '桌面抽屉') '确认框是系统消息框，标题为“桌面抽屉”'
    # 原生消息框：直接发 WM_COMMAND/IDOK 相当于点“确定”
    [void][W]::PostMessage($msg, 0x0111, [IntPtr]1, [IntPtr]::Zero)
    Wait-Async $inv
    Start-Sleep -Milliseconds 1200
    Check ((Window-ByTitle 'UIA新建') -eq [IntPtr]::Zero) '确认后面板从桌面移除'
    Check (Test-Path (Join-Path $DataRoot 'UIA新建')) '移除面板不会删除存储目录'
    Check (@((Read-Config).folders | Where-Object { $_.name -eq 'UIA新建' }).Count -eq 0) '配置里不再有这个文件夹'

    [void][W]::PostMessage($settings, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
}

# ---------------------------------------------------------------- 主流程
try {
    New-TestData
    $script:Proc = Start-App
    Info "测试实例 pid=$($script:Proc.Id)，数据目录 $DataRoot"
    foreach ($t in $TestNames) {
        $script:Skipped = $false
        Write-Host "`n== $t ==" -ForegroundColor Cyan
        switch ($t) {
            'zorder' { Test-ZOrder }
            'hit' { Test-Hit }
            'watch' { Test-Watch }
            'launch' { Test-Launch }
            'launchfile' { Test-LaunchFile }
            'delete' { Test-Delete }
            'collapse' { Test-Collapse }
            'missing' { Test-Missing }
            'rename' { Test-Rename }
            'labelrename' { Test-LabelRename }
            'menu' { Test-Menu }
            'move' { Test-Move }
            'resize' { Test-Resize }
            'snap' { Test-Snap }
            'multiselect' { Test-MultiSelect }
            'deskclear' { Test-DeskClear }
            'dragout' { Test-DragOut }
            'dragsettings' { Test-DragSettings }
            'ctxmenu' { Test-CtxMenu }
            'arrange' { Test-Arrange }
            'listview' { Test-ListView }
            'viewbutton' { Test-ViewButton }
            'todo' { Test-Todo }
            'settings' { Test-Settings }
            'theme' { Test-Theme }
            'manage' { Test-Manage }
            'autostart' { Test-Autostart }
            default { Info "未知测试: $t" }
        }
    }
    $log = Join-Path $DataRoot 'log.txt'
    if (Test-Path $log) {
        $errors = @(Select-String -Path $log -Pattern '\[ERROR\]')
        Check ($errors.Count -eq 0) "应用日志中没有错误（共 $($errors.Count) 条）"
        foreach ($e in $errors) { Info $e.Line }
    }
}
catch {
    $script:Fail++
    Write-Host "ERROR $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    Stop-App
    # 无论如何都把启动项恢复成测试前的样子（包括用户旧版实例的 DesktopFolders 值）
    Restore-RunValues
    # 把用户自己的右键菜单键恢复成测试前的样子
    Restore-ContextMenuKeys
}
Write-Host "`n失败项: $script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
exit $script:Fail
