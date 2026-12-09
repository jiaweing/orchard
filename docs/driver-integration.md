# How Orchard uses drivers

Full research, sources and signing costs: [driver-research.md](driver-research.md).

## Magic Trackpad: MagicTrackpad2ForWindows (installed on request, never bundled)

- Driver: [vitoplantamura/MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows)
  v2.3, by Vito Plantamura and Bingxing Wang, based on imbushuo/mac-precision-touchpad. **GPL-2.0.**
  It covers Magic Trackpad 2 (0x0265) and the USB-C Magic Trackpad (0x0324) over USB and Bluetooth, and
  is Microsoft attestation-signed for Windows 11 (no test mode).
- Orchard never ships the driver and contains none of its code. The Trackpad tab's **Install trackpad
  driver** button runs [`drivers/trackpad/Install-OrchardTrackpadDriver.ps1`](../drivers/trackpad/Install-OrchardTrackpadDriver.ps1)
  elevated. The script downloads the official release pinned in
  [`driver-pins.json`](../drivers/trackpad/driver-pins.json), checks the SHA-256 and the Microsoft signer,
  checks for conflicting drivers/utilities and installs with `pnputil`. It downloads only on that button.
  (Orchard's other network access is its own update check; see development.md. Updates never install a driver.)
- The scripts are embedded in Orchard.exe. To start them, Orchard writes them to a temp folder; the
  elevated PowerShell copies them into a new folder under `%SystemRoot%\Temp`, checks the SHA-256 Orchard
  computed from its embedded copy, and only then runs them (`ElevatedScriptCommand`, unit-tested
  including a PowerShell parse check).
- Exit codes: 0 / 3010 success (3010 = restart), 2 hash mismatch, 3 signature failure, 4 conflicts
  (another AmtPtpDevice build, Apple's driver, Magic Utilities, Trackpad++), 5 unsupported, 6 needs admin,
  7 (Orchard) script changed on disk, -1 UAC declined.
- Windows 10: the package catalog is signed with the maintainer's own certificate. Orchard asks for
  explicit consent before passing `-AllowWindows10SelfSigned`; uninstalling removes the certificate if
  Orchard added it.
- **Remove trackpad driver** runs `Uninstall-OrchardTrackpadDriver.ps1` (only packages Orchard installed).

### Driver settings

The Trackpad tab edits the driver's own settings through its public interface (registry values under
`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm\Parameters` and
`HKLM\SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters`, then a reload request). Because those
are machine-wide, saving starts `Orchard.exe --apply-trackpad-driver-settings "Name=Value;..."` elevated;
it accepts only the ten known value names and integers. Offered: click feedback (off, light, medium,
firm, maximum), silent clicking, palm rejection, ignore near fingers, ignore a resting finger, invert
movement, and `AllowNonAdminAccess` (lets Orchard read battery without admin). Encodings are tested in
`TrackpadDriverTests`.

### Battery

Order: Apple HID report 0x90 (vendor collection FF00:0014) → the driver (USB named pipe
`\\.\pipe\AmtPtpControlPanelUsbUmInterface`, command 0x01, reply `[status][percent]`; Bluetooth control
device `\\.\AmtPtpControlDeviceUm`, IOCTL 0x222004 returning a ULONG) → the Bluetooth battery device
property, which v2.3 fills for Bluetooth.

## Magic Mouse: experimental filter, not offered in the app

Scrolling and gestures need a kernel lower filter under the Bluetooth HID driver: user mode cannot send
the `F1 02 01` mode switch or read the oversized touch reports. The skeleton is in
[`drivers/magicmouse/kmdf-filter`](../drivers/magicmouse/kmdf-filter) (not compiled, not built in CI,
test-signing only). The user-mode frame parser and IOCTL mirror are in `src/Orchard.MagicMouse.Protocol`
(14 unit tests). The Mouse tab says plainly: pointer, clicks and battery work; scrolling needs a driver
that is not signed yet. The suggested route to a signature is upstreaming the filter to
MagicTrackpad2ForWindows (see driver-research.md section 4).

## Magic Keyboard Fn

No driver. Orchard probes each Apple keyboard's HID collections at runtime (`FnProbe`): real Fn is used
only if a collection other than the keyboard collection declares the Fn usage (0x0003 on 0x00FF / 0xFF00 /
0xFF01) or the aluminium keyboard's vendor report 0x11. Otherwise the Right Option / Right Command / F24
stand-ins apply.

## Container IDs

Orchard groups a device's collections by `DEVPKEY_Device_ContainerId`. If a driver changes the container,
Orchard still carries battery values and low-battery alert state across by product ID + connection
(`AppleDevice.StableKey`).
