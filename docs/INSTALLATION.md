# Installation Guide — Android XYD

## System Requirements
- **OS**: Windows 11 x64
- **CPU**: x86_64 with Intel VT-x or AMD SVM enabled in BIOS/UEFI
- **Virtualization**: Windows Hypervisor Platform (WHPX) enabled in Windows Features

## Installing
Run `Android-XYD-Setup-x64.msi` (or `Android-XYD-Setup-x64.exe`). The installer places binaries under `C:\Program Files\Android XYD\` and creates Start Menu and Desktop shortcuts using the official Android XYD icon.

## Data Locations
- **Application Logs, Config & Database (`AndroidXYD.db`)**: `%LOCALAPPDATA%\Android XYD\`
- **Managed SDK & System Images**: `%PROGRAMDATA%\Android XYD\SDK\` (configurable in Settings)
- **Virtual Devices & Shared Folders**: `%USERPROFILE%\Android XYD\` (configurable in Settings)
