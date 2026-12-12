# Troubleshooting — Android XYD

## WHPX Not Available
- Ensure **Windows Hypervisor Platform** is enabled in **Turn Windows features on or off**.
- Verify Intel VT-x / AMD SVM is enabled in BIOS/UEFI.
- Run `emulator.exe -accel-check` to confirm WHPX status.

## Emulator Fails to Boot
- Check `%LOCALAPPDATA%\Android XYD\Logs\` for structured diagnostic logs.
- Verify the AVD `config.ini` includes `hw.cpu.arch=x86_64`.

## ADB Device Offline
- Click **Refresh Status** in Android XYD or restart the device from the **Devices** page.
