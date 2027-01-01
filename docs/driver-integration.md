# How Orchard uses drivers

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
  (Orchard also checks for app updates and downloads the Bluetooth mouse service on request; see
  [development.md](development.md). Updates never install a driver.)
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

## Magic Mouse: OpenMagicMouse (Bluetooth background service installed on request)

- [OpenMagicMouse v2.2.0](https://github.com/haikieudng-cyber/OpenMagicMouse/releases/tag/v2.2.0), by the
  OpenMagicMouse Contributors (MIT), covers the Lightning Magic Mouse 2 (0x0269) over Bluetooth on
  x64 Windows in this integration. The USB-C model (0x0323) has separate USB driver work below.
- **Set up Bluetooth scrolling** runs the embedded
  [installer](../drivers/openmagicmouse/Install-OrchardOpenMagicMouse.ps1) through the same
  hash-checked elevated launcher used for the trackpad. It verifies the official ZIP against a pinned
  SHA-256, keeps or installs the Apple mouse driver from that package and registers the background service.
  The release payload is downloaded on request. The installer saves the previous Windows Bluetooth tracing
  settings. The capture service requires full Bluetooth payload tracing, a system-wide Windows setting.
- **Move mouse controls into Orchard** adopts the existing service and user settings from the supported
  installation, closes the standalone tray app and disables its sign-in task.
- The service supplies touch frames and battery reports. Orchard matches the battery report to a single
  connected Lightning Bluetooth mouse and uses its own settings window, tray and battery alerts.
  The [integrated input engine](../src/Orchard/Vendor/OpenMagicMouse) handles scrolling and gestures.

## Magic Mouse: USB driver, not offered in the app

[`drivers/magicmouse`](../drivers/magicmouse) is a user-mode (UMDF 2) driver that adds touch scrolling,
middle click and Back/Forward when the mouse is on a USB cable. It installs by script, signed per PC like
the globe key driver; the app does not offer it yet. Over Bluetooth, ordinary HID access cannot read the
oversized touch reports or send the `F1 02 01` mode switch with the stock descriptor. The experimental
driver would need a Microsoft-signed kernel filter for direct Bluetooth access. The OpenMagicMouse service
above uses Windows Bluetooth tracing with the Apple mouse driver. Details:
[magic-mouse-driver.md](magic-mouse-driver.md).

## Magic Keyboard Fn

No driver. Orchard probes each Apple keyboard's HID collections at runtime (`FnProbe`): real Fn is used
only if a collection other than the keyboard collection declares the Fn usage (0x0003 on 0x00FF / 0xFF00 /
0xFF01) or the aluminium keyboard's vendor report 0x11. Otherwise the Right Option / Right Command / F24
stand-ins apply.

## Container IDs

Orchard groups a device's collections by `DEVPKEY_Device_ContainerId`. If a driver changes the container,
Orchard still carries battery values and low-battery alert state across by product ID + connection
(`AppleDevice.StableKey`).
