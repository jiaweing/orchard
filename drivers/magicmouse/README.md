# OrchardMagicMouse filter (EXPERIMENTAL)

**Not for normal use.** This is a KMDF lower-filter **source skeleton** for Magic Mouse 2 (0x0269) and the
USB-C Magic Mouse (0x0323) over Bluetooth. It has **not been compiled** (no WDK on the authoring PC),
**not been run on hardware**, and is **not signed**. It could only load with Secure Boot off and Windows
test signing on. It is not built in CI and Orchard does not offer to install it.

- What it does, build notes and open hardware questions: [kmdf-filter/BUILD-NOTES.md](kmdf-filter/BUILD-NOTES.md)
  and `HW-CHECK` comments in `kmdf-filter/Bth.c`.
- Why a kernel filter is needed and how it could be signed: [docs/driver-research.md](../../docs/driver-research.md) section 3-4.
- The app-side protocol (frame parser, IOCTL codes) lives in `src/Orchard.MagicMouse.Protocol` and is unit-tested.

Written from Microsoft documentation and the byte formats documented in Linux `hid-magicmouse.c`; no
code from GPL or unlicensed projects. MIT, like the rest of Orchard.
