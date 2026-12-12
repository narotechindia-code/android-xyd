param(
    [string]$PayloadRoot = "$PSScriptRoot\..\payload",
    [string]$ManifestPath = "$PSScriptRoot\..\installer\PayloadManifest\payload-manifest.json"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $ManifestPath)) {
    throw "Payload manifest not found: $ManifestPath"
}

$manifest = Get-Content $ManifestPath -Raw | ConvertFrom-Json
$failures = 0

foreach ($entry in $manifest.files) {
    $fullPath = Join-Path $PayloadRoot $entry.relativePath
    if (-not (Test-Path $fullPath)) {
        Write-Error "MISSING: $($entry.relativePath)"
        $failures++
        continue
    }

    $actualHash = (Get-FileHash -Path $fullPath -Algorithm SHA256).Hash
    if ($actualHash -ne $entry.sha256) {
        Write-Error "CORRUPTED: $($entry.relativePath) (expected $($entry.sha256), got $actualHash)"
        $failures++
    }
}

if ($failures -gt 0) {
    throw "Payload verification failed with $failures error(s)."
}

Write-Output "Verified $($manifest.fileCount) payload files (SHA-256 OK)."
