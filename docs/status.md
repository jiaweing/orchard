# Status

What has been checked, and how.

## On a real device

- Magic Keyboard with USB-C (2024) over Bluetooth, Windows 11: detected, named and shown with its battery level.
- The same keyboard over USB, with its MI_00 interface bound to WinUSB: battery level and charging read from report 0x90.

## By unit tests (fake input)

- Apple device detection from USB and Bluetooth device paths, including the Magic Keyboard with USB-C over
  Bluetooth with the globe key driver (its keyboard is the driver's child collection, `...&Col01&Col01`).
- The settings window: every drop-down on the Keyboard and Trackpad tabs opens and closes the way a click does,
  in the tests and in the release build (`--self-check`).
- Remapping only keys that come from the Apple keyboard, with no feedback loops and no stray Start menu.
- Fast Command + Tab on a busy PC: a model of Windows' key queue (keys typed while the hook is busy queue ahead of
  Orchard's own, Raw Input before or after the hook, Windows sometimes not waiting for the hook) drives the hook's
  real code; every Tab arrives once with Alt and never with the Windows key when the hook decides.
- Command and Control swap and the other layouts, Command+Tab, Command+Q, Command+Space, Command+Shift+3/4/5,
  Command and Option with arrows and Backspace.
- Top row as media keys or F1 to F12, Mission Control, Launchpad, Spotlight, Dictation, Do Not Disturb.
- Fn layer: Fn+Backspace, Fn+arrows, the stand-in Fn keys, F24 as Fn, the A1314 Fn report, Eject.
- Battery: report 0x90 and descriptor parsing, alerts, tooltip text, battery panel placement.
- Trackpad: driver status, install and remove exit codes, driver settings encoding, battery replies, gesture
  presets and their registry and system settings mapping.
- Globe key driver: the FnMapping value is read exactly as the driver reads it; the driver's own tests are in
  [keyboard-driver.md](keyboard-driver.md).
- The admin logon task: its XML and the schtasks arguments.
- Magic Mouse touch report parsing.

## On a PC without Apple devices

The app builds with no warnings, starts, installs its keyboard hook and Raw Input, shows the settings window and tray
icon, passes other keyboards through untouched, and `--unregister` removes autostart.
