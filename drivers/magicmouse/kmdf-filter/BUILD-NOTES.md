# OrchardMagicMouse filter: build notes

Status: a source skeleton only. It has **not been compiled** (the WDK is not installed on the
authoring PC) and **not run on hardware** (no Magic Mouse was available). Treat every `HW-CHECK`
comment in `Bth.c` as an open question.

## Files

| File | What it is |
|---|---|
| `Driver.c` | DriverEntry, filter device creation, product-ID check, resets on power-up |
| `Bth.c` | BRB interception under HidBth: learns the L2CAP control/interrupt channels, swaps in a 256-byte read buffer, copies multitouch frames out, passes the 8-byte mouse report up, sends `53 F1 02 01` |
| `Control.c` | `\\.\OrchardMagicMouse` control device: frame ring buffer, read/enable IOCTLs |
| `Public.h` | IOCTL codes and the 160-byte frame layout. The C# mirror is `../protocol-cs/Orchard.MagicMouse.Protocol/FilterProtocol.cs`, and its unit test checks the IOCTL values |
| `OrchardMagicMouse.inf` | Installs as `LowerFilters` on the BTHENUM devnodes for PID 0x0269 and 0x0323, reusing the in-box `hidbth.inf` sections |
| `OrchardMagicMouse.vcxproj` | WDK KMDF 1.15 project for x64 and ARM64, test-sign mode |

## What a build needs (and what this PC has)

| Needed | On this PC (2026-12-04) |
|---|---|
| MSVC C/C++ toolset | Yes: VS Build Tools 2026 (18.6), MSVC 14.51 |
| Windows SDK headers | Yes, user-mode only: `10.0.26100.0` has no `km` folder |
| WDK (kernel headers, libs, `WindowsKernelModeDriver10.0` toolset, inf2cat, stampinf) | **No** |
| Spectre-mitigated MSVC libs | No. The project sets `SpectreMitigation=false` until they are added |

### Option A: WDK through NuGet (smallest)
Microsoft's guide is "Install the WDK using NuGet":
<https://learn.microsoft.com/en-us/windows-hardware/drivers/install-the-wdk-using-nuget>.

Download sizes, from the `Content-Length` of the nuget.org packages on 2026-12-04:

| Package (10.0.28000.3231) | Download |
|---|---|
| `Microsoft.Windows.WDK.x64` | 115 MB |
| `Microsoft.Windows.SDK.CPP` | 161 MB |
| `Microsoft.Windows.SDK.CPP.x64` | 53 MB |
| **Total** | **about 330 MB** |

Add `Microsoft.Windows.WDK.ARM64` for ARM64 builds. The extracted size in the NuGet cache was
not measured; plan for roughly 1–1.5 GB. Microsoft documents this route for Visual Studio 2022.
Whether it works with the Build Tools 2026 already installed here is **not verified**.

### Option B: full WDK installer plus the VS extension
This is the classic route. Microsoft doesn't publish a size, and it was not measured. Expect several GB
with the matching SDK. It is not recommended on this PC, which has 29 GB free on C:.

### Option C (recommended): build in CI, not on this PC
Use a GitHub Actions Windows runner with the WDK NuGet packages restored in the job, then
`msbuild OrchardMagicMouse.vcxproj /p:Configuration=Release /p:Platform=x64`. This keeps every
toolchain byte off this PC. Check the runner image's software list for a preinstalled WDK
before adding the NuGet step.

Do not install anything on this PC without checking the space first. Nothing was installed for this deliverable.

## Testing it (on a spare PC or VM, never on the main PC)
1. Turn off Secure Boot in the firmware. Microsoft's TESTSIGNING page says the setting is
   "protected by Secure Boot policy" otherwise. Have the BitLocker recovery key ready.
2. Run `bcdedit /set testsigning on` as administrator, then reboot. A "Test Mode" watermark appears.
3. Trust the WDK test certificate, then run `pnputil /add-driver OrchardMagicMouse.inf /install`.
4. Pair the mouse. In Device Manager, open the Bluetooth HID device, go to Details and choose
   "Lower filters". It should list `OrchardMagicMouse`.
5. Attach a kernel debugger (KDNET) and check each `HW-CHECK`:
   - the bytes per read (`BufferSize - RemainingBufferSize`);
   - whether the control channel is learned without help;
   - whether the handshake reply upsets HidBth;
   - whether the pointer still moves with the 8-byte truncation.
6. Run a small reader that opens `\\.\OrchardMagicMouse` and loops on `IOCTL_ORCHARD_MM_READ_FRAMES`,
   feeding `FilterFrame.ParseMany` and `MagicMouseReportParser.TryParse`.

To undo it, run `pnputil /delete-driver oemNN.inf /uninstall`, then `bcdedit /set testsigning off`, and reboot.

## Release signing
A test-signed build only loads in Test Mode. To install it on normal Windows 10/11 with Secure Boot,
the package must be **attestation-signed by Microsoft** through the Partner Center hardware
programme. That needs an EV code-signing certificate, which only an organisation can get. The
cheapest route is to upstream the filter to a project that already signs drivers. Costs and options
are in `../../FINDINGS.md`, section "Signing".

## Licence hygiene
This code was written from Microsoft's public WDK documentation and the report formats documented
in Linux `hid-magicmouse.c`. Only facts were used; no code was copied, so it can be MIT. Do not paste in code from:
- the GPL drivers (imbushuo, MagicTrackpad2ForWindows, Linux), unless the filter is released as GPL-2.0;
- the unlicensed third-party Magic Mouse repositories (no licence means all rights reserved);
- Apple's or Magic Utilities' binaries.
