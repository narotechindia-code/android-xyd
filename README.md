# Android XYD

**Android XYD** is a standalone Android Development Emulator for Windows 11 x64, built with .NET 10 LTS, WPF (MVVM), the official Android Emulator (QEMU2), and Windows Hypervisor Platform (WHPX).

## Features
- **Zero Android Studio Dependency**: Manages its own Android SDK, ADB, Emulator Engine, and AOSP system images.
- **WHPX Hardware Acceleration**: Supports Intel VT-x and AMD SVM x64 processors via Windows Hypervisor Platform.
- **Device Manager**: Create, clone, configure, start, stop, and delete isolated Android Virtual Devices (AVDs).
- **File Transfer & Shared Folders**: ADB push/pull with non-overwriting exports, retry logic, and SQLite transfer history.
- **APK Manager**: Install, list, and uninstall `.apk` packages directly.
- **Developer Tools**: ADB shell runner, screenshot capture, GPS coordinate simulation, and AVD snapshot management.
- **Bidirectional Clipboard**: Host-guest clipboard synchronization with SHA-256 loop prevention (never logged).

## Requirements
- Windows 11 64-bit (x64)
- CPU virtualization enabled in BIOS/UEFI (Intel VT-x or AMD SVM)
- Windows Hypervisor Platform (WHPX) enabled

## Quick Build & Test
```powershell
.\scripts\Build.ps1 -Configuration Release
.\scripts\RunTests.ps1 -Configuration Release
```
