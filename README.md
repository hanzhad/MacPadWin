# MacPadWin

MacPadWin provides macOS-style trackpad gestures and driver controls for Apple Magic Trackpad on Windows 11 x64.
It combines one lightweight system tray application (`MacPadWin.exe`) with the official Microsoft-signed `vitoplantamura/MagicTrackpad2ForWindows` (`v2.3`) kernel driver inside one installer (`MacPadWin-Setup.exe`).

## Features

- **Single Tray Application**: Runs one `MacPadWin.exe` process with one system tray icon and no external helper utilities.
- **Three-Finger Drag**: Moves windows and selects items with three fingers, using a configurable release delay for finger repositioning and automatic left-button release on exit or lock.
- **Two-Finger Back / Forward Swipe**: Triggers browser navigation (`APPCOMMAND` or `Alt+Left` / `Alt+Right`) in configured apps while locking out vertical scroll and pinch gestures.
- **Smart Zoom (Optional)**: Toggles `Ctrl++` and `Ctrl+0` on two-finger double-tap (`off` by default so Windows two-finger tap right-click remains responsive).
- **Battery & Taptic Control**: Displays trackpad battery percentage in the tray tooltip and configures click strength, silent clicking, and haptic feedback via `AmtPtp` driver interfaces.
- **Bluetooth Sleep Recovery**: Monitors `PowerModes.Resume` and reports or restarts stuck trackpad PnP nodes after sleep.
- **Windows PTP Integration**: Backs up and applies recommended `HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad` settings (natural scroll and disabled OS 3-finger swipes).

## Supported Hardware

- **Apple Magic Trackpad USB-C (`A3120`, `PID_0324`)** over Bluetooth and USB.
- **Apple Magic Trackpad 2 (`A1535`, `PID_0265`)** over Bluetooth and USB.
- **OS**: Windows 11 x64 (uses Microsoft-signed driver binaries without `Test Mode`).

## Repository Layout

- `src\MacPadWin\`: .NET 8 WinForms tray application, Raw Input PTP parser, gesture engines, driver controller, and UI.
- `tests\MacPadWin.Tests\`: xUnit unit tests for HID parsing, gesture state machines, configuration, and driver recovery logic.
- `drivers\AMD64\`: Official signed `AmtPtpDevice.inf`, `amtptpdevice.cat`, `AmtPtpDeviceUsbUm.dll`, and `AmtPtpHidFilter.sys`.
- `scripts\fetch-driver.ps1`: Downloads driver release `v2.3`, verifies SHA-256, and checks Microsoft Authenticode signatures.
- `scripts\build.ps1`: Restores, builds, tests, publishes self-contained `MacPadWin.exe`, and builds `dist\MacPadWin-Setup.exe`.
- `scripts\verify-package.ps1`: Validates signatures, test results, packaged outputs, and clean host state.
- `installer\MacPadWin.iss`: Inno Setup 6 script for `dist\MacPadWin-Setup.exe`.

## Build From Source

Prerequisites:
- .NET 8 SDK (`8.0.x`, targeting `net8.0-windows` x64)
- Inno Setup 6 (`ISCC.exe`, default path `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`)
- Windows 10/11 PowerShell 5.1 or newer

1. Download and verify the signed driver payload (if `drivers\AMD64\` is not already populated):

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\fetch-driver.ps1
   ```

2. Build, test, publish single-file `MacPadWin.exe`, and compile `dist\MacPadWin-Setup.exe`:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
   ```

3. Verify signatures, unit tests, and packaged artifacts:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify-package.ps1
   ```

## Installation

**Warning:** Run `dist\MacPadWin-Setup.exe` with Administrator privileges; it modifies HKLM driver parameters and installs a kernel driver.

1. Run `dist\MacPadWin-Setup.exe`.
2. Select optional tasks:
   - **Apply recommended Windows Precision Touchpad settings** (backs up original `HKCU` values to `%APPDATA%\MacPadWin\ptp-backup.json`).
   - **Start MacPadWin automatically with Windows** (adds `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MacPadWin`).
3. Finish the wizard and launch `MacPadWin` in the system tray.

Notes:
- The installer sets `AllowNonAdminAccess = 1` in `HKLM` for `AmtPtpHidFilter` and `AmtPtpDeviceUsbUm`, installs `AmtPtpDevice.inf` via `pnputil.exe`, and restarts any matching trackpad PnP nodes still bound to `msmouse.inf` or `input.inf`.
- If Windows 11 continues using old 3-finger or 4-finger swipe actions after updating PTP settings, restart `explorer.exe` or sign out and back in.
- Enabling Smart Zoom works best when Windows two-finger tap right-click is disabled; otherwise the first tap opens a context menu.

## Uninstallation

1. Open **Windows Settings -> Apps -> Installed apps -> MacPadWin -> Uninstall**, or run `unins000.exe` in the install folder.
2. The uninstaller signals `MacPadWin.exe --shutdown` to release any held mouse button, removes per-user autostart (`--remove-autostart`), and asks whether to restore your original Precision Touchpad settings (`--restore-ptp`).
3. The kernel driver remains in the Windows Driver Store so your pointing device does not drop unexpectedly; remove it manually in Device Manager if desired.

## Licensing

- **MacPadWin Application & Scripts**: Licensed under the **MIT License** (`LICENSE-MIT`).
- **Bundled `MagicTrackpad2ForWindows` (`v2.3`) Driver Binaries**: Licensed under **GNU GPL v2.0** (`LICENSE`).
- **Attributions & Source Offer**: See `THIRD-PARTY-NOTICES.md` for upstream credits (`vitoplantamura`, `imbushuo`, `dos1`, `1Revenger1`) and GPL-2.0 source code links.
