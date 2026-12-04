# Orchard keyboard driver (Magic Keyboard Fn/globe key)

Windows' own keyboard driver throws away the globe/Fn key of Apple's Magic Keyboard, so no app can see
it. This small driver fixes that for the **Magic Keyboard USB-C (2024, A3203, PID 0x0320) connected by
cable**: the globe key works as **Left Ctrl** by default, or as **F24** so Orchard's Fn layer
("treat F24 as Fn") can use it.

Files: `drivers/keyboard/` (driver source, INF, prebuilt DLL, install and uninstall scripts, tests).

## What it does

- Every ordinary key, media key and Apple vendor report reaches Windows exactly as the keyboard sends it.
- When the globe key is down, the driver also sets the Left Ctrl bit (or adds F24) in the same keyboard
  report. When globe is released, the next report goes up untouched. Each report is a full snapshot of
  the keys held, and the driver rewrites each one on its own, so Ctrl cannot get stuck, even if globe is
  released together with other keys.
- The driver hands Windows the keyboard's **own** report descriptor, unchanged. Caps Lock light, media
  keys, Orchard's raw-input features and battery reading keep working as before.
- **It never logs or stores key presses.** The only things it writes are, once per start, the keyboard's
  report descriptor and where it found the Fn bit (registry values `OrchardReportDescriptor`,
  `OrchardFnLayout`, `OrchardFnLayoutValid` under the device's hardware key), for troubleshooting.

### How it sits in Windows

The keyboard is three USB interfaces. The driver takes only **MI_01** (keyboard + media keys + vendor
collection). **MI_00** ("Device Management", battery reports) is left alone.

| Layer on MI_01 (top to bottom) | Whose | Job |
|---|---|---|
| kbdhid, kbdclass | Microsoft | turn keyboard reports into key strokes |
| HIDClass + mshidumdf | Microsoft (in-box) | hand reports out by collection; mshidumdf bridges to user mode |
| WUDFRd + **OrchardKeyboard.dll** | Microsoft (in-box) + Orchard | reads the USB interrupt endpoint itself (`UmdfDispatcher=NativeUSB`), rewrites Fn, answers HIDClass |
| usbccgp | Microsoft | splits the USB device into interfaces |

OrchardKeyboard.dll is a **UMDF 2** (user-mode) driver: it runs in its own `WUDFHost.exe` process. A bug
in it can crash that process, not Windows. Both kernel parts are Microsoft's in-box drivers, so no
kernel code of ours is loaded. It replaces Windows' `hidusb` on that one interface.

The driver does not assume byte positions. At start it reads the keyboard's HID report descriptor over
USB and finds the Fn field (Apple usage 0x0003 on page 0x00FF, 0xFF00 or 0xFF01) and the Left Ctrl bit
in the same input report. On the A3203 that is report 1 (10 bytes), Fn at byte 9 mask 0x02. If a
future firmware moves Fn somewhere it cannot handle, the driver passes everything through unchanged,
like Windows' own driver.

Reads are done one at a time, so a key release can never overtake its press. Reports that arrive while
Windows has no read pending wait in a small queue; if it ever fills up, the oldest report is dropped,
never the newest.

## How the signing works

Windows only installs a driver package whose catalog is signed by a certificate it trusts. Orchard
cannot afford Microsoft's signing (an EV certificate and the hardware programme), and **test signing is
never used**. Instead the install script signs the package **on your PC, for your PC only**:

1. It creates a new self-signed code-signing certificate, `CN=Orchard Keyboard Driver (this PC only)`
   (RSA 3072, SHA-256, valid 30 years, private key not exportable).
2. It adds the **public** certificate to the machine's Trusted Root and Trusted Publishers stores.
3. It signs `OrchardKeyboard.dll` and a catalog (`OrchardKeyboard.cat`) with it. The catalog is built by
   Windows' own MakeCat engine in `wintrust.dll` (the same engine `New-FileCatalog` uses), laid out like
   the WDK's Inf2Cat output. No WDK or SDK is needed on your PC.
4. It **deletes the private key** straight away, checks that the key file is gone, and checks that no
   copy of the certificate in any store still has a key.

So the certificate can vouch for exactly one thing: the driver files hashed in that catalog. Nobody,
not even Orchard, can sign anything else with it, because the key no longer exists anywhere. Every PC
gets its own certificate, so a certificate trusted on one PC means nothing on another. Uninstalling
removes the certificate from both stores.

Why this is allowed with Secure Boot on: Secure Boot and driver-signature enforcement govern
**kernel-mode** code. This package adds no kernel code (the kernel parts are Microsoft's in-box WUDFRd
and mshidumdf), only a user-mode DLL, and Windows accepts a user-mode driver package whose catalog
chains to a certificate the machine trusts. The MagicFn project reports the same for its UMDF driver
signed with its own certificate. See "What has been verified" below for what was checked on a real PC.

The prebuilt DLL in `drivers/keyboard/prebuilt/x64` is unsigned; its SHA-256 is pinned in
`prebuilt/package.json`, and the install script refuses a DLL that does not match.

## Install

Needs: Windows 11 x64, administrator rights, and the keyboard **plugged in with a USB-C data cable**.

From the repository (or Orchard's release folder), run:

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1"'
```

1. Click **Yes** on the Windows admin prompt.
2. The script checks the keyboard and looks for other keyboard drivers (Magic Utilities, Apple's
   Boot Camp driver, MagicFn, filters), signs the package as above and installs it with
   `pnputil /add-driver /install`. If Windows keeps its own driver on the keyboard, the script binds
   the keyboard's MI_01 interface to the new package explicitly (like Device Manager's "Have Disk").
   It then checks the interface runs on the new driver and its keyboard device is up.
3. When it says **CONFIRM ON THE APPLE KEYBOARD**, **hold the globe key and press K**, on the Apple
   keyboard, within 90 seconds. Seeing Ctrl+K arrive from that keyboard proves typing and globe both
   work. The script watches only for that combination from that keyboard (Raw Input) and records nothing.
4. Confirmed: the driver stays. Not confirmed in 90 seconds (or the keyboard does not type): the script
   removes everything again and the keyboard returns to Windows' own driver.

Two more safety nets:

- Before installing, the script registers a SYSTEM scheduled task, **"Orchard keyboard driver safety
  revert"**, that removes the driver **10 minutes later and at the next start-up** unless the install was
  confirmed. If the script window is closed or the PC restarts mid-install, the driver still comes off.
  Confirmation deletes the task.
- Logs: `%ProgramData%\Orchard\keyboard-driver\logs`. When Windows refuses the package or the device does
  not start, the log has pnputil's output, the device problem code, related setupapi.dev.log lines and
  Code Integrity / UMDF events.

Options: `-FnMapping F24` (or `None`) to start with another mapping; `-ConfirmSeconds 120`; `-Force` to
install despite another keyboard driver (not recommended).

Exit codes: 0 installed and confirmed; 1 failed (undone); 2 DLL hash mismatch; 3 signing failed;
4 another keyboard driver found; 5 not Windows 11 x64; 6 needs admin; 8 keyboard not on USB;
9 Windows did not start the driver (undone); 10 not confirmed in time (undone).

## Choosing what globe does

The driver reads `FnMapping` under
`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters`:

| Value | Globe acts as |
|---|---|
| `LeftCtrl` (default; also missing or unknown values) | Left Ctrl |
| `F24` | F24. Orchard's "Treat F24 as Fn" layer then gives Fn + arrows, Fn + Backspace and so on |
| `None` | nothing (reports pass through unchanged) |

REG_DWORD 0 / 1 / 2 work too. The driver watches the key, so a change applies to the next key press
without replugging. Writing the value needs admin rights. Orchard.Core has the same parser
(`KeyboardDriverSettings`) so the app and the driver always agree.

In F24 mode, F24 goes into a free slot of the keyboard's six-key list. If six other keys are already
held, F24 waits until one is released (the keyboard itself reports at most six keys).

## Uninstall

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Uninstall-OrchardKeyboardDriver.ps1"'
```

It removes the driver from the keyboard and the package from the Driver Store
(`pnputil /delete-driver oemNN.inf /uninstall /force`, then a device rescan, and re-enumerates the
keyboard if needed), checks the keyboard is back on Windows' own driver, removes the
`CN=Orchard Keyboard Driver` certificate from Trusted Root and Trusted Publishers, deletes the
`OrchardKeyboard` settings key, the safety task and the state file. It only touches what Orchard
created. Exit code 0 means everything is gone.

## Limits

- **USB only.** Over Bluetooth the keyboard uses Windows' Bluetooth HID stack, which this driver does not
  attach to; globe does nothing there. Bluetooth needs a different design (later).
- **One model so far:** A3203, `USB\VID_05AC&PID_0320&MI_01`. The code reads each keyboard's own
  descriptor, so the Touch ID (0x0321) and numeric-keypad (0x0322) models need only a line in
  `OrchardKeyboard.inf` once someone has tested them.
- **Windows 11 x64 only.** The INF relies on `MsHidUmdf.inf` (Windows 11). No ARM64 build yet (the
  ARM64 compiler is not installed on the build PC).
- If the keyboard is later plugged into a **different USB port**, Windows creates a new device entry and
  ranks drivers again. If it picks its own driver there, run the install script again.
- No USB selective suspend, and waking the PC from the keyboard has not been tested.
- The confirmation proves Ctrl+K came from the Apple keyboard. The keyboard's own Control key also makes
  Left Ctrl, so press **globe**, not Control, for the check to mean anything.

## What has been verified

| Item | Status |
|---|---|
| Report-rewriting and descriptor parser (`src/FnRemap.c`) | 22 unit tests, 353,575 checks, built with AddressSanitizer: A3203 layout, Fn alone, Fn+K, release orders (no stuck Ctrl), real Ctrl held, other reports untouched byte for byte, short reports, F24 array and bitmap, rollover, every modifier/button combination, malformed descriptors, 20,000 fuzzed descriptors |
| Driver DLL | builds warning-free (`/W4 /WX`) against UMDF 2.15, exports `FxDriverEntryUm`, no CRT DLL dependency |
| INF | InfVerif: valid (including hardware-submission rules); Inf2Cat signability test: no errors |
| Catalog | built by the install script's code; holds the INF's file hash and the DLL's Authenticode hash, rejects a changed file; same member hashes and attributes as an Inf2Cat catalog |
| Scripts | parse in Windows PowerShell 5.1 and PowerShell 7; not-admin exit; the confirmation probe's key logic and Raw Input setup/timeout |
| Install on real hardware, loading with Secure Boot on, the Fn bit position on a live keyboard | **not yet**: needs the user present (admin prompt and key press). Results go here after the first install. |

Facts the design relies on come from: the A3203 capability dump published by OpenMagicKeyboard
(report 1, 10 bytes, key array at data bit 16, Fn page 0x00FF usage 3 at data bit 65), Linux
`hid-apple.c` (Fn usage pages), and Microsoft's HID minidriver documentation.

## Building (developers)

```powershell
pwsh drivers/keyboard/build.ps1 -Test                                    # C unit tests (AddressSanitizer)
pwsh drivers/keyboard/build.ps1 -WdkRoot D:\Tools\WDK\10.0.26100.6584\c -UpdatePrebuilt
```

Needs Visual Studio (Build Tools) with the C++ x64 tools and the WDK headers and libraries. The WDK does
not have to be installed: the NuGet package `Microsoft.Windows.WDK.x64` (matching the Windows SDK,
here 10.0.26100.6584) unpacked anywhere is enough; point `-WdkRoot` (or `ORCHARD_WDK_ROOT`) at its `c`
folder. The build uses cl.exe directly, with the static C runtime, so the DLL needs nothing extra on
users' PCs. `-UpdatePrebuilt` copies the DLL to `prebuilt/x64` and records its SHA-256 in
`prebuilt/package.json`; commit both.

## Credits and prior art

- **Aezakme/MagicFn** (GPL-3.0): showed that a UMDF 2 HID minidriver with mshidumdf + WUDFRd and
  `UmdfDispatcher=NativeUSB` can replace hidusb on a Magic Keyboard's MI_01, that a filter between kbdhid
  and HIDClass cannot work in UMDF, that WinUSB in the stack gets in the way, that one read at a time
  keeps releases in order, and that a UMDF driver signed with its own certificate installs with Secure
  Boot on. Read for design only; **no code was copied** (Orchard is MIT).
- **mtoof/OpenMagicKeyboard** (MIT): the A3203 (PID 0x0320) HID capability dump and report layout used
  to build the test descriptor.
- **jameschealey/fnremap** (MIT): the WinUSB + SendInput approach for Fn on the USB-C Magic Keyboard,
  with an install-time self-signed certificate. Reviewed; Orchard takes the driver route instead.
- **Linux `drivers/hid/hid-apple.c`** (GPL-2.0): which vendor usages mean Fn. Facts only, no code.
- **Microsoft Windows-driver-samples** (MIT): `hid/vhidmini2` (UMDF 2 HID minidriver IOCTL handling,
  the `IOCTL_UMDF_HID_*` buffer conventions) and `usb/umdf2_fx2` (NativeUSB, continuous reader).
- **libwdi / Zadig**: the idea of a per-PC self-signed certificate whose private key is deleted after
  signing.
