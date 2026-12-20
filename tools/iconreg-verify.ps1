# 校验桌面抽屉写入资源管理器右键菜单的 Icon 注册表值（Issue #7）
#
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\iconreg-verify.ps1
#       powershell ... -File tools\iconreg-verify.ps1 -Root 'HKCU:\Software\Classes\Directory\shell'
#
# 检查 HKCU:\Software\Classes\DesktopBackground\shell 下的桌面抽屉相关键：
# Icon 必须是 "C:\path\DeskDrawer.exe",0 这种引号格式（引号包路径 + 逗号 + 索引），
# 且路径指向真实存在的文件。裸路径（老版本写法）在路径含空格时 Explorer 解析失败，菜单图标会丢失。
# 根键和全部动词子键（a000_xxx…）里的 Icon 值都会逐一校验；任何一个不符合就以非 0 码退出。
# 旧版应用用过的键名 DesktopFolders 也顺带检查。路径含 * 的注册表键一律用 -LiteralPath 读写。
param(
    [string]$Root = 'HKCU:\Software\Classes\DesktopBackground\shell',
    [string[]]$Names = @('DeskDrawer', 'DesktopFolders')
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# Icon 值的标准格式："路径",索引（路径必须被引号包裹）
$IconPattern = '^"([^"]+)",(\d+)$'

$script:Checked = 0
$script:Failed = 0

function Test-IconValue {
    param([string]$KeyPath, [object]$Value)
    $script:Checked++
    if ($null -eq $Value) {
        Write-Host ("[FAIL] {0}  Icon 值为空" -f $KeyPath) -ForegroundColor Red
        $script:Failed++
        return
    }
    $match = [regex]::Match([string]$Value, $IconPattern)
    if (-not $match.Success) {
        Write-Host ("[FAIL] {0}  Icon={1}  不是引号格式（老版本写法，路径含空格时 Explorer 解析失败、图标丢失）" -f $KeyPath, $Value) -ForegroundColor Red
        $script:Failed++
        return
    }
    $target = $match.Groups[1].Value
    $index = $match.Groups[2].Value
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
        Write-Host ("[FAIL] {0}  Icon={1}  指向的文件不存在: {2}" -f $KeyPath, $Value, $target) -ForegroundColor Red
        $script:Failed++
        return
    }
    Write-Host ("[OK]   {0}  Icon={1}  （目标文件存在，索引 {2}）" -f $KeyPath, $Value, $index) -ForegroundColor Green
}

function Check-Key {
    param([string]$KeyPath)
    $key = Get-Item -LiteralPath $KeyPath -ErrorAction SilentlyContinue
    if (-not $key) { return }
    if ($key.GetValueNames() -contains 'Icon') {
        Test-IconValue -KeyPath $KeyPath -Value $key.GetValue('Icon', $null)
    }
    else {
        Write-Host ("[WARN] {0}  键存在但没有 Icon 值" -f $KeyPath) -ForegroundColor Yellow
    }
    foreach ($child in $key.GetSubKeyNames()) {
        Check-Key -KeyPath (Join-Path $KeyPath $child)
    }
}

Write-Host ("正在校验 {0} 下的桌面抽屉右键菜单键..." -f $Root)
$found = $false
foreach ($name in $Names) {
    $keyPath = Join-Path $Root $name
    if (Test-Path -LiteralPath $keyPath) {
        $found = $true
        Check-Key -KeyPath $keyPath
    }
}

if (-not $found) {
    Write-Host '未找到桌面抽屉的右键菜单键：可能未开启“添加到右键菜单”，或新版应用尚未运行过（运行后会按新格式写入）。' -ForegroundColor Yellow
    exit 0
}

Write-Host ''
if ($script:Failed -gt 0) {
    Write-Host ("校验失败：{0}/{1} 个 Icon 值不符合要求。请重新启动桌面抽屉，应用会自动按新格式重写注册表。" -f $script:Failed, $script:Checked) -ForegroundColor Red
    exit 1
}
Write-Host ("校验通过：{0} 个 Icon 值全部为引号格式且目标文件存在。" -f $script:Checked) -ForegroundColor Green
exit 0
