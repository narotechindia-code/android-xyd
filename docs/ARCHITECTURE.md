# Android XYD — Architecture

## 1. Overview

**Android XYD** is a standalone Android development emulator for Windows 11 x64. It bundles and manages its own Android Emulator engine, Android SDK command-line tools, Platform-Tools (ADB), and AOSP system images without requiring Android Studio or a global `ANDROID_HOME` installation.

## 2. Technology Stack

- **Desktop Application**: C#, .NET 10 LTS, WPF, MVVM (`CommunityToolkit.Mvvm`), Dependency Injection (`Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Logging`, `Microsoft.Extensions.Configuration`).
- **Emulator Engine**: Official Android Emulator (QEMU2) accelerated via Windows Hypervisor Platform (WHPX) for Intel VT-x and AMD SVM x64 processors.
- **Guest Integration**: Kotlin Android service/app + AOSP platform integration where privileged functionality is required, communicating over ADB.
- **Persistence**: SQLite (`AndroidXYD.db`) for device metadata, transfer history, and preferences; JSON for device configurations and component manifests; structured file logging.
- **Installer & Updates**: Offline x64 Windows installer (`Android-XYD-Setup-x64.exe`), SHA-256 payload manifests, GitHub Releases auto-updater.

## 3. Repository & Module Structure

```text
Android XYD/
├── src/
│   ├── DesktopApp/            # WPF UI, Views, ViewModels, Themes, Branding Assets
│   ├── ApplicationCore/       # DI composition root, lifecycle, coordination
│   ├── SharedContracts/       # Domain models, interfaces, DTOs, constants
│   ├── EmulatorEngine/        # Emulator binary detection, launch, health, args
│   ├── DeviceManager/         # AVD creation, cloning, deletion, hardware profiles
│   ├── SDKManager/            # Bundled SDK validation, manifests, repair
│   ├── ADBService/            # ADB server lifecycle, shell, install/uninstall, logcat
│   ├── ClipboardService/      # Bidirectional host-guest clipboard sync
│   ├── FileTransferService/   # ADB push/pull, drag-drop, shared folder sync
│   ├── ConfigurationService/  # App settings, migrations, import/export
│   ├── SnapshotService/       # AVD snapshot create/list/restore/delete
│   ├── UpdateService/         # GitHub Releases check, SHA-256 verification, rollback
│   └── DiagnosticService/     # WHPX/VT-x/SVM diagnostics, structured log export
├── guest/
│   ├── AndroidIntegration/    # Kotlin guest companion app/service
│   └── AOSPIntegration/       # Privileged AOSP integration components
├── installer/                 # WiX / offline installer & payload manifests
├── payload/                   # Staged offline SDK/emulator/system-image payload
├── Assets/                    # Official Android XYD logo & centralized branding assets
├── tests/                     # UnitTests, IntegrationTests, EmulatorTests, etc.
├── scripts/                   # Build, packaging, verification, and release scripts
└── docs/                      # Architecture, build, installation, release, licensing docs
```

## 4. Module Responsibilities & Data Flow

1. **DesktopApp -> ApplicationCore**: `App.xaml.cs` boots an `IHost` configured in `ApplicationCore`. ViewModels depend on `SharedContracts` service interfaces rather than concrete implementations.
2. **SDKManager & DiagnosticService**: On startup, `SDKManager` resolves the application-managed SDK directory (`%PROGRAMDATA%\AndroidXYD\SDK` or user-configured path) and validates component manifests. `DiagnosticService` checks Windows 11 x64, CPU virtualization, and WHPX (`WinHvPlatform.dll`).
3. **DeviceManager & EmulatorEngine**: `DeviceManager` manages AVD configurations under `%USERPROFILE%\AndroidXYD\Devices` and metadata in `AndroidXYD.db`. `EmulatorEngine` probes the bundled `emulator.exe` capabilities before constructing launch arguments and monitors the running QEMU process.
4. **ADBService, FileTransferService, ClipboardService**: Once `EmulatorEngine` reports a running instance, `ADBService` tracks the emulator serial, manages APK installation, logcat streaming, and delegates file push/pull and clipboard synchronization without exposing ADB to external networks or logging clipboard contents.

## 5. Application Data Separation

- **Application Binaries**: `%PROGRAMFILES%\Android XYD\`
- **Managed SDK / Emulator / System Images**: `%PROGRAMDATA%\Android XYD\` (configurable)
- **User Devices / Shared / Backups / Exports**: `%USERPROFILE%\Android XYD\` (configurable)
- **Logs / Cache / Config / Database (`AndroidXYD.db`)**: `%LOCALAPPDATA%\Android XYD\`
