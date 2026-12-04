# Notes for the driver side (trackpad, Magic Mouse, Fn)

Orchard's app is user mode only. These are the points where a driver would plug in, and what the app
already expects.

## What the app already does

- Detects an Apple trackpad Precision Touchpad driver by finding a HID collection with usage page 0x0D,
  usage 0x05 under the Apple device (USB 0x05AC or Bluetooth 0x004C, grouped by container ID).
- Writes Windows' own touchpad gesture settings (see touchpad-settings.md); it does not interpret touches.
- Treats **F24 from an Apple keyboard as Fn**. A keyboard filter or a descriptor fix that reports Fn as
  keyboard usage 0x73 (F24) makes Orchard's whole Fn layer work (Fn+F-keys, Fn+arrows, Fn+Backspace).
- Reads battery from the vendor collection FF00:0014 (report 0x90) and from the Bluetooth battery
  device property `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`. If a driver takes over the device, keeping
  FF00:0014 exposed (or filling that property) keeps battery working.
- Shows a placeholder Mouse page with connection and battery.

## Open questions

1. Which PTP driver will Orchard point users to or bundle: imbushuo/mac-precision-touchpad (no USB-C
   0x0324) or the MagicTrackpad2ForWindows fork (signed, USB-C, battery)? Licensing and signing decide
   whether it can ship inside Orchard's installer.
2. Does the chosen driver keep the vendor battery collection (FF00:0014) visible, or does it report
   battery another way? Orchard needs one of the two.
3. Magic Mouse: is a filter driver that turns surface touches into wheel/horizontal scroll (and maybe
   Precision Touchpad-style gestures) feasible and signable? What should the app expose (scroll speed,
   natural scrolling, swipe actions)?
4. Fn on Magic Keyboard 2015/2021/2024: will the driver side provide a keyboard filter (or a Bluetooth
   descriptor patch) that turns the vendor Fn bit into F24 or another code? If it picks a different code,
   tell the app side so `KeyRemapEngine` can accept it.
5. Lock key (2021+, Consumer 0x019E) and Eject (Consumer 0xB8 in report 1 on A1843) are also invisible to
   user mode; same filter could map them (e.g. to F23).
6. Does the driver change the device's container or hardware IDs? Orchard groups collections by
   `DEVPKEY_Device_ContainerId` and parses VID/PID from interface paths.
7. Haptic click strength / force click: if the driver exposes it, should Orchard show it on the Trackpad
   page (Windows' own `ClickForceSensitivity` and `FeedbackIntensity` values exist on 24H2+)?
