# Orchard Magic Mouse driver (touch scrolling, middle click, Back/Forward)

This page describes Orchard's experimental direct-USB driver. For Bluetooth scrolling and gestures on the
Lightning Magic Mouse 2, see the [OpenMagicMouse integration](driver-integration.md#magic-mouse-openmagicmouse-bluetooth-background-service-installed-on-request).

Windows treats the Apple Magic Mouse as a plain two-button mouse: no scrolling, because the mouse only
sends touch data after a mode-switch report that Windows never sends. This driver sends the switch,
reads the touches and gives Windows a normal mouse with a smooth vertical and horizontal wheel.

**Short version.** The driver works on paper **over USB** (Magic Mouse 2 `0x0269` and USB-C Magic Mouse
`0x0323` on a cable). **Over Bluetooth, which is how the mouse is really used, a user-mode (UMDF) driver
cannot do it.** The proof is below. Bluetooth needs a kernel-mode filter, and Windows will only load
that if Microsoft signs it, which the project rules exclude for now. Nothing has run on a real mouse yet
(none was available); see "Needs a real mouse".

Files: `drivers/magicmouse/` (driver, INF, install and uninstall scripts, tests), `src/Orchard.MagicMouse.Protocol`
(C# parser and settings mirror).

## What it does

| Gesture | Result | Setting (default) |
|---|---|---|
| One finger slides up/down on the shell | Vertical scrolling, high resolution (1/120 detent steps), faster for faster strokes | `ScrollSpeed` 25-400 % (100) |
| One finger slides sideways | Horizontal scrolling (AC Pan) | `HorizontalScroll` (on) |
| Flick and lift | Scrolling coasts on and slows down (inertia); a finger landing stops it, as do a click or moving the mouse | `Inertia` (on) |
| Direction | Wheel direction: finger towards you scrolls down. Natural: content follows the finger, as on a Mac | `NaturalScrolling` (off) |
| Short one-finger tap at the centre | Middle click | `MiddleClick` 1 = tap (default), 2 = click with one finger at the centre (the Linux behaviour), 0 = off |
| Two fingers swipe right / left | Back / Forward (mouse buttons 4 and 5, which browsers and Explorer understand) | `SwipeNavigation` (on) |
| Pointer, left and right click | Unchanged, as the mouse reports them | |

Guards against accidents: scrolling starts only after about 1 mm of travel, never while the mouse itself
is moving (fingers shift on the shell when you push it) and never from the side grip or the palm end.
A tap counts only if it is short (15-220 ms), still (under about 1 mm), at the centre, made with one
finger, with no click and no mouse movement. A swipe needs two fingers moving the same way, mostly
sideways, at least about 9 mm within 0.7 s, and fires once per swipe. These numbers are first guesses
for a real mouse to tune (`MM_*` constants in `src/MagicMouseCore.h`).

Settings are DWORD values under
`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardMagicMouse\Parameters`. The
driver watches the key, so changes apply at once. The exception is `WheelResolution` (the multiplier
offered to Windows, a divisor of 120, default 120), which applies when the mouse next starts.
`HighResolution` = 0 gives whole wheel detents only. Orchard's C# mirror is
`Orchard.MagicMouse.Protocol.MagicMouseDriverSettings`, which uses the same names, defaults and clamping.

## Design

```
Windows (mouhid, mouclass) ── standard mouse: 5 buttons, X, Y, Wheel, AC Pan, resolution multipliers
        │
HIDClass + mshidumdf            Microsoft, in-box
        │
WUDFRd + OrchardMagicMouse.dll  UMDF 2 (user mode, its own WUDFHost process)
   ├─ USB: SET_REPORT(Feature) F1 02 01, retried 4 times 500 ms apart until touch reports arrive,
   │       again after every power-up, and again if plain reports come back
   ├─ interrupt IN reader, one read at a time (keeps clicks in order)
   └─ MagicMouseCore.c: parse -> gestures -> output queue
        │
usbccgp (Microsoft) ── the mouse's USB interface
```

- **Same pattern as the keyboard driver.** The DLL is a UMDF 2 lower filter under Microsoft's
  mshidumdf on the mouse's USB interface (`UmdfDispatcher=NativeUSB`). It replaces hidusb there and
  talks to the USB endpoint itself. No kernel code of Orchard's is loaded. A bug can crash the WUDFHost
  process, not Windows.
- **`src/MagicMouseCore.c` is plain portable C**: integer arithmetic only, no allocation, no Windows
  headers. The tests also compile it with `/kernel`, so the same file can go into a future kernel filter
  for Bluetooth unchanged. It holds:
  - the **parser** for report 0x12 (Magic Mouse 2 / USB-C: 8 bytes plain, 14 + 8·N with touches) and
    0x29 (2009 mouse: 6 + 8·N), with or without the Bluetooth `A1` header. It follows the byte layout
    documented in Linux `hid-magicmouse.c`. No Linux code was used.
  - the **gesture engine**, Orchard's own design. It tracks touches by ID. One usable finger scrolls,
    locked to one axis. Gain is 120 fine units per surface unit (about 6 mm per detent), with up to 4×
    acceleration between about 12 and 100 mm/s. Inertia uses exponential decay (time constant about
    330 ms, ticked every 8 ms by a WDF timer). Natural scrolling flips both axes.
  - the **HID descriptor** Windows sees: buttons 1-5, X/Y (16-bit relative), Wheel and AC Pan (16-bit
    relative), each in a logical collection with a Resolution Multiplier (Generic Desktop 0x48,
    physical 1..120) in feature report 2. Windows sets the multiplier when the mouse starts. Until it
    does, or if it never does, the engine sends whole detents.
  - a 32-slot **output queue**. When it is full, motion and scrolling are added into the newest report
    (nothing is lost). It drops the oldest report only when the buttons differ.
- **Diagnostics** go under the device's hardware key, refreshed for 30 s after each start:
  - `OrchardMouseInfo`: interface, packet size, mode-switch attempts and status, report counts, a
    histogram of report lengths, and the multipliers Windows chose;
  - `OrchardMultitouchReports`;
  - `OrchardDeviceReportDescriptor`: the mouse's own descriptor.

  These hold counts and lengths only, never the contents of a report. The install script copies them
  into its log even when it reverts, so a single attempt with a real mouse gives the facts still
  missing below.
- **Kept in step with C#.** `drivers/magicmouse/tests/report-vectors.txt` holds 28 hand-derived reports,
  each with its derivation written out. The C tests and the C# tests
  (`tests/Orchard.MagicMouse.Protocol.Tests/SharedVectorTests.cs`) both run every vector.

## Why Bluetooth cannot be done in user mode

Over Bluetooth the mouse is a Bluetooth HID device: `BTHENUM\{00001124-…}_VID&0001004c_PID&0269`, run by
Microsoft's kernel driver HidBth. The mode switch has to go out as a HID SET_REPORT on the L2CAP control
channel, and the touch reports arrive on the interrupt channel. Here is every place a UMDF driver could
sit, and why each one fails:

1. **Below HidBth (where the working drivers sit), as a lower filter on the BTHENUM device.** HidBth
   talks to the Bluetooth stack with `IOCTL_INTERNAL_BTH_SUBMIT_BRB`.
   - That request's major code is `IRP_MJ_INTERNAL_DEVICE_CONTROL`, and the BRB is passed as a pointer
     in `Parameters.Others.Argument1` ([IOCTL_INTERNAL_BTH_SUBMIT_BRB](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/bthioctl/ni-bthioctl-ioctl_internal_bth_submit_brb)).
   - Microsoft's rules for kernel-mode drivers sending to a UMDF driver: "The I/O request cannot contain
     an IRP_MJ_INTERNAL_DEVICE_CONTROL function code", and "The I/O request's buffers must not contain
     pointers to additional information, because the user-mode driver cannot dereference the pointers"
     ([Supporting kernel-mode clients in UMDF drivers](https://learn.microsoft.com/en-us/windows-hardware/drivers/wdf/supporting-kernel-mode-clients-in-umdf-drivers)).
   - So a UMDF driver under HidBth never even receives HidBth's traffic.
2. **In place of HidBth, talking L2CAP itself.** A UMDF driver cannot send BRBs.
   - Microsoft lists internal device-control requests (`WdfIoTargetSendInternalIoctlOthersSynchronously`
     and the matching format call) among the features "available only to KMDF drivers"
     ([Comparing UMDF 2 to KMDF](https://learn.microsoft.com/en-us/windows-hardware/drivers/wdf/comparing-umdf-2-0-functionality-to-kmdf)).
   - `UmdfDispatcher` offers FileHandle, WinUsb and NativeUSB, and nothing for Bluetooth
     ([WDF directives in INF files](https://learn.microsoft.com/en-us/windows-hardware/drivers/wdf/specifying-wdf-directives-in-inf-files)).
   - "Bluetooth profile drivers should follow the Windows Driver Model (WDM) architecture"
     ([Bluetooth profile drivers](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-profile-drivers-overview)).
3. **From an app, over raw L2CAP.** Windows sockets for Bluetooth: "BTHPROTO_RFCOMM is the supported
   protocol" ([Bluetooth and socket](https://learn.microsoft.com/en-us/windows/win32/bluetooth/bluetooth-and-socket)).
   There is no user-mode L2CAP.
4. **Above HidBth, on the HID collections (UMDF can sit there).** The data is already lost by the time
   it gets there.
   - The mouse's Bluetooth descriptor declares report 0x12 as 8 bytes and declares no report 0xF1
     ([descriptor dump, LKML 2021](https://lkml.iu.edu/2103.3/04661.html)).
   - HIDClass rejects SET_FEATURE for an undeclared report ID. Two projects report this
     ([thinhnh113 protocol notes](https://github.com/thinhnh113/magic-mouse-driver-windows),
     [daniel0104/magicmouse-win](https://github.com/daniel0104/magicmouse-win)).
   - For the touch reports (14 + 8·N bytes), a fork of the trackpad driver measured that HidBth sizes
     each transfer to HIDClass's read, so longer packets are split, and HIDClass drops reports shorter
     than the declared length and drops undeclared ones
     ([yuu61/mac-precision-touchpad PR #12](https://github.com/yuu61/mac-precision-touchpad/pull/12), `docs/rust-port/bthfilter.md`).
   - The mouse collection is also opened exclusively by Windows, so no app can read it
     ([HID architecture](https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/hid-architecture)).
5. **Above HidBth, after patching the cached SDP descriptor** (`HKLM\SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices\<MAC>\CachedServices`).
   This is the only near-miss.
   - Declaring 0xF1 there would let `HidD_SetFeature` send the switch. One project does this for a
     Magic Keyboard ([LesleyMurfin/magic-tray](https://github.com/LesleyMurfin/magic-tray)), and one
     does it from a kernel filter for the mouse
     ([LesleyMurfin PR #52](https://github.com/LesleyMurfin/magic-mouse-v3-windows-fix/pull/52)).
   - But the touch reports vary in length with the number of fingers. Any single declared length makes
     HIDClass split or drop most of them (point 4).
   - The cache patch is also wiped whenever the mouse is re-paired.
   - The one project that got further padded the reports with a kernel filter.

**Conclusion:** the Bluetooth case needs a kernel-mode lower filter under HidBth. Every working Windows
solution found does exactly that: Apple's Boot Camp `applewirelessmouse.sys`, Magic Utilities, and the
test-signed KMDF projects. A kernel driver loads with Secure Boot on only if Microsoft has signed it
(attestation, which needs an EV certificate). The per-PC self-signed certificate approved for Orchard
works for user-mode drivers only. So it was not attempted here. `MagicMouseCore.c` is kernel-safe, so
it can go into a kernel filter if that changes. Upstreaming to MagicTrackpad2ForWindows, whose
maintainer already signs drivers, is the free route.

## Prior art (how others do it)

| Project | How | Bluetooth | Signing |
|---|---|---|---|
| [Rain9333/MagicMouse2DriversWin10x64](https://github.com/Rain9333/MagicMouse2DriversWin10x64), [tealtadpole/MagicMouse2DriversWin11x64](https://github.com/tealtadpole/MagicMouse2DriversWin11x64) | Repackage Apple's Boot Camp `AppleWirelessMouse.sys`: an INF that includes `hidbth.inf` and adds the `applewirelessmouse` LowerFilter on the BTHENUM device (`PID&0269`, `030d`; no `0323`) | Yes, kernel lower filter | Apple-signed; Apple's licence covers Apple hardware in Boot Camp |
| [sbagirici/apple-magic-mouse-scroll-fix-windows](https://github.com/sbagirici/apple-magic-mouse-scroll-fix-windows), [avoidiocy/magic-mouse-scroll-windows](https://github.com/avoidiocy/magic-mouse-scroll-windows), [deminden/magic-scroll-windows](https://github.com/deminden/magic-scroll-windows) | Register Apple's same binary as LowerFilter for the USB-C mouse too | Yes | Apple's binary |
| [daniel0104/magicmouse-win](https://github.com/daniel0104/magicmouse-win), [thinhnh113/magic-mouse-driver-windows](https://github.com/thinhnh113/magic-mouse-driver-windows), [LesleyMurfin/magic-mouse-v3-windows-fix](https://github.com/LesleyMurfin/magic-mouse-v3-windows-fix), [toasty-wheeler/magic-mouse-windows](https://github.com/toasty-wheeler/magic-mouse-windows) | Own KMDF lower filter under HidBth: raw SET_REPORT on the control channel, bigger reads, touch parsing | Yes | Test-signed (Secure Boot off) |
| [wotkosky/magic-mouse-for-windows](https://github.com/wotkosky/magic-mouse-for-windows) | Fork of imbushuo's trackpad driver; KMDF filter on the HID collection | Yes | Test-signed |
| [vrAxiom/MagicMouse](https://github.com/vrAxiom/MagicMouse) | KMDF HID filter plus SendInput from user mode | Yes | Unsigned |
| Magic Utilities (commercial) | KMDF lower filter below hidbth / hidusb (per thinhnh113's notes) | Yes | Signed |
| [saulatalibaig/magic-mouse-enhancer](https://github.com/saulatalibaig/magic-mouse-enhancer) | User mode plus SendInput. Reports that over USB the feature report works with no driver | No (falls back to Apple's driver) | n/a |
| imbushuo / [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) (trackpad) | **UMDF for USB** (`AmtPtpDeviceUsbUm`), **KMDF filter for Bluetooth** (`AmtPtpHidFilter`) | Kernel | Attestation-signed |

The trackpad drivers show the same split this driver hits: UMDF is enough on USB, and Bluetooth
needs a kernel filter for direct access. The OpenMagicMouse integration uses Windows Bluetooth tracing with the Apple mouse driver.
The experimental USB driver uses no code from the projects in the table. Orchard is MIT, and most of those projects are GPL or carry no licence.

## Install

Needs Windows 11 x64, administrator rights, and the mouse **connected with a USB data cable**. (The
Magic Mouse 2 and the USB-C model have their port underneath, so on a cable the mouse is for trying the
touch surface rather than everyday use.)

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\magicmouse\Install-OrchardMagicMouseDriver.ps1"'
```

1. The script checks Windows, the mouse and conflicting drivers.
   - If the mouse is found only on Bluetooth, it stops with exit code 8 and explains why.
2. It picks the mouse's USB interface: the boot-mouse interface if there is one, else MI_00. Override
   with `-Interface MI_01`.
3. It narrows the INF to that one hardware ID and checks the prebuilt DLL's pinned SHA-256.
4. It signs the package on this PC, the same way as the keyboard driver
   ([keyboard-driver.md](keyboard-driver.md), "How the signing works"):
   - creates a new self-signed code-signing certificate `CN=Orchard Magic Mouse Driver (this PC only)`;
   - adds its public part to LocalMachine Root and TrustedPublisher;
   - signs the DLL and a catalog built with Windows' MakeCat engine;
   - **deletes the private key** and checks that it is gone.

   No test signing, no Secure Boot or BCD change.
5. It arms a SYSTEM scheduled task, "Orchard Magic Mouse driver safety revert". The task removes
   everything 10 minutes later, or at the next start-up, unless the install is confirmed.
6. It runs `pnputil /add-driver /install`, binds the interface explicitly if Windows keeps its own
   driver, and checks that the interface and its mouse device run.
7. When it says **CONFIRM ON THE MAGIC MOUSE**, slide one finger up and down on the top surface within
   90 seconds. The script watches only wheel input from that mouse (Raw Input) and needs three
   detents' worth.
   - Confirmed: the driver stays and the task is deleted.
   - Not confirmed: everything is removed again and the mouse goes back to Windows' own driver.

Options: `-NaturalScrolling`, `-ScrollSpeed 150`, `-MiddleClick Tap|Click|Off`, `-NoInertia`,
`-NoSwipe`, `-ConfirmSeconds 120`, `-Interface MI_xx`, `-Force` (install despite another driver; not
recommended).

Exit codes:

| Code | Meaning |
|---|---|
| 0 | Installed and confirmed |
| 1 | Failed (undone) |
| 2 | DLL hash mismatch |
| 3 | Signing failed |
| 4 | Another driver on the interface |
| 5 | Not Windows 11 x64 |
| 6 | Needs admin |
| 8 | Mouse not on USB (or Bluetooth only) |
| 9 | Windows did not start the driver (undone) |
| 10 | Not confirmed in time (undone) |

Logs, including the driver's diagnostics and Windows' reasons if the package or device was refused,
are in `%ProgramData%\Orchard\magicmouse-driver\logs`.

## Uninstall

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\magicmouse\Uninstall-OrchardMagicMouseDriver.ps1"'
```

The uninstall script:
1. runs `pnputil /delete-driver oemNN.inf /uninstall /force` for every package whose catalog is
   `OrchardMagicMouse.cat`, rescans, and re-enumerates the mouse if needed;
2. checks that the mouse is back on Windows' own driver;
3. removes the `CN=Orchard Magic Mouse Driver` certificates from Root, TrustedPublisher (and My);
4. deletes the settings key, the safety task and the state file.

It touches nothing else. Exit code 0 means everything is gone.

## Verified here (no mouse attached)

| Item | Result |
|---|---|
| C core (`build.ps1 -Test`) | 37 tests, 7,346,602 checks, AddressSanitizer, 0 failures, covering: shared vectors, every touch field round-tripped for all 16 IDs, 300,000 fuzzed reports fed through parser *and* engine with invariants checked, 100,000 bit-flipped and truncated valid reports, the descriptor checked by an independent HID item walker (bit offsets, sizes, multipliers), scroll direction and natural mode, axis lock, start threshold, acceleration, speed scaling, high resolution versus whole detents, no scroll while the mouse moves, click cancels scroll, inertia (coasts, decays, finishes, stops on touch, move, click or setting, bounded when the timer is late or the clock jumps), tap rules, middle by click, swipes (direction, once per swipe, vertical, too short or too slow, opposite fingers), palms and grip fingers, the queue merge and drop. Also compiles warning-free with `/kernel /W4 /WX` |
| C# (`dotnet test`) | 45 tests pass: the original 14, the 28 shared vectors and the settings mirror |
| Driver DLL | Builds warning-free (`/W4 /WX`) against UMDF 2.15 from the NuGet WDK. Exports `FxDriverEntryUm`, no CRT DLL dependency. SHA-256 pinned in `prebuilt/package.json` |
| INF | InfVerif `/w` and `/h`: valid. Inf2Cat signability: no errors, no warnings. The narrowed INF the script writes also passes InfVerif |
| Scripts (`tests/Test-SetupScripts.ps1`) | 34 checks on PowerShell 7.6 and Windows PowerShell 5.1: both scripts parse, the helpers compile on both, the interface picker, INF narrowing, the catalog holds both hashes and rejects a changed file, the scroll-confirmation logic, and both scripts exit 6 without admin and create nothing |
| Install on a PC, loading with Secure Boot on, anything on a real mouse | **Not done**: no mouse here, and no elevated install was run (as instructed) |

## Needs a real mouse

One install attempt answers most of these: the log keeps the driver's diagnostics even when it reverts.

1. **Does the mouse send touch reports over USB at all, and on which interface?** Linux does not enable
   multitouch on the USB Magic Mouse 2 / USB-C. Its probe stops early because the mouse registers
   several USB interfaces (Linux commit 0b91b4e4dae6). magic-mouse-enhancer reports that the feature
   report works over USB. Look at `multitouch=` and `lengths={…}` in `OrchardMouseInfo`, and retry
   with `-Interface MI_01` if needed.
2. Whether the USB reports have the same layout as on Bluetooth (0x12, 14 + 8·N). Check the length
   histogram.
3. **The scroll direction.** Linux says touch Y is inverted relative to pointer motion and negates it.
   The engine assumes the result grows towards the user. If scrolling runs the wrong way,
   `NaturalScrolling` flips it, and the default sign in `DirectionSign()` should be changed.
4. Whether mouhid sets the resolution multiplier to 120 and scales the wheel by it. If scrolling is far
   too fast or slow, set `WheelResolution` to 8 and reconnect.
5. Tuning: active area, palm size, tap, swipe and inertia constants (`MM_*` in `MagicMouseCore.h`).
6. Whether the mouse drops out of multitouch mode by itself. The driver switches again when plain
   reports return; this is rate-limited to once per 5 s.
7. That Windows loads the per-PC-signed UMDF package with Secure Boot on. The design is the same as the
   keyboard driver's, which is also still waiting for its first hardware run.

## Building (developers)

```powershell
pwsh drivers/magicmouse/build.ps1 -Test                       # C tests (AddressSanitizer)
pwsh drivers/magicmouse/build.ps1 -WdkRoot D:\Tools\WDK\10.0.26100.6584\c -UpdatePrebuilt -LockFile D:\Tools\orchard-build.lock
pwsh drivers/magicmouse/tests/Test-SetupScripts.ps1           # install/uninstall script tests (no admin)
dotnet test tests/Orchard.MagicMouse.Protocol.Tests           # C# parser and settings
```

The build needs the same tools as the keyboard driver: Visual Studio Build Tools with the x64 C++
tools, and the WDK NuGet package unpacked anywhere. `-LockFile` holds the file exclusively for the
whole build, for machines that must run one build at a time. Commit `prebuilt/` after `-UpdatePrebuilt`.

## Limits

- USB only (see above). x64 only, Windows 11 only (`MsHidUmdf.inf`).
- The 2009 Magic Mouse (`0x030D`) is Bluetooth-only, so it is not covered, although the parser and
  engine handle its reports.
- Battery level is not reported while the driver runs on the interface. The presented mouse has no
  battery collection.
- A different USB port is a new device to Windows; run the install again there.
