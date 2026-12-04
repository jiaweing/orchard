# Driver research: Magic Trackpad, Magic Mouse and Magic Keyboard on Windows

> Imported from the driver research worker's FINDINGS.md (2026-12-04). File locations were updated to this repo's layout: trackpad scripts in `drivers/trackpad/`, the Magic Mouse filter skeleton in `drivers/magicmouse/kmdf-filter/`, the protocol library in `src/Orchard.MagicMouse.Protocol`. How the app uses it is summarised in [driver-integration.md](driver-integration.md).

Date: 2026-12-04. This is for the Orchard app (repo `jiaweing/orchard`, MIT, C#/.NET). No Apple input device was paired to the research PC, so **nothing here was tested on hardware**. Each claim is tagged:

- **[verified]**: checked directly on this PC, such as files downloaded, hashed and signature-checked, INFs read, or code built and tested.
- **[source]**: taken from a cited primary source (Microsoft docs, Linux kernel source, Apple docs, the project's own repo) but not tested here.
- **[third-party]**: claimed by a small or unvetted project, or reasoned by me without a test.

## 1. Recommended plan

| Device | Plan | Test mode? |
|---|---|---|
| **Magic Trackpad 2 (0x0265) and USB-C Magic Trackpad (0x0324), USB and Bluetooth** | At install time, have Orchard download the **Microsoft-signed MagicTrackpad2ForWindows release** (vitoplantamura, GPL-2.0) from GitHub, check the pinned SHA-256 and the Microsoft signer, and install it with pnputil. Use `drivers/trackpad/Install-OrchardTrackpadDriver.ps1`. Windows then treats the trackpad as a Precision Touchpad, so native 2/3/4-finger gestures work. Orchard adds its own UI for the driver's settings (haptics, click, palm rejection, battery) and can add extra gestures by reading the touchpad with Raw Input. | **No** on Windows 11. On Windows 10 the user has to opt in to trusting the maintainer's code-signing certificate. |
| **Magic Mouse 2 (0x0269) and USB-C Magic Mouse (0x0323)** | Scrolling and gestures **cannot be done from user mode** (section 3). A small KMDF lower filter under the Bluetooth HID driver is required. The skeleton is in `drivers/magicmouse/kmdf-filter/`, and the tested C# frame parser is in `src/Orchard.MagicMouse.Protocol` (tests in `tests/Orchard.MagicMouse.Protocol.Tests`). For the signature, the best free route is to **upstream the filter to MagicTrackpad2ForWindows**: its maintainer already has an EV certificate and Partner Center access, and said in issue #33 he may add Magic Mouse 2. Failing that, Orchard needs its own EV certificate (about US$349 a year, organisations only). Until it is signed, Orchard ships only free user-mode mouse features (battery level, button settings), plus an "experimental, Test Mode" option for advanced users. | **Yes**, until the filter is attestation-signed. |
| **Magic Keyboard (all models)** | No driver. Typing works in-box. Orchard does Cmd/Option and media-key mapping with a low-level keyboard hook (or the Scancode Map registry value). **Fn**: Orchard should probe at runtime whether Fn comes on a separate vendor HID collection. If it does, Raw Input can read it; if not, Fn is invisible without a kernel filter. **Touch ID cannot work on Windows.** | No |

### What Orchard can offer for free today, with no Test Mode

✓ = available now, free, Secure Boot on, no Test Mode. — = not possible without a signed kernel driver, or not possible at all.

| Device | Feature | Free today | How / notes |
|---|---|:-:|---|
| Magic Trackpad 2 (0x0265), USB + BT | Precision Touchpad gestures (scroll, zoom, 3/4-finger swipes, tap) | ✓ | MT2FW v2.3 (Windows 11, MS-signed) [verified signature] |
| USB-C Magic Trackpad (0x0324), USB + BT | Precision Touchpad gestures | ✓ | MT2FW v2.3 INF lists `USB\Vid_05ac&Pid_0324&MI_01` and the BT `PID&0324` collections [verified INF] |
| Trackpad on Windows 10 x64 | Same | ✓* | *Only after the user agrees to trust the pinned code-signing certificate. No Test Mode [verified package contents] |
| Trackpad on Windows 10 ARM64 | Same | — | No package |
| Trackpad | Battery level | ✓ | v2.3 reports BT battery to Windows; USB battery comes through the driver's pipe [source] |
| Trackpad | Haptic strength, click/release feedback, palm rejection, invert | ✓ | Driver `Parameters` registry values plus a reload command [source] |
| Trackpad | Gestures beyond Windows' set (e.g. 3-finger drag, custom swipes) | ✓ | Orchard reads the PTP collection with Raw Input and injects input. Not built yet [third-party: emoacht/RawInput.Touchpad shows the API works] |
| Magic Trackpad 1 (2010, 0x030E) | Gestures | — | No signed Windows PTP driver supports it |
| Magic Mouse 2 / USB-C | Pointer, left/right click | ✓ | In-box Windows HID [source: descriptor] |
| Magic Mouse 2 / USB-C | Battery level | ✓ | User-mode read of report 0x90 on the shared vendor collection 0xFF00/0x0014 [source: descriptor; not tested] |
| Magic Mouse 2 / USB-C | Smooth vertical scroll, horizontal scroll, swipes, middle click, tap | — | Needs the signed kernel filter (section 3) |
| Magic Keyboard | Typing, Cmd/Option swap, remaps | ✓ | User-mode keyboard hook or Scancode Map |
| Magic Keyboard | Top row as media/brightness keys | ✓ (partly) | Apple keyboards send F1–F12 and the host maps them [source: Linux hid-apple]. Orchard can map them. Without Fn there is no "hold Fn for F-keys" toggle unless Fn turns out to be readable |
| Magic Keyboard | Fn key | — (unknown) | Free only if Fn is on a separate vendor collection. Needs a hardware probe |
| Magic Keyboard with Touch ID | Touch ID / Windows Hello | — | Impossible: the sensor pairs only with an Apple-silicon Mac's Secure Enclave [source: Apple] |

## 2. Question 1: the trackpad driver

### 2.1 imbushuo/mac-precision-touchpad (the original)
- **Status: unmaintained.**
  - The last release is `2105-3979` (2021-06-02), which added Bluetooth for Magic Trackpad 2.
  - The last commit was 2022-03-15. That commit is a README line.
  - There are 201 open issues. [verified with the GitHub API]
- **Models:**
  - Magic Trackpad 2 **0x0265** over USB (`USB\Vid_05ac&Pid_0265&MI_01`) and Bluetooth (`HID\{00001124-…}_VID&0001004c_PID&0265&Col01/Col02`).
  - Older MacBook internal USB and SPI trackpads.
  - **Not the USB-C 0x0324.** [verified: INF in the repo and in the release zip]
- **Signing:**
  - Release `Drivers-amd64-ReleaseMSSigned.zip`: the catalog and every .sys/.dll are signed by *Microsoft Windows Hardware Compatibility Publisher*.
  - The EKUs include *Windows Hardware Driver Attested Verification (1.3.6.1.4.1.311.10.3.5.1)*, so it is **attestation-signed**, not WHQL.
  - The catalog OSAttr is `2:10.0` (the Windows 10 family, which includes 11). [verified]
- **Licence: not MIT for the trackpad parts.**
  - `LICENSE.md` says the USB PTP projects (`AmtPtpDeviceUsbUm`, `AmtPtpDeviceUsbKm`) are **GPLv2**.
  - Only the SPI MacBook driver is MIT.
  - GitHub shows the repo licence as NOASSERTION. [verified]

### 2.2 vitoplantamura/MagicTrackpad2ForWindows (recommended)
- **What it is:** a fork of imbushuo's driver. It adds the USB-C model, battery, haptics, pointer options and a control panel. [source: README]
- **Maintenance:**
  - Latest release **v2.3** (2026-11-11). Last commit 2026-11-28. About 990 stars.
  - It is actively maintained. [verified with the GitHub API]
- **Licence:** **GPL-2.0** for the whole repository. [verified]
- **Models and transports (v2.3 INF):** [verified]
  - USB: `USB\Vid_05ac&Pid_0265&MI_01` and `USB\Vid_05ac&Pid_0324&MI_01`.
  - Bluetooth: `HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0265&Col01/Col02` and the same for `PID&0324`.
  - The INF also lists the old MacBook USB PIDs.
- **Signing (v2.3, downloaded and checked here):** [verified]
  - **`MT2FW11-amd64-20261111-MSSigned.zip`**:
    - SHA-256 `cbcc67302e03b83733a3c4e42b1667e6ae3bfe333b33879cde2f4115a6608121`, which matches GitHub's asset digest.
    - `amtptpdevice.cat`, `AmtPtpDeviceUsbUm.dll` (UMDF) and `AmtPtpHidFilter.sys` (KMDF) are all signed by Microsoft Windows Hardware Compatibility Publisher, with the *Attested Verification* EKU.
    - That means **attestation-signed**, so it installs on Windows 11 with Secure Boot on and **no Test Mode**.
    - INF `DriverVer = 11/09/2026, 2026.3983.1.1000`. Provider "Bingxing Wang, Vito Plantamura".
  - **ARM64 zip:** pinned from GitHub's asset digest. It was not downloaded here.
  - **Windows 10 x64 package** (`MT2FW10-…-SelfSigned.zip`, checked on v2.2):
    - The `.sys` and `.dll` carry Microsoft's signature.
    - The **catalog is signed by the maintainer's own `CN=MagicTrackpad2ForWindows` certificate** (thumbprint `6119E05384DB4B3656B7F3D69436B3C8BE629906`, Code Signing EKU only, valid to 2040).
    - Windows 10 users import that certificate into Trusted Root and Trusted Publishers. Test Mode is not needed, because the kernel binary itself is Microsoft-signed.
  - Whether the Windows 11 attestation package would also install on Windows 10 (the catalog says `2:10.0`) is **not verified**. The maintainer supports only the self-signed route there.
- **Download size:** each v2.3 zip is about 60 MB, because it bundles a 65 MB WinUI 3 control panel that Orchard does not need. v2.2 (1.4 MB, both architectures) is pinned too, as a smaller fallback. It lacks v2.3's Bluetooth battery reporting and Bluetooth initialisation fixes.
- **Conflicts:** the maintainer's README says to uninstall imbushuo's driver, Apple's 2021 trackpad driver, **Magic Utilities** and **Trackpad++** first. The install script checks for all of these and stops unless `-Force` is given.
- **How Orchard can drive the settings** (interop with the installed driver, read from the repo's control panel; no code copied):
  - Settings are DWORD values under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm\Parameters` (USB) and `HKLM\SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters` (Bluetooth).
  - Value names: `ButtonDisabled`, `FeedbackClick`, `FeedbackRelease`, `StopPressure`, `StopSize`, `IgnoreButtonFinger`, `IgnoreNearFingers`, `PalmRejection`, `InvertMovement`, `AllowNonAdminAccess`.
  - Reload and battery over USB: named pipe `\\.\pipe\AmtPtpControlPanelUsbUmInterface`. Send one byte: `0x00` = reload, `0x01` = battery. The reply is 2 bytes: status, then payload.
  - Reload and battery over Bluetooth: device `\\.\AmtPtpControlDeviceUm` with IOCTL `CTL_CODE(0x22, 0x800 | 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS)`.
  - Writing to HKLM needs admin rights, so Orchard needs an elevated helper or must ask for elevation when settings change.
- **Licence terms for Orchard (MIT):** this is not legal advice.
  - **Download at install time from the official release (recommended):** Orchard never distributes the GPL binaries, so it takes on no GPL obligations. Credit the project and link its licence and source in Orchard's UI. Orchard talks to the driver only through the registry, IOCTL and pipe interfaces, so Orchard's code stays MIT.
  - **Bundling the zip in Orchard's installer:** Orchard would then be distributing GPLv2 binaries. It must ship the GPL text, plus the corresponding source or a written offer for it (GPLv2 §3). An MIT app shipped alongside counts as "mere aggregation", so this is allowed, but it is more paperwork. **Never copy GPL code into Orchard's MIT code.**

### 2.3 Other forks (none recommended)
All of these appeared in 2026, have 0–15 stars, and are either wrappers around MT2FW or test-signed/self-signed. [verified: GitHub API metadata]
- `Sager1145/mac-precision-touchpad`: an imbushuo fork with a 0324 claim, v0.3.2.
- `theveebeeproject/apple_magic_trackpad_precision_driver`: claims to be signed. Not verified.
- `sneakyjoeru/magic-trackpad-windows`: ships a "self-signed" asset.
- `linxianmiao/TrackPad-Driver`: needs test signing.
- `Suki-Kyaru/magic-trackpad-windows`: an installer and lifecycle manager around the MT2FW payload.
- `vax1ne0/magic-trackpad-setup` and `piyush-18327/trackpad-free`: setup wrappers.

## 3. Question 2: Magic Mouse

### 3.1 Protocol facts
Sources: Linux `drivers/hid/hid-magicmouse.c` (torvalds/linux master, fetched 2026-12-04) and `hid-ids.h`. [source]
- **Product IDs:**
  - Magic Mouse 2 = 0x0269.
  - USB-C Magic Mouse = **0x0323**.
  - 2009 Magic Mouse = 0x030D.
  - Bluetooth vendor 0x004C (`VID&0001004c` in Windows IDs).
- **Mode switch** (`magicmouse_enable_multitouch`):
  - Magic Mouse 2 and USB-C: feature report **`F1 02 01`**. 2009 mouse: **`D7 01`**.
  - Sent as `HID_REQ_SET_REPORT` / `HID_FEATURE_REPORT`. On Bluetooth that is HIDP header **0x53** on the L2CAP control channel.
  - The driver re-sends it after resume, with a 500 ms delay, and accepts an "invalid report ID" error because some mice answer that even though the switch worked.
  - One third-party project reports `F1 02 00` turns multitouch off on the USB-C mouse. [third-party]
- **Touch reports:**
  - Magic Mouse 2 / USB-C: report **0x12**, either 8 bytes (plain) or **14 + 8·N** bytes. Byte 1 = buttons, bytes 2–5 = dx/dy as int16 little-endian, touches start at offset 14.
  - 2009 mouse: report 0x29, 6 + 8·N bytes.
- **Touch block (8 bytes):**
  - `id = ((t6<<2)|(t5>>6)) & 0xF`
  - `x = (t1<<28 | t0<<20) >> 20` (12-bit signed)
  - `y = -((t2<<24 | t1<<16) >> 20)`
  - `size = t5 & 0x3F`, `orientation = (t6>>2) - 32`, major = t3, minor = t4
  - state = `t7 & 0xF0` (0x30 start, 0x40 drag)
  - Surface range: x about -1100..1258, y about -1589..2047.
- **The Magic Mouse 2 Bluetooth HID report descriptor**, posted on LKML by John Chen in 2021 and decoded by me:
  - **Collection 1, Generic Desktop / Mouse (opened exclusively by Windows):**
    - Input report **0x12**: 2 buttons, 6 padding bits, X and Y as int16 (-2047..2047), 2 constant bytes. **8 bytes.**
    - Feature report **0x55**: 64 bytes, vendor page 0xFF02.
  - **Collection 2, vendor page 0xFF00 / usage 0x0014 (shared):** input report **0x90**, battery (charging flags plus a 1-byte AbsoluteStateOfCharge).
  - **Report 0xF1 is not declared anywhere.** [source: descriptor bytes, my decoding]

### 3.2 Can it be done from user mode? **No.**
1. **The switch cannot be sent.**
   - `HidD_SetFeature` goes through hidclass, which only accepts report IDs declared in the collection's descriptor. 0xF1 is not declared.
   - The only collection with feature reports is the mouse collection. Windows' Raw Input Manager opens mouse collections **exclusively**. User mode can still open them with zero access for `HidD_GetXxx` information calls, but cannot read them. [source: Microsoft HID architecture, "HID clients supported in Windows"]
   - Two independent Magic Mouse projects report that `HidD_SetFeature(0xF1)` is rejected. [third-party]
2. **The touch data cannot be read.**
   - Touch frames arrive as an *oversized* report 0x12 on the exclusive mouse collection.
   - Raw Input for a mouse collection hands applications only the parsed `RAWMOUSE` (movement, buttons, wheel), never the raw report bytes. [source: RAWINPUT docs]
   - The in-box Bluetooth HID driver sizes its interrupt-channel reads for the declared 8-byte report, so the extra touch bytes never reach hidclass. [third-party, reported independently by two projects; it matches the descriptor]
3. **There is no way round it below HID either.** Windows exposes Bluetooth to user mode through Winsock with **RFCOMM only**; L2CAP, which carries HID, is a kernel-mode profile-driver interface. [source: Microsoft "Bluetooth and socket"]

**Conclusion:** a kernel lower filter under HidBth (on the BTHENUM devnode) is required. It has to send `53 F1 02 01` on the L2CAP control channel, enlarge HidBth's read buffers, copy out the touch frames, and pass the 8-byte mouse report up. This is the same layer at which, per the third-party notes, Apple's Boot Camp `applewirelessmouse.sys` and Magic Utilities work. USB is not needed: the mouse cannot be used while its cable is plugged in, and Linux does not enable multitouch over USB.

### 3.3 Existing open-source Magic Mouse drivers
None is Microsoft-signed. All need Test Mode with Secure Boot off, or Apple's driver. [verified: GitHub API and READMEs]

| Repo | Created | Stars | Licence | Approach | Signing |
|---|---|---|---|---|---|
| daniel0104/magicmouse-win | 2026-11 | 0 | none (all rights reserved) | KMDF lower filter under HidBth, plus VHF virtual hi-res mouse | Test-signed; turns Secure Boot off and test signing on |
| thinhnh113/magic-mouse-driver-windows | 2026-10 | 3 | none | KMDF lower filter plus C# tray app | Test-signed |
| igorgiledragovic-gile/MagicMouseStudio | 2026-11 | 0 | MIT | KMDF filter that **relies on Apple's applewirelessmouse** | Test-signed |
| vrAxiom/MagicMouse | 2025-09 | 1 | none | KMDF HID filter plus SendInput | Unsigned |
| LesleyMurfin/magic-mouse-v3-windows-fix | 2026-05 | 4 | NOASSERTION | KMDF filter, USB-C model only | Not MS-signed |
| wotkosky/magic-mouse-for-windows | 2026-03 | 1 | NOASSERTION | imbushuo fork presenting the mouse as a Precision Touchpad | Needs Secure Boot off and test signing |
| sbagirici/apple-magic-mouse-scroll-fix-windows | 2026-02 | 14 | NOASSERTION | Installs **Apple's Boot Camp `applewirelessmouse.sys`** | Apple's licence covers Apple hardware only. **Do not use or ship.** |
| Linux hid-magicmouse.c | — | — | GPL-2.0 | Reference for the report formats | n/a |

Rules: do not copy code from the unlicensed repositories (no licence means all rights reserved), or from GPL code, into Orchard's MIT code. The Orchard skeleton was written from Microsoft's documentation and the published byte formats only.

### 3.4 Orchard design for the mouse (deliverables in `drivers/magicmouse/` and `src/Orchard.MagicMouse.Protocol`)
- **`kmdf-filter/`** (skeleton, **not compiled**):
  - `OrchardMagicMouse.sys`, a KMDF 1.15 lower filter on `BTHENUM\{00001124-…}_VID&0001004c_PID&0269` and `…PID&0323`. It reuses the in-box `hidbth.inf` sections, whose names were checked against this PC's `C:\Windows\INF\hidbth.inf`.
  - It learns the control and interrupt L2CAP channel handles from traffic, swaps in a 256-byte read buffer, and pushes full frames into a ring for Orchard. It truncates to the 8-byte mouse report going up, so the pointer always works.
  - It sends `53 F1 02 01` 500 ms after both channels are known, and again after power-up or reconnect.
  - It exposes `\\.\OrchardMagicMouse`, with IOCTLs to read frames (inverted call), switch multitouch on or off, and list devices.
  - Open hardware questions are marked `HW-CHECK`. See `kmdf-filter/BUILD-NOTES.md`.
- **`protocol-cs/`** (built and tested here):
  - `Orchard.MagicMouse.Protocol` is a dependency-free C# library with the report parser (Magic Mouse 2/USB-C 0x12 and 2009 0x29, with or without the Bluetooth `A1` header), the mode-switch bytes, Apple PIDs, and a mirror of the filter's IOCTL codes and 160-byte frame layout.
  - It is meant to move into `Orchard.Core`.
  - **14 tests pass** with `dotnet run -c Release` (.NET 8 SDK; plain C#, so it also builds on net10.0). The sample reports were built by hand from the Linux layout, with each derivation written in the test comments. **None was captured from a real mouse.** [verified build and test run]
- **Gesture output:** Orchard turns frames into input with `SendInput`:
  - smooth scrolling as wheel deltas smaller than 120 (`MOUSEEVENTF_WHEEL`, `MOUSEEVENTF_HWHEEL`);
  - swipes as keyboard shortcuts.
  - Caveat: injected input does not reach elevated windows unless Orchard runs elevated or with `uiAccess`. Later options, both of which mean more kernel code:
    - have the filter itself create a VHF virtual mouse with resolution multipliers;
    - present the surface as a Precision Touchpad, as wotkosky's fork does.

## 4. Signing: options and real costs

| Option | Cost | What the user has to do | Notes |
|---|---|---|---|
| **Test signing** | Free | Turn off Secure Boot in firmware, run `bcdedit /set testsigning on`, reboot | Microsoft: the setting "is protected by Secure Boot policy" otherwise, and BitLocker may get in the way. A "Test Mode" watermark appears. Anti-cheat games and some corporate policies refuse to run. **Not for general users.** |
| **Attestation signing (Partner Center hardware programme)**, needed for any kernel driver on Windows 10/11 with Secure Boot on | **EV code-signing certificate**, organisations only. Examples:<br>• SSL.com EV: **US$349 for 1 year**, US$299/yr for 2, US$249/yr for 3, US$149/yr for 5 (paid up front). The key must live on an EV-compliant token or cloud HSM, which can cost extra; SSL.com's YubiKey add-on is US$379, and SSL.com warns it may not meet EV rules for kernel-driver signing.<br>• DigiCert: a third-party comparison quotes about **US$685–972/yr**.<br>• Certum EV cloud: about **€379/yr** (third-party figure).<br>• The MT2FW maintainer paid **€485 including tax** in 2024.<br>**The Microsoft hardware programme itself: no fee is listed.** | Nothing | Microsoft requires: an EV certificate (used only to register and to sign the submission CAB), an organisation with a Microsoft Entra ID global admin (free to create), a legal contact, and D-U-N-S or company details. **Azure Trusted/Artifact Signing cannot replace the EV certificate** (Microsoft Q&A answer, April 2026). Renew the certificate to keep submitting. |
| WHQL (HLK-tested) | Same EV and programme, plus HLK test effort | Nothing | Not needed for Orchard; attestation is enough to install on client Windows 10/11. |
| **Upstream into an already-signing project** (recommended) | Free for Orchard | Nothing | MT2FW's maintainer signs through Landlogic IT and said in issue #33 (2026-03-05) he may support Magic Mouse 2 ("everything we need is in the Linux Kernel sources"). Issue #51 asks for the same. The filter would become GPL-2.0 in that repo; Orchard (MIT) talks to it over IOCTL, which is fine. |

## 5. Question 3: Magic Keyboard
- **Product IDs:** [source: Linux hid-ids.h]
  - 2015: 0x0267; with numpad: 0x026C.
  - 2021: 0x029C; with Touch ID: 0x029A; with numpad: 0x029F.
  - 2024 USB-C: 0x0320; with Touch ID: 0x0321; with numpad: 0x0322.
- **No driver is needed for typing.** The keyboard collection is standard HID, and Windows' kbdhid handles it. Raw Input for a keyboard gives `RAWKEYBOARD` (scan codes) for every key Windows understands.
- **Top row:** the keyboard sends F1–F12. macOS and Linux turn them into brightness and media keys **on the host** (Linux `hid-apple` "fnmode"). Orchard can do the same with a low-level keyboard hook. [source]
- **Fn:** Fn is a vendor usage **0x0003** on page 0x00FF, 0xFF00 or 0xFF01, depending on model and firmware. Linux added the 0xFF01 form for firmware 0x0100. [source: Linux hid-apple.c and its 2020 patch]
  - If that usage sits **inside the keyboard collection**, Windows drops it and user mode cannot see it, so a kernel filter would be needed (same signing problem).
  - If it is on a **separate vendor collection**, Raw Input (`RIM_TYPEHID`) can read it with no driver. Older Apple Wireless Keyboards worked this way, as an AutoHotkey Raw Input script for them shows. [third-party]
  - **Not verified for any Magic Keyboard.** Orchard should enumerate the keyboard's HID collections (`HidP_GetCaps`) at runtime and turn on Fn features only when a vendor collection exists.
- **Touch ID: will not work on Windows. Confirmed.** Apple: Magic Keyboard with Touch ID "can be used with any Mac with Apple silicon", must be "securely paired" with the Mac's Secure Enclave, "only one Mac at a time". Current models need macOS 15.1 or later. There is no Windows biometric driver and none can be written. The key is still usable as a normal key if it sends a HID usage (unverified).

## 6. Question 4: Apple drivers already on this PC
[verified: registry, `oem128.inf`, `applessd.inf`, the Driver Store and file signatures]

| Service | Package | Where it came from | Binds to | Conflict with Orchard? |
|---|---|---|---|---|
| `AppleKmdfFilter`, `AppleLowerFilter` (stopped, manual) | `oem128.inf` = **`appleusb.inf`**, "Apple Mobile Device USB Driver", Apple Inc., 538.0.0.0 (2023-06-14), signed by Microsoft Windows Hardware Compatibility Publisher. In the Driver Store since 2026-05-19 | Installed when an **iPhone/iPad** was plugged in (device history shows VID 05AC, PID 0x12A8 and 0x12AB). No Apple app is installed now, so most likely **Windows Update** installed it automatically (inferred, not proven) | Only iPhone, iPad, Watch, HomePod, Apple TV and recovery-mode USB PIDs `0x12xx`. **No input-device PIDs** (no `PID_02xx`/`03xx` entries) | **No.** Different hardware. Orchard must **not** remove it, or iPhone USB sync and tethering would break. |
| `AppleSSD` (stopped) | `applessd.inf`, an **in-box Windows driver** (signer "Microsoft Windows", 6.1.7800.1) | Ships with Windows | `PCI\VEN_106B&CC_0180`, Apple NVMe SSDs in Intel Macs running Boot Camp | **No.** Stopped because this PC has no such disk. Leave it. |
| Apple mouse, keyboard or trackpad drivers (`applewirelessmouse`, `AppleKeyboard`, `AmtPtpHidFilter`) | — | Not present | — | Nothing to clean up. The install script will still detect them on users' PCs. |

## 7. What is verified and what is not

**Verified on this PC**
- GitHub release metadata, licences, commit dates and hardware IDs for imbushuo and MT2FW.
- MT2FW v2.3 amd64 and v2.2 packages: downloaded, SHA-256 matches GitHub's digest, Microsoft attestation signatures valid, Windows 10 catalog certificate thumbprint.
- The C# parser and protocol library: build plus 14 passing tests.
- `Install-OrchardTrackpadDriver.ps1` in `-DownloadOnly` mode on Windows PowerShell 5.1 and PowerShell 7 (amd64 and arm64 selection), the hash-mismatch path (exit 2), the not-admin path (exit 6), and temp-folder cleanup.
- Both scripts parse cleanly on 5.1 and 7.
- The in-box `hidbth.inf` section names.
- The origins of the Apple drivers on this PC.

**Not verified**
- Any behaviour on real hardware: trackpad gestures, mouse frames, Fn, battery.
- The actual install and uninstall (`pnputil`): **not run, as instructed.**
- The ARM64 and Windows 10 v2.3 zips (pinned from GitHub digests only).
- The KMDF skeleton: not compiled, since the WDK is not installed. See BUILD-NOTES for sizes (WDK NuGet about 330 MB download).
- Whether the Windows 11 MT2FW package installs on Windows 10.
- CA prices other than SSL.com's own page.
- Third-party projects' claims.

## 8. Deliverables (this folder)

```
FINDINGS.md                                   this file
trackpad/driver-pins.json                     pinned URLs, SHA-256, signer, cert thumbprint (MT2FW v2.3 default, v2.2 small fallback)
trackpad/Install-OrchardTrackpadDriver.ps1    download, hash check, signature check, conflict check, pnputil install, state file
trackpad/Uninstall-OrchardTrackpadDriver.ps1  pnputil /delete-driver /uninstall; removes the Windows 10 cert only if Orchard added it
magicmouse/kmdf-filter/                       OrchardMagicMouse KMDF lower-filter skeleton (Driver.c, Bth.c, Control.c, Public.h,
                                              Driver.h, .inf, .vcxproj) and BUILD-NOTES.md
magicmouse/protocol-cs/                       Orchard.MagicMouse.Protocol (parser, commands, IOCTL mirror) and .Tests (14 tests)
```

For the app worker:
- Call the install script elevated, during Orchard setup or on first run when a trackpad is detected. Exit codes: 0 or 3010 = success, 4 = conflicts (show the warnings), 5 = unsupported. Use `-AllowWindows10SelfSigned` only after explicit consent on Windows 10.
- The state file is `%ProgramData%\Orchard\trackpad-driver.json`.

## 9. Sources
- imbushuo driver: https://github.com/imbushuo/mac-precision-touchpad (LICENSE.md; release https://github.com/imbushuo/mac-precision-touchpad/releases/tag/2105-3979)
- MagicTrackpad2ForWindows: https://github.com/vitoplantamura/MagicTrackpad2ForWindows (README, LICENSE, release https://github.com/vitoplantamura/MagicTrackpad2ForWindows/releases/tag/v2.3, issues https://github.com/vitoplantamura/MagicTrackpad2ForWindows/issues/33 and https://github.com/vitoplantamura/MagicTrackpad2ForWindows/issues/51, `AmtPtpControlPanel.WinUI3/SettingsService.cs` and `DeviceInterop.cs`)
- Linux hid-magicmouse.c: https://github.com/torvalds/linux/blob/master/drivers/hid/hid-magicmouse.c ; hid-ids.h: https://github.com/torvalds/linux/blob/master/drivers/hid/hid-ids.h ; hid-apple.c: https://github.com/torvalds/linux/blob/master/drivers/hid/hid-apple.c
- Magic Mouse 2 descriptor dump (John Chen, 2021): https://lkml.iu.edu/2103.3/04661.html ; Magic Mouse 2 patch: https://lkml.iu.edu/2103.3/04667.html
- Magic Keyboard Fn firmware patch: https://lkml.iu.edu/hypermail/linux/kernel/2003.2/04788.html ; old Apple Wireless Keyboard Raw Input Fn script: https://gist.github.com/TheZoc/a913642e9bedf62ba3ef
- Microsoft HID architecture (exclusive collections): https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/hid-architecture
- Microsoft RAWINPUT: https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-rawinput
- Microsoft Bluetooth and socket (RFCOMM only): https://learn.microsoft.com/en-us/windows/win32/bluetooth/bluetooth-and-socket
- Microsoft test signing: https://learn.microsoft.com/en-us/windows-hardware/drivers/install/the-testsigning-boot-configuration-option
- Microsoft hardware programme registration (EV required): https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/hardware-program-register
- Trusted Signing not accepted for hardware programme: https://learn.microsoft.com/en-us/answers/questions/5866910/hardware-program-verification-using-azures-trusted
- SSL.com EV code signing prices: https://www.ssl.com/products/software-integrity/code-signing/ev/
- Other CA price comparison (third-party): https://onesign.sg/blog/industry-news/code-signing-certificate-prices-2026
- WDK via NuGet: https://learn.microsoft.com/en-us/windows-hardware/drivers/install-the-wdk-using-nuget
- Apple, Magic Keyboard with Touch ID security: https://support.apple.com/guide/security/magic-keyboard-with-touch-id-secf60513daa/web ; tech specs: https://support.apple.com/en-us/121954
- PTP Raw Input sample: https://github.com/emoacht/RawInput.Touchpad
- Third-party mouse projects: https://github.com/daniel0104/magicmouse-win , https://github.com/thinhnh113/magic-mouse-driver-windows (docs/protocol-notes.md), https://github.com/igorgiledragovic-gile/MagicMouseStudio , https://github.com/vrAxiom/MagicMouse , https://github.com/LesleyMurfin/magic-mouse-v3-windows-fix , https://github.com/wotkosky/magic-mouse-for-windows , https://github.com/sbagirici/apple-magic-mouse-scroll-fix-windows
