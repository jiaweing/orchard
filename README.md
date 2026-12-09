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

- **Mac shortcuts**: Command+C, Command+Tab, Command+Space and the top row work the way your hands expect, also in admin windows if you want.
- **Globe key**: an optional driver makes globe work as Ctrl or as Fn on the Magic Keyboard with USB-C, over the cable or over Bluetooth (one at a time).
- **Trackpad gestures**: one button installs a Precision Touchpad driver, with Mac-style presets.
- **Battery**: click the tray icon to see every device's level, and get an alert before one runs out.
- **Only your Apple devices** are changed. No account, no telemetry, one small exe.
- **Updates itself** quietly from GitHub releases (checksum-verified, no admin prompt). Turn it off in About.

## Install

1. Download **[Orchard-Setup.exe](https://github.com/jiaweing/orchard/releases/latest/download/Orchard-Setup.exe)**, one installer for every Windows PC (Intel, AMD and Arm).
2. Open it. Orchard installs in seconds, with no admin prompt, and starts in the tray. If Windows says it protected your PC, click **More info**, then **Run anyway**: Orchard is open source and not code signed.
3. Pair your devices over Bluetooth or plug them in, then click the Orchard tray icon.

To remove it, use Settings > Apps > Installed apps > Orchard > Uninstall. The zips and `install.ps1` stay in each release for scripted installs.

<p>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/flyout-dark.png"><img src="docs/images/flyout-light.png" alt="Battery panel" width="31%"></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/devices-dark.png"><img src="docs/images/devices-light.png" alt="Devices tab" width="33%"></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/keyboard-dark.png"><img src="docs/images/keyboard-light.png" alt="Keyboard tab" width="33%"></picture>
</p>

Orchard is an independent project, not affiliated with or endorsed by Apple Inc. or the makers of Magic Utilities.
Apple, Magic Keyboard, Magic Trackpad and Magic Mouse are trademarks of Apple Inc.

**Licence**: MIT, see [LICENSE](LICENSE). Building and project notes: [docs/development.md](docs/development.md). What is tested: [docs/status.md](docs/status.md).

**Credits**: the trackpad driver is [MagicTrackpad2ForWindows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) by Vito Plantamura and Bingxing Wang (GPL-2.0, downloaded on request, not bundled).
