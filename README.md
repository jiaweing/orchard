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

- **Mac shortcuts**: Command+C, Command+Tab, Command+Space and the top row work like on a Mac, in admin windows too.
- **Globe key**: use globe as Ctrl or Fn on the Magic Keyboard with USB-C, over cable or Bluetooth.
- **Trackpad gestures**: one click installs a Precision Touchpad driver with Mac-style presets.
- **Magic Mouse scrolling**: one click sets up Bluetooth momentum scrolling and gestures for the Lightning Magic Mouse 2 with OpenMagicMouse.
- **Battery**: every device's level in the tray, and an alert before one runs out.
- **Private**: no account, no telemetry.
- **Updates itself** quietly. Turn it off in About.

## Install

1. Download **[Orchard-Setup.exe](https://github.com/jiaweing/orchard/releases/latest/download/Orchard-Setup.exe)** (Intel, AMD and Arm).
2. Open it. Windows warning? **More info**, then **Run anyway**.
3. Pair or plug in your devices, then click the Orchard tray icon.

Scripted installs: each release also has a zip for x64 and one for Arm, with `install.ps1` inside.

To try changes ahead of the latest release, [build and run from source](docs/development.md#build).

### Bluetooth Magic Mouse scrolling

Pair a Lightning Magic Mouse 2 over Bluetooth, then choose **Mouse → Set up Bluetooth scrolling** on x64 Windows. Orchard downloads and verifies the OpenMagicMouse background service on request. Restart Windows when setup finishes and adjust scrolling and gestures in Orchard. If OpenMagicMouse is already installed, choose **Move mouse controls into Orchard**. See the [driver integration notes](docs/driver-integration.md#magic-mouse-openmagicmouse-bluetooth-background-service-installed-on-request).

<p>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/flyout-dark.png"><img src="docs/images/flyout-light.png" alt="Battery panel" width="31%"></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/devices-dark.png"><img src="docs/images/devices-light.png" alt="Devices tab" width="33%"></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/keyboard-dark.png"><img src="docs/images/keyboard-light.png" alt="Keyboard tab" width="33%"></picture>
</p>

Orchard is an independent project, not affiliated with Apple Inc.
Apple, Magic Keyboard, Magic Trackpad and Magic Mouse are trademarks of Apple Inc.

**Licence**: MIT, see [LICENSE](LICENSE). Building and project notes: [docs/development.md](docs/development.md). What is tested: [docs/status.md](docs/status.md).

**Credits**: the trackpad driver is [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) by Vito Plantamura and Bingxing Wang (GPL-2.0). Bluetooth mouse scrolling and gestures use [OpenMagicMouse](https://github.com/haikieudng-cyber/OpenMagicMouse) by the OpenMagicMouse Contributors ([MIT](src/Orchard/Vendor/OpenMagicMouse/LICENSE)). The app and the website use the [Allo Round](https://allo.joshpuckett.me) font by Josh Puckett (SIL Open Font License 1.1, see [LICENSE-Allo-OFL.txt](src/Orchard/Assets/Fonts/LICENSE-Allo-OFL.txt)).
