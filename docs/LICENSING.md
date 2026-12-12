# Licensing & Third-Party Notices — Android XYD

## Bundled Components
- **Android XYD Desktop Application**: .NET 10 LTS, WPF, CommunityToolkit.Mvvm (MIT), Microsoft.Data.Sqlite (MIT), Microsoft.Extensions.Hosting (MIT).
- **Android Emulator (QEMU2)**: Licensed under GPLv2 / Apache-2.0 (`NOTICE.txt` aggregated by `PackagePayload.ps1`).
- **Android SDK Platform-Tools & Command-line Tools**: Android SDK License.
- **Android 17 (API 37) AOSP Default x86_64 System Image**: AOSP (`system-images;android-37.0;default;x86_64`). Proprietary Google Play / GMS packages are intentionally excluded.

## Generating Notice Bundle
Run `scripts/PackagePayload.ps1` to aggregate `NOTICE.txt` files into `installer/LicenseNotices/LICENSE-NOTICES.txt`.
