# Orchard keyboard driver (Magic Keyboard Fn/globe key)

Windows' own keyboard driver throws away the globe/Fn key of Apple's Magic Keyboard, so no app can see
it. This small driver fixes that for the **Magic Keyboard USB-C (2024) connected by cable**: A3203
(PID 0x0320), and the Touch ID models (PID 0x0321, and 0x0322 with numeric keypad). The globe key works
as **Left Ctrl** by default, or as **F24** so Orchard's Fn layer ("treat F24 as Fn") can use it.

Over **Bluetooth** the globe key keeps doing nothing. A user-mode driver cannot reach it there; see
"Bluetooth" below for why.

Files: `drivers/keyboard/` (driver source, INF, prebuilt x64 and ARM64 DLLs, install and uninstall
scripts with their C# helper, tests).

## What it does

- Every ordinary key, media key and Apple vendor report reaches Windows exactly as the keyboard sends it.
- When the globe key is down, the driver also sets the Left Ctrl bit (or adds F24) in the same keyboard
  report. When globe is released, the next report goes up untouched. Each report is a full snapshot of
  the keys held, and the driver rewrites each one on its own.
- **A lost report cannot leave Ctrl held** (the key-state guard, added after the first live test; see
  "Stuck Ctrl on 4 December 2026" below). While globe is held, the driver asks the keyboard for its
  current keys (HID GET_REPORT) every 250 ms and sends that state up if Windows was told something else.
  Before it lets go of the keyboard (uninstall, revert, driver update, unplug, sleep) and after a USB read
  failure, it sends an all-keys-up report. A change of `FnMapping` re-sends the last report with the new
  mapping, so `FnMapping=None` releases an added Ctrl at once.
- The driver hands Windows the keyboard's **own** report descriptor, unchanged. Caps Lock light, media
  keys, Orchard's raw-input features and battery reading keep working as before.
- **It never logs or stores key presses.** The only things it writes are, once per start, the keyboard's
  report descriptor and where it found the Fn bit (registry values `OrchardReportDescriptor`,
  `OrchardFnLayout`, `OrchardFnLayoutValid` under the device's hardware key), and, when they change, the
  guard's counters (`OrchardGuardStats`: polls, failed or stale polls, corrections of lost reports,
  all-keys-up reports, USB read failures, queue drops), for troubleshooting. The last keyboard report
  is kept in memory only, to resend or release it.

### How it sits in Windows

The keyboard is three USB interfaces. The driver takes only **MI_01** (keyboard, media keys, vendor
collection). **MI_00** ("Device Management", battery reports) goes to Microsoft's in-box WinUSB after a
confirmed install, so Orchard can read the battery. MI_02 (Touch ID models: the fingerprint sensor) is
left alone.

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
like Windows' own driver. Reports up to 1 KB fit, which covers the long reports of the Touch ID models.

Reads are done one at a time, so a key release can never overtake its press. Reports that arrive while
Windows has no read pending wait in a small queue; if it ever fills up, the oldest report is dropped,
never the newest.

### Stuck Ctrl on 4 December 2026 (first live test)

What happened: the install worked and globe came through as Left Ctrl, but the confirmation never saw
the K, and afterwards Left Ctrl stayed held on every keyboard. A Ctrl key-up sent by hand was undone
within 2 seconds while the driver was loaded; after the safety task removed it, Left Ctrl, A and X were
still held until key-ups were sent.

What the evidence shows:

- **The Fn bit is right.** The descriptor the keyboard itself returned (saved by the driver as
  `OrchardReportDescriptor`, 207 bytes, now a test vector) puts Apple usage FF:0003 at data bit 65 of
  report 1 (wire byte 9, mask 0x02), between Consumer Eject (bit 64) and Consumer Menu (bit 66). That
  matches Linux `hid-apple` (Fn = usage 0x0003 on page 0x00FF) and the published capability dump. Bit 65
  is not a constant or padding bit.
- **Windows lists Left Ctrl before the vendor Fn usage**: `HidP_GetUsagesEx` on the keyboard's
  collection (checked on the Bluetooth one, the keyboard was no longer on USB) returns
  `7:E0, 7:E, FF01:3` for "Left Ctrl, a key and Fn", so the Ctrl break is not lost behind the
  untranslatable Fn usage.
- **Ctrl coming back within 2 s is kbdhid's own auto-repeat.** kbdhid repeats the keys of the last report
  it received until a newer report says otherwise. So the evidence means one thing: the report that said
  "globe released" (and later the releases of A and X) never reached Windows. Windows' own driver ignores
  the Fn bit, so with it the same loss goes unnoticed; with this driver it leaves Ctrl held for good. The
  first driver had no way to recover: the keyboard sends reports only on change, and the driver sent
  nothing on removal, so the keys stayed held even after it was gone.
- **During the test a sibling USB hub was failing.** A Genesys hub (05E3:0610) on the same parent hub as
  the keyboard (both on Hub_#0005, ports 4 and 1) was surprise-removed and re-added every 3 to 4 seconds
  (Kernel-PnP event 1010, dozens of times up to 20:41). That is the most likely source of lost interrupt
  transfers, but it could not be proved without a USB trace.

What changed (driver 1.2.0.0): the key-state guard above, an all-keys-up report on query-remove,
query-stop, surprise removal, D0 exit and reader failure, and the `FnMapping` resend. The installer now
confirms with globe pressed and released on its own (read from the cable keyboard by Raw Input, so no
app such as Notion can take it as a shortcut), then checks for 1.5 s that Windows lets go of Left Ctrl,
and reverts at once if not.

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
signed with its own certificate.

The prebuilt DLLs in `drivers/keyboard/prebuilt/x64` and `prebuilt/arm64` are unsigned; their SHA-256
hashes are pinned in `prebuilt/package.json`. The install script picks the DLL for the PC's own CPU and
refuses one that does not match.

## Install

Needs: Windows 11 (x64 or ARM64), administrator rights, and the keyboard **plugged in with a USB-C data
cable**.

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
3. When it says **CONFIRM ON THE APPLE KEYBOARD**, **press the globe key once and let go** (on its own,
   no other key), within 90 seconds, then leave every keyboard alone for 2 seconds. The script reads that
   one key from that keyboard over the cable (Raw Input, so it works whichever window has focus and no
   app gets a shortcut), and records nothing but counts. After the release it checks for 1.5 s that
   Windows really lets go of Left Ctrl (`GetAsyncKeyState`). If Ctrl stays held, or globe does not come
   back up within 5 s, it sets `FnMapping=None` at once (the driver then re-sends the last report without
   Ctrl), sends key-ups for Ctrl, Shift, Alt and Win, and removes the driver (exit code 11). It logs how
   many key events came over the cable, over Bluetooth and from other keyboards; if the keyboard types
   over Bluetooth instead of the cable, it says so. With `-FnMapping F24` the key is globe as F24; with
   `None` it is the Control key.
4. Confirmed: the driver stays, and MI_00 is bound to Microsoft's WinUSB (`winusb.inf`) with
   `DeviceInterfaceGUIDs = {6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}`, which Orchard's battery reader
   opens. If MI_00 is already bound that way, nothing changes. Not confirmed in 90 seconds (or the
   keyboard does not type): the script removes everything again and the keyboard returns to Windows'
   own driver.

Two more safety nets:

- Before installing, the script registers a SYSTEM scheduled task, **"Orchard keyboard driver safety
  revert"**, that removes the driver **10 minutes later and at the next start-up** unless the install was
  confirmed. If the PC restarts mid-install, the driver still comes off. Confirmation deletes the task.
- Closing the script window while the install is unconfirmed sets `FnMapping=None`, releases the
  modifiers and starts the safety task **at once**. Ctrl+C and Ctrl+Break are ignored meanwhile, so a
  stray C typed while Ctrl is held cannot kill the script half-way (in the first live test the script
  stopped logging 30 s into the confirmation and the driver stayed on for 10 minutes).
- Whenever the script reverts or fails, it sends key-ups for Ctrl, Shift, Alt and Win (and any other key
  Windows thinks is held). The uninstall script does the same in a user session, and sets
  `FnMapping=None` before it starts removing.
- Logs: `%ProgramData%\Orchard\keyboard-driver\logs`. When Windows refuses the package or the device does
  not start, the log has pnputil's output, the device problem code, related setupapi.dev.log lines and
  Code Integrity / UMDF events.

### Built not to hang

The first real run froze right after the line with the Windows build. Nothing had been changed yet.
The likely cause was a click into the console: with QuickEdit on, a click starts a text selection,
and every console write waits until it ends. The next step, `Get-PnpDevice`, goes through WMI and can
also stall on a busy PC. The script now:

- turns QuickEdit off for its own window, and writes to the console from a background thread, so a
  paused, minimised or hidden window never holds it up;
- writes every step to the log file before and after it runs, plus a "still on step X" line every
  10 seconds while a step takes long, so a stuck step shows up by name;
- asks Windows about devices through `cfgmgr32` directly instead of WMI, reads the Windows build and
  Secure Boot state from the registry, and creates the safety task with `schtasks.exe` instead of the
  WMI-based ScheduledTasks cmdlets;
- puts a time limit on everything that can block: device queries (20 s), pnputil and driver binds
  (5 min), the WinUSB bind (3 min), the uninstall or revert script (10 min), event-log reads (30 s);
- shows its window again (restores and flashes it) for the confirmation if it was minimised or hidden.

Options: `-FnMapping F24` (or `None`) to start with another mapping; `-ConfirmSeconds 120`; `-Force` to
install despite another keyboard driver (not recommended); `-SkipWinUsb` to leave MI_00 alone.

Exit codes: 0 installed and confirmed; 1 failed (undone); 2 DLL hash mismatch; 3 signing failed;
4 another keyboard driver found; 5 not Windows 11 or not x64/ARM64; 6 needs admin; 8 keyboard not on
USB (also when it is on Bluetooth only); 9 Windows did not start the driver (undone); 10 not confirmed
in time (undone); 11 Left Ctrl stayed held after the release (driver removed at once, keys released).

## Choosing what globe does

The driver reads `FnMapping` under
`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters`:

| Value | Globe acts as |
|---|---|
| `LeftCtrl` (default; also missing or unknown values) | Left Ctrl |
| `F24` | F24. Orchard's "Treat F24 as Fn" layer then gives Fn + arrows, Fn + Backspace and so on |
| `None` | nothing (reports pass through unchanged) |

REG_DWORD 0 / 1 / 2 work too. The driver watches the key, so a change applies at once without
replugging (it re-sends the last report with the new mapping). Writing the value needs admin rights. Orchard.Core has the same parser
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
`OrchardKeyboard` settings key, the safety task and the state file. It also undoes the WinUSB binding
of MI_00 if that binding carries Orchard's interface GUID: it deletes `DeviceInterfaceGUIDs` and
removes the device node, so Windows detects MI_00 again with its normal driver (on the A3203 that is
HidUsb, which fails on it with Code 10, as before). This also takes away Orchard's battery reading over
USB. It only touches what Orchard created. Exit code 0 means everything is gone.

The install script's own revert and the safety task run the same script with `-KeepWinUsb`: they never
bind MI_00 before a confirmed install, so they leave it as it was. It uses the same no-WMI, time-limited
helpers as the installer.

## Bluetooth

Over Bluetooth the keyboard's report 1 has the same layout as over USB (Fn at byte 9, mask 0x02, on
page 0xFF01 instead of 0x00FF). The keyboard's real Bluetooth descriptor is in the tests, and the
driver's rewriter handles it. The problem is that no user-mode driver can sit where that report passes
through. These are all the places a driver could attach on the Bluetooth stack
(BthEnum, then HidBth + HIDClass, then a keyboard collection per HID collection, then kbdhid):

| Where | Why UMDF cannot do it |
|---|---|
| Replace HidBth (function driver on `BTHENUM\{00001124...}_VID&0001004C_PID&0320`) | It would have to talk L2CAP to the keyboard. That is done with Bluetooth request blocks: internal IOCTLs (`IOCTL_INTERNAL_BTH_SUBMIT_BRB`) whose data is a kernel pointer. UMDF can only send internal IOCTLs that carry plain buffers (the "Others" style is KMDF-only), and Windows offers no user-mode L2CAP (its Bluetooth sockets do RFCOMM only). |
| Lower filter between HidBth and BthEnum (where Sager1145/magic-keyboard-windows and mtoof/OpenMagicKeyboard sit) | It would receive those same request blocks, sent from HidBth's completion routines. The UMDF reflector cannot take pointer-carrying internal IOCTLs. Both projects use test-signed **kernel** filters here. |
| Filter between kbdhid and HIDClass on the keyboard collection | MagicFn tried it: UMDF cannot return data into a read that kbdhid issues from the kernel. |
| Function driver on the keyboard collection in place of kbdhid, feeding a virtual keyboard | HIDClass refuses user-mode readers on keyboard collections. On this PC, opening any keyboard or mouse collection for reading fails with "access denied" (error 5), even when sharing everything. Other collections give "sharing violation" (error 32) at most. So this is a hard rule, not a share conflict. UMDF's I/O comes from a user-mode host. |

The other Bluetooth collections are no way round either: COL02 is only the battery report (0x90), and
Fn exists only in report 1. Making globe work over Bluetooth needs a kernel filter. Without
Microsoft's signature, Windows only loads that with test signing on, which Orchard does not use. So
over Bluetooth the installer explains this and exits (code 8). With the cable plugged in, the keyboard
switches to USB and globe works.

## Limits

- **USB only** (see "Bluetooth").
- **Touch ID models untested.** PIDs 0x0321 and 0x0322 are in the INF (MI_01, the keyboard interface,
  as MagicFn uses for 0x0321). The driver reads each keyboard's own descriptor, and the confirmation
  step reverts the install if the keyboard does not type, but no Touch ID keyboard has been tried yet.
- **Windows 11 only** (x64 and ARM64). The INF relies on `MsHidUmdf.inf` (Windows 11). The ARM64 DLL
  is built and checked, but not yet run on an ARM64 PC.
- If the keyboard is later plugged into a **different USB port**, Windows creates a new device entry and
  ranks drivers again. If it picks its own driver there, run the install script again.
- No USB selective suspend, and waking the PC from the keyboard has not been tested.
- The confirmation proves Left Ctrl went down and up from the Apple keyboard. The keyboard's own Control
  key also makes Left Ctrl, so press **globe**, not Control, for the check to mean anything.
- The key-state guard assumes the keyboard answers GET_REPORT (Input, report 1) with its current keys,
  Fn included. That has not been seen on a live keyboard yet. If GET_REPORT fails three times, or answers
  "globe up" twice within 20 ms of a globe press, the driver turns polling off (`trust=no` in
  `OrchardGuardStats`) and relies on the all-keys-up reports alone.

## What has been verified

| Item | Status |
|---|---|
| Report-rewriting and descriptor parser (`src/FnRemap.c`) | 40 unit tests, 371,181 checks, built with AddressSanitizer: A3203 layout (published dump and the keyboard's own 207-byte descriptor), the real Bluetooth descriptor (Fn on 0xFF01, the constant FF00:0003 byte never taken as Fn, no F24 slot, battery report untouched), Fn alone, Fn+K, release orders (no stuck Ctrl), real Ctrl held, other reports untouched byte for byte, short reports, F24 array and bitmap, rollover, long reports, malformed descriptors, 20,000 fuzzed descriptors |
| Key-state guard (`src/FnRemap.c`) | globe down then up leaves Ctrl up; a lost release is fixed by the next poll; a stale poll never undoes a newer report; a replayed globe report does not keep Ctrl down; all-keys-up on stop or removal; `FnMapping=None` releases an added Ctrl; keyboards whose GET_REPORT fails or ignores Fn; 3,000 random sequences with lost reports through the queue never end with Ctrl held |
| Install script's confirmation and key release (`tests/Test-SetupScripts.ps1`) | 43 checks in PowerShell 5.1 and 7: press and release confirms only after Ctrl stays up for 1.5 s; Ctrl still held after the release, or no release within 5 s, fails; only the cable keyboard counts; the list of key-ups; the 10-minute SYSTEM task and the pinned hash are still there |
| Driver DLL | x64 and ARM64 build warning-free (`/W4 /WX`) against UMDF 2.15, export `FxDriverEntryUm`, right machine type, no CRT DLL dependency |
| INF | InfVerif: valid (including hardware-submission rules) |
| Install and uninstall scripts | parse in Windows PowerShell 5.1 and PowerShell 7; the helper compiles in both; without admin: device listing through cfgmgr32 (0.1 s), the first half of the install up to staging, catalog building, child-process capture with time limit, the safety task's XML format, QuickEdit switch-off |
| Install on real hardware | 4 December 2026: installs, loads, keyboard child starts, descriptor parsed (Fn bit 65 as expected). Ctrl then stuck (see "Stuck Ctrl on 4 December 2026"); driver 1.2.0.0 is the fix, not yet run live. |
| GET_REPORT answer of a live keyboard, globe press and release reports on the wire, loading with Secure Boot on | **not yet**: needs the user present. |

Facts the design relies on come from: the A3203 capability dump published by OpenMagicKeyboard
(report 1, 10 bytes, key array at data bit 16, Fn page 0x00FF usage 3 at data bit 65), the keyboard's
own Bluetooth SDP record as Windows caches it, Linux `hid-apple.c` (Fn usage pages), and Microsoft's
HID minidriver documentation.

## Building (developers)

```powershell
pwsh drivers/keyboard/build.ps1 -Test                    # C unit tests (AddressSanitizer)
pwsh drivers/keyboard/tools/Get-Arm64BuildTools.ps1      # once: ARM64 cross compiler and WDK lib
pwsh drivers/keyboard/build.ps1 -UpdatePrebuilt          # x64 and ARM64 DLLs into prebuilt\
```

Needs Visual Studio (Build Tools) with the C++ x64 tools and the WDK headers and libraries. The WDK does
not have to be installed: the NuGet package `Microsoft.Windows.WDK.x64` (matching the Windows SDK,
here 10.0.26100.6584) unpacked anywhere is enough; point `-WdkRoot` (or `ORCHARD_WDK_ROOT`) at its `c`
folder. For ARM64, `Get-Arm64BuildTools.ps1` downloads the MSVC x64-to-ARM64 compiler, the ARM64 static
C runtime (from the Visual Studio channel manifest) and `Microsoft.Windows.WDK.ARM64` (from NuGet),
checks every file against the publisher's hash, and unpacks them without admin rights and without
touching the Visual Studio install (default `D:\Tools\arm64`; `-Arm64Msvc` / `-Arm64WdkRoot` point
elsewhere). The build uses cl.exe directly, with the static C runtime, so the DLL needs nothing extra
on users' PCs. `-UpdatePrebuilt` copies both DLLs to `prebuilt\x64` and `prebuilt\arm64` and records
their SHA-256 in `prebuilt/package.json`; commit all three.

## Credits and prior art

- **Aezakme/MagicFn** (GPL-3.0): showed that a UMDF 2 HID minidriver with mshidumdf + WUDFRd and
  `UmdfDispatcher=NativeUSB` can replace hidusb on a Magic Keyboard's MI_01 (it targets the Touch ID
  model, PID 0x0321), that a filter between kbdhid and HIDClass cannot work in UMDF, that WinUSB in the
  stack gets in the way, that one read at a time keeps releases in order, and that a UMDF driver signed
  with its own certificate installs with Secure Boot on. Read for design only; **no code was copied**
  (Orchard is MIT).
- **mtoof/OpenMagicKeyboard** (MIT, Sepehr toof): the A3203 HID capability dump and report layout used
  to build the USB test descriptor, the same Bluetooth descriptor bytes, and how Bluetooth is handled:
  a KMDF lower filter below HidBth that reads the descriptor from the SDP reply and rewrites L2CAP input
  packets (test-signed).
- **Sager1145/magic-keyboard-windows** (MIT): its Bluetooth path is a WDM lower filter on the BTHENUM
  device below HidBth that rewrites the 0xA1 input packets in place, plus WinUSB on MI_00 for the
  battery report 0x90. Both confirm the Bluetooth report has the USB layout, and that their Bluetooth
  route needs kernel code. Read for design only; no code was copied.
- **jameschealey/fnremap** (MIT): the WinUSB + SendInput approach for Fn on the USB-C Magic Keyboard,
  with an install-time self-signed certificate. Reviewed; Orchard takes the driver route instead.
- **Linux `drivers/hid/hid-apple.c`** (GPL-2.0): which vendor usages mean Fn. Facts only, no code.
- **Microsoft Windows-driver-samples** (MIT): `hid/vhidmini2` (UMDF 2 HID minidriver IOCTL handling,
  the `IOCTL_UMDF_HID_*` buffer conventions) and `usb/umdf2_fx2` (NativeUSB, continuous reader).
- **libwdi / Zadig**: the idea of a per-PC self-signed certificate whose private key is deleted after
  signing.
