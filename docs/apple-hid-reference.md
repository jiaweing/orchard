# Apple keyboard, trackpad and mouse HID reference

What Orchard relies on, where each fact comes from, and what Windows lets a user-mode app see.
Sources were read on 2026-12-04. "Unconfirmed" means no primary source was found.

## Vendor and product IDs

Apple uses vendor **0x05AC** on USB and the Bluetooth SIG company ID **0x004C** over Bluetooth. The same
product ID is used on both. Source: Linux `drivers/hid/hid-ids.h`
(<https://raw.githubusercontent.com/torvalds/linux/master/drivers/hid/hid-ids.h>).

| Device | PID |
|---|---|
| Magic Keyboard (2015, A1644) | 0x0267 |
| Magic Keyboard with Numeric Keypad (A1843) | 0x026C |
| Magic Keyboard (2021) | 0x029C |
| Magic Keyboard with Touch ID (2021) | 0x029A |
| Magic Keyboard with Touch ID and Numeric Keypad (2021) | 0x029F |
| Magic Keyboard USB-C (2024) / with Touch ID / with numpad | 0x0320 / 0x0321 / 0x0322 |
| Apple Wireless Keyboard (aluminium, A1314) 2009 / 2011 | 0x0239-0x023B / 0x0255-0x0257 |
| Magic Trackpad / Magic Trackpad 2 / USB-C | 0x030E / 0x0265 / 0x0324 |
| Magic Mouse / Magic Mouse 2 / USB-C | 0x030D / 0x0269 / 0x0323 |

Model numbers A2449/A2450/A2520 to the 2021 PIDs: unconfirmed (hid-ids.h uses names only).

Windows device paths look like `HID#VID_05AC&PID_0267&MI_01&Col01#...` (USB) and
`HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0265&Col01#...` (Bluetooth classic;
`0001` = vendor ID source Bluetooth SIG). Parsed by `HidDeviceId` (tested).

## Fn key

Linux `hid-apple.c` `apple_input_mapping()` maps usage **0x0003** on any of three vendor pages to `KEY_FN`
(<https://raw.githubusercontent.com/torvalds/linux/master/drivers/hid/hid-apple.c>):

- `HID_UP_CUSTOM | 0x0003` = page 0x00FF
- `HID_UP_MSVENDOR | 0x0003` = page 0xFF00
- `HID_UP_HPVENDOR2 | 0x0003` = page 0xFF01

Where the bit lives:

- **Magic Keyboard 2015/2021/2024: inside keyboard report ID 1.** Magic Keyboard 2021 BLE descriptor
  (PID 0x029C): byte 8 bit 1 = FF01:0003 (Fn), bit 3 = Consumer 0x019E (lock key)
  (<https://gist.github.com/xloc/9f1ecca90ca29a9039c2a2468af70763>). USB-C 0x0321 MI_01: last byte of
  the 10-byte report, Fn = 0x02, lock = 0x04 (<https://github.com/Aezakme/MagicFn>). A1843: Fn is
  0x00FF:0003 over USB and 0xFF00:0003 over Bluetooth, Eject is Consumer 0xB8 in report 1
  (<https://github.com/dooperdrew/mackeys-win/blob/main/docs/hardware-findings.md>).
- **Aluminium Apple Wireless Keyboard (A1314): separate vendor report 0x11.** Byte 1: 0x10 = Fn,
  0x08 = Eject. Report 0x13 = power button. Sources: AppleWKHelper.ahk
  (<https://gist.github.com/anonymous/4294405>), uxsoft/AppleWirelessKeyboard
  (<https://github.com/uxsoft/AppleWirelessKeyboard/blob/master/AppleWirelessKeyboardCore/Keyboard/Apple/AppleKeyboardHID2.cs>).

### What Windows user mode can see

`kbdhid.sys` opens the keyboard collection exclusively and only turns keyboard-page (0x07) usages into
key strokes, so **the Fn bit inside report 1 never reaches user mode** (CreateFile on that collection gives
ACCESS_DENIED; Raw Input delivers only make/break codes). Reported for A1843 over USB and Bluetooth by
mackeys-win. Consequences for Orchard:

| Keyboard | Fn readable from user mode | Orchard behaviour |
|---|---|---|
| A1314 (aluminium wireless) | Yes, vendor report 0x11 via Raw Input (RIM_TYPEHID) | Fn layer and Eject work from the HID report |
| Magic Keyboard 2015 / 2021 / 2024 | No | Top row follows the "standard function keys" setting; Fn layer via a stand-in key (Right Option / Right Command) or F24 |
| Any keyboard whose descriptor or driver reports Fn as F24 | Yes, as VK_F24 | Treated as Fn |

### Lock key (Consumer 0x019E)

The top-right lock key of newer Magic Keyboards (the Touch ID key on Touch ID models) is HID Consumer usage
0x019E (AL Terminal Lock). On the Magic Keyboard with USB-C (A3203) it is a button in **keyboard report 1**
(data bit 67, wire byte 9 mask 0x08, in the 207-byte descriptor the keyboard returned on 4 December 2026), next
to Fn and Eject, over the cable and over Bluetooth. The keyboard's own consumer collection (report 0x52) has only
play/pause, fast forward, rewind, next and previous. So, like Fn, the lock key is only visible to Windows'
keyboard driver (kbdhid) or to Orchard's globe key driver.

kbdhid makes no key of it: `hidparse.sys` (10.0.26100.9974) translates only eight consumer usages (0x18A and
0x221-0x22A), so 0x019E fails with `HIDP_STATUS_I8042_TRANS_UNKNOWN`, and like the Fn usage that also makes kbdhid
skip its key-state update (a key typed while lock is held stays down). Checked in the file with `dumpbin`; details
in [keyboard-driver.md](keyboard-driver.md), "The lock key".

Orchard 0.3.6 added a "Lock key" setting (Delete = forward delete, or Nothing) that works wherever Raw Input can
read 0x019E: a collection outside the keyboard collection that declares it (`FnProbe.CollectionReportsLock`).
On the A3203 there is none, so **globe key driver 1.6.0.0 (Orchard 0.3.7)** does it in the report itself: it
removes the 0x019E bit and adds keyboard usage 0x4C (Delete Forward) while the key is held, so Windows gets a
plain Delete key (VK_DELETE). The registry value `LockMapping` (Delete or None) chooses; Orchard's "Lock key"
setting writes it when the driver is installed. Since Orchard 0.3.8 one driver install covers the cable and Bluetooth.
Known workarounds outside Orchard's user-mode scope: patching the cached Bluetooth SDP descriptor under
`HKLM\SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices\<MAC>\CachedServices` so FF01:0003
becomes keyboard usage 0x73 (F24) (admin, Bluetooth only; <https://github.com/Mrlouder/magic-keyboard-helper-windows>),
or a WinUSB/UMDF driver on USB MI_01 (<https://github.com/Aezakme/MagicFn>, jameschealey/fnremap). Orchard
treats F24 from an Apple keyboard as Fn so it cooperates with either.

Orchard still registers Raw Input for pages 0x00FF, 0xFF00, 0xFF01 and Consumer 0x000C:0x01, decodes every
Apple report with `HidP_GetUsages` against the device's own preparsed data, and falls back to the 0x11
layout. The Diagnostics tab logs these reports so new devices can be checked.

## Top row (F1-F12)

The keyboard sends plain F1-F12; the host decides what they mean. Tables from hid-apple.c:

| Key | 2015 table (0x0267, 0x026C) | 2021/2024 table | Orchard on Windows |
|---|---|---|---|
| F1 / F2 | Brightness down / up | same | WMI (built-in panel) or DDC/CI VCP 0x10 |
| F3 | Mission Control (KEY_SCALE) | same | Win+Tab (Task View) |
| F4 | Launchpad (KEY_DASHBOARD) | Spotlight (KEY_SEARCH) | Win (Start) / Win+S |
| F5 | — | Dictation (KEY_MICMUTE) | — / Win+H (voice typing) |
| F6 | — | Do Not Disturb (KEY_SLEEP) | — / Win+N (notification centre) |
| F7 / F8 / F9 | Previous / play-pause / next | same | media virtual keys |
| F10 / F11 / F12 | Mute / volume down / up | same | volume virtual keys |

Fn + Backspace = Delete, Fn + Enter = Insert, Fn + Up/Down = Page Up/Down, Fn + Left/Right = Home/End
(all tables). Linux `fnmode` 1 ("fkeyslast", the Apple default) matches Orchard's default; Orchard's
"Use F1, F2, etc. as standard function keys" is fnmode 2.

## Battery

- Linux polls the battery with `HID_REQ_GET_REPORT` every 60 s on USB Magic Keyboards, Magic Mouse 2 and
  Magic Trackpad 2 after rewriting a vendor collection header (`APPLE_RDESC_BATTERY`, hid-apple.c and
  hid-magicmouse.c). It does not hard-code the report ID.
- Report **0x90** = `[0x90][status bits][charge]` (<https://lkml.iu.edu/2607.0/11399.html>). Magic
  Keyboard 2021 BLE descriptor: vendor collection **FF00:0014**, byte 1 bit 1 = Battery System 0x85:0x44
  (Charging), byte 2 = 0x85:0x65 AbsoluteStateOfCharge.
- Observed samples: `90 01 64` over USB and `90 00 64` over Bluetooth (mackeys-win). Status bit names
  disagree between projects, so Orchard reads Charging from the descriptor with HidP and otherwise reports
  only the percentage.
- FF00:0014 is not held exclusively by Windows, so Orchard reads it with `HidD_GetInputReport` /
  `HidD_GetFeature`, and also accepts 0x90 reports that arrive through Raw Input.
- Fallback: the undocumented Bluetooth device property `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`
  (byte 0-100), which Windows fills for some Bluetooth devices. mackeys-win reports it is not filled for
  the A1843.
- Bluetooth GATT Battery Service (Windows.Devices.Bluetooth) is not used: Magic devices connect over
  Bluetooth Classic HID and keep their battery in the vendor HID collection.

## Trackpad and Magic Mouse

Windows only gives multi-finger gestures to Precision Touchpads. Without a driver, Magic Trackpad shows up
as a mouse. Open-source drivers:

- imbushuo/mac-precision-touchpad: Magic Trackpad 2 over USB (`USB\Vid_05ac&Pid_0265&MI_01`) and Bluetooth
  (`HID\{00001124-...}_VID&0001004c_PID&0265&Col01`); no USB-C 0x0324, no Magic Mouse
  (<https://github.com/imbushuo/mac-precision-touchpad>).
- vitoplantamura/MagicTrackpad2ForWindows: adds USB-C 0x0324, battery and haptics, signed for Windows 11
  (<https://github.com/vitoplantamura/MagicTrackpad2ForWindows>).

Orchard detects an active Precision Touchpad driver by looking for a digitizer **0x0D / touch pad 0x05**
collection on the Apple trackpad (a PTP driver exposes one; the raw device does not).
