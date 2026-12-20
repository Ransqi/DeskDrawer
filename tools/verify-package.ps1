﻿# dist 产物的自动化验证（7.3）：便携版启动/退出 + 安装包静默安装/卸载到临时目录。
# 全程 /S 静默，不弹任何界面；临时目录的 exe 与正在运行的实例互不影响（不同数据目录）。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class WP {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    public static List<string> TitlesOf(uint pid) {
        var list = new List<string>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); list.Add(sb.ToString()); } return true; }, IntPtr.Zero);
        return list;
    }
}
'@

$script:Fail = 0
function Check([bool]$cond, [string]$msg) {
    if ($cond) { Write-Host "PASS  $msg" -ForegroundColor Green }
    else { $script:Fail++; Write-Host "FAIL  $msg" -ForegroundColor Red }
}

$root = Split-Path -Parent $PSScriptRoot
$portable = Join-Path $root 'publish\self-contained\DeskDrawer.exe'
$setup = Join-Path $root 'dist\DeskDrawer-Setup-1.1.0-win-x64.exe'

foreach ($f in $portable, $setup) { Check (Test-Path $f) "产物存在：$f" }

$tmpData = Join-Path $env:TEMP 'dd-portable-test'
$tmpInst = Join-Path $env:TEMP 'dd-install-test'
foreach ($d in $tmpData, $tmpInst, (Join-Path $env:TEMP 'dd-uninst-check')) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
}

# ================ 便携版：启动出现面板，--exit 退出 ================
Write-Host "`n== 便携版 ==" -ForegroundColor Cyan
$p = Start-Process -FilePath $portable -ArgumentList "--data-dir `"$tmpData`"" -PassThru
$deadline = (Get-Date).AddSeconds(20)
$found = $false
while ((Get-Date) -lt $deadline -and -not $found) {
    Start-Sleep -Milliseconds 400
    if ($p.HasExited) { break }
    $titles = [WP]::TitlesOf([uint32]$p.Id)
    $found = $titles -contains '常用'
}
Check $found '便携版启动后出现示例面板「常用」'

$exitP = Start-Process -FilePath $portable -ArgumentList "--data-dir `"$tmpData`" --exit" -PassThru
$p.WaitForExit(10000) | Out-Null
Check $p.HasExited '便携版 --exit 后退出'

# ================ 安装包：静默安装到临时目录 ================
Write-Host "`n== 安装包静默安装 ==" -ForegroundColor Cyan
$before = (Get-Date)
Start-Process -FilePath $setup -ArgumentList "/S /D=$tmpInst" -Wait
Start-Sleep -Milliseconds 800
Check (Test-Path (Join-Path $tmpInst 'DeskDrawer.exe')) '静默安装后 DeskDrawer.exe 到位'
Check (Test-Path (Join-Path $tmpInst 'README.md')) 'README.md 到位'
Check (-not (Test-Path (Join-Path $tmpInst 'Uninstall.exe') -PathType Leaf -ErrorAction SilentlyContinue) -eq $false) 'Uninstall.exe 到位'
$un = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDrawer' -ErrorAction SilentlyContinue
Check ($null -ne $un -and $un.DisplayName -eq '桌面抽屉') 'HKCU 卸载信息已写入（DisplayName=桌面抽屉）'
Check ($null -ne $un -and $un.UninstallString -like '*Uninstall.exe*') "UninstallString = $($un.UninstallString)"
Check ($null -ne (Get-ItemProperty 'HKCU:\Software\DeskDrawer' -ErrorAction SilentlyContinue)) 'HKCU\Software\DeskDrawer 安装目录登记'

# ================ 静默卸载：文件与注册表全部清掉 ================
Write-Host "`n== 静默卸载 ==" -ForegroundColor Cyan
# 卸载前的安全确认：--uninstall-cleanup 只删 DeskDrawer 名字的右键菜单键和指向临时目录 exe 的启动项
$ctxBefore = Test-Path 'HKCU:\Software\Classes\AllFilesystemObjects\shell\DeskDrawer'
$runBefore = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).DeskDrawer
Start-Process -FilePath (Join-Path $tmpInst 'Uninstall.exe') -ArgumentList '/S' -Wait
Start-Sleep -Seconds 2
Check (-not (Test-Path (Join-Path $tmpInst 'DeskDrawer.exe'))) '卸载后安装目录里的 exe 被删除'
Check (-not (Test-Path (Join-Path $tmpInst 'README.md'))) '卸载后 README 被删除'
Check ($null -eq (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDrawer' -ErrorAction SilentlyContinue)) '卸载信息被删除'
Check ($null -eq (Get-ItemProperty 'HKCU:\Software\DeskDrawer' -ErrorAction SilentlyContinue)) 'HKCU\Software\DeskDrawer 被删除'
# 卸载只清自己的键，别的右键菜单键（如果有）不受卸载影响
$ctxAfter = Test-Path 'HKCU:\Software\Classes\AllFilesystemObjects\shell\DeskDrawer'
Write-Host "      卸载前右键菜单键存在=$ctxBefore，卸载后存在=$ctxAfter（用户数据 %APPDATA%\DeskDrawer 不受卸载影响）"

foreach ($d in $tmpData, $tmpInst) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host "`n失败项: $script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
exit $script:Fail
