# Changelog

Release notes for each version. `tools/release.ps1` uses the section that matches the version in
`Directory.Build.props` as the GitHub release notes, so add a section before you tag a release.

## [Unreleased]

## [0.3.0] - 2026-12-04

Preview build. A new look, and a battery panel in the tray.

- New settings window, rebuilt in WPF: a sidebar with Devices, Keyboard, Trackpad, Mouse, Diagnostics and About, in black and white, with fills instead of borders. It follows the Windows light or dark setting, title bar included.
- Battery panel: click the tray icon to see every Apple device with its battery level, whether it is charging, and a low-battery warning. It sits against the taskbar on whichever side the taskbar is. Double-click the icon for the settings window; right-click for the menu.
- New logo, Keycap bloom, as the app icon and as tray icons drawn for light and dark taskbars.
- The tray menu and dialogs match the new window.
- The Devices tab says "Looking for devices" until the first scan finishes, instead of "no device".
- Settings, the gesture Apply button and the elevated trackpad driver install, remove and settings flows are the same as in 0.2.0; only their look changed.
- Developers: `Orchard.exe --ui-preview` opens the window with sample devices and no input engine.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.
## [0.2.0] - 2026-12-04

Preview build. Not yet tested with real Apple hardware.

- Trackpad tab: "Install trackpad driver" / "Remove trackpad driver" buttons. These run scripts that download the official MagicTrackpad2ForWindows v2.3 release (GPL-2.0, by Vito Plantamura and Bingxing Wang). The download is pinned and SHA-256 verified, and the scripts run elevated. The driver is not bundled. This is the only network access in Orchard, and it only happens when you press the button. On Windows 10, the self-signed certificate is used only after you explicitly agree.
- Driver settings (click feedback, silent click, palm rejection, ignore near or resting fingers, invert, non-admin access) are saved through an elevated helper.
- Trackpad battery is read from the driver (USB pipe or Bluetooth control device).
- Fn key: real Fn is used only when the keyboard exposes it in a separate HID collection (checked at runtime). Otherwise Orchard uses the Right Option / Right Command / F24 stand-ins.
- Battery and alert state carry over when a driver changes a device's container ID.
- Magic Mouse: the Mouse tab now states plainly that pointer, clicks and battery work and that scrolling needs a driver that isn't signed yet. Adds the protocol library and tests, plus an experimental KMDF filter skeleton (not built, not signed).
- docs/driver-research.md and docs/driver-integration.md.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.1.0] - 2026-12-04

First preview of Orchard (single-file, self-contained, win-x64).

Not yet tested with real Apple hardware: the key mapping, HID parsing and gesture mapping are covered by unit tests with fake input; device behaviour needs real-device testing.

Not affiliated with Apple Inc. or with Magic Utilities.
