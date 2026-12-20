# dist 产物的自动化验证：便携版启动/退出 + 安装包静默安装/卸载到临时目录。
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
# 版本号取自 csproj：安装包和便携版的文件名、exe 里的版本号都要和它一致
$csproj = Get-Content -LiteralPath (Join-Path $root 'DeskDrawer.csproj') -Raw -Encoding UTF8
$version = ''
if ($csproj -match '<Version>(\d+\.\d+\.\d+)</Version>') { $version = $Matches[1] }
Check ($version -ne '') "csproj 里读出版本号（$version）"
$setup = Join-Path $root "dist\DeskDrawer-Setup-$version-win-x64.exe"
$setupCopy = Join-Path $root "dist\DeskDrawer-$version-win-x64.exe"

foreach ($f in $portable, $setup, $setupCopy) { Check (Test-Path $f) "产物存在：$f" }
if (Test-Path $portable) {
    # ProductVersion 可能带 git 哈希后缀，只比前缀
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($portable).ProductVersion
    Check ($product -like "$version*") "便携版的版本号是 $version（实际 $product）"
}

$tmpData = Join-Path $env:TEMP 'dd-portable-test'
$tmpInst = Join-Path $env:TEMP 'dd-install-test'
foreach ($d in $tmpData, $tmpInst) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
}

# ================ 测试会改动的用户设置：先备份，结束时（finally）恢复 ================
# 1) 开机启动项：便携版首次运行按默认设置（开机启动 = 开）会往 Run 键写一条指向
#    publish\self-contained 的值；记下用户原来的值，测完删掉测试写的、原样恢复。
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runBefore = (Get-ItemProperty $runKey -ErrorAction SilentlyContinue).DeskDrawer

# 2) 右键菜单键：卸载程序删键有两条路——安装目录里还有 exe 时让它自己跑
#    --uninstall-cleanup；exe 已经不在时由安装脚本兜底删。两条路各走一遍，卸载前先在
#    旧版的键和现在的四个根键下各写一个测试键，卸载后应当全部消失。
#    用户自己的 DeskDrawer 菜单键和测试键在同一个位置：先导出备份，结束后原样导回。
#    路径里的 * 对 PowerShell 的注册表 provider 是通配符，这里一律走 .NET 的注册表 API（按字面处理）
$ctxSubkeys = @(
    'Software\Classes\AllFilesystemObjects\shell\DeskDrawer',
    'Software\Classes\*\shell\DeskDrawer',
    'Software\Classes\Directory\shell\DeskDrawer',
    'Software\Classes\Directory\Background\shell\DeskDrawer',
    'Software\Classes\DesktopBackground\shell\DeskDrawer'
)
$hkcu = [Microsoft.Win32.Registry]::CurrentUser
$regDir = Join-Path $env:TEMP 'dd-verify-package-reg'
if (Test-Path $regDir) { Remove-Item $regDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $regDir | Out-Null
$saved = @{}
for ($i = 0; $i -lt $ctxSubkeys.Count; $i++) {
    $file = Join-Path $regDir ('{0}.reg' -f $i)
    if ($hkcu.OpenSubKey($ctxSubkeys[$i])) {
        & reg.exe export ('HKCU\' + $ctxSubkeys[$i]) $file /y | Out-Null
        $saved[$i] = ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $file))
    }
}
Write-Host "      测试前已有的 DeskDrawer 右键菜单键：$(@($saved.Keys).Count) 个（已备份，结束后导回）；开机启动项：$(if ($runBefore) { '有，结束后恢复' } else { '无，结束后保持没有' })"

try {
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

    foreach ($cycle in @(@{ Name = 'exe 还在（走 --uninstall-cleanup）'; RemoveExe = $false }, @{ Name = 'exe 已不在（安装脚本兜底删键）'; RemoveExe = $true })) {
        # ================ 安装包：静默安装到临时目录 ================
        Write-Host "`n== 静默安装 → 静默卸载：$($cycle.Name) ==" -ForegroundColor Cyan
        Start-Process -FilePath $setup -ArgumentList "/S /D=$tmpInst" -Wait
        Start-Sleep -Milliseconds 800
        $installed = (Test-Path (Join-Path $tmpInst 'DeskDrawer.exe')) -and (Test-Path (Join-Path $tmpInst 'README.md')) -and (Test-Path (Join-Path $tmpInst 'Uninstall.exe'))
        Check $installed '静默安装后 DeskDrawer.exe、README.md、Uninstall.exe 到位'
        $un = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDrawer' -ErrorAction SilentlyContinue
        Check ($null -ne $un -and $un.DisplayName -eq '桌面抽屉' -and $un.DisplayVersion -eq $version) "HKCU 卸载信息已写入（DisplayName=桌面抽屉，DisplayVersion=$version）"
        Check ($null -ne $un -and $un.UninstallString -like '*Uninstall.exe*') "UninstallString = $($un.UninstallString)"
        Check ($null -ne (Get-ItemProperty 'HKCU:\Software\DeskDrawer' -ErrorAction SilentlyContinue)) 'HKCU\Software\DeskDrawer 安装目录登记'

        foreach ($sub in $ctxSubkeys) {
            $hkcu.DeleteSubKeyTree($sub, $false)
            $key = $hkcu.CreateSubKey($sub)
            $key.SetValue('', 'DeskDrawerVerify')
            $key.Close()
        }
        if ($cycle.RemoveExe) { Remove-Item (Join-Path $tmpInst 'DeskDrawer.exe') -Force }

        Start-Process -FilePath (Join-Path $tmpInst 'Uninstall.exe') -ArgumentList '/S' -Wait
        Start-Sleep -Seconds 2
        Check (-not (Test-Path $tmpInst)) '卸载后安装目录被删除'
        Check ($null -eq (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDrawer' -ErrorAction SilentlyContinue)) '卸载信息被删除'
        Check ($null -eq (Get-ItemProperty 'HKCU:\Software\DeskDrawer' -ErrorAction SilentlyContinue)) 'HKCU\Software\DeskDrawer 被删除'
        $left = @($ctxSubkeys | Where-Object { $hkcu.OpenSubKey($_) })
        Check ($left.Count -eq 0) "卸载后右键菜单键全部清除：旧版的键 + 文件 / 文件夹 / 文件夹空白处 / 桌面空白处四个根键（残留 $($left.Count) 个）"
        Check (-not $hkcu.OpenSubKey('Software\Classes\DesktopBackground')) '空的 DesktopBackground 类键被一并删除'
    }
}
finally {
    # 开机启动项：删掉测试实例写的，用户原来的值原样放回
    Remove-ItemProperty -Path $runKey -Name DeskDrawer -ErrorAction SilentlyContinue
    if ($runBefore) { New-ItemProperty -Path $runKey -Name DeskDrawer -Value $runBefore -PropertyType String -ErrorAction SilentlyContinue | Out-Null }
    # 用户自己的菜单键原样导回；原本没有的键确保测试键不残留
    for ($i = 0; $i -lt $ctxSubkeys.Count; $i++) {
        $hkcu.DeleteSubKeyTree($ctxSubkeys[$i], $false)
        if ($saved[$i]) { & reg.exe import (Join-Path $regDir ('{0}.reg' -f $i)) | Out-Null }
    }
    # 导回后 DesktopBackground 及其 shell 子键若为空（本来就不存在）也清掉
    foreach ($empty in 'Software\Classes\DesktopBackground\shell', 'Software\Classes\DesktopBackground') {
        $key = $hkcu.OpenSubKey($empty)
        if ($key) { $count = $key.SubKeyCount; $key.Close(); if ($count -eq 0) { $hkcu.DeleteSubKeyTree($empty, $false) } }
    }
    Remove-Item $regDir -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($d in $tmpData, $tmpInst) {
        if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Write-Host "      用户数据 %APPDATA%\DeskDrawer 不受卸载影响" -ForegroundColor DarkGray
}

Write-Host "`n失败项: $script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
exit $script:Fail
