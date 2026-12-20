# 打包成可直接双击运行的目录：dist\SubtitleStudio\
#   full（默认）：自包含，目标机不需要装 .NET
#   -Mode slim：框架依赖，需要目标机装 .NET 10 Desktop Runtime
#   两种模式都附带 ffmpeg；加 -Zip 额外压一个带版本号的 zip（dist\SubtitleStudio-<Mode>-<版本>.zip）；
#   加 -NoModel 不打包模型（首次运行在「设置 → 本地模型」里下载）
#
# 运行前需要把 ffmpeg 放到 tools\ffmpeg\bin\（ffmpeg.exe + ffprobe.exe + 依赖 dll）。

param(
    [ValidateSet('full', 'slim')] [string]$Mode = 'full',
    [switch]$Zip,
    [switch]$NoModel
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $root
$tools = Join-Path $repo '.tools'

# 版本号只维护 src\Directory.Build.props 一处，zip 文件名跟着走（与 installer.ps1 一致）
$props = Get-Content (Join-Path $root 'src\Directory.Build.props') -Raw
if ($props -notmatch '<Version>([^<]+)</Version>') {
    throw '没在 src\Directory.Build.props 里找到 <Version>'
}
$version = $Matches[1].Trim()

$dotnet = 'dotnet'
$restoreSource = @()

if (Test-Path $tools) {
    $localSdk = Join-Path $tools 'dotnet'
    $localFeed = Join-Path $tools 'nuget-local'

    $tempRoot = Join-Path $tools 'tmp'
    New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
    $env:TMP = (Resolve-Path $tempRoot).Path
    $env:TEMP = $env:TMP

    $env:NUGET_PACKAGES = Join-Path $tools 'nuget-packages'
    foreach ($pair in @(@('DOTNET_CLI_HOME', 'clihome'), @('APPDATA', 'appdata\Roaming'), @('LOCALAPPDATA', 'appdata\Local'))) {
        $dir = Join-Path $tools $pair[1]
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Set-Item -Path ('env:' + $pair[0]) -Value $dir
    }

    if (Test-Path (Join-Path $localSdk 'dotnet.exe')) {
        $env:DOTNET_ROOT = $localSdk
        $env:PATH = "$localSdk;$env:PATH"
        $dotnet = Join-Path $localSdk 'dotnet.exe'
    }

    if (Test-Path $localFeed) {
        $restoreSource = @('--source', $localFeed)
    }
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$app = Join-Path $root 'src\SubtitleStudio.App\SubtitleStudio.App.csproj'
$cli = Join-Path $root 'src\SubtitleStudio.Cli\SubtitleStudio.Cli.csproj'
$dist = Join-Path $root ('dist\SubtitleStudio' + $(if ($Mode -eq 'slim') { '-slim' } else { '' }))

# Compress-Archive 在 Windows PowerShell 5.1 下会写成反斜杠条目名，
# Linux/macOS 解压会得到带 \ 的文件名；这里统一手写正斜杠。
function New-Zip([string]$sourceDir, [string]$zipPath) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $base = (Resolve-Path $sourceDir).Path.TrimEnd('\')
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Get-ChildItem -LiteralPath $base -Recurse -File -Force | ForEach-Object {
            $rel = $_.FullName.Substring($base.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $_.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
}

if (Test-Path $dist) {
    # AI 工具的沙箱（Codex/DSH）会在工作区文件上留下拒绝型 ACE，偶尔有个文件删不掉
    # （Access denied / The handle is invalid）。删不动就把整个目录改名让路，
    # 改名只需要父目录权限，新产物照常生成，旧目录留给用户或人工清理。
    try {
        Remove-Item -Recurse -Force $dist -ErrorAction Stop
    } catch {
        $aside = "$dist-old-$(Get-Date -Format 'HHmmss')"
        Write-Warning "旧发布目录删不掉（$($_.Exception.Message)），改名让路：$aside"
        Move-Item -LiteralPath $dist -Destination $aside -Force
    }
}

$selfContained = ($Mode -eq 'full')
$ridArgs = @('-r', 'win-x64')

foreach ($proj in @($app, $cli)) {
    Write-Host "`n=== publish $(Split-Path -Leaf $proj)  ($Mode)"
    & $dotnet restore $proj @restoreSource @ridArgs
    if ($LASTEXITCODE -ne 0) { throw "restore failed: $proj" }

    & $dotnet publish $proj --no-restore -c Release @ridArgs --self-contained $selfContained `
        -p:DebugType=none -p:IncludeNativeLibrariesForSelfExtract=false -o $dist
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $proj" }
}

# 运行时资源：ffmpeg 与模型，让装好的目录开箱即用。
$ffmpegBin = Join-Path $root 'tools\ffmpeg\bin'
if (Test-Path $ffmpegBin) {
    $toolsDst = Join-Path $dist 'tools\ffmpeg\bin'
    New-Item -ItemType Directory -Force -Path $toolsDst | Out-Null
    Copy-Item (Join-Path $ffmpegBin '*') $toolsDst -Force
    # ffplay 是 ffmpeg 自带的播放器，程序用不到，但它有 200 多 MB，别塞进包里
    Get-ChildItem $toolsDst -File -Filter 'ffplay*' -ErrorAction SilentlyContinue | Remove-Item -Force
} else {
    Write-Warning "没找到 tools\ffmpeg\bin，发布目录里不带 ffmpeg，运行前需要自己放进去。"
}

# GPU 版 whisper 原生库不再随包分发（体积考虑）：第一次勾选「GPU 加速」时由应用按需下载，
# 多个镜像自动降级。想离线预置的话，把原生库放进用户目录 %LOCALAPPDATA%\SubtitleStudio\whisper\vulkan\runtimes\vulkan\win-x64。

$modelsSrc = Join-Path $root 'models'
if (-not $NoModel -and (Test-Path $modelsSrc)) {
    $modelsDst = Join-Path $dist 'models'
    New-Item -ItemType Directory -Force -Path $modelsDst | Out-Null
    Get-ChildItem $modelsSrc -Filter 'ggml-*.bin' -File -ErrorAction SilentlyContinue |
        ForEach-Object { Copy-Item $_.FullName $modelsDst -Force }
}

# README 只随源码包分发，运行包与安装程序不带

# 运行期产生的用户数据不能跟着发布：安全软件拦用户目录时程序会退到这里存设置
$runtimeConfig = Join-Path $dist 'config'
if (Test-Path $runtimeConfig) {
    Write-Host "清理发布目录里的用户配置：$runtimeConfig"
    Remove-Item $runtimeConfig -Recurse -Force
}
Get-ChildItem $dist -File -Filter '*.log' -ErrorAction SilentlyContinue | Remove-Item -Force

# 只留 Windows 原生库：NuGet 包里带了 linux/macos/wasm 各平台产物，删掉能省 100MB 左右
$runtimes = Join-Path $dist 'runtimes'
if (Test-Path $runtimes) {
    Get-ChildItem $runtimes -Directory |
        Where-Object { $_.Name -ne 'win-x64' } |
        ForEach-Object { Remove-Item $_.FullName -Recurse -Force }
}

# 调试期才用得上的东西，发布版删掉；
# 另外 win-x64 用不到其他平台的 Avalonia 后端（Linux/macOS）和设计器远程协议。
# Avalonia.Metal.dll 必须保留：Avalonia.Skia.dll 在 Windows 上也引用它，
# 删了窗口只剩标题栏、客户区不再重绘，看起来像“窗口变透明”。
foreach ($junk in @('createdump.exe', 'Microsoft.DiaSymReader.Native.amd64.dll', '*.pdb', '*.lib', '*.exp',
                    'Avalonia.X11.dll', 'Avalonia.FreeDesktop.dll', 'Avalonia.Native.dll',
                    'Avalonia.DesignerSupport.dll', 'Avalonia.Remote.Protocol.dll', 'ggml-metal.metal')) {
    Get-ChildItem $dist -Recurse -File -Filter $junk -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue }
}

# AI 工具（Codex/DSH）的 elevated 沙箱会把 Low Mandatory Level 完整性标签打进
# 工作区内的所有文件。带 Low 标签的安装包双击时，Windows 拒绝其写 Temp
# （「无法创建目录 is-xxx.tmp 错误 5」）；管理员运行绕过 ACL 所以能装。
# 这里把发布产物里的可执行文件统一抬到 Medium 标签，保证双击可安装。
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
Get-ChildItem $dist -Recurse -File -Include *.exe | ForEach-Object {
    # 沙箱留下的拒绝型 ACE 偶尔让 icacls 拿不到写 DAC 的权限；失败就跳过，不影响打包
    & icacls $_.FullName /setintegritylevel Medium /q 2>&1 | Out-Null
}
$ErrorActionPreference = $prevEap

$size = (Get-ChildItem $dist -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("`nOK -> {0}  ({1:0.0} MB, {2} 个文件)" -f $dist, ($size / 1MB), (Get-ChildItem $dist -Recurse -File).Count)

if ($Zip) {
    $zipPath = Join-Path $root ("dist\SubtitleStudio-{0}-{1}.zip" -f $Mode, $version)
    Write-Host "压缩中 ..."
    New-Zip $dist $zipPath
    Write-Host ("ZIP -> {0}  ({1:0.0} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
}

if ($selfContained) {
    Write-Host "双击 dist\SubtitleStudio\SubtitleStudio.exe 即可运行（自包含，无需安装 .NET）"
} else {
    Write-Host "slim 版需要目标机装 .NET 10 Desktop Runtime：https://dotnet.microsoft.com/download/dotnet/10.0"
}
