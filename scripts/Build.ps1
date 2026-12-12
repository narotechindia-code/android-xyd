param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = if (Test-Path "X:\NaroLibSpace\dotnet\dotnet.exe") { "X:\NaroLibSpace\dotnet\dotnet.exe" } else { "dotnet" }

if (Test-Path "X:\NaroLibSpace\nuget") {
    $env:NUGET_PACKAGES = "X:\NaroLibSpace\nuget"
}

& $dotnet restore "$repoRoot\AndroidXYD.sln"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $dotnet build "$repoRoot\AndroidXYD.sln" --configuration $Configuration -p:Platform=x64 --no-restore
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
