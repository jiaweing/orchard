# Status

What is verified by unit tests and what still needs a test on a real Apple device. The mapping logic is
covered by tests that feed fake input; everything that depends on how a real device reports itself to
Windows needs a real-device test.

Seen on a real device so far (0.3.0, Windows 11): a Magic Keyboard (USB-C, 2024) over Bluetooth is detected,
named and shown with its battery level. Other rows still need real-device reports.

| Feature | Logic verified by tests | Needs real-device test |
|---|---|---|
| Detect Apple devices (USB 0x05AC, Bluetooth 0x004C) from device paths | ✓ | ✓ |
| Remap only keys from the Apple keyboard (Raw Input + low-level hook attribution) | ✓ (correlator) | ✓ |
| Command ↔ Control swap (default on, Apple keyboards only); Option = Alt; alternative layouts | ✓ | ✓ |
| Command+Tab app switcher (held), Command+Q, Command+Space, Command+Shift+3/4/5 | ✓ | ✓ |
| Command+arrows (line/document), Option+arrows/Backspace (word) | ✓ | ✓ |
| No stray Start menu / menu bar after re-routed Alt/Win (menu-mask key) | ✓ | ✓ |
| No feedback loops (own SendInput tagged in dwExtraInfo, injected input ignored) | ✓ | ✓ |
| Top row as media keys by default; "Use F1, F2 as standard function keys" | ✓ | ✓ |
| Volume, mute, play/pause, previous/next | ✓ | ✓ |
| Mission Control → Task View, Launchpad → Start, Spotlight → Search, Dictation → Win+H, Do Not Disturb → notification centre | ✓ | ✓ |
| Brightness keys (WMI for built-in panels, DDC/CI for monitors) | No | ✓ |
| Fn + Backspace = Delete, Fn + arrows = Home/End/Page Up/Page Down | ✓ | ✓ |
| Fn key itself on aluminium Apple Wireless Keyboard (HID report 0x11) | ✓ (parser) | ✓ |
| Fn key itself on Magic Keyboard 2015/2021/2024 | No: not possible from user mode (see below) | |
| Fn stand-in key (Right Option or Right Command) and F24-as-Fn | ✓ | ✓ |
| Eject → Delete (A1314 report 0x11, Consumer Eject) | ✓ | ✓ |
| Battery from HID report 0x90 / Bluetooth device property, tray tooltip, low-battery toast | ✓ (parser, alert logic, tooltip) | ✓ |
| Precision Touchpad driver status for Apple trackpads | ✓ (status logic) | ✓ |
| Install / remove the Magic Trackpad driver (MagicTrackpad2ForWindows, downloaded and verified on request) | ✓ (exit codes, elevated launcher, hash check) | ✓ (install not run on the dev PC) |
| Trackpad driver settings: click feedback, silent click, palm rejection, invert (elevated save + reload) | ✓ (value encoding) | ✓ |
| Trackpad battery from the driver (USB pipe / Bluetooth control device) | ✓ (reply parsing) | ✓ |
| Runtime Fn probe (real Fn only when a separate HID collection carries it) | ✓ | ✓ |
| Gesture presets (Mac style / Windows default / custom) written to Windows touchpad settings | ✓ (registry and SPI struct mapping) | ✓ |
| Natural scrolling, tap to click, two-finger right-click | ✓ | ✓ |
| Multi-finger gestures on Magic Trackpad without a Precision Touchpad driver | No: install the driver from the Trackpad tab | |
| Magic Mouse pointer, clicks, battery | ✓ (battery parser) | ✓ |
| Magic Mouse touch scrolling and swipes | No: needs a signed kernel filter; experimental skeleton only (drivers/magicmouse) | |
| Magic Mouse touch report parsing (for the future filter) | ✓ (14 tests) | ✓ |
| Touch ID | No: impossible on Windows (pairs only with a Mac's Secure Enclave) | |
| Battery panel on a left click of the tray icon, placed against the taskbar on any side | ✓ (placement) | ✓ |

What was checked on a PC without Apple devices: the app builds with no warnings, starts, installs its
keyboard hook and Raw Input registration, shows the settings window and tray icon, reports "no Apple
device", passes other keyboards through untouched, and `--unregister` removes autostart.

## Why the Magic Keyboard's Fn key is limited

On Magic Keyboards from 2015 on, Fn is a vendor bit inside the main keyboard report. Windows' keyboard
driver holds that collection exclusively and drops everything that is not a normal key, so no user-mode app
can see Fn. Orchard therefore offers:

- the top row as media keys or as F1-F12 (tray menu toggle), like the macOS setting;
- a stand-in Fn key (Right Option or Right Command) for Fn + arrows, Fn + Backspace and Fn + F-keys;
- F24-as-Fn, for setups where a driver or a patched Bluetooth descriptor reports Fn as F24.

Details and sources: [docs/apple-hid-reference.md](apple-hid-reference.md).
