param(
    [string]$Version = "0.1.0",
    [switch]$IncludeOfflinePayload
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $repoRoot "releases\$Version"
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

& (Join-Path $PSScriptRoot "Build.ps1") -Configuration Release
& (Join-Path $PSScriptRoot "RunTests.ps1") -Configuration Release
& (Join-Path $PSScriptRoot "BuildInstaller.ps1") -Version $Version -IncludeOfflinePayload:$IncludeOfflinePayload

$manifest = [PSCustomObject]@{
    product = "Android XYD"
    version = $Version
    channel = "Android XYD Stable"
    platform = "win-x64"
    releasedUtc = (Get-Date).ToUniversalTime().ToString("O")
}
$manifest | ConvertTo-Json -Depth 3 | Set-Content -Path (Join-Path $releaseDir "release-manifest.json") -Encoding UTF8

$sbom = [PSCustomObject]@{
    bomFormat = "CycloneDX"
    specVersion = "1.5"
    version = 1
    metadata = @{
        component = @{
            name = "Android XYD"
            version = $Version
            type = "application"
        }
    }
}
$sbom | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $releaseDir "SBOM.json") -Encoding UTF8

$notes = @"
# Android XYD v$Version

## Highlights
- Standalone Android Development Emulator for Windows 11 x64
- WHPX hardware acceleration with Android 17 (API 37) AOSP baseline
- Integrated Device Manager, File Transfer, APK Manager, Clipboard Sync, and Developer Tools
"@
$notes | Set-Content -Path (Join-Path $releaseDir "RELEASE-NOTES.md") -Encoding UTF8
Write-Output "Release artifacts generated in $releaseDir"
