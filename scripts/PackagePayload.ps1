param(
    [string]$SdkSource = "X:\NaroLibSpace\AndroidSDK\Sdk",
    [string]$PayloadOutput = "$PSScriptRoot\..\payload",
    [string]$ManifestOutput = "$PSScriptRoot\..\installer\PayloadManifest\payload-manifest.json",
    [string]$LicenseOutput = "$PSScriptRoot\..\installer\LicenseNotices\LICENSE-NOTICES.txt"
)

$ErrorActionPreference = "Stop"

$components = @(
    @{ Name = "emulator"; Source = (Join-Path $SdkSource "emulator"); Dest = (Join-Path $PayloadOutput "emulator") },
    @{ Name = "platform-tools"; Source = (Join-Path $SdkSource "platform-tools"); Dest = (Join-Path $PayloadOutput "platform-tools") },
    @{ Name = "cmdline-tools"; Source = (Join-Path $SdkSource "cmdline-tools"); Dest = (Join-Path $PayloadOutput "command-line-tools") },
    @{ Name = "platforms-android-37"; Source = (Join-Path $SdkSource "platforms\android-37.0"); Dest = (Join-Path $PayloadOutput "platforms\android-37.0") },
    @{ Name = "system-image-android-37"; Source = (Join-Path $SdkSource "system-images\android-37.0\default\x86_64"); Dest = (Join-Path $PayloadOutput "system-images\android-37.0\default\x86_64") }
)

New-Item -ItemType Directory -Force -Path (Split-Path $ManifestOutput), (Split-Path $LicenseOutput) | Out-Null

$manifestEntries = @()
$licenseSections = New-Object System.Text.StringBuilder
[void]$licenseSections.AppendLine("ANDROID XYD — THIRD-PARTY COMPONENT LICENSE NOTICES")
[void]$licenseSections.AppendLine("Generated: $(Get-Date -Format 'O')")
[void]$licenseSections.AppendLine("=" * 72)

foreach ($comp in $components) {
    if (-not (Test-Path $comp.Source)) {
        throw "Required SDK component missing at $($comp.Source)"
    }

    Write-Output "Staging $($comp.Name)..."
    New-Item -ItemType Directory -Force -Path $comp.Dest | Out-Null
    $null = robocopy $comp.Source $comp.Dest /MIR /NFL /NDL /NJH /NJS /NC /NS /NP
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed for $($comp.Name) with exit code $LASTEXITCODE"
    }

    $noticeFile = Get-ChildItem $comp.Dest -Filter "NOTICE.txt" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($noticeFile) {
        [void]$licenseSections.AppendLine("`n--- $($comp.Name) (NOTICE.txt) ---")
        [void]$licenseSections.AppendLine((Get-Content $noticeFile.FullName -Raw | Select-Object -First 1))
    }

    $files = Get-ChildItem $comp.Dest -File -Recurse
    foreach ($f in $files) {
        $rel = [System.IO.Path]::GetRelativePath($PayloadOutput, $f.FullName)
        $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash
        $manifestEntries += [PSCustomObject]@{
            component = $comp.Name
            relativePath = $rel
            sizeBytes = $f.Length
            sha256 = $hash
        }
    }
}

$manifest = [PSCustomObject]@{
    product = "Android XYD"
    generatedUtc = (Get-Date).ToUniversalTime().ToString("O")
    fileCount = $manifestEntries.Count
    files = $manifestEntries
}

$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $ManifestOutput -Encoding UTF8
$licenseSections.ToString() | Set-Content -Path $LicenseOutput -Encoding UTF8
Write-Output "Packaged $($manifestEntries.Count) files into $PayloadOutput"
