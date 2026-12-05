# Changelog

Release notes for each version. `tools/release.ps1` uses the section that matches the version in
`Directory.Build.props` as the GitHub release notes, so add a section before you tag a release.

## [Unreleased]

## [0.3.1] - 2026-12-05

Preview build. Fixes keys that stayed held down on a busy PC.

- Fix: on a busy PC a modifier Orchard sends for you (Ctrl for Command, Windows for Control, Alt for the Command+Tab app switcher) could stay held down, so keys stuck or doubled until Orchard was closed. Windows skips a keyboard hook that answers too slowly and can remove it without notice, so Orchard missed the key-up. Orchard now follows the real key state through Raw Input: a key whose key-up the hook missed is released within about half a second (or at once, before the next key is remapped), a key you are really holding is never released, and keys Raw Input cannot vouch for are released after 5 seconds without keyboard input. When Windows got a key-down Orchard meant to swallow, Orchard releases that too. A hook that stops getting events is reinstalled, after releasing every key Orchard holds.
- The keyboard hook thread runs at high priority, reads device details at start-up instead of on the first key press, and warms up its code, so it answers Windows faster.
- "Also work in admin windows" on the Devices tab: a Task Scheduler logon task starts Orchard as administrator in place of the normal autostart, so keys remap in apps run as administrator. Turning it on or off asks for admin once; a normal start hands over to the task, so only one copy runs.
- Keyboard tab: a Globe key section shows whether the globe key driver is installed and running, installs or removes it (elevated, from `drivers\keyboard` next to Orchard.exe), and sets globe to Ctrl, Fn layer (F24) or Nothing.
- The uninstaller also removes the admin logon task.
- Magic Keyboard (USB-C, 2024) battery over USB, read from its WinUSB-bound MI_00 interface; shows on the Devices tab, in the battery panel and in the tooltip. Read-only, and skipped quietly when the interface is not bound.

- Keyboard driver (experimental, USB only): a small user-mode (UMDF 2) driver for the Magic Keyboard USB-C (A3203, PID 0x0320) that makes the globe/Fn key reach Windows as Left Ctrl (or F24 for Orchard's Fn layer, or nothing), switchable without a restart. Every other key passes through unchanged and no key is logged. The install script signs the driver on your PC with a per-PC certificate and deletes its private key; no test signing, Secure Boot untouched. It undoes itself unless you hold globe and press K on the Apple keyboard within 90 seconds, and a safety task removes it after 10 minutes or at the next start-up if the install was never confirmed. See docs/keyboard-driver.md. The win-x64 zip carries it in `drivers/keyboard`.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.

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
