# Build Guide — Android XYD

## Prerequisites
- .NET 10 SDK (x64)
- WiX Toolset v5 (`dotnet tool install --global wix --version 5.0.2`)
- OpenJDK 17 (for Gradle guest integration and Android `sdkmanager`)

## Build Solution
```powershell
.\scripts\Build.ps1 -Configuration Release
```

## Run Unit Tests
```powershell
.\scripts\RunTests.ps1 -Configuration Release
```

## Run Emulator Integration Tests
```powershell
dotnet test tests/EmulatorTests/EmulatorTests.csproj -c Release -p:Platform=x64
```

## Build Windows Installer
```powershell
.\scripts\BuildInstaller.ps1 -Version 0.1.0
```
To include the full offline Android SDK/emulator/system-image payload in `payload/` with SHA-256 verification:
```powershell
.\scripts\BuildInstaller.ps1 -Version 0.1.0 -IncludeOfflinePayload
```
