# 生成微软应用商店用的 MSIX：把 dist\SubtitleStudio 的完整载荷打进包，附上清单与图标。
# 用法：powershell -File make-msix.ps1            生成未签名 MSIX（提交商店用）
#       powershell -File make-msix.ps1 -Pfxcert a.pfx -PfxPassword pwd   额外自签名（本机侧载测试）
param(
    [string]$Payload = "",
    [string]$OutDir = "",
    [string]$MakeAppx = "",
    [string]$Pfxcert = "",
    [string]$PfxPassword = ""
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (-not $Payload) { $Payload = Join-Path $root "..\dist\SubtitleStudio" }
if (-not $OutDir) { $OutDir = Join-Path $root "..\dist" }
if (-not $MakeAppx) { $MakeAppx = Join-Path $root "..\tools\sdkbt\x64\makeappx.exe" }

$payload = (Resolve-Path $Payload).Path
$outDir = (Resolve-Path $OutDir).Path
$stage = Join-Path $outDir "msix-stage"
$version = ([xml](Get-Content (Join-Path $root "AppxManifest.xml") -Raw -Encoding UTF8)).Package.Identity.Version
Write-Host "payload : $payload"
Write-Host "version : $version"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $payload "*") $stage -Recurse -Force
Copy-Item (Join-Path $root "AppxManifest.xml") $stage -Force
Copy-Item (Join-Path $root "Assets") $stage -Recurse -Force
$privacy = Join-Path $root "..\PRIVACY.txt"
if (Test-Path $privacy) { Copy-Item $privacy $stage -Force }

$target = Join-Path $outDir ("SubtitleStudio_{0}_x64.msix" -f $version)
& $MakeAppx pack /d $stage /p $target /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed with exit code $LASTEXITCODE" }
$mb = ((Get-Item $target).Length / 1MB).ToString("0.0")
Write-Host "packed  : $target  ${mb} MB"

if ($Pfxcert) {
    $signtool = Join-Path (Split-Path $MakeAppx) "signtool.exe"
    & $signtool sign /fd SHA256 /a /f $Pfxcert /p $PfxPassword $target
    if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }
    Write-Host "signed  : $target"
}
Write-Host "done."
