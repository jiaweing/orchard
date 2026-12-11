# Orchard keyboard driver (Magic Keyboard Fn/globe key)

Windows' own keyboard driver throws away the globe/Fn key of Apple's Magic Keyboard, so no app can see
it. This small driver fixes that for the **Magic Keyboard USB-C (2024) connected by cable**: A3203
(PID 0x0320), and the Touch ID models (PID 0x0321, and 0x0322 with numeric keypad). The globe key works
as **Left Ctrl** by default, or as **F24** so Orchard's Fn layer ("treat F24 as Fn") can use it.

Over **Bluetooth**, driver **1.5.0.0** puts the same user-mode DLL on the keyboard's Bluetooth HID
collection in place of Windows' kbdhid, with the same Fn rewriting and guard. **Run live on 6 December
2026: works over Bluetooth** (globe gives Left Ctrl through the driver, install confirmed and kept; see
"What has been verified"). The cable path is unchanged from 1.4.0.0. Up to Orchard 0.3.7 one install
covered one transport; **since Orchard 0.3.8 one install covers both** (the script asks you to plug in or
unplug the cable half way; see "Modifier layout and both connections (driver 1.7.0.0)" below).
`-Transport Usb` and `-Transport Bluetooth` still install one transport only.

**Driver 1.6.0.0** (Orchard 0.3.7) also makes the **lock key** (top right, HID Consumer 0x019E) work: it
becomes **forward Delete** (VK_DELETE, not Backspace), on whichever transport the driver is installed for.
See "The lock key (driver 1.6.0.0)" below. Installed and confirmed over Bluetooth on 7 December 2026; the
lock key was tested by hand over the cable on 11 December 2026.

**Driver 1.7.0.0** (Orchard 0.3.8) also does the **modifier layout** in the report: Command swapped with
Option (Command = Alt, Option = Windows key) or with Control, as set by the Keyboard tab's "Layout". Windows
then gets real presses of the swapped keys. **Not yet run live**: installing it needs the person at the
keyboard (see "Install").

Files: `drivers/keyboard/` (driver source, INF, prebuilt x64 and ARM64 DLLs, install and uninstall
scripts with their C# helper, tests).

## What it does

- Every ordinary key, media key and Apple vendor report reaches Windows exactly as the keyboard sends it.
- When the globe key is down, the driver sets the Left Ctrl bit (or adds F24) in the same keyboard
  report **and clears the Fn bit itself**, because Windows cannot translate that bit and, when it is
  there, misses the next release (see "Stuck Ctrl: the cause, found on 5 December 2026"). When globe is
  released, the next report goes up untouched. Each report is a full snapshot of the keys held, and the
  driver rewrites each one on its own, so Left Ctrl follows the physical globe key both ways, for as
  long as it is held, with any other keys. With `FnMapping=None` the driver adds nothing, but since
  1.4.0.0 it still takes the Fn bit out, so (unlike Windows' own driver) a key typed while globe is held
  never stays down.
- **A lost report cannot leave Ctrl held** (the key-state guard, added after the first live test; see
  "Stuck Ctrl on 4 December 2026" below). While globe is held, the driver asks the keyboard for its
  current keys (HID GET_REPORT) every 250 ms. Since 1.4.0.0 an answer can only **release** keys the last
  report had down (never press one), and it is used only when an earlier poll showed globe held (so this
  keyboard's GET_REPORT is known to reflect globe) **and** the next poll gives the same answer with no
  report in between. Until then answers are only probes. So a keyboard whose GET_REPORT lags or answers
  zeros can never cut a real hold; a release that really got lost is put right in about half a second.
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
  is kept in memory only, to resend or release it. Only with the installer's `-Diagnostics` switch
  (registry `DiagTrace=1`) does it also write `OrchardTrace`: the last 48 reports as time, source,
  report ID, length and the Fn bit in and out. No key codes, no other bits. The switch is turned off
  again after a confirmed install.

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
- At the time this was read as lost reports (a failing Genesys hub next to the keyboard), and driver
  1.2.0.0 added the key-state guard for that. **That theory was wrong**: see the next section.

What changed (driver 1.2.0.0): the key-state guard above, an all-keys-up report on query-remove,
query-stop, surprise removal, D0 exit and reader failure, and the `FnMapping` resend. The installer now
confirms with globe pressed and released on its own (read from the cable keyboard by Raw Input, so no
app such as Notion can take it as a shortcut), then checks for 1.5 s that Windows lets go of Left Ctrl,
and reverts at once if not.

### Stuck Ctrl: the cause, found on 5 December 2026

The second live test (driver 1.2.0.0, keyboard plugged straight into the PC, no hub, Bluetooth unused)
failed the same way: one globe press and release, Windows got Left Ctrl down and never up, and the
guard's polls did not help. So no report was being lost. The cause is in how Windows' kbdhid handles
the Fn bit, read in this PC's `kbdhid.sys` and `hidparse.sys` (10.0.26100.9818) with Microsoft's public
symbols:

1. For each report kbdhid gets the list of usages that are on (`HidP_GetUsagesEx`). The vendor Fn usage
   FF:0003 sits in the keyboard collection's report 1, so it is in that list, after Left Ctrl.
2. kbdhid diffs the list with the one it kept from the previous report and translates the breaks, then
   the makes, with `HidP_TranslateUsageAndPagesToI8042ScanCodes`. hidparse translates only usage pages
   0x07 (keyboard) and 0x0C (consumer). For any other page it stops at once with
   `HIDP_STATUS_I8042_TRANS_UNKNOWN`, and by then the usages before it (Left Ctrl) are already queued.
3. When that call fails, kbdhid skips the step that stores the new list as "previous".

So the globe-down report (Ctrl + Fn) gave Windows a Ctrl press, but kbdhid kept "nothing held" as the
previous state. The globe-up report ("nothing held") then diffed as no change, and no Ctrl release was
ever made. That explains everything seen: Ctrl stuck after one tap; a hand-sent Ctrl key-up undone by
the next report while globe was held (every such report diffs against the stale state and presses Ctrl
again); A and X stuck on 4 December (typed with globe held, so their releases were lost the same way).
The guard could not help, because the keyboard's true state was exactly what Windows had been sent.
On 5 December it was not `FnMapping=None` that released Ctrl (the last report had globe up, so there was
nothing to resend) but the installer's key-ups. Windows' own driver does the same with the Fn bit, but
there a globe press alone queues nothing, so it goes unnoticed (a key released while globe is held
stays "held" without auto-repeat).

What changed (driver 1.3.0.0): whenever the driver maps globe, it **clears the Fn bit** in the report it
sends up, so kbdhid sees only usages it can translate. The kill-switch resend for `FnMapping=None` goes
without the Fn bit too. The unit tests now model kbdhid as it really works (usage diff, a failed
translation skips the state update) instead of "Windows holds the last report". They reproduce the
1.2.0.0 failure (Ctrl and A/X stuck) and show the new reports release every key.

### Which build failed, and driver 1.4.0.0 (5 December 2026, evening)

The install log of 5 December 02:21 (`install-20261205-022138.log`: "Left Ctrl did not come back up
within 5 s", revert, driver removed at 02:36) ran DLL SHA-256 `AA82072D...`, which is **driver
1.2.0.0**, the build that still let the Fn bit through. Driver 1.3.0.0, with the fix above, was built at
11:24 the same morning and shipped in the 0.3.1 zip, but was never installed. Orchard 0.3.1 itself only
added an app-side guard for Orchard's own remapped keys; it does not touch Left Ctrl from this driver.

The kbdhid cause was checked again independently on this PC's `kbdhid.sys` (disassembled with
`dumpbin`): in the read completion, the break and make calls to
`HidP_TranslateUsageAndPagesToI8042ScanCodes` (at 0x140003AFB and 0x140003B69) both jump on a failed
status (`js 0x140003CE6`) past the code at 0x140003B7D that makes the current usage list the "previous"
one. So a report that carries FF:0003 delivers what was translated before the vendor usage (Left Ctrl)
and leaves kbdhid's state stale; the release that follows diffs as no change. The release is lost in
Windows' keyboard class driver, above Orchard's driver, and the only fix a user-mode driver can make
is the one it makes: never let the vendor usage reach kbdhid.

What changed (driver 1.4.0.0):

- The Fn bit is taken out in **every** mode, `None` included.
- The key-state guard can no longer cut a real hold. In 1.3.0.0 the first GET_REPORT answer 20 ms
  after a globe press was sent up even before the keyboard was known to report globe in GET_REPORT; on
  a keyboard that answers zeros, that released Ctrl 20 ms into the first two holds. Now answers before
  that are only probes, a trusted answer may only release keys, and only when two polls in a row agree
  (see "What it does"). `OrchardGuardStats` shows the probes as `ignored=N`.
- Tests: ten-minute globe holds with Ctrl+K against GET_REPORT answers that are always zero, one report
  late, a stray "globe up" now and then, or invent a key: Ctrl is never released early and goes up exactly
  at globe up.

### The lock key (driver 1.6.0.0, 7 December 2026)

Where the key arrives: on the A3203 the lock key is **Consumer usage 0x019E (AL Terminal Lock) in keyboard
report 1**, data bit 67 (wire byte 9, mask 0x08), right after Fn (mask 0x02). The same bit over the cable
(the 207-byte descriptor the keyboard returned on 4 December) and over Bluetooth (the keyboard's SDP
record). The keyboard's own consumer collection (report 0x52) has only the media keys, and the vendor
collections carry no key, so there is no other report an app could read it from.

What Windows does with it: nothing useful, and worse. `hidparse.sys` (10.0.26100.9974 on this PC) turns
consumer usages into scan codes from a table of just eight entries (at `.data+0x140`: 0x224, 0x225,
0x226, 0x227, 0x221, 0x22A, 0x223, 0x18A, the browser and mail keys; read from the file with `dumpbin`,
the lookup at `0x180006CB0` scans it and returns 0 for anything else). For 0x019E,
`HidP_TranslateUsageAndPagesToI8042ScanCodes` therefore fails with `HIDP_STATUS_I8042_TRANS_UNKNOWN`,
exactly like the Fn usage (see "Stuck Ctrl: the cause"): no key comes out, and kbdhid skips its state
update, so a key typed while the lock key is held stays down in Windows. That is the case with Windows'
own driver and with Orchard drivers up to 1.5.0.0, which passed the bit through. Raw Input cannot see it
either (kbdhid holds the keyboard collection), which is why Orchard 0.3.6's app-side "Lock key" setting
had nothing to read on this keyboard.

What 1.6.0.0 does, on the cable and over Bluetooth (both go through the same report code):

- The lock bit **never goes up** to kbdhid (cleared in every mode, like Fn), so it can no longer freeze
  kbdhid's key state.
- While the lock key is held, the driver adds **keyboard usage 0x4C (Delete Forward)** to the same report:
  in a free slot of the six-key array (if all six are taken, Delete waits for a free one, as F24 does).
  kbdhid turns that into an ordinary Delete key (scan code E0 53, VK_DELETE): auto-repeat, Shift+Delete and
  Ctrl+Delete all work as on any keyboard, and it works without Orchard running. Backspace (0x2A) is never
  touched; globe and Fn are handled exactly as before. Globe + lock gives Ctrl + Delete.
- The descriptor parser now records the key array even when it does not reach F24: over Bluetooth the
  array stops at 0x65, which still covers 0x4C. The driver logs where it found the lock key in
  `OrchardFnLayout`, e.g. `... lock=67 delete=array` (`lock=none/0` if the keyboard has no lock usage).
- The key-state guard covers the lock key as it covers globe: while it is held, GET_REPORT polls can
  release a Delete whose release report was lost; the all-keys-up report and the kill switches release it.
- `LockMapping` under the same Parameters key chooses what it does: `Delete` (default, also when the value
  is missing) or `None` (the bit is still removed, no key is added). REG_DWORD 0 / 1 work too. Like
  `FnMapping` it applies at once (the last report is re-sent). The installer's `-LockMapping Delete|None`
  writes it; Orchard's Keyboard tab writes it through its elevated helper when you change "Lock key".
  Every emergency stop (installer, window close, uninstall) sets `LockMapping=None` together with
  `FnMapping=None`.

On the Touch ID models (PIDs 0x0321 and 0x0322, untested) the Touch ID key is the same usage, so it would
become Delete as well; Windows cannot use their fingerprint sensor over this interface anyway.

Nothing in the INF's install sections or model lines changed in 1.6.0.0; only the DLL (and its version) did.

### Modifier layout and both connections (driver 1.7.0.0, Orchard 0.3.8)

**Why in the driver.** Up to 0.3.7 Orchard swapped Command and Option with its keyboard hook: it swallowed the
real key and sent the other one with `SendInput`. Apps that ignore injected input (Raycast bound to the Windows
key) never saw a Windows key from Option, and injected keys can trip game anti-cheat. The driver already
rewrites report 1, which carries the eight modifier bits (keyboard usages 0xE0 to 0xE7, data byte 0 on both
transports), so it now swaps them there and Windows gets real key presses.

**What the driver does.** `ModifierLayout` under the same Parameters key: `Native` (default, also missing or
unknown values; REG_DWORD 0), `SwapCommandOption` (Command = Alt, Option = Windows key; DWORD 2) or
`SwapCommandControl` (Command = Ctrl, Control = Windows key; DWORD 1), the names of Orchard's "Layout" setting.
Left swaps with left and right with right. The swap comes first, on the keys as pressed; globe's Left Ctrl is
added after it, so globe is Left Ctrl in every layout (with `SwapCommandControl` that means globe and Command
both give Left Ctrl, and Orchard's Mac shortcuts cannot tell them apart). Shift is never touched. The swap adds
no key, and every report carries the whole modifier state, so it cannot leave a key held; a change of the value
re-sends the last report with the new layout, so a held modifier moves to its new meaning at once. The swap
needs all eight modifier bits in the report the Fn bit is in (`mods=yes` in `OrchardFnLayout`); otherwise only
it is skipped. A lone tap of the key that is now the Windows key is a real Windows key press and release, so
Start opens.

**What Orchard does.** It reads `ModifierLayout` (and follows changes within a second) and, for each Apple
keyboard, whether the device node above it runs Orchard's driver 1.7.0.0 or later (driver provider and
`DEVPKEY_Device_DriverVersion`). For such a keyboard it works out the physical key behind the driver's swap
and changes only what is still different from its own setting: with both the same, modifier keys pass through
untouched. Keyboards without the driver are swapped by the hook as before. Changing "Layout" on the Keyboard
tab writes `ModifierLayout` through Orchard's elevated helper (`Orchard.exe --set-modifier-layout <name>`;
Windows asks for permission); cancelled, Orchard makes up the difference itself. The install passes the
setting as `-ModifierLayout`. **Right Option as Fn stays in Orchard**: Fn is Orchard's layer (Fn + arrows,
Backspace, top row), whose output Orchard sends itself anyway, so moving only the key into the driver would
gain nothing. Orchard recognises the physical Right Option behind the swap (it arrives as Right Windows with
`SwapCommandOption`) and swallows it as before. The swap stays while Orchard is paused or closed; pick "As
Windows sees it" to turn it off.

**Settings that appear later.** Adding a driver package can recreate the service key without its Parameters
key (the 7 December install ran with no values at all). Up to 1.6.0.0 a device that started then kept the
defaults until it restarted. 1.7.0.0 looks for the key again every 2 seconds while it is missing or cannot be
watched, and opens it again on every change, so values written afterwards apply at once. The installer writes
the values before and after each package; Orchard's helpers create a missing Parameters key under an installed
driver.

**Both connections in one install.** With `-Transport Auto` (the default, what the Keyboard tab runs):

1. The connection the keyboard uses now goes first (the cable when it is plugged in). Its package has only that
   connection's model lines, so the keyboard on the other connection keeps Windows' own driver and keeps typing
   (plug in the cable or switch over if typing stops). It is confirmed with globe as before; the safety task
   and window-close stop cover it as before.
2. Confirmed, the script asks you to **unplug the cable** (for Bluetooth) or **plug it in** (for the cable),
   within 2 minutes (or `-ConfirmSeconds` if longer); Esc in the window skips this part. Over Bluetooth it first
   checks the keyboard is paired at all (registry, since the cable keeps Bluetooth disconnected). Then the Left
   Shift check proves the keyboard types over that connection on Windows' own driver.
3. `state.json` gets `pendingTransport`, the safety task is armed again, and a second package goes on: the INF
   exactly as shipped (both connections), signed in step 3 of the install with the same per-PC certificate
   before its private key was deleted. Globe is confirmed over the second connection.
4. Confirmed: `transports` lists both, the safety task is removed, exit code 0. Anything else (skipped, not
   switched in time, not confirmed, a stuck key, the window closed, a restart) undoes **only the second
   package**: the uninstall script with `-IfNotConfirmed` sees `pendingTransport`, removes every package but the
   confirmed first one, resets the second connection's device nodes, points the shared UMDF service back at the
   kept package (and puts the service key back if the removal took it), and restores `FnMapping`,
   `LockMapping` and `ModifierLayout`. Exit code 12: confirmed on the first connection only.

So the keyboard always types on both connections: with the confirmed driver on the first, with Windows' own or
the confirmed driver on the second. A connection whose device node is not there at install time keeps
Windows' driver until it is confirmed in step 3; a device node an earlier install left on the Orchard stack
that is not connected now is removed first, so it cannot come back on an old, unconfirmed configuration.
After a confirmed Auto install two Orchard packages stay in the Driver Store (one per connection, the same
DLL); the uninstall removes both.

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

Needs: Windows 11 (x64 or ARM64), administrator rights, and the keyboard connected **with a USB-C data
cable or over Bluetooth**, and you at the keyboard for the whole run. By default (`-Transport Auto`, also the
Keyboard tab) one run sets up both connections: the steps below run for the connection in use now, then the
script asks you to plug in or unplug the cable and repeats the Left Shift check and the globe confirmation
for the other one (see "Modifier layout and both connections (driver 1.7.0.0)").

From the repository (or Orchard's release folder), run (`-Diagnostics` is optional; it logs the
driver's Fn trace and guard counts, no key codes, and is recommended until a live install has been
confirmed):

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1" -Diagnostics'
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
   `None` it is the left Control key (the left Command key with `-ModifierLayout SwapCommandControl`).
4. Confirmed: the driver stays, and MI_00 is bound to Microsoft's WinUSB (`winusb.inf`) with
   `DeviceInterfaceGUIDs = {6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}`, which Orchard's battery reader
   opens. If MI_00 is already bound that way, nothing changes. Not confirmed in 90 seconds (or the
   keyboard does not type): the script removes everything again and the keyboard returns to Windows'
   own driver.

Two more safety nets:

- Before installing, the script registers a SYSTEM scheduled task, **"Orchard keyboard driver safety
  revert"**, that removes the driver **10 minutes later and at the next start-up** unless the install was
  confirmed. If the PC restarts mid-install, the driver still comes off. Confirmation deletes the task.
- Closing the script window while the install is unconfirmed sets `FnMapping=None`, asks the safety task
  to start **at once** (without waiting for `schtasks`, which on a busy PC can take longer than the few
  seconds Windows gives a closing window), and releases the modifiers. The task's 10-minute and start-up
  triggers stay armed whatever happens. Ctrl+C and Ctrl+Break are ignored meanwhile, so a stray C typed
  while Ctrl is held cannot kill the script half-way.
- A revert first sets `FnMapping=None` and sends key-ups, then **hands the removal to the SYSTEM safety
  task** and follows its log in the window. Closing the window from then on does not stop the removal.
  On 5 December the PC was so busy that the removal took 8 minutes (3.5 of them just starting
  PowerShell), so the wait is up to 25 minutes, the task may run for an hour, and nothing in the removal
  is killed for being slow. If the task cannot be started, the script runs the uninstall itself.
- The uninstall script runs one copy at a time (a later run waits for the earlier one), and a run that
  finds everything already removed exits 0. It also works when its helper file is already gone (it then
  skips only the device check and the key-ups). On 5 December a second, late safety-task run failed for
  exactly that reason.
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
  (5 min), the WinUSB bind (3 min), event-log reads (30 s). The removal is the exception: it is never
  cut short (the window follows it for up to 25 minutes, then leaves it running; `pnputil
  /delete-driver` gets 15 minutes before the uninstall script stops waiting for it);
- shows its window again (restores and flashes it) for the confirmation if it was minimised or hidden.

Options: `-FnMapping F24` (or `None`) to start with another mapping; `-LockMapping None` (driver 1.6.0.0)
to keep the lock key doing nothing instead of Delete; `-ModifierLayout SwapCommandOption` (or
`SwapCommandControl`; default `Native`, driver 1.7.0.0) for the modifier swap in the driver, which the
Keyboard tab passes from its "Layout" setting; `-ConfirmSeconds 300` for a longer
confirmation wait (30 to 600, default 90; the safety task is moved out by the extra time); `-Force` to
install despite another keyboard driver (not recommended); `-SkipWinUsb` to leave MI_00 alone;
`-Diagnostics` to log the driver's report trace (report IDs, lengths and the Fn bit only) and guard
counters at the end of the check:

```powershell
Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1" -Diagnostics'
```

In the trace, a globe tap with the fix in place reads `int id=01 len=10 fn=1>0 LeftCtrl` (Fn arrived,
did not go up to Windows) followed by `int id=01 len=10 fn=0>0 LeftCtrl` (the release).

Exit codes: 0 installed and confirmed (with `Auto`: on both connections); 1 failed (undone); 2 DLL hash
mismatch; 3 signing failed; 4 another keyboard driver found; 5 not Windows 11 or not x64/ARM64; 6 needs
admin; 8 keyboard not found (on the cable or over Bluetooth); 9 Windows did not start the driver
(undone); 10 not confirmed in time (undone); 11 Left Ctrl stayed held after the release (driver removed
at once, keys released); 12 (`Auto`) confirmed on the first connection only, the second was skipped or
undone.

`-Transport`: `Auto` (default, also what the app's Keyboard tab runs) covers both connections, starting
with the one in use now (the cable when it is plugged in; see "Modifier layout and both connections").
`Usb` installs for the cable only, exactly as 1.4.0.0, and exits with code 8 when the keyboard is on
Bluetooth only. `Bluetooth` installs for Bluetooth only (cable unplugged). For those two the package signed
on the PC covers **one transport**: the installer drops the other transport's model lines from the INF
before it builds the catalog, so a cable install never touches the Bluetooth keyboard and the reverse.
Every install replaces the previous one.

### Install for Bluetooth (driver 1.5.0.0, run live on 6 December 2026)

Stay at the keyboard for the whole run (about 5 minutes on a slow PC). The first live run on 6 December
was undone only because nobody pressed globe at the confirmation; the second, with a press, worked.

1. Unplug the keyboard's cable, switch it on, and check it types over Bluetooth.
2. Run (one line):

   ```powershell
   Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1" -Transport Bluetooth -Diagnostics -ConfirmSeconds 300'
   ```

3. Before it changes anything, it asks you to press **Left Shift** on the Apple keyboard (60 seconds),
   to check the keyboard really types over Bluetooth on Windows' own driver. No press: it stops with
   exit code 8 and nothing is installed.
4. When it says **CONFIRM ON THE APPLE KEYBOARD** (it beeps, shows a Windows notification and beeps
   again every 20 seconds while it waits), press the **globe key once and let go** on its own, within
   the confirmation time (90 seconds, or `-ConfirmSeconds`), then leave the keyboards alone for 2
   seconds. If nothing happens, press it again. The check reads the key from the
   keyboard device the driver creates (`...&Col01&Col01`), so it proves the key went through the driver.
5. If the Apple keyboard stops typing at any point, **plug in its USB-C cable**: the keyboard switches
   to USB and types at once on Windows' own driver (the Bluetooth package has no USB lines). The install
   undoes itself if it is not confirmed in time; the safety task also removes it after 10
   minutes or at the next start-up. A Bluetooth collection that is not connected at removal time is
   reset by the uninstall script, so the next connection gets Windows' own driver.

## Choosing what globe does

The driver reads `FnMapping` under
`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters`:

| Value | Globe acts as |
|---|---|
| `LeftCtrl` (default; also missing or unknown values) | Left Ctrl |
| `F24` | F24. Orchard's "Treat F24 as Fn" layer then gives Fn + arrows, Fn + Backspace and so on |
| `None` | nothing (only the Fn bit is taken out, so no key sticks; before 1.4.0.0 reports passed through unchanged) |

REG_DWORD 0 / 1 / 2 work too. The driver watches the key, so a change applies at once without
replugging (it re-sends the last report with the new mapping). Writing the value needs admin rights. Orchard.Core has the same parser
(`KeyboardDriverSettings`) so the app and the driver always agree.

In F24 mode, F24 goes into a free slot of the keyboard's six-key list. If six other keys are already
held, F24 waits until one is released (the keyboard itself reports at most six keys).

The lock key (driver 1.6.0.0) reads `LockMapping` in the same key:

| Value | Lock key acts as |
|---|---|
| `Delete` (default; also missing or unknown values) | forward Delete (VK_DELETE) |
| `None` (also `Off`, `Nothing`) | nothing (only its consumer bit is taken out, so no key sticks) |

REG_DWORD 0 / 1 work too. Orchard.Core's `KeyboardDriverSettings.ParseLock` reads it the same way.

The modifier layout (driver 1.7.0.0) reads `ModifierLayout` in the same key:

| Value | Modifier keys |
|---|---|
| `Native` (default; also `None`, missing or unknown values) | as the keyboard sends them (Command = Windows key) |
| `SwapCommandOption` | Command = Alt, Option = Windows key |
| `SwapCommandControl` | Command = Ctrl, Control = Windows key |

REG_DWORD 0 / 2 / 1 work too. Orchard.Core's `KeyboardDriverSettings.ParseModifierLayout` reads it the same way.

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
USB. It only touches what Orchard created. Exit code 0 means everything is gone, including when an
earlier run had already removed it all. Only one copy runs at a time; a second one waits (up to 30
minutes) for the first.

The install script's own revert and the safety task run the same script with `-KeepWinUsb`: they never
bind MI_00 before a confirmed install, so they leave it as it was. It uses the same no-WMI, time-limited
helpers as the installer.

## Bluetooth

Over Bluetooth the keyboard's report 1 has the same layout as over USB (Fn at byte 9, mask 0x02, on
page 0xFF01 instead of 0x00FF). The keyboard's real Bluetooth descriptor is in the tests, and the
driver's rewriter handles it. The Bluetooth stack is BthEnum, then HidBth + HIDClass, then one HID
collection per top-level collection (`...&Col01` keyboard, `...&Col02` battery), then kbdhid on Col01.

**Driver 1.5.0.0** sits on the keyboard collection Col01 in place of kbdhid, with the same stack as on
USB (HIDClass + mshidumdf, WUDFRd + OrchardKeyboard.dll) but no USB dispatcher:

| Layer on `HID\{00001124...}_VID&0001004c_PID&0320&Col01` (top to bottom) | Whose | Job |
|---|---|---|
| kbdhid, kbdclass (on the child `...&Col01&Col01`) | Microsoft | turn keyboard reports into key strokes |
| HIDClass + mshidumdf | Microsoft (in-box) | the driver's own HID device, one keyboard collection plus a small guard collection |
| WUDFRd + **OrchardKeyboard.dll** | Microsoft (in-box) + Orchard | opens the collection below (`WdfIoTargetOpenLocalTargetByFile`), reads one report at a time, rewrites Fn with the same code and guard as on USB, answers HIDClass |
| HIDClass collection, HidBth | Microsoft | the keyboard over Bluetooth |

- **Descriptor:** HIDClass hands a collection only that collection's reports, so the driver needs the
  keyboard collection's own descriptor. It takes the keyboard's descriptor from the SDP record Windows
  caches (`BTHPORT\Parameters\Devices\<address>\CachedServices`, attribute 0x0206; the address comes
  from the parent device), keeps the keyboard collection (with the global items in force before it) and
  adds a vendor feature collection (page 0xFF00, report ID 0xFE or the next free one) answered by the
  driver itself. For the A3203 there is a built-in copy if the record cannot be read. Because the
  descriptor has two collections, HIDClass names the keyboard child `...&Col01&Col01`, which never
  matches the INF's `...&Col01` lines, so the driver never loads on its own child.
- **Why this place works when a user-mode reader does not:** opening the keyboard collection from an
  app fails with "access denied", but that refusal comes from kbdhid and kbdclass (checked in this
  PC's `kbdhid.sys` and `kbdclass.sys`); HIDClass itself checks only sharing (and SeTcb for user-mode
  callers). With this driver in place of kbdhid, nothing above HIDClass refuses the open, and the
  driver opens it through its own device stack with a file object, as HIDClass requires for collection
  devices.
- **Reads:** one read pending at a time, so a release can never overtake its press. A failed read sends
  all-keys-up and retries after 50 ms, 250 ms, then 1 s. The guard's GET_REPORT polls go to the
  collection below as `IOCTL_HID_GET_INPUT_REPORT`. Feature, output and string requests from above are
  passed down; the guard collection's feature report is answered locally.
- **Diagnostics:** `OrchardTransport` (next to `OrchardFnLayout`) reads, for example,
  `bluetooth descriptor=sdp guardreport=0xFE open=0x00000000 vid=0x004C pid=0x0320`. `open` is the
  status of opening the collection below; the installer prints it when the device does not start.

What is proven and what is not: the descriptor handling, the SDP parser and the Bluetooth report
pipeline are unit-tested (`tests/BtHidTests.c`, with the keyboard's real SDP record, 46,538 checks under
AddressSanitizer, 40,000 fuzz rounds). **Run live on 6 December 2026** (A3203, Windows 11 26200 x64):
HIDClass starts mshidumdf on top of its own collection device, the open through the UMDF reflector
succeeds (`open=0x00000000`, descriptor from the SDP record, guard report 0xFE), and globe reaches
Windows as Left Ctrl through the driver's keyboard child (see "What has been verified"). Not yet seen
live: a GET_REPORT answer over Bluetooth that proves the guard (`trust=unknown` after the run), a
reconnect or sleep, and the Touch ID models.

Places that remain closed to a user-mode driver (Orchard adds no kernel code and does not use test
signing):

| Where | Why UMDF cannot do it |
|---|---|
| Replace HidBth (function driver on `BTHENUM\{00001124...}_VID&0001004C_PID&0320`) | It would have to talk L2CAP to the keyboard. That is done with Bluetooth request blocks: internal IOCTLs (`IOCTL_INTERNAL_BTH_SUBMIT_BRB`) whose data is a kernel pointer. UMDF can only send internal IOCTLs that carry plain buffers (the "Others" style is KMDF-only), and Windows offers no user-mode L2CAP (its Bluetooth sockets do RFCOMM only). |
| Lower filter between HidBth and BthEnum (where Sager1145/magic-keyboard-windows and mtoof/OpenMagicKeyboard sit) | It would receive those same request blocks, sent from HidBth's completion routines. The UMDF reflector cannot take pointer-carrying internal IOCTLs. Both projects use test-signed **kernel** filters here. |
| Filter between kbdhid and HIDClass on the keyboard collection | MagicFn tried it: UMDF cannot return data into a read that kbdhid issues from the kernel. |

The app alone cannot do it either: over Bluetooth Windows' own kbdhid gets the report with the Fn
usage, a globe press alone produces no key event at all, and kbdhid refuses apps that try to read the
keyboard collection. COL02 is only the battery report (0x90).

## Limits

- **Both connections need you to switch the cable once during the install** (Orchard 0.3.8). Skipped or not
  confirmed, the second connection keeps Windows' own driver until the install is run again. The
  two-connection flow has not been run on the keyboard yet; Bluetooth has had confirmed live runs, reconnects
  and sleep over Bluetooth are not yet tested.
- With `SwapCommandControl` in the driver, globe and Command both give Left Ctrl, so Orchard's Mac shortcuts
  treat globe as Command.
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
| kbdhid and the Fn bit (`tests/FnRemapTests.c`) | Windows modelled as kbdhid 10.0.26100.9818 works (usage diff; an untranslatable usage stops the translation and skips the state update): 1.2.0.0's reports reproduce the stuck Ctrl of 5 December and the stuck A/X of 4 December; the 1.3.0.0 and later reports release every key; 3 x 20,000 random globe/modifier/key sequences (Left Ctrl, F24 and None) keep Windows equal to the keyboard with no failed translation; `FnMapping=None` drops the Fn bit too, so no key sticks (Windows' own driver leaves keys typed with globe held down); the opt-in trace holds no key codes |
| Report-rewriting and descriptor parser (`src/FnRemap.c`) | 48 unit tests in all, 571,952 checks, built with AddressSanitizer: A3203 layout (published dump and the keyboard's own 207-byte descriptor), the real Bluetooth descriptor (Fn on 0xFF01, the constant FF00:0003 byte never taken as Fn, no F24 slot, battery report untouched), Fn alone, Fn+K, release orders (no stuck Ctrl), real Ctrl held, other reports untouched byte for byte, short reports, F24 array and bitmap, rollover, long reports, malformed descriptors, 20,000 fuzzed descriptors |
| Key-state guard (`src/FnRemap.c`) | globe down then up leaves Ctrl up; a lost release is fixed by two agreeing polls; polls never press a key and never act before GET_REPORT has shown globe; ten-minute holds against bad GET_REPORT answers are never cut; a stale poll never undoes a newer report; a replayed globe report does not keep Ctrl down; all-keys-up on stop or removal; `FnMapping=None` releases an added Ctrl; keyboards whose GET_REPORT fails or ignores Fn; 3,000 random sequences with lost reports through the queue never end with Ctrl held |
| Install script's confirmation and key release (`tests/Test-SetupScripts.ps1`) | 53 checks in PowerShell 5.1 and 7: press and release confirms only after Ctrl stays up for 1.5 s; Ctrl still held after the release, or no release within 5 s, fails; only the cable keyboard counts; the list of key-ups; the 10-minute SYSTEM task and the pinned hash are still there; the revert goes through the safety task (1 hour limit), slow children are left to finish (checked with a real child process), the uninstall runs one at a time and exits 0 when nothing is left, `-Diagnostics` prints the trace |
| Driver DLL | x64 and ARM64 build warning-free (`/W4 /WX`) against UMDF 2.15, export `FxDriverEntryUm`, right machine type, no CRT DLL dependency |
| INF | InfVerif: valid (including hardware-submission rules) |
| Install and uninstall scripts | parse in Windows PowerShell 5.1 and PowerShell 7; the helper compiles in both; without admin: device listing through cfgmgr32 (0.1 s), the first half of the install up to staging, catalog building, child-process capture with time limit, the safety task's XML format, QuickEdit switch-off |
| Install on real hardware | 4 December 2026 (1.1) and 5 December 2026 02:21 (1.2.0.0, DLL `AA82072D...`, direct port): installs, loads, keyboard child starts, descriptor parsed (Fn bit 65 as expected), globe gives Left Ctrl down, never up (cause: see "Stuck Ctrl: the cause"). 1.3.0.0 and 1.4.0.0 carry the fix, **not yet run live**. |
| kbdhid skipping its state update on a failed translation | re-checked in this PC's `kbdhid.sys` with `dumpbin /disasm` (see "Which build failed") |
| Driver 1.4.0.0 package | x64 and ARM64 build warning-free; 571,952 unit checks (ASan); setup-script tests 53/53 in PowerShell 5.1 and 7; InfVerif valid; per-PC signing dry run without admin (DLL and catalog signed, catalog holds both hashes, test certificate and key deleted) |
| GET_REPORT answer of a live keyboard, loading with Secure Boot on, the 1.4.0.0 trace of a globe tap | **not yet**: needs the user present (run the install with `-Diagnostics`). |
| Driver 1.5.0.0 Bluetooth path (`tests/BtHidTests.c`) | 11 tests, 46,538 checks (ASan): transport from the hardware ID (USB IDs keep the USB path; the driver's own `&Col01&Col01` child is not Bluetooth), the keyboard's real 416-byte SDP record (descriptor 189 bytes, country 0x21, HID 1.11), the keyboard-plus-guard descriptor gives the same Fn layout as the whole-device descriptor (Fn bit 65, 10-byte report), free guard report ID, malformed and fuzzed records and descriptors, globe as Left Ctrl both ways and long holds through the Bluetooth descriptor |
| Driver 1.5.0.0 package | x64 and ARM64 warning-free; INF valid (InfVerif) in full and as the one-transport INFs the installer makes; setup-script tests 97/97 in PowerShell 5.1 and 7 (119/119 with the 0.3.3 installer additions: Left Shift pre-check, beep and notification, `-ConfirmSeconds` and the safety task, Bluetooth diagnostics), including: the USB install sections, model lines and WDF settings identical to 1.4.0.0, the cable package keeps only USB lines, Raw Input patterns for both transports |
| Driver 1.5.0.0 over Bluetooth on real hardware | **Works, 6 December 2026** (A3203, Windows 11 26200.9974 x64, Secure Boot off, no test signing). Run 1 (01:22, log `install-20261206-012204.log`): installed and started (`open=0x00000000`), but no key at all reached the check because nobody was at the keyboard; undone by the safety task, PC left clean. Run 2 (02:55, log `install-20261206-025551.log`): pnputil 97 s, driver running on MsHidUmdf with the keyboard child OK; layout report 0x01, Fn bit 65, 10-byte report; `bluetooth descriptor=sdp guardreport=0xFE open=0x00000000`; at the confirmation 2 key events from the Apple keyboard over Bluetooth through the driver (cable 0, other keyboards 0), 1 press of Left Ctrl from globe; guard polls 1, poll failures 0, reader failures 0; **confirmed**, driver 1.5.0.0 stays installed, globe = Left Ctrl. Not yet: `OrchardTrace` was not written on that run (follow-up), the guard's GET_REPORT trust, reconnect and sleep. |
| Driver 1.6.0.0: the lock key (`tests/FnRemapTests.c`) | 57 tests, 4,847,046 checks (ASan), BtHid 46,538 checks: the lock key found at bit 67 in the keyboard's own USB descriptor and in its Bluetooth descriptor (and bit 66 in the published dump), the key array and Delete's value (0x4C) found on both, including the Bluetooth array that stops at 0x65; lock press gives Delete down, release Delete up, over the cable and Bluetooth, through the kbdhid model with no failed translation, never Ctrl, never Backspace; Backspace alone byte for byte unchanged in every mode, Backspace + lock gives both; globe and Fn reports identical to 1.5.0.0 in every globe mode with either lock setting; globe + lock = Ctrl + Delete (F24 + Delete in F24 mode on the cable); six keys held: Delete waits; rollover kept; the old behaviour reproduced (lock bit passed up: a key typed while it is held sticks) and fixed; the guard releases a lost Delete after two agreeing polls; `LockMapping=None` re-sends without Delete at once; keys-up releases it; 2 x 2 x 10,000 random sequences keep Windows equal to the keyboard; `LockMapping` names; every modifier/button byte with random arrays in six modes |
| Driver 1.6.0.0 package | x64 and ARM64 warning-free (`/W4 /WX`); INF valid (InfVerif `/w` and `/h`); setup-script tests 125/125 in PowerShell 5.1 and 7 (`-LockMapping`, `LockMapping=None` in every emergency stop, DLL version resource 1.6.0.0); app tests for `LockMapping` parsing and the `--set-lock-key` helper |
| Driver 1.6.0.0 on real hardware | Installed and confirmed over Bluetooth on 7 December 2026 (globe confirmation). Lock key tested by hand over the cable (USB) on 11 December 2026; test closed. `OrchardFnLayout` should end in `lock=67 delete=array`. |
| Driver 1.7.0.0: the modifier layout (`tests/FnRemapTests.c`) | 64 tests, 5,071,825 checks (ASan), BtHid 11 tests, 46,538 checks: all eight modifier bits found in the keyboard's own USB descriptor, its Bluetooth descriptor and the published dump; every globe mode x lock setting x layout x 256 modifier states x globe and lock up or down, over the cable and Bluetooth: the modifiers trade places left with left and right with right, globe adds Left Ctrl after the swap, the lock key adds Delete, nothing else changes; a lone Option tap is a real Left GUI press and release; Command + Tab is Alt + Tab; Shift untouched; no swap without all eight bits; other reports untouched; a layout change while a modifier is held moves it at once (resend), the lost-release guard and the kill switch with the swap, keys-up releases swapped keys; 2 x 20,000 random sequences with random layout changes keep Windows equal to the keyboard with the swap; `ModifierLayout` names |
| Driver 1.7.0.0 package and install | x64 and ARM64 warning-free (`/W4 /WX`), DLL version 1.7.0.0; InfVerif `/w` and `/h` valid on the full INF (the both-connections package) and on both one-connection INFs, run by the setup-script tests; setup-script tests 177/177 in PowerShell 5.1 and 7 (two-connection flow and its order, partial undo of the second package, the shared UMDF service key kept, settings written before and after each package, the confirmation key under the Command/Control swap, `-ModifierLayout`, the 2-second settings retry); app tests (402 in Orchard.Core): no double swap for every driver layout and setting, Right Option as Fn and Command shortcuts behind the swap, `ModifierLayout` parsing and helper, install state transports, device refresh |
| Driver 1.7.0.0 on real hardware | **not yet**: needs the person at the keyboard (see "Install"). After the install `OrchardFnLayout` should end in `mods=yes`. |
| hidparse and the lock key | this PC's `hidparse.sys` 10.0.26100.9974 read with `dumpbin`: the consumer table has eight entries, none 0x019E (see "The lock key") |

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
