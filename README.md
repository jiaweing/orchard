<p align="center">
  <a href="https://github.com/jiaweing/orchard/releases/latest">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png" />
      <img src=".github/banner.png" alt="Orchard: your Magic Keyboard, Trackpad and Mouse, at home on Windows" width="100%" />
    </picture>
  </a>
</p>

<h1 align="center">Orchard</h1>

<p align="center">
  Free, open-source support for Apple Magic Keyboard, Magic Trackpad and Magic Mouse on Windows 10 and 11.
</p>

<p align="center">
  <a href="https://github.com/jiaweing/orchard/stargazers"><img src="https://shieldcn.dev/github/stars/jiaweing/orchard.svg" alt="GitHub stars" /></a>&nbsp;
  <a href="https://github.com/jiaweing/orchard/releases"><img src="https://shieldcn.dev/github/tag/jiaweing/orchard.svg" alt="Latest version" /></a>&nbsp;
  <a href="https://github.com/jiaweing/orchard/actions/workflows/ci.yml"><img src="https://shieldcn.dev/github/ci/jiaweing/orchard.svg?workflow=ci.yml&branch=main" alt="CI" /></a>&nbsp;
  <a href="./LICENSE"><img src="https://shieldcn.dev/badge/License-MIT-09090b.svg?logo=opensourceinitiative&logoColor=white" alt="MIT licence" /></a>
</p>

## Why Orchard

Apple's keyboard, trackpad and mouse pair with Windows, but they do not feel right there: Command and
Control are the wrong way round, the top row and Mac shortcuts do nothing useful, the trackpad has no
gestures, and you cannot see the battery. Orchard is a small tray app that fixes those things and stays
out of the way.

- **Mac muscle memory**: Command+C, Command+Tab, Command+Space and the rest work the way your hands expect.
- **Only your Apple devices**: other keyboards and mice pass through untouched.
- **Real trackpad gestures**: one button installs a Precision Touchpad driver, with Mac-style presets.
- **Battery at a glance**: click the tray icon for every device's level, and get an alert before one runs out.
- **Private**: no account and no telemetry. The only network use is the driver download you ask for.
- **Free and open**: MIT licence, a single exe, no admin rights for everyday use.

> **Preview.** Orchard has had very little testing on real Apple hardware so far. The mapping logic is covered
> by unit tests, but most of what depends on how a real device reports itself to Windows still needs a
> real-device test. See [what is verified](docs/status.md) before you rely on it.

> Orchard is an independent project. It is **not affiliated with, endorsed by or sponsored by Apple Inc.**,
> and it is **not affiliated with Magic Utilities** or its makers. Apple, Magic Keyboard, Magic Trackpad
> and Magic Mouse are trademarks of Apple Inc.

## Get started

1. Download the zip for your PC from the [latest release](https://github.com/jiaweing/orchard/releases/latest):
   `win-x64` for most PCs, `win-arm64` for Arm PCs. Unzip it.
2. In the unzipped folder, run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```

   It copies Orchard to `%LOCALAPPDATA%\Programs\Orchard`, adds a Start menu shortcut and starts it.
   No admin rights needed.
3. Pair your devices, then click the Orchard tray icon. Double-click it, or choose Open settings, for the settings window.

You can also run `Orchard.exe` directly from any folder. Orchard starts when you sign in; you can turn
that off on the Devices tab. Settings live in `%APPDATA%\Orchard\settings.json`.

**Pair your devices**

- **Bluetooth:** turn the device off and on, then open Windows Settings > Bluetooth & devices > Add device >
  Bluetooth. Magic Keyboard may ask you to type a PIN on it.
- **USB:** connect the Lightning or USB-C cable. Magic Keyboard and Magic Trackpad then work wired.

## Features

**Keyboard**

- Command and Control swapped, so Command+C, Command+V and Command+Z work as on a Mac. Only keys from the
  Apple keyboard are changed; other keyboards pass through untouched.
- Mac shortcuts: Command+Tab app switcher, Command+Q, Command+Space, Command+Shift+3/4/5 for screenshots,
  Command+arrows for line and document, Option+arrows and Option+Backspace for words.
- The top row as media keys (volume, mute, play/pause, previous/next, brightness) or as F1 to F12.
- Mission Control opens Task View, Launchpad opens Start, Spotlight opens Search, Dictation opens voice typing.
- An Fn layer: Fn+Backspace is Delete, Fn+arrows are Home, End, Page Up and Page Down.

**Trackpad**

- One button installs a Precision Touchpad driver for Magic Trackpad 2 and the USB-C model, over USB and
  Bluetooth.
- Gesture presets: Mac style, Windows default, or your own. Natural scrolling, tap to click, two-finger
  right-click.
- Driver settings: click feedback, silent click, palm rejection, invert.

**Magic Mouse**

- Pointer, left and right click, and battery work today.
- Touch scrolling and swipes do not work yet. See [Known limits](#known-limits).

**Battery**

- Click the tray icon: a small panel shows each device with its battery level and whether it is charging.
- Battery levels also show in the tray tooltip and on the Devices tab.
- A low-battery alert before a device runs out.

## Screenshots

| | |
|---|---|
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/devices-dark.png"><img src="docs/images/devices-light.png" alt="Devices tab"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/keyboard-dark.png"><img src="docs/images/keyboard-light.png" alt="Keyboard tab"></picture> |
| **Devices.** Each device, its connection, battery and status. | **Keyboard.** Modifier layout, Mac shortcuts, the top row and the Fn stand-in. |
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/trackpad-dark.png"><img src="docs/images/trackpad-light.png" alt="Trackpad tab"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/mouse-dark.png"><img src="docs/images/mouse-light.png" alt="Mouse tab"></picture> |
| **Trackpad.** Driver install, gesture presets and driver settings. | **Mouse.** What works today and what needs a driver. |
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/diagnostics-dark.png"><img src="docs/images/diagnostics-light.png" alt="Diagnostics tab"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/about-dark.png"><img src="docs/images/about-light.png" alt="About tab"></picture> |
| **Diagnostics.** Which device each key came from and the raw reports. Nothing is logged to disk. | **About.** Version, licence and links. |

Click the tray icon for the battery panel; right-click it for the menu.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/flyout-dark.png">
  <img src="docs/images/flyout-light.png" alt="Orchard battery panel" width="376">
</picture>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/tray-dark.png">
  <img src="docs/images/tray-light.png" alt="Orchard tray menu" width="320">
</picture>

Orchard follows the Windows light or dark setting. The devices shown above are sample data.

## Uninstall

Run `powershell -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\Orchard\uninstall.ps1"`. Add
`-KeepSettings` to keep `%APPDATA%\Orchard`. It stops Orchard and removes autostart, the Start menu shortcut
and the program folder. Touchpad settings that Orchard applied stay as ordinary Windows settings. If you
installed the trackpad driver, press **Remove trackpad driver** on the Trackpad tab first.

If you ran `Orchard.exe` without installing: turn off "Start Orchard when I sign in" (or run
`Orchard.exe --unregister`), exit from the tray menu and delete the file.

## The trackpad driver

Trackpad gestures need a Precision Touchpad driver. Orchard does not include one. When you press
**Install trackpad driver** on the Trackpad tab, Orchard downloads
[MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) from its official
release, checks a pinned SHA-256 hash and the Microsoft signature, and installs it. This needs
administrator permission, and it is the only time Orchard uses the network.

- **Licence:** GPL-2.0. The driver keeps its own licence. It is not bundled with Orchard and no code is copied.
- **Credit:** Vito Plantamura and Bingxing Wang, based on
  [imbushuo/mac-precision-touchpad](https://github.com/imbushuo/mac-precision-touchpad).
- **Windows 11** needs no test mode. On **Windows 10** you are asked to trust the maintainer's
  code-signing certificate first.
- Remove Magic Utilities, Trackpad++ or other trackpad drivers before you install it.

More detail: [docs/driver-integration.md](docs/driver-integration.md).

## Known limits

- **Fn key on Magic Keyboard (2015 and later).** Fn is a private bit inside the main keyboard report, and
  Windows drops it before any app can see it. Orchard offers a stand-in Fn key (Right Option or Right
  Command), the top row as media keys or F1 to F12, and F24-as-Fn for setups that report Fn as F24. On the
  older aluminium Apple Wireless Keyboard the real Fn key can work.
- **Magic Mouse scrolling needs a driver.** Touch scrolling and swipes need a signed kernel driver. The
  repo has an experimental skeleton (`drivers/magicmouse`) that is not built and not signed, so Orchard
  does not install one.
- **Touch ID will never work.** It pairs only with the Secure Enclave of a Mac.
- **Windows running as administrator.** Like any normal app, Orchard cannot remap keys typed into
  elevated windows.
- **Brightness keys** depend on your display: WMI for built-in panels, DDC/CI for monitors that support it.

The full feature list, with what is verified by tests and what still needs a real device, is in
[docs/status.md](docs/status.md). Background and sources: [docs/apple-hid-reference.md](docs/apple-hid-reference.md).

## FAQ

**Is it really free?**
Yes. MIT licence, no paid tier, no account.

**Does it send any data?**
No. There is no telemetry. The only network access is the optional trackpad driver download, when you press
the install button. The Diagnostics tab shows live input on screen and logs nothing to disk.

**Does it need admin rights?**
Not for everyday use. Installing or removing the trackpad driver and saving driver settings ask for
administrator permission.

**Will it change my other keyboards?**
No. Orchard remaps only keys that come from an Apple keyboard.

**Can I keep the Windows layout and use only some features?**
Yes. The Command and Control swap, each group of Mac shortcuts and the top row behaviour are separate
settings on the Keyboard tab.

**Which devices are supported?**
Apple keyboards, trackpads and mice over USB or Bluetooth. The trackpad driver covers Magic Trackpad 2 and
the USB-C model. Orchard is a preview with very little real-hardware testing so far, so reports
from real devices are very welcome.

**Is this related to Magic Utilities?**
No. Orchard is an independent project and shares no code with it.

**Something does not work. What should I send?**
Open an issue with your device model, how it is connected (USB or Bluetooth), your Windows version and
what the Diagnostics tab shows when you press the key.

## Build

Requires the .NET 10 SDK.

```powershell
dotnet build Orchard.slnx
dotnet test Orchard.slnx
# single-file, self-contained release exe
dotnet publish src/Orchard -c Release -r win-x64 -o publish
```

Project layout:

- `src/Orchard.Core`: platform-independent logic (device IDs, HID report parsing, key remap engine,
  device attribution, gesture presets and registry mapping, settings, battery alerts). Fully unit-tested.
- `src/Orchard`: the tray app. Input thread (keyboard hook, Raw Input, SendInput), device scan, battery,
  brightness, touchpad settings, autostart, the WPF settings window and the tray battery panel. Run
  `Orchard.exe --ui-preview` to work on the UI with sample devices.
- `src/Orchard.MagicMouse.Protocol`: Magic Mouse touch report parser and the experimental filter's protocol.
- `tests/`: xUnit tests that drive the engine with fake input, and the Magic Mouse protocol tests.
- `drivers/trackpad`: scripts that download, verify and install or remove the trackpad driver.
- `drivers/magicmouse`: experimental KMDF filter skeleton (not compiled, not signed).
- `assets/brand`: the Orchard logo. `tools/logo` regenerates the icons from it.
- `docs/`: HID formats with sources, touchpad settings, driver research and how Orchard uses drivers.

## Credits

- [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) by Vito Plantamura
  and Bingxing Wang, based on [imbushuo/mac-precision-touchpad](https://github.com/imbushuo/mac-precision-touchpad):
  the trackpad driver Orchard installs on request (GPL-2.0, not bundled, no code copied).
- Report formats documented in the Linux kernel's `hid-apple.c` and `hid-magicmouse.c` (facts only, no code copied).

## Licence

MIT. See [LICENSE](LICENSE). The optional trackpad driver keeps its own GPL-2.0 licence.
