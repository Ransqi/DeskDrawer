# 发布脚本
#
#   .\build.ps1                 框架依赖发布（体积小；目标电脑需要安装 .NET 10 Desktop Runtime）
#   .\build.ps1 -SelfContained  自包含单文件发布（免安装运行时，体积大一些）
#   .\build.ps1 -Installer      自包含发布 + 打出便携版和 NSIS 安装包到 dist\
#
#   注意：不带参数的发布默认输出到 publish\ 根目录；如果那里还留着正在运行的旧版本
#   （文件被进程锁住），发布会失败——发布前先退出正在运行的旧版本，或改用 -Installer
#   （输出到 publish\self-contained\，不会被锁）。
#
param(
    [string]$Output = 'publish',
    [switch]$SelfContained,
    [switch]$Installer,
    # NSIS 的 makensis.exe 位置；不存在时脚本会自动下载 NSIS 3.10 并解压
    [string]$NsisPath = (Join-Path $env:LOCALAPPDATA 'DesktopFolders-build\nsis-3.10\nsis-3.10\makensis.exe')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root

# 下载并解压 NSIS 3.10（zip 只下载一次；解压到全新的空目录，makensis 用绝对路径调用）
function Get-Nsis {
    $buildDir = Join-Path $env:LOCALAPPDATA 'DesktopFolders-build'
    $zip = Join-Path $buildDir 'nsis-3.10.zip'
    # 已存在的文件也要校验：SourceForge 有时会下载回一个 HTML 跳转页
    if (Test-Path $zip) {
        $bytes = [IO.File]::ReadAllBytes($zip)
        if ($bytes.Length -le 4 -or $bytes[0] -ne 0x50 -or $bytes[1] -ne 0x4B) { Remove-Item $zip -Force }
    }
    if (-not (Test-Path $zip)) {
        # SourceForge 的下载链接可能返回镜像跳转页，多试几个直连地址，下载后校验 PK 头
        $urls = @(
            'https://master.dl.sourceforge.net/project/nsis/NSIS%203/3.10/nsis-3.10.zip?viasf=1',
            'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.10/nsis-3.10.zip?download',
            'https://prdownloads.sourceforge.net/nsis/nsis-3.10.zip'
        )
        New-Item -ItemType Directory -Force -Path $buildDir | Out-Null
        $ok = $false
        foreach ($url in $urls) {
            try {
                Write-Host "下载 NSIS 3.10：$url"
                Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing -UserAgent 'Mozilla/5.0'
                $bytes = [IO.File]::ReadAllBytes($zip)
                if ($bytes.Length -gt 4 -and $bytes[0] -eq 0x50 -and $bytes[1] -eq 0x4B) { $ok = $true; break }
                Write-Host "下载到的不是 zip（$([Math]::Round($bytes.Length / 1KB)) KB），换下一个地址"
                Remove-Item $zip -Force
            }
            catch {
                Write-Host "下载失败：$($_.Exception.Message)"
                if (Test-Path $zip) { Remove-Item $zip -Force }
            }
        }
        if (-not $ok) {
            # SourceForge 不可达时改走 NuGet（官方二进制的打包版，版本 3.13，编译同样的脚本）
            Write-Host '改从 NuGet 下载 NSIS-Tool 包（官方 NSIS 二进制打包）'
            try {
                $nupkg = Join-Path $buildDir 'nsis-tool.nupkg'
                Invoke-WebRequest -Uri 'https://www.nuget.org/api/v2/package/NSIS-Tool/3.13.0' -OutFile $nupkg -UseBasicParsing -UserAgent 'Mozilla/5.0' -TimeoutSec 120
                $bytes = [IO.File]::ReadAllBytes($nupkg)
                if ($bytes.Length -le 4 -or $bytes[0] -ne 0x50 -or $bytes[1] -ne 0x4B) { throw '下载到的不是有效的 NuGet 包' }
                # nupkg 就是 zip（Expand-Archive 只认 .zip 扩展名，先复制一份）
                $zipCopy = Join-Path $buildDir 'nsis-tool.zip'
                Copy-Item $nupkg $zipCopy -Force
                $extractDir = Join-Path $buildDir 'nsis-nuget'
                if (Test-Path $extractDir) { Remove-Item $extractDir -Recurse -Force }
                New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
                Expand-Archive -Path $zipCopy -DestinationPath $extractDir -Force
                $candidate = Join-Path $extractDir 'tools\Bin\makensis.exe'
                if (-not (Test-Path $candidate)) { throw "NuGet 包里找不到 makensis.exe（$candidate）" }
                return $candidate
            }
            catch {
                throw "NSIS 下载失败（SourceForge 和 NuGet 都不可达）：$($_.Exception.Message)。可手动下载 nsis-3.10.zip 放到 $zip，或用 -NsisPath 指定已有的 makensis.exe"
            }
        }
    }
    # 解压到全新的空目录（重复构建时清掉旧的）
    $extractDir = Join-Path $buildDir 'nsis-3.10'
    if (Test-Path $extractDir) { Remove-Item $extractDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
    Expand-Archive -Path $zip -DestinationPath $extractDir -Force
    $candidate = Join-Path $extractDir 'nsis-3.10\makensis.exe'
    if (-not (Test-Path $candidate)) { throw "解压后找不到 makensis.exe（$candidate）" }
    return $candidate
}

try {
    if ($Installer) {
        # ---- 1) 自包含单文件发布（输出到 publish\self-contained，避开可能被锁的 publish\ 根目录）----
        $outDir = 'publish\self-contained'
        dotnet publish -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:DebugType=embedded `
            -o $outDir
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出代码 $LASTEXITCODE）" }

        # ---- 2) 读版本号（ProductVersion 可能带 git 哈希后缀，截取主.次.修订）----
        $exe = Join-Path $root (Join-Path $outDir 'DeskDrawer.exe')
        $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        $version = if ($vi.ProductVersion -match '^\d+\.\d+\.\d+') { $Matches[0] }
            elseif ($vi.FileVersion -match '^\d+\.\d+\.\d+') { $Matches[0] }
            else { throw "无法从 $exe 读出版本号（Product=$($vi.ProductVersion) File=$($vi.FileVersion)）" }
        Write-Host "版本号：$version"

        # ---- 3) 便携版复制到 dist\ ----
        $dist = Join-Path $root 'dist'
        New-Item -ItemType Directory -Force -Path $dist | Out-Null
        $portable = Join-Path $dist "DeskDrawer-$version-win-x64.exe"
        Copy-Item $exe $portable -Force

        # ---- 4) 安装包：替换版本号后用 makensis 编译 ----
        $script = Join-Path $root 'installer\DeskDrawer.nsi'
        if (-not (Test-Path $script)) { throw "找不到 NSIS 脚本：$script" }
        # 让脚本里的 APPVERSION 和 csproj 保持一致
        $nsi = [IO.File]::ReadAllText($script)
        $nsi = [regex]::Replace($nsi, '!define APPVERSION "[^"]+"', "!define APPVERSION `"$version`"")
        [IO.File]::WriteAllText($script, $nsi, (New-Object System.Text.UTF8Encoding($true)))

        $makensis = $NsisPath
        if (-not (Test-Path $makensis)) {
            $makensis = Get-Nsis
        }
        Write-Host "makensis：$makensis"
        # 从仓库根运行（脚本的 OutFile/File 用的是仓库根的相对路径），用绝对路径调用 makensis
        & $makensis /INPUTCHARSET UTF8 $script
        if ($LASTEXITCODE -ne 0) { throw "makensis 失败（退出代码 $LASTEXITCODE）" }

        $setup = Join-Path $dist "DeskDrawer-Setup-$version-win-x64.exe"
        foreach ($artifact in $portable, $setup) {
            if (-not (Test-Path $artifact)) { throw "产物没有生成：$artifact" }
            $mb = [Math]::Round((Get-Item $artifact).Length / 1MB, 1)
            Write-Host ("产物：{0}（{1} MB）" -f $artifact, $mb)
        }
        Write-Host ''
        Write-Host '自包含单文件：' (Join-Path $root $outDir)
        return
    }

    if ($SelfContained) {
        dotnet publish -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:DebugType=embedded `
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
        Write-Host '想要免安装运行时的版本，请用 .\build.ps1 -SelfContained 或 .\build.ps1 -Installer'
    }
}
finally {
    Pop-Location
}
