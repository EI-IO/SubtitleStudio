# 下载 Vulkan 版 whisper 原生库到 tools\whisper\vulkan\runtimes\vulkan\win-x64
#
# Whisper.net 把各后端的原生库分别打在独立的 NuGet 包里，这里只取 Vulkan：
#   Whisper.net.Runtime.Vulkan
# Vulkan 一套原生库同时支持 NVIDIA / AMD / Intel，体积也比 CUDA 小得多。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools\fetch-whisper-gpu.ps1
#   powershell -ExecutionPolicy Bypass -File tools\fetch-whisper-gpu.ps1 -Version 1.9.1

param(
    [string]$Version = '1.9.1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $root 'whisper\vulkan\runtimes\vulkan\win-x64'

$id = 'Whisper.net.Runtime.Vulkan'
$url = "https://api.nuget.org/v3-flatcontainer/$($id.ToLower())/$Version/$($id.ToLower()).$Version.nupkg"
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "$id.$Version.nupkg"
$zip = Join-Path ([System.IO.Path]::GetTempPath()) "$id.$Version.zip"

Write-Host "下载 $id $Version ..."
Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing
Copy-Item $tmp $zip -Force

if (Test-Path $target) { Remove-Item $target -Recurse -Force }
New-Item -ItemType Directory -Force -Path $target | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        if (-not $entry.Name.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)) { continue }
        # 只要 Windows 的产物：包里还带 linux / mac / android 的原生库
        if ($entry.FullName -match '(linux|osx|macos|android|ios|maccatalyst|tvos)') { continue }

        $dest = Join-Path $target $entry.Name
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
    }
} finally {
    $archive.Dispose()
}

Remove-Item $tmp, $zip -Force -ErrorAction SilentlyContinue

$count = @(Get-ChildItem $target -File).Count
Write-Host ("  -> {0}（{1} 个 dll）" -f $target, $count)
Write-Host ''
Write-Host '完成。重新运行 publish.ps1 就会把 Vulkan 原生库打进发布包；'
Write-Host '直接运行源码版的话，把 tools\whisper\vulkan 整个复制到 bin\...\whisper\vulkan 也一样生效。'
