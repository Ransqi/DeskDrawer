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
    [string]$Tests = 'zorder,hit,watch,launch,launchfile,delete,collapse,missing,rename,menu,move,resize,settings,manage,autostart',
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

Add-Type -AssemblyName System.Drawing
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
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUTK[] inputs, int size);

    public const uint MouseMove = 0x0001, MouseLeftDown = 0x0002, MouseLeftUp = 0x0004, MouseRightDown = 0x0008, MouseRightUp = 0x0010;
    public const ushort VkF2 = 0x71, VkEnter = 0x0D, VkEscape = 0x1B, VkDelete = 0x2E;

    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string TitleOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static uint PidOf(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
    public static List<IntPtr> WindowsOf(uint pid) {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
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
function Scale-Of([IntPtr]$h) { return [W]::GetDpiForWindow($h) / 96.0 }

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
        Info "SKIP  面板被其它窗口遮挡（命中 class=$([W]::ClassOf($under))）"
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
function Drag-Mouse([int]$sx, [int]$sy, [int]$ex, [int]$ey) {
    [void][W]::SendMouse($sx, $sy, [W]::MouseLeftDown); Start-Sleep -Milliseconds 60
    for ($i = 1; $i -le 8; $i++) {
        [void][W]::SendMouse(($sx + [int](($ex - $sx) * $i / 8)), ($sy + [int](($ey - $sy) * $i / 8)), 0)
        Start-Sleep -Milliseconds 25
    }
    [void][W]::SendMouse($ex, $ey, [W]::MouseLeftUp)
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
function Window-ByTitle([string]$title) { return [W]::FindByTitle([uint32]$script:Proc.Id, $title) }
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
    $x = $r.Left + [int](150 * $s); $y = $r.Top + [int](16 * $s)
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
# 返回面板组最底层那个窗口下方的窗口（应当是桌面宿主）
function Below-Group([IntPtr]$panel) {
    $w = $panel
    while ($w -ne [IntPtr]::Zero -and [W]::PidOf($w) -eq [uint32]$script:Proc.Id) { $w = [W]::Below($w) }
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
        settings = [ordered]@{ runAtStartup = $false; defaultRoot = $DataRoot; defaultDropAction = 'Move'; defaultDisplayMode = 'Normal'; defaultIconSize = 48; showHiddenFiles = $false; panelsVisible = $true; firstRunDone = $true }
        folders = @(
            [ordered]@{ id = 'a'; name = '测试A'; directory = $dirA; x = 60; y = 60; width = 420; height = 300; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 },
            [ordered]@{ id = 'b'; name = '测试B'; directory = $dirB; x = 520; y = 60; width = 420; height = 300; isCollapsed = $false; mode = 'ClickThrough'; iconSize = 48; opacity = 0.85 },
            [ordered]@{ id = 'c'; name = '启动测试'; directory = $dirC; x = 980; y = 60; width = 220; height = 190; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 }
        )
    }
    $config | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $DataRoot 'config.json') -Encoding UTF8
}

function Start-App {
    $running = @(Get-Process DeskDrawer -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) { throw "已有 DeskDrawer 实例在运行（pid $($running.Id -join ',')），请先退出它再运行测试。" }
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
    $rb = Rect-Of $b
    $s = Scale-Of $b
    Check (-not [W]::IsTransparent($a)) '遮挡模式的面板不透明（拦截鼠标）'

    # 会短暂移动鼠标：空白点（右下角）、第一个图标的中心、标题栏
    $blank = Pt ($rb.Right - [int](30 * $s)) ($rb.Bottom - [int](30 * $s))
    $icon = Pt ($rb.Left + [int](45 * $s)) ($rb.Top + [int](76 * $s))
    $title = Pt ($rb.Left + [int](60 * $s)) ($rb.Top + [int](16 * $s))
    Invoke-WithMouse {
        [void][W]::SendMouse($blank.X, $blank.Y, 0); Start-Sleep -Milliseconds 350
        $hitBlank = [W]::WindowFromPoint($blank)
        # 这个测试要求面板下方露出来的是桌面；被别的窗口挡住就跳过
        if ([W]::ClassOf($hitBlank) -notin @('SysListView32', 'SHELLDLL_DefView', 'Progman', 'WorkerW')) {
            $script:Skipped = $true
            Info "SKIP  面板下方不是桌面而是 class=$([W]::ClassOf($hitBlank))（被其它窗口挡住），跳过穿透测试"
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
    $a = Panel '测试A'; $r0 = Rect-Of $a; $s = Scale-Of $a
    $x = $r0.Left + [int](150 * $s); $y = $r0.Top + [int](16 * $s)
    Invoke-WithMouse {
        if (-not (Aim $a $x $y)) { return }
        DoubleClick-At $x $y
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 700
    $r1 = Rect-Of $a
    Info ("折叠前 {0}x{1} -> 折叠后 {2}x{3}" -f $r0.Width, $r0.Height, $r1.Width, $r1.Height)
    Check ($r1.Width -eq [int][Math]::Ceiling(104 * $s) -and $r1.Height -eq [int][Math]::Ceiling(126 * $s)) '双击标题栏折叠成安卓风格的小图标（104x126）'
    Save-Shot $a 'collapse'
    $x2 = $r1.Left + [int](52 * $s); $y2 = $r1.Top + [int](45 * $s)
    Invoke-WithMouse {
        if (-not (Aim $a $x2 $y2)) { return }
        DoubleClick-At $x2 $y2
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 700
    $r2 = Rect-Of $a
    Check ($r2.Width -eq $r0.Width -and $r2.Height -eq $r0.Height) '再双击折叠图标恢复为原来的尺寸'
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
    $a = Panel '测试A'; $r0 = Rect-Of $a; $s = Scale-Of $a
    function Rename-Panel([IntPtr]$panel, [string]$newName) {
        $x = $r0.Left + [int](150 * $s); $y = $r0.Top + [int](16 * $s)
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
    Check ($dlg -ne [IntPtr]::Zero) '按 F2 弹出“重命名文件夹”对话框'
    if ($dlg -eq [IntPtr]::Zero -or $script:Skipped) { return }
    Save-Shot $dlg 'rename-dialog'
    Start-Sleep -Milliseconds 800
    Check ($null -ne (Window-ByTitle '测试A改')) '输入新名称并回车后面板改名'
    # 改回原名，方便其它测试
    $dlg2 = Rename-Panel $a '测试A'
    Start-Sleep -Milliseconds 800
    Check ($null -ne (Window-ByTitle '测试A')) '再次重命名生效'
}

# ---------------------------------------------------------------- 测试：拖动标题栏
function Test-Move {
    $a = Panel '测试A'; $r0 = Rect-Of $a; $s = Scale-Of $a
    $sx = $r0.Left + [int](20 * $s); $sy = $r0.Top + [int](16 * $s)
    $ex = $r0.Left + [int](62 * $s); $ey = $r0.Top + [int](20 * $s)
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
    $a = Panel '测试A'; $s = Scale-Of $a
    # 先从外部缩小：只够 1 列
    $r0 = Rect-Of $a
    [void][W]::SetWindowPos($a, [IntPtr]::Zero, $r0.Left, $r0.Top, 200, 300, 0x0002 -bor 0x0004 -bor 0x0010)
    Start-Sleep -Milliseconds 700
    $names = Item-Names $a
    Check ($names.Count -ge 3) '缩小面板后条目仍全部保留（换行排列）'
    Save-Shot $a 'resize-small'

    # 用鼠标拖右下角手柄把面板拉大
    $r1 = Rect-Of $a
    # 瞄准点离边缘 5px：既在 6px 宽的手柄里，又避开了 10px 圆角的透明区域
    $sx = $r1.Right - 5; $sy = $r1.Bottom - 5; $ex = $r1.Right + 120; $ey = $r1.Bottom + 60
    Invoke-WithMouse {
        if (-not (Aim $a $sx $sy)) { return }
        Drag-Mouse $sx $sy $ex $ey
    }
    if ($script:Skipped) { return }
    Start-Sleep -Milliseconds 900
    $r2 = Rect-Of $a
    Info ("拖手柄缩放: {0}x{1} -> {2}x{3}（缩放 {4}）" -f $r1.Width, $r1.Height, $r2.Width, $r2.Height, $s)
    Check ($r2.Width -gt $r1.Width + 60 -and $r2.Height -gt $r1.Height + 20) '拖右下角手柄能放大面板'
    # 格子宽度 = 图标尺寸 + 28（DIP），从配置里读当前图标尺寸
    $cfg = Get-Content (Join-Path $DataRoot 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $tile = ((($cfg.folders | Where-Object { $_.id -eq 'a' }).iconSize) + 28)
    $rem = (($r2.Width - 1) / $s - 16) % $tile
    Check ($rem -lt 2.5 -or ($tile - $rem) -lt 2.5) "放大后的宽度对齐到整数个图标列（余量 $([Math]::Round($rem, 2))）"
    Save-Shot $a 'resize-large'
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
    Check (@(Get-Process DeskDrawer -ErrorAction SilentlyContinue).Count -eq 1) '始终只有一个应用进程'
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
    $cfgPath = Join-Path $DataRoot 'config.json'
    function Folder-A {
        $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
        return ($cfg.folders | Where-Object { $_.id -eq 'a' })
    }

    # 1) 新建子文件夹…
    $menu = Open-TitleMenu $a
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
    Check ((Folder-A).iconSize -eq 64) "图标大小切换为 64 并保存（实际 $((Folder-A).iconSize)）"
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
            'menu' { Test-Menu }
            'move' { Test-Move }
            'resize' { Test-Resize }
            'settings' { Test-Settings }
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
    # 无论如何都不要留下测试写入的启动项
    $expected = '"' + [IO.Path]::GetFullPath($Exe) + '"'
    if ((Get-ItemProperty $RunKey -ErrorAction SilentlyContinue).DeskDrawer -eq $expected) {
        Remove-ItemProperty -Path $RunKey -Name DeskDrawer -ErrorAction SilentlyContinue
    }
}
Write-Host "`n失败项: $script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
exit $script:Fail
