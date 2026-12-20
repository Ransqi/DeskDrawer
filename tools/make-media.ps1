# 为 README 生成展示素材：面板截图、框选动画 GIF、折叠态、空状态、深浅色设置窗口、右键菜单。
# 输出到 docs\img\；测试实例用独立数据目录，结束后自动退出并清理。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName PresentationCore

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class WM {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
    [DllImport("user32.dll")] public static extern bool GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUTK[] inputs, int size);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern uint SendInput2(uint n, INPUT[] i, int s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public int dx; [FieldOffset(12)] public int dy; [FieldOffset(16)] public uint mouseData; [FieldOffset(20)] public uint dwFlags; [FieldOffset(24)] public uint time; [FieldOffset(32)] public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] public struct INPUTK { [FieldOffset(0)] public uint type; [FieldOffset(8)] public ushort vk; [FieldOffset(10)] public ushort scan; [FieldOffset(12)] public uint flags; }
    public const ushort VkEscape = 0x1B;
    public static uint SendKey(ushort vk) {
        var d = new INPUTK(); d.type = 1; d.vk = vk;
        var u = new INPUTK(); u.type = 1; u.vk = vk; u.flags = 2;
        return SendInput(2, new INPUTK[] { d, u }, Marshal.SizeOf(typeof(INPUTK)));
    }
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
    public static string TitleOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static uint SendMouse(int x, int y, uint flags) {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        var i = new INPUT(); i.type = 0;
        i.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1)); i.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        i.dwFlags = 0x8000 | 0x4000 | 1 | flags;
        return SendInput(1, new INPUT[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int n);
}
'@

# 每显示器 DPI 感知
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DPI2 { [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v); }
'@
[void][DPI2]::SetProcessDpiAwarenessContext([IntPtr](-4))

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\Debug\net10.0-windows\DeskDrawer.exe'
$data = Join-Path $PSScriptRoot 'out\media-data'
$imgDir = Join-Path $root 'docs\img'
New-Item -ItemType Directory -Force -Path $imgDir | Out-Null

# ---------- 演示数据 ----------
if (Test-Path $data) { Remove-Item $data -Recurse -Force }
$dirA = Join-Path $data '项目文件'; $dirB = Join-Path $data '空白抽屉'; $dirC = Join-Path $data '收纳'; $dirD = Join-Path $data '折叠演示'
foreach ($d in $dirA, $dirB, $dirC, $dirD) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
Set-Content (Join-Path $dirA '会议纪要.txt') 'demo'
Set-Content (Join-Path $dirA 'todo.txt') 'demo'
Set-Content (Join-Path $dirA 'notes.txt') 'demo'
Set-Content (Join-Path $dirA 'readme.txt') 'demo'
Set-Content (Join-Path $dirA '数据1.txt') 'demo'
Set-Content (Join-Path $dirA '数据2.txt') 'demo'
$sh = New-Object -ComObject WScript.Shell
foreach ($n in '记事本', '画图', '计算器') {
    $target = "$env:SystemRoot\System32\$($n).exe"; if (-not (Test-Path $target)) { $target = "$env:SystemRoot\System32\notepad.exe" }
    $lnk = $sh.CreateShortcut((Join-Path $dirA "$n.lnk")); $lnk.TargetPath = $target; $lnk.Save()
}
Set-Content (Join-Path $dirC '文档A.txt') 'x'; Set-Content (Join-Path $dirC '文档B.txt') 'x'
Set-Content (Join-Path $dirC '文档C.txt') 'x'; Set-Content (Join-Path $dirC '文档D.txt') 'x'
Set-Content (Join-Path $dirD 'a.txt') 'x'; Set-Content (Join-Path $dirD 'b.txt') 'x'

$config = [ordered]@{
    version = 1
    settings = [ordered]@{ runAtStartup = $false; defaultRoot = $data; defaultDropAction = 'Move'; defaultDragOutAction = 'Copy'; defaultDisplayMode = 'Normal'; defaultIconSize = 48; showHiddenFiles = $false; panelsVisible = $true; theme = 'System'; addToContextMenu = $false; firstRunDone = $true }
    folders = @(
        [ordered]@{ id = 'a'; name = '项目文件'; directory = $dirA; x = 200; y = 200; width = 520; height = 400; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 },
        [ordered]@{ id = 'b'; name = '空白抽屉'; directory = $dirB; x = 800; y = 200; width = 330; height = 220; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 },
        [ordered]@{ id = 'c'; name = '收纳'; directory = $dirC; x = 800; y = 500; width = 300; height = 220; isCollapsed = $false; mode = 'Normal'; iconSize = 48; opacity = 0.85 },
        [ordered]@{ id = 'd'; name = '折叠演示'; directory = $dirD; x = 1100; y = 200; width = 300; height = 220; isCollapsed = $true; mode = 'Normal'; iconSize = 48; opacity = 0.85 }
    )
}
$config | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $data 'config.json') -Encoding UTF8

# ---------- 辅助 ----------
function Save-Shot([IntPtr]$h, [string]$name) {
    $r = New-Object WM+RECT; [void][WM]::GetWindowRect($h, [ref]$r)
    $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][WM]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    $bmp.Save((Join-Path $imgDir "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host "截图: $name.png ($($r.R - $r.L)x$($r.B - $r.T))"
}
function Find-Panel([string]$title) {
    foreach ($h in [WM]::WindowsOf([uint32]$script:Proc.Id)) { if ([WM]::TitleOf($h) -eq $title) { return $h } }
    return [IntPtr]::Zero
}
# 把面板挪到一块不被任何可见窗口盖住的屏幕区域（避开用户正在用的窗口）
function Move-ToFreeSpot([IntPtr]$panel) {
    $vx = [WM]::GetSystemMetrics(76); $vy = [WM]::GetSystemMetrics(77)
    $vw = [WM]::GetSystemMetrics(78); $vh = [WM]::GetSystemMetrics(79)
    $r = New-Object WM+RECT; [void][WM]::GetWindowRect($panel, [ref]$r)
    $obstacles = @()
    foreach ($h in [WM]::AllWindows()) {
        if ($h -eq $panel) { continue }
        $cls = New-Object System.Text.StringBuilder 64
        [void][WM]::GetClassName($h, $cls, 64)
        if ($cls.ToString() -in @('Progman', 'WorkerW')) { continue }
        $o = New-Object WM+RECT; [void][WM]::GetWindowRect($h, [ref]$o)
        $obstacles += $o
    }
    for ($y = $vy + 40; $y -lt $vy + $vh - ($r.B - $r.T) - 40; $y += 50) {
        for ($x = $vx + 40; $x -lt $vx + $vw - ($r.R - $r.L) - 40; $x += 60) {
            $l = $x; $t = $y; $rr = $x + ($r.R - $r.L); $bb = $y + ($r.B - $r.T)
            $clear = $true
            foreach ($o in $obstacles) {
                if (-not ($l -gt $o.R -or $rr -lt $o.L -or $t -gt $o.B -or $bb -lt $o.T)) { $clear = $false; break }
            }
            if ($clear) {
                [void][WM]::SetWindowPos($panel, [IntPtr]::Zero, $x, $y, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010)
                Start-Sleep -Milliseconds 500
                return $true
            }
        }
    }
    return $false
}

# 上一次生成可能留下一个使用同一数据目录的实例：只让它退出，不碰用户自己的实例
$stale = @(Get-CimInstance Win32_Process -Filter "Name='DeskDrawer.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($data) })
if ($stale.Count -gt 0) {
    Start-Process -FilePath $exe -ArgumentList "--data-dir `"$data`" --exit" -Wait | Out-Null
    Start-Sleep -Milliseconds 800
}
$script:Proc = Start-Process -FilePath $exe -ArgumentList "--data-dir `"$data`"" -PassThru
Start-Sleep -Seconds 5

# ---------- 1) 展开面板（等图标全部加载） ----------
$a = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(15)
while ((Get-Date) -lt $deadline -and $a -eq [IntPtr]::Zero) { $a = Find-Panel '项目文件'; if ($a -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 300 } }
if ($a -eq [IntPtr]::Zero) { Write-Host '找不到面板'; Get-Process DeskDrawer -ErrorAction SilentlyContinue | Stop-Process -Force; exit 1 }
Start-Sleep -Seconds 2
Save-Shot $a 'panel'

# ---------- 2) 框选动画：空白处按下，分步拖动，每步一帧 ----------
[void](Move-ToFreeSpot $a)
$ra = New-Object WM+RECT; [void][WM]::GetWindowRect($a, [ref]$ra)
$s = [WM]::GetSystemMetrics(0); [void][WM]::GetSystemMetrics(1)
# 缩放：用 DPI（窗口 DPI）
$dpi = 96; try { $sig = 'using System.Runtime.InteropServices; public static class D3 { [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h); }'; Add-Type -TypeDefinition $sig -ErrorAction SilentlyContinue; $dpi = [D3]::GetDpiForWindow($a) } catch {}
$scale = $dpi / 96.0
$frames = @()
$sx = $ra.R - [int](40 * $scale); $sy = $ra.B - [int](30 * $scale)
$ex = $ra.L + [int](70 * $scale); $ey = $ra.T + [int](100 * $scale)
# 起点先确认在面板上
[void][WM]::SendMouse($sx, $sy, 0); Start-Sleep -Milliseconds 400
$under = [WM]::WindowFromPoint((New-Object WM+POINT -Property @{ X = $sx; Y = $sy }))
if ($under -eq $a) {
    [void][WM]::SendMouse($sx, $sy, 2); Start-Sleep -Milliseconds 120   # 左键按下
    for ($i = 1; $i -le 7; $i++) {
        $x = $sx + [int](($ex - $sx) * $i / 7); $y = $sy + [int](($ey - $sy) * $i / 7)
        [void][WM]::SendMouse($x, $y, 0)
        Start-Sleep -Milliseconds 90
        $frame = Join-Path $imgDir ("band-{0:d2}.png" -f $i)
        $r = New-Object WM+RECT; [void][WM]::GetWindowRect($a, [ref]$r)
        $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
        $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
        [void][WM]::PrintWindow($a, $hdc, 2); $g.ReleaseHdc($hdc); $g.Dispose()
        $bmp.Save($frame, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        $frames += $frame
    }
    [void][WM]::SendMouse($ex, $ey, 4)   # 松开
    Start-Sleep -Milliseconds 400
    Save-Shot $a 'panel-selected'
    Write-Host "框选帧: $($frames.Count)"
}
else { Write-Host 'SKIP 框选（面板被遮挡）' }

# ---------- 3) 折叠演示面板（已是折叠态）与空状态面板 ----------
$d = Find-Panel '折叠演示'
if ($d -ne [IntPtr]::Zero) { Save-Shot $d 'collapsed' }
$b = Find-Panel '空白抽屉'
if ($b -ne [IntPtr]::Zero) { Save-Shot $b 'empty' }
$c = Find-Panel '收纳'
if ($c -ne [IntPtr]::Zero) { Save-Shot $c 'panel-small' }

# ---------- 4) 右键菜单（跟随系统主题） ----------
$menu = [IntPtr]::Zero
[void](Move-ToFreeSpot $a)
$ra = New-Object WM+RECT; [void][WM]::GetWindowRect($a, [ref]$ra)
$before = @([WM]::WindowsOf([uint32]$script:Proc.Id))
$x = $ra.L + [int](150 * $scale); $y = $ra.T + [int](28 * $scale)
[void][WM]::SendMouse($x, $y, 0); Start-Sleep -Milliseconds 300
if ([WM]::WindowFromPoint((New-Object WM+POINT -Property @{ X = $x; Y = $y })) -eq $a) {
    [void][WM]::SendMouse($x, $y, 8); Start-Sleep -Milliseconds 40
    [void][WM]::SendMouse($x, $y, 16); Start-Sleep -Milliseconds 500
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline -and $menu -eq [IntPtr]::Zero) {
        foreach ($h in [WM]::WindowsOf([uint32]$script:Proc.Id)) {
            if ($before -notcontains $h) { Start-Sleep -Milliseconds 400; Save-Shot $h 'menu'; $menu = $h; break }
        }
        if ($menu -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 200 }
    }
    # 关闭菜单：Esc 键
    [void][WM]::SendKey([WM]::VkEscape)
    Start-Sleep -Milliseconds 300
}
else { Write-Host 'SKIP 右键菜单（面板被遮挡）' }
Start-Sleep -Milliseconds 400

# ---------- 5) 设置窗口：深色 + 浅色 ----------
Start-Process -FilePath $exe -ArgumentList "--data-dir `"$data`"" | Out-Null
$settings = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(10)
while ((Get-Date) -lt $deadline -and $settings -eq [IntPtr]::Zero) {
    foreach ($h in [WM]::WindowsOf([uint32]$script:Proc.Id)) { if ([WM]::TitleOf($h) -eq '桌面抽屉 — 设置') { $settings = $h } }
    if ($settings -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 300 }
}
if ($settings -ne [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 800
    Save-Shot $settings 'settings-dark'
    # UIA 切浅色
    try {
        $root2 = [System.Windows.Automation.AutomationElement]::FromHandle($settings)
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CmbTheme')
        $combo = $root2.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($combo) {
            $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep -Milliseconds 450
            $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
            foreach ($it in $combo.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond)) {
                if ($it.Current.Name -eq '浅色') { $it.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); break }
            }
            Start-Sleep -Milliseconds 900
            Save-Shot $settings 'settings-light'
            # 恢复跟随系统
            $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep -Milliseconds 450
            foreach ($it in $combo.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond)) {
                if ($it.Current.Name -eq '跟随系统') { $it.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); break }
            }
            Start-Sleep -Milliseconds 600
        }
    } catch { Write-Host "切浅色失败: $($_.Exception.Message)" }
    [void]((New-Object 'System.Runtime.InteropServices.HandleRef'))
}

# ---------- 6) 退出 ----------
Start-Process -FilePath $exe -ArgumentList "--data-dir `"$data`" --exit" -Wait | Out-Null
# 兜底：媒体实例还没退就只结束它自己（按命令行里的数据目录认），不动其它实例
Get-CimInstance Win32_Process -Filter "Name='DeskDrawer.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($data) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

# ---------- 7) 合成框选 GIF（WPF 编码 + 字节级帧延迟修补） ----------
if ($frames.Count -ge 3) {
    $gifPath = Join-Path $imgDir 'band-select.gif'
    $enc = New-Object System.Windows.Media.Imaging.GifBitmapEncoder
    foreach ($f in $frames) {
        $dec = New-Object System.Windows.Media.Imaging.PngBitmapDecoder((Join-Path $imgDir (Split-Path $f -Leaf)), [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat, [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
        $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($dec.Frames[0]))
    }
    $fs = [IO.File]::Create($gifPath)
    $enc.Save($fs); $fs.Close()
    # WPF 编码的每帧延迟为 0，修补 Graphic Control Extension（21 F9 04 <flags> d d t t）为 90ms
    $bytes = [IO.File]::ReadAllBytes($gifPath)
    $patched = 0
    for ($i = 0; $i -lt $bytes.Length - 8; $i++) {
        if ($bytes[$i] -eq 0x21 -and $bytes[$i+1] -eq 0xF9 -and $bytes[$i+2] -eq 0x04 -and $true) {
            $bytes[$i+4] = 9; $bytes[$i+5] = 0   # 9 个 1/100 s = 90ms
            $patched++
            $i += 8
        }
    }
    [IO.File]::WriteAllBytes($gifPath, $bytes)
    Write-Host "GIF: band-select.gif（$($frames.Count) 帧，修补 $patched 处延迟）"
}

Write-Host '完成，图片在 docs\img\'
