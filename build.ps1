# 发布脚本
#
#   .\build.ps1                 框架依赖发布（体积小；目标电脑需要安装 .NET 10 Desktop Runtime）
#   .\build.ps1 -SelfContained  自包含单文件发布（免安装运行时，体积大一些）
#
param(
    [string]$Output = 'publish',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root
try {
    if ($SelfContained) {
        dotnet publish -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
            -o $Output
    }
    else {
        dotnet publish -c Release --self-contained false -o $Output
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出代码 $LASTEXITCODE）" }

    $target = (Resolve-Path $Output).Path
    Write-Host ''
    Write-Host "已发布到：$target" -ForegroundColor Green
    Write-Host "运行：    $target\DeskDrawer.exe"
    if (-not $SelfContained) {
        Write-Host '框架依赖模式：目标电脑需要安装 .NET 10 Desktop Runtime（https://dotnet.microsoft.com/download/dotnet/10.0）。'
        Write-Host '想要免安装运行时的版本，请用 .\build.ps1 -SelfContained'
    }
}
finally {
    Pop-Location
}
