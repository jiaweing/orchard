# Orchard

Free, open-source support for Apple **Magic Keyboard**, **Magic Trackpad** and **Magic Mouse** on
Windows 10 and 11. Orchard is a small tray app: Mac-style modifier keys and shortcuts, the media top row,
an Fn layer, Mac-like trackpad gesture presets, and battery levels with low-battery alerts.

> Orchard is an independent project. It is **not affiliated with, endorsed by or sponsored by Apple Inc.**,
> and it is **not affiliated with Magic Utilities** or its makers. Apple, Magic Keyboard, Magic Trackpad
> and Magic Mouse are trademarks of Apple Inc.

No telemetry and no admin rights for everyday use. The only network access is the optional trackpad driver download, when you press "Install trackpad driver". MIT licence.

## Status

Orchard has **not yet been tested with real Apple hardware**. The mapping logic is covered by unit tests
that feed fake input; everything that depends on how a real device reports itself to Windows still needs a
real-device test. The table keeps the two apart.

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
| Brightness keys (WMI for built-in panels, DDC/CI for monitors) | — | ✓ |
| Fn + Backspace = Delete, Fn + arrows = Home/End/Page Up/Page Down | ✓ | ✓ |
| Fn key itself on aluminium Apple Wireless Keyboard (HID report 0x11) | ✓ (parser) | ✓ |
| Fn key itself on Magic Keyboard 2015/2021/2024 | — not possible from user mode (see below) | |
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
| Multi-finger gestures on Magic Trackpad without a Precision Touchpad driver | — install the driver from the Trackpad tab | |
| Magic Mouse pointer, clicks, battery | ✓ (battery parser) | ✓ |
| Magic Mouse touch scrolling and swipes | — needs a signed kernel filter; experimental skeleton only (drivers/magicmouse) | |
| Magic Mouse touch report parsing (for the future filter) | ✓ (14 tests) | ✓ |
| Touch ID | — impossible on Windows (pairs only with a Mac's Secure Enclave) | |

What was checked on a PC without Apple devices: the app builds with no warnings, starts, installs its
keyboard hook and Raw Input registration, shows the settings window and tray icon, reports "no Apple
device", passes other keyboards through untouched, and `--unregister` removes autostart.

### Why the Magic Keyboard's Fn key is limited

On Magic Keyboards from 2015 on, Fn is a vendor bit inside the main keyboard report. Windows' keyboard
driver holds that collection exclusively and drops everything that is not a normal key, so no user-mode app
can see Fn. Orchard therefore offers:

- the top row as media keys or as F1-F12 (tray menu toggle), like the macOS setting;
- a stand-in Fn key (Right Option or Right Command) for Fn + arrows, Fn + Backspace and Fn + F-keys;
- F24-as-Fn, for setups where a driver or a patched Bluetooth descriptor reports Fn as F24.

Details and sources: [docs/apple-hid-reference.md](docs/apple-hid-reference.md).

## Install

1. Download `Orchard.exe`, `install.ps1` and `uninstall.ps1` from the latest release (or build them, below)
   into one folder.
2. Run `powershell -ExecutionPolicy Bypass -File install.ps1`. It copies Orchard to
   `%LOCALAPPDATA%\Programs\Orchard`, adds a Start menu shortcut and starts it. No admin rights needed.
3. Orchard starts at sign-in (Settings > Devices > "Start Orchard when I sign in"; stored in
   `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).

You can also run `Orchard.exe` directly from any folder. Settings live in `%APPDATA%\Orchard\settings.json`.

Note: like any unelevated app, Orchard cannot remap keys typed into windows running as administrator.

## Pair your devices

- **Bluetooth:** turn the device off and on, then Windows Settings > Bluetooth & devices > Add device >
  Bluetooth. Magic Keyboard may ask you to type a PIN on it.
- **USB:** connect the Lightning or USB-C cable; Magic Keyboard and Magic Trackpad then work wired.
- **Trackpad gestures** need a Precision Touchpad driver. On the Trackpad tab, press **Install trackpad
  driver**: Orchard downloads [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows)
  (Magic Trackpad 2 and USB-C, USB and Bluetooth; GPL-2.0, by Vito Plantamura and Bingxing Wang) from its
  official release, checks the pinned SHA-256 and Microsoft signature, and installs it (administrator
  permission needed). Windows 11 needs no test mode; on Windows 10 you are asked to trust the
  maintainer's code-signing certificate first. Remove Magic Utilities, Trackpad++ or other trackpad drivers
  first. Details: [docs/driver-integration.md](docs/driver-integration.md).
- **Magic Mouse** works as a pointer with left/right click and battery. Scrolling needs a kernel driver that
  is not signed yet, so Orchard does not install one.

Open Orchard from the tray icon to see each device, its connection, battery and status.

## Uninstall

Run `powershell -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\Orchard\uninstall.ps1"`
(add `-KeepSettings` to keep `%APPDATA%\Orchard`). It stops Orchard, removes autostart, the Start menu
shortcut and the program folder. Touchpad settings Orchard applied stay as ordinary Windows settings; change
them in Windows Settings > Bluetooth & devices > Touchpad. If you installed the trackpad driver, press
**Remove trackpad driver** on the Trackpad tab before uninstalling Orchard.

If you ran Orchard.exe without installing: untick "Start Orchard when I sign in" (or run
`Orchard.exe --unregister`), exit from the tray menu and delete the file.

## Build

Requires the .NET 10 SDK.

```powershell
dotnet build Orchard.slnx
dotnet test Orchard.slnx
# single-file, self-contained release exe
dotnet publish src/Orchard -c Release -r win-x64 -o publish
```

Project layout:

- `src/Orchard.Core` - platform-independent logic (device IDs, HID report parsing, key remap engine,
  device attribution, gesture presets and registry mapping, settings, battery alerts). Fully unit-tested.
- `src/Orchard` - WinForms tray app: input thread (WH_KEYBOARD_LL hook, Raw Input, SendInput), device scan
  (SetupAPI/HID), battery, brightness (WMI/DDC-CI), touchpad settings, autostart, settings window.
- `src/Orchard.MagicMouse.Protocol` - Magic Mouse touch report parser and the experimental filter's IOCTL protocol.
- `tests/` - xUnit tests driving the engine with fake input, and the Magic Mouse protocol tests.
- `drivers/trackpad` - scripts that download, verify and install/remove the trackpad driver (embedded in Orchard.exe).
- `drivers/magicmouse` - **experimental** KMDF filter skeleton (not compiled, not signed, not built in CI).
- `docs/` - HID formats with sources, touchpad settings, driver research and how Orchard uses drivers.

The Diagnostics tab shows which device each key came from and the raw Apple HID reports, which is the
quickest way to check a new keyboard model. Nothing is logged to disk.

## Credits

- [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) by Vito Plantamura
  and Bingxing Wang, based on [imbushuo/mac-precision-touchpad](https://github.com/imbushuo/mac-precision-touchpad):
  the trackpad driver Orchard installs on request (GPL-2.0; not bundled, no code copied).
- Report formats documented in the Linux kernel's `hid-apple.c` and `hid-magicmouse.c` (facts only, no code copied).

## Licence

MIT. See [LICENSE](LICENSE). The optional trackpad driver keeps its own GPL-2.0 licence.
