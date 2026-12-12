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

& $dotnet test "$repoRoot\tests\UnitTests\UnitTests.csproj" --configuration $Configuration -p:Platform=x64 --verbosity normal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
