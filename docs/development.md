# Development

## Build

Requires the .NET 10 SDK.

```powershell
dotnet build Orchard.slnx
dotnet test Orchard.slnx
# single-file, self-contained release exe
dotnet publish src/Orchard -c Release -r win-x64 -o publish
.\publish\Orchard.exe
# the release zips, checksums and notes, as CI makes them (does not publish anything)
pwsh tools/release.ps1 -Runtimes win-x64
```

`tools/release.ps1` takes the release notes from the matching section of `CHANGELOG.md`, and runs
`Orchard.exe --self-check` on the published exe for this machine's CPU (exit 0 when WPF bindings work and every
drop-down on the real Keyboard and Trackpad tabs opens and closes the way a click does).

Never publish with `InvariantGlobalization`: WPF bindings need culture data (0.3.0 and 0.3.1 crashed on the first
drop-down or hover). `tests/Orchard.Tests` runs without cultures on purpose to prove the start-up fallback works.

Orchard writes start-up checks and exceptions it caught (never keys) to `%LOCALAPPDATA%\Orchard\logs\orchard.log`, with times in UTC (marked `Z`; lines from 0.5.9 and before have local times and no `Z`). Each error names the Orchard version, the Windows build and the last 15 steps (pages opened, settings changed, buttons clicked, devices found; kept in memory only). Settings > General > Report a problem copies that, the devices and the end of the log to the clipboard (user folder shown as `%USERPROFILE%`) and opens a blank GitHub issue to paste it into, so nothing leaves the PC until the person submits it.

The release exe is not compressed and is compiled ahead of time (`src/Orchard/Orchard.csproj`), which halves the start
time and the memory in use. The "App speed" workflow (by hand, on a GitHub runner) measures start time, memory and idle
CPU of the latest release and of the current commit; run it before and after a change that could slow the start.

## UI work

`Orchard.exe --ui-preview` opens the settings window with sample devices, no input engine, no tray icon and a
throwaway settings file. Options: `--theme light|dark`, `--scale 1.5`, `--scan-devices` (read the real devices),
`--paused` (as while Orchard is paused),
`--flyout` (the battery panel only), `--tray-menu`, and `--save-png <folder or file>` to save PNGs and quit.

The look lives in `src/Orchard/UI/Theme.xaml`: zinc black and white, fills instead of borders, the Allo Round font,
light and dark.

After a visible change, refresh the README pictures, the README banner and the link preview card with
`tools/readme/make-art.ts` (the steps are at the top of the file).

## Project layout

- `src/Orchard.Core`: platform-independent logic (device IDs, HID report and descriptor parsing, the key remap
  engine, device attribution, gesture presets, settings, battery alerts, driver and task helpers). Unit-tested.
- `src/Orchard`: the tray app. Keyboard hook, Raw Input, SendInput, device scan, battery (HID, Bluetooth, the
  trackpad driver and the keyboard's WinUSB interface), brightness, touchpad settings, autostart and the
  admin logon task, the WPF settings window and the battery panel.
- `src/Orchard.MagicMouse.Protocol`: Magic Mouse touch report parser (checked against the driver's shared
  report vectors) and the Magic Mouse driver's settings.
- `tests/`: xUnit tests.
- `drivers/trackpad`: scripts that download, verify and install or remove the trackpad driver.
- `drivers/openmagicmouse`: hash-checked installer for the Bluetooth mouse service. The integrated input engine lives in `src/Orchard/Vendor/OpenMagicMouse`.
- `drivers/keyboard`: the globe key driver for the Magic Keyboard with USB-C. See [keyboard-driver.md](keyboard-driver.md).
- `drivers/magicmouse`: the Magic Mouse driver for USB (touch scrolling, middle click, Back/Forward). See
  [magic-mouse-driver.md](magic-mouse-driver.md).
- `assets/brand`, `tools/logo`: the logo and the script that makes the icons from it.
- `site/brand`: the brand kit page of the website (logo files, colours, fonts, usage notes). Its logo files and
  the zip are made by `bun tools/logo/make-brand-kit.ts`; run it again after any change to the logo.

## How the app uses admin rights

Everyday use needs none. These ask Windows for permission once each time:

- installing or removing the trackpad driver, and saving its settings;
- setting up the Bluetooth mouse service or migrating the existing OpenMagicMouse tray setup;
- installing or removing the globe key driver, and changing what globe does, the lock key or (with the driver
  installed) the modifier layout (the `FnMapping`, `LockMapping` and `ModifierLayout` values under
  `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters`);
- turning "Also work in admin windows" on or off. On: a Task Scheduler logon task, "Orchard start as
  administrator", runs `Orchard.exe --background` with highest privileges, and the normal Run key entry is
  removed. A normal start (Start menu) hands over to that task, so only one copy runs.

## Keyboard battery over USB

Over USB the Magic Keyboard (USB-C, 2024) sends battery reports on its first USB interface (MI_00, "Device
Management"), not on the keyboard interface. When that interface is bound to Microsoft's WinUSB driver, Orchard
opens it for a moment on each battery poll, asks for input report 0x90 with a HID GET_REPORT control request,
reads the charge and charging bits at the positions the interface's own report descriptor gives, and closes it.
It sends nothing else. If the interface is not bound, or another app has it open, Orchard skips it quietly.

## The trackpad driver

Orchard does not include a trackpad driver. **Install trackpad driver** downloads
[MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) (GPL-2.0, by Vito
Plantamura and Bingxing Wang, based on [imbushuo/mac-precision-touchpad](https://github.com/imbushuo/mac-precision-touchpad))
from its official release, checks a pinned SHA-256 and the Microsoft signature, and installs it. Details:
[driver-integration.md](driver-integration.md).

## Bluetooth mouse service

**Set up Bluetooth scrolling** downloads and verifies the pinned OpenMagicMouse background service. Orchard
runs its own copy of the MIT-licensed input engine in the user session, consumes the service's touch data and
battery reports, and exposes its controls on the Mouse page. See [driver-integration.md](driver-integration.md).

## Updates

An installed copy (`%LOCALAPPDATA%\Programs\Orchard`) updates itself while **About > Check for updates
automatically** is on (the default). At most every 6 hours it asks the GitHub Releases API for
`jiaweing/orchard` (anonymous, no token) for a newer `vX.Y.Z` release, downloads `Orchard-X.Y.Z-<rid>.zip`, and
requires the zip's SHA-256 to match both the release's `SHA256SUMS.txt` and the digest GitHub reports for the
upload. It unpacks only what `Orchard-Setup.exe` and `install.ps1` install (Orchard.exe, uninstall.ps1, `drivers\keyboard`) into
`%LOCALAPPDATA%\Orchard\updates` and checks the new exe's version. Then a small **Restart to update** card appears
by the tray (once per version, without taking the focus, and not while the PC is locked or a full-screen game, app
or presentation is on; the tray menu and About keep the offer). On **Restart to update**, once nobody has used the PC for 5
minutes, or at the next start, it renames the running exe to `Orchard.exe.old`, puts the new one
in place and starts it; the new copy shows one "Orchard updated" notice and deletes the leftovers. No installer,
console window or administrator prompt. Drivers are never installed by an update: the Keyboard tab notices a newer
globe key driver in `drivers\keyboard` and offers **Reinstall** behind its usual prompt. Releases are not
Authenticode-signed; `gh attestation verify` checks a download against the release workflow's build attestation.
`tools/release.ps1` refuses to publish a release without the zips and checksum lines the updater needs. Code:
`src/Orchard/Platform/Update*.cs`, `src/Orchard/UI/UpdatePrompt.cs`, `src/Orchard.Core/Updates`.

Network access in Orchard consists of the app update check and download, plus on-request downloads for the
trackpad driver and Bluetooth mouse service.

## Installer

`Orchard-Setup.exe` ([installer/Orchard.iss](../installer/Orchard.iss), Inno Setup 6.7) is what the site and the
README link to. One file for x64 and Arm: it installs the build for the PC's CPU per user into
`%LOCALAPPDATA%\Programs\Orchard`, the folder `install.ps1` and the updater use, with no administrator prompt. It
adds the Start menu shortcut and an entry in Settings, Apps (HKCU, AppId `{30894144-5E9D-4BB0-9970-656284A9BB99}`;
never change it). Before it replaces Orchard.exe it sets the `Local\Orchard.Quit` event so a running copy exits as
from its tray menu, and ends older copies that do not listen for it. `/VERYSILENT` installs quietly and `/LAUNCH=0`
skips starting Orchard. `tools/release.ps1` builds it into every release (its name has no version, so
`releases/latest/download/Orchard-Setup.exe` always works), and on CI `tools/test-installer.ps1` installs it,
installs it again over the top, runs the installed copy's self-check and uninstalls it. Locally, add
`-TestInstaller` to run that test (it replaces your own installed Orchard). Releases are published as normal
GitHub releases, not pre-releases, so `releases/latest` points at the newest one.

A release holds `Orchard-Setup.exe`, `Orchard-X.Y.Z-win-x64.zip`, `Orchard-X.Y.Z-win-arm64.zip` and
`SHA256SUMS.txt`. From 0.5.6 there is no loose `Orchard.exe`, `Orchard-arm64.exe` or script next to the installer.
Orchard.exe and Orchard-Setup.exe carry the keycap icon and, in Properties > Details, product Orchard, publisher
A Major, the copyright and the same version. They come from `Directory.Build.props` and
[installer/Orchard.iss](../installer/Orchard.iss). `tools/release.ps1` checks each exe before packaging,
`tools/test-installer.ps1` checks the Settings, Apps entry, and the updater rewrites that entry's publisher.

## Uninstall

Settings > Apps > Installed apps > Orchard > Uninstall (the installer's uninstaller), or
`powershell -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\Orchard\uninstall.ps1"` (add `-KeepSettings`
to keep `%APPDATA%\Orchard`). Remove the trackpad and globe key drivers from their tabs first. Without installing,
run `Orchard.exe --unregister`, exit from the tray menu and delete the file.

## Sources

HID formats and where they come from: [apple-hid-reference.md](apple-hid-reference.md). Report formats are taken
from the Linux kernel's `hid-apple.c` and `hid-magicmouse.c` as facts only; no code is copied.
