# Orchard Magic Mouse driver

Touch scrolling (vertical and horizontal, high resolution, inertia), middle click by a tap at the centre,
and Back/Forward by a two-finger swipe, for the Magic Mouse 2 (0x0269) and USB-C Magic Mouse (0x0323)
**connected over USB**. It is a UMDF 2 (user-mode) driver, signed at install time with a per-PC
certificate whose private key is deleted, the same way as `drivers/keyboard`. **Bluetooth cannot be done
in user mode**; the proof and the full write-up are in [docs/magic-mouse-driver.md](../../docs/magic-mouse-driver.md).
Not yet run on a real mouse.

| Path | What |
|---|---|
| `src/MagicMouseCore.c/.h` | Portable C (also kernel-safe): report parser, gesture engine, HID descriptor, output queue |
| `src/Driver.c`, `Usb.c`, `Hid.c`, `Settings.c` | The UMDF 2 HID minidriver (NativeUSB) around the core |
| `OrchardMagicMouse.inf` | Package INF (the install script narrows it to the mouse's interface before signing) |
| `prebuilt/` | Unsigned x64 DLL and its pinned SHA-256 |
| `Install-OrchardMagicMouseDriver.ps1`, `Uninstall-OrchardMagicMouseDriver.ps1`, `OrchardMagicMouseSetup.cs` | Per-PC signing install with auto-revert unless you scroll on the mouse, safety task, uninstall |
| `tests/` | C unit and fuzz tests, shared report vectors (also run by the C# tests), setup-script tests |
| `build.ps1` | Developer build (`-Test`, `-UpdatePrebuilt`, `-LockFile`) |
| `kmdf-filter/` | Older **experimental** KMDF lower-filter skeleton for Bluetooth: not compiled, not signed, could only load in Test Mode. Kept as the starting point if a Microsoft-signed kernel filter ever becomes possible ([kmdf-filter/BUILD-NOTES.md](kmdf-filter/BUILD-NOTES.md), [docs/driver-research.md](../../docs/driver-research.md) sections 3-4) |

Written from Microsoft documentation and the byte formats documented in Linux `hid-magicmouse.c`; no
code from GPL or unlicensed projects. MIT, like the rest of Orchard.
