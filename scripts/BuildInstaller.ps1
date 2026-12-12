param(
    [string]$Version = "0.1.0",
    [switch]$IncludeOfflinePayload
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = if (Test-Path "X:\NaroLibSpace\dotnet\dotnet.exe") { "X:\NaroLibSpace\dotnet\dotnet.exe" } else { "dotnet" }
$makensis = if (Test-Path "X:\NaroLibSpace\NSIS\nsis-3.10\makensis.exe") { "X:\NaroLibSpace\NSIS\nsis-3.10\makensis.exe" } else { "makensis.exe" }

if (Test-Path "X:\NaroLibSpace\nuget") {
    $env:NUGET_PACKAGES = "X:\NaroLibSpace\nuget"
}

$publishDir = Join-Path $repoRoot "publish\win-x64"
$releaseDir = Join-Path $repoRoot "releases\$Version"
New-Item -ItemType Directory -Force -Path $publishDir, $releaseDir | Out-Null

Write-Output "Publishing Android XYD v$Version (win-x64 self-contained)..."
& $dotnet publish (Join-Path $repoRoot "src\DesktopApp\DesktopApp.csproj") `
    -c Release -r win-x64 --self-contained true -p:Platform=x64 -o $publishDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$nsiArgs = @(
    "/DPRODUCT_VERSION=$Version",
    "/DREPO_ROOT=$repoRoot",
    "/DPUBLISH_DIR=$publishDir"
)

if ($IncludeOfflinePayload) {
    & (Join-Path $PSScriptRoot "PackagePayload.ps1")
    & (Join-Path $PSScriptRoot "VerifyPayload.ps1")
    $payloadDir = Join-Path $repoRoot "payload"
    $nsiArgs += "/DINCLUDE_PAYLOAD=1"
    $nsiArgs += "/DPAYLOAD_DIR=$payloadDir"
}

$exeOut = Join-Path $releaseDir "Android-XYD-Setup-x64.exe"
$nsiArgs += "/DOUT_FILE=$exeOut"
$nsiArgs += (Join-Path $repoRoot "installer\NSIS\AndroidXYD.nsi")

Write-Output "Building custom NSIS installer: $exeOut"
& $makensis @nsiArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$hash = (Get-FileHash -Path $exeOut -Algorithm SHA256).Hash
"$hash  Android-XYD-Setup-x64.exe" | Set-Content -Path (Join-Path $releaseDir "checksums.txt") -Encoding UTF8
Write-Output "Custom Setup built successfully: $exeOut"
