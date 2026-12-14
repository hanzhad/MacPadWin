# Third-Party Notices

This package distributes original `MacPadWin` application code (licensed under the MIT License in `LICENSE-MIT`) together with unmodified official Microsoft-signed driver binaries from `MagicTrackpad2ForWindows` (licensed under GNU GPL v2.0 in `LICENSE`).

## 1. MagicTrackpad2ForWindows (`v2.3`)
- **Upstream Repository**: https://github.com/vitoplantamura/MagicTrackpad2ForWindows
- **Release**: `v2.3` (`MT2FW11-amd64-20261111-MSSigned.zip`, published 2026-11-11)
- **Author / Maintainer**: Vito Plantamura (`vitoplantamura`)
- **License**: GNU General Public License, Version 2.0 (`GPL-2.0`, see `LICENSE`)
- **Bundled Binaries (`drivers/AMD64/`)**:
  - `AmtPtpDevice.inf`
  - `amtptpdevice.cat`
  - `AmtPtpDeviceUsbUm.dll`
  - `AmtPtpHidFilter.sys`
- **Source Code Offer (GPL-2.0 Section 3)**: The complete corresponding source code for the bundled driver binaries is publicly available from the upstream repository above at tag `v2.3`.

## 2. mac-precision-touchpad
- **Upstream Repository**: https://github.com/imbushuo/mac-precision-touchpad
- **Authors**: Bingxing Wang (`imbushuo`) and contributors
- **Contribution**: Original Windows Precision Touchpad HID filter/UMDF driver architecture upon which `MagicTrackpad2ForWindows` is based.

## 3. Additional Upstream Contributors
- **dos1**: Magic Trackpad 2 HID descriptor and protocol research (`libinput` / Linux `hid-magicmouse`).
- **1Revenger1**: Windows precision touchpad and Apple trackpad HID/driver contributions referenced by upstream `MagicTrackpad2ForWindows`.
