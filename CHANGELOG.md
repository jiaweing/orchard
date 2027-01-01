# Changelog

Release notes for each version. `tools/release.ps1` uses the section that matches the version in
`Directory.Build.props` as the GitHub release notes, so add a section before you tag a release.

## [Unreleased]

- Mouse tab: set up Bluetooth momentum scrolling, battery reporting and configurable gestures for the Lightning Magic Mouse 2 on x64 Windows. Setup verifies and installs the official OpenMagicMouse background service on request. Existing OpenMagicMouse users can migrate their settings and retire its separate tray UI from Orchard.

## [0.5.11] - 2026-12-30

Settings pages fade softly under the title bar, and Orchard tells you when the globe key needs its driver.

- Settings: a scrolled page now blurs and fades out as it reaches the title bar, instead of being cut off at a hard line. With "Transparency effects" off in Windows it fades without the blur.
- On a PC without the globe key driver, Orchard says once that the globe key and the lock key need it. A click on the notice opens Settings at the install button.
- Settings: on the **Devices** page the Refresh button keeps the same distance from the list below it as the section titles do.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.10] - 2026-12-23

Orchard starts faster, uses less memory, and follows your time zone when you travel.

- Orchard starts faster and uses less memory: the app is no longer compressed inside its exe, and is compiled ahead of time. The installed app takes about 100 MB more disk space; the update download is a little larger.
- The tray icon and your keys no longer wait for the settings window's parts to load at sign-in.
- Settings > About: "Last checked" follows the PC's time zone when it changes while Orchard runs.
- orchard.log is written in UTC, and each time ends in Z.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.9] - 2026-12-18

Orchard keeps your settings after a Windows reset, and its log shows what it found.

- Settings: when your settings file appears or changes while Orchard runs, Orchard loads it within two seconds. After a Windows reset the old settings could be copied back after Orchard had already started, and Orchard kept its defaults until the next restart, so keys behaved differently from before.
- Globe key driver: a Windows reset keeps the driver but drops its settings. Orchard now notices and offers to put your globe key, lock key and modifier layout back, with one administrator prompt.
- orchard.log now records which settings were loaded, whether the keyboard hook is installed, which Apple keyboards Orchard sees and whether they run through the globe key driver, and the driver's own settings. Never key presses.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.8] - 2026-12-15

Report a problem from Settings, with what it takes to trace it.

- Settings > General > Help: "Report a problem" copies your Orchard and Windows versions, your devices, the last few things Orchard did and the end of its log, then opens a new GitHub issue to paste them into. Your user folder shows as %USERPROFILE%. Nothing leaves your PC until you submit the issue.
- "Log file" shows orchard.log in File Explorer, to attach to a report.
- Each error in the log now names the Orchard version, the Windows build and the last steps before it (pages opened, settings changed, buttons clicked, devices found). Never key presses.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.7] - 2026-12-15

An update that installs as you sign in now always starts the new version.

- Updates: when Orchard installed an update at sign-in, it could put the new version in place and then close without starting it, so Orchard stayed off until the next sign-in. It now loads everything it needs before the swap and always starts the new version.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.6] - 2026-12-15

Orchard.exe and Orchard-Setup.exe say who made them, and the release has no loose exe next to the installer.

- Windows: in Properties > Details, Orchard.exe and Orchard-Setup.exe now show product Orchard, publisher A Major, copyright Jia Wei Ng and the same version (0.5.6). Both keep the keycap icon.
- Settings, Apps lists Orchard by A Major, with the keycap icon. Copies that update themselves switch to A Major too.
- Release files: Orchard-Setup.exe, a zip for x64 and one for Arm (each with install.ps1), and SHA256SUMS.txt. The loose Orchard.exe, Orchard-arm64.exe, install.ps1 and uninstall.ps1 are gone: on their own they looked like a stray portable build.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.5] - 2026-12-13

Settings uses Allo Round, the same round font as the website. About links to the website and to what changed, and the Diagnostics log says what to do next.

- Settings: all text uses Allo Round, the round font of orchard.jiaweing.com, instead of Inter. The Diagnostics log stays monospace. Drop-downs are wider so every choice fits.
- Settings: the **About** page's Links now start with orchard.jiaweing.com and "What changed in each version", which opens this changelog.
- Settings: a copy of Orchard that does not run from its install folder, and so does not update itself, now says to install it from orchard.jiaweing.com instead of "the releases page".
- Settings: on the **Diagnostics** page, once you turn on live events the empty log says "Press a key. Each key and Apple HID report shows here as it comes in." Before, it still asked you to turn live events on until the first key came in.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.4] - 2026-12-12

Settings has a General page.

- Settings: a new **General** page, first in the list and the page that opens. It holds Pause Orchard, Startup (start when you sign in, admin windows) and Appearance (Mica background).
- Settings: the **Devices** page is now only about your devices: the device list and the low battery alerts.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.3] - 2026-12-12

The Mica switch now works in dark mode too.

- Settings: with "Mica background" on, the window takes on your wallpaper's tint in dark mode as well, with see-through dark cards. Before, the switch only did something in light mode. Off is still the default: solid light grey or near-black.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.2] - 2026-12-11

Mica is now a setting, and it starts off.

- Settings: a new "Mica background" switch under Devices > Appearance. Off by default, so the window is a plain light or dark grey. Turn it on to let your wallpaper tint the window in light mode. Only on Windows 11, where Mica exists.
- App icon: the mark has more room inside its tile, matching the brand kit.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.1] - 2026-12-10

Dark mode is near-black again, and Windows 10 gets a title bar that matches the window.

- Settings, dark: a solid near-black window with dark grey cards, as in 0.4.0. Mica only shows in light mode, where it stays light.
- Switches, dark: the "on" track is bright white again.
- Windows 10: the title bar is the same colour as the window, in light and dark, instead of a white or black strip. It has its own minimise, maximise and close buttons, and dragging, snapping and resizing work as before.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.5.0] - 2026-12-10

A new look for Orchard: softer, rounder and easier to read, in light and dark.

- Settings: on Windows 11 the window has the frosted Mica backdrop that tints with your wallpaper. Windows 10 gets a plain light or dark grey.
- Settings: neutral greys, rounder cards with a faint shadow in light, full pill buttons, menus and sidebar items, and the Inter font inside the app.
- Switches and sliders: a long oval thumb that stretches a little while you hold it and springs back when you let go.
- Battery panel and the "Restart to update" card: rounder corners, thicker battery bars, the same colours as the settings window.
- Tray menu: the same colours as the new popups.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.4.0] - 2026-12-10

Orchard is out of preview. Every release from here on is a full release.

- Setup: a fading Magic Keyboard under the progress bar, and smooth round ends on the bar.
- Setup: the Welcome page says "Click Install to continue", like its button.
- Site: the same keyboard in the closing card. Shorter text on the site, in the README and in Setup.

Install: download Orchard-Setup.exe and open it. Windows warning? More info, then Run anyway. Copies of 0.3.9 and later update by themselves.

Not affiliated with Apple Inc.

## [0.3.11] - 2026-12-10

Preview build. Updates always finish: the new version starts even when the old one has trouble closing.

### Fixed

- After "Restart to update", the new version now starts as soon as the old one is gone. Before, Orchard started the new version only after it had fully shut down, so when the old copy crashed on the way out (0.3.9 did on some PCs) the update was installed but nothing came back until the next sign-in.
- Orchard could crash while quitting (heap corruption around the Raw Input buffer it frees on exit). That buffer now lives in memory of its own with a spare page behind it, so closing no longer brings the app down, and the log says so if anything ever writes past it.

## [0.3.10] - 2026-12-10

Preview build. Quiet updates now ask once: a small "Restart to update" card by the tray.

- From this version on, when an update has downloaded and passed its checks, a small card appears by the tray, for example "Version 0.3.11 is ready", with Restart to update and Later. It never takes the keyboard from the window you are typing in, shows once per version, and waits while the PC is locked or a full-screen game, app or presentation is on. Restart to update swaps the files and starts the new version in about a second, with no installer window and no administrator prompt. Later closes it; while "Check for updates automatically" is on, the update still installs by itself once the PC has been left alone for 5 minutes or at the next start, and the tray menu and About always offer it. (0.3.9 has no card: it updates to 0.3.10 the quiet way, or from its tray menu.)
- Setup: the Welcome page's button says Install, since it starts the install (there is no separate Ready page).
- The updater code is split into its parts (state, download, install, files), and the battery panel and the new card share one tray card window.

Install: download Orchard-Setup.exe and open it. If Windows SmartScreen says it protected your PC, click More info, then Run anyway (Orchard is not code signed yet). Installed copies of 0.3.9 update to this version by themselves.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.9] - 2026-12-10

Preview build. A real installer: download Orchard-Setup.exe and open it. No zip, no PowerShell. Also the first version that updates itself.

- Orchard-Setup.exe, one installer for x64 and Arm PCs. It installs per user into the same folder as before (%LOCALAPPDATA%\Programs\Orchard) with no administrator prompt, adds the Start menu shortcut, lists Orchard in Settings, Apps with its version, and starts it. Installing over an older version (from install.ps1 or an earlier Setup) keeps your settings: a running Orchard 0.3.9 or later is asked to quit first so it lets go of every key it holds; older versions are closed as install.ps1 closed them.
- Uninstall from Settings, Apps removes the app, its shortcut, its start-at-sign-in entry, its settings and any update waiting to install, like uninstall.ps1. If "Also work in admin windows" made the administrator logon task, Windows asks once to remove it. Drivers stay installed; remove them from the Keyboard and Trackpad tabs first if you want them gone.
- Setup is black and white like the app, with a light and a dark version that follow your Windows setting.
- The app icon has clear space around the keycap, as in the brand kit, so it no longer touches the edges of the taskbar button or title bar.
- Updates that Orchard installs itself keep the version in Settings, Apps current.
- Releases are now published as normal GitHub releases (still titled preview), so the site's Download button always gets the newest Orchard-Setup.exe.
- Release script and CI build Orchard-Setup.exe with Inno Setup 6.7.3 (pinned by SHA-256 on CI) and, on CI, install it, install it again over the top, run the installed Orchard's self-check and uninstall it.
- install.ps1 waits for a running Orchard to exit before replacing Orchard.exe (updating over a running 0.3.7 failed with "file in use").
- Automatic updates. An installed Orchard checks GitHub for a new release at most every 6 hours, downloads the zip for its CPU, requires its SHA-256 to match the release's SHA256SUMS.txt and GitHub's own digest, and installs it per user while nobody is using the PC (or on "Restart to update" in the tray menu or About), then restarts on the new version with one "Orchard updated" notice. No installer, console window or administrator prompt. About > "Check for updates automatically" (on by default) turns it off. Updates never install drivers: when one brings a newer globe key driver, the Keyboard tab says so and offers Reinstall behind its usual prompt.
- About > Privacy now says what Orchard sends over the network: the update check and download, and the trackpad driver download.
- Release script: refuses to publish without the zips and SHA256SUMS.txt lines that installed copies update from.

Install: download Orchard-Setup.exe and open it. If Windows SmartScreen says it protected your PC, click More info, then Run anyway (Orchard is not code signed yet). The zips and install.ps1 are still attached for scripted installs. To install the globe key driver, use the Keyboard tab, or see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.8] - 2026-12-08

Preview build. Globe key driver 1.7.0.0: one install covers the cable and Bluetooth, and the driver swaps the modifier keys itself.

- One install for both connections. The install from the Keyboard tab (and the script's default, `-Transport Auto`) sets up the Magic Keyboard with USB-C (A3203) on the cable and over Bluetooth. It installs and confirms the connection the keyboard uses now, then asks you to plug in or unplug the cable and confirms globe again over the other connection. The first connection gets a package with only its own model lines, so the other connection keeps Windows' own driver (and keeps typing) until it is confirmed too; the second gets the full package. If the second part is skipped (Esc), not switched in time, not confirmed, or a key sticks, only the second package is removed again and the first connection keeps its confirmed driver (exit code 12). The safety task and the window-close stop undo only that second part as well. A connection whose device is not there at install time keeps Windows' driver, and a device node an earlier install left on the Orchard stack is reset first. `-Transport Usb` and `-Transport Bluetooth` still install one connection only.
- Modifier layout in the driver. With driver 1.7.0.0 the Command/Option (or Command/Control) swap from the Keyboard tab's "Layout" setting happens in the keyboard report itself, over the cable and Bluetooth. Windows gets real key presses: apps that ignore injected keys (Raycast bound to the Windows key) see Option as the Windows key, games' anti-cheat sees no injected modifier keys, and a lone Option tap opens Start as a real Windows key. The driver reads the new `ModifierLayout` value (Native, SwapCommandOption, SwapCommandControl) next to `FnMapping`; the Keyboard tab writes it when you change the layout (Windows asks for administrator permission) and the install passes it on. Orchard knows which keyboards run on the driver and only changes what is still different, so nothing is swapped twice, and keyboards without the driver are swapped by Orchard as before. Globe stays Left Ctrl in every layout. Right Option as Fn stays in Orchard (the Fn layer is Orchard's): Orchard recognises the physical Right Option behind the driver's swap.
- The driver reads its settings again when the Parameters key appears later (it checks every 2 seconds while the key is missing), so values written after an install apply without reconnecting the keyboard. Before, a device that started while the key was missing kept the defaults. The Keyboard tab's helpers recreate a missing Parameters key under an installed driver.
- Orchard reads its input devices again after a device arrives or leaves and after its own driver install or removal, once the changes settle. A keyboard read while it was still starting (for example re-enumerated by a driver reinstall) no longer stays "not an Apple keyboard" until Orchard restarts, so the layout keeps applying. Orchard also follows a change of the driver's `ModifierLayout` within a second.
- Fix (in main since 0.3.7): the Bluetooth install's Left Shift check accepts keys that arrive through an earlier Orchard driver, so reinstalling over Bluetooth no longer stops at that check.
- The driver is not installed by updating Orchard. Install it again from the Keyboard tab and follow the PowerShell window; it now covers both connections in one run.
- Tests: the driver's report rewrite in every globe mode, lock setting and layout for all 256 modifier states over the cable and Bluetooth, globe and lock with the swap, a layout change while a key is held, the guard's lost-release fix and keys-up with the swap, random sequences through a model of Windows' keyboard driver; the install script's two-connection flow, partial undo, settings written after each package, InfVerif on the full INF and both one-connection INFs; the app's no-double-swap rule for every driver layout and setting, a lone Option tap and Command shortcuts through the driver, Right Option as Fn behind the swap, and the device refresh.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver, use the Keyboard tab (it covers the cable and Bluetooth), or see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.7] - 2026-12-07

Preview build. Globe key driver 1.6.0.0: the lock key on the Magic Keyboard with USB-C becomes forward Delete.

- Lock key (top right on the Magic Keyboard with USB-C, A3203): globe key driver 1.6.0.0 turns it into forward Delete (VK_DELETE, not Backspace), over the cable or over Bluetooth, whichever the driver is installed for. The key is HID Consumer 0x019E inside the keyboard's own report 1 (wire byte 9, mask 0x08), which only Windows' keyboard driver sees, and Windows makes no key of it: its HID parser translates only eight consumer usages (mail and browser keys), so 0x019E fails, and like the Fn bit it then makes Windows keep a key typed while lock is held pressed. The driver now takes that bit out of every report and, while lock is held, adds the keyboard's own Delete key to the report, so Windows gets an ordinary Delete key with auto-repeat, even when Orchard is not running. Backspace, globe and Fn are unchanged.
- The driver's new `LockMapping` value (Delete or None) chooses what the lock key does. Orchard's "Lock key" setting on the Keyboard tab writes it when the driver is installed (Windows asks for administrator permission), and the install passes it on. The installer has `-LockMapping Delete|None`; every emergency stop also turns the added Delete off.
- The driver now finds the keyboard's key array even when it does not reach F24 (over Bluetooth it stops at 0x65), and its key-state guard and all-keys-up reports cover the lock key too.
- The driver is not installed by updating Orchard. Install it again from the Keyboard tab (cable) or with the install script (Bluetooth, see docs/keyboard-driver.md), and press globe when the script asks. One install still covers one transport.
- Tests: lock key as Delete down and up over the cable and Bluetooth (the keyboard's real descriptors), Backspace untouched, globe and Fn reports unchanged in every mode, globe + lock, a full key array, the lost-release guard, the kill switch, random sequences through a model of Windows' keyboard driver, the `LockMapping` value and helper; a Delete from the driver passes through Orchard unchanged.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver for the cable, use the Keyboard tab; for Bluetooth, see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.6] - 2026-12-07

Preview build. A lone Option tap opens Start again (with Option as the Windows key), and a setting for the lock key.

- Fix: tapping Option on its own (Option = Windows key) could stop opening Start in 0.3.5. 0.3.5 added a check for keys Windows got although Orchard swallowed them (Windows does that when the keyboard hook answers too late): at every modifier release, every key press and every 250 ms Orchard asked Windows (GetAsyncKeyState) whether it holds the physical key. When the answer was yes for Option, Orchard sent the Windows key-up followed by a masking key and an Alt key-up, and the 250 ms timer could put the masking key between Windows down and Windows up; a masking key is exactly what keeps Start shut. Orchard now trusts that answer only for a key-down its hook answered so late that Windows could have stopped waiting (50 ms, or less if LowLevelHooksTimeout is shorter). A lone Option tap reaches Windows as Windows down and Windows up with nothing in between or right behind it.
- Fix: Orchard counts the keys it sends before calling SendInput instead of after. Called from the hook, SendInput can run the hook for those keys before it returns, and counting afterwards left the count above zero, so for a second after any remapped key every key typed was held back and sent again by Orchard.
- Lock key (top right on newer Apple keyboards): a new "Lock key" setting on the Keyboard tab, Delete (forward delete, not Backspace) or Nothing, default Delete, like the Eject key. It works wherever Windows lets Orchard read the key (HID Consumer 0x019E outside the keyboard collection). On the Magic Keyboard with USB-C the key sits inside the keyboard's own report, which only Windows' keyboard driver and Orchard's globe key driver can see, so there it needs a future globe key driver release; the driver is unchanged in 0.3.6.
- Tests: a lone Option tap over the cable and Bluetooth, with Raw Input before or after the hook, through timer ticks, after a fast Command + Tab, and with Windows reporting the swallowed key as held; Option + E, D and Tab still give Windows + E, D and Tab; a key Windows really got is still let go; the fast Command + Tab model (Windows key never reaches Tab when the hook decides) is unchanged; lock key as Delete down and up, Backspace untouched, Eject unchanged, the setting's default and file format.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver for the cable, use the Keyboard tab; for Bluetooth, see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.5] - 2026-12-06

Preview build. Fixes a fast Command + Tab opening Task View.

- Fix: a quick Command + Tab (with Command as Alt) sometimes reached Windows as Windows + Tab and opened Task View. Cause: Orchard tells keyboards apart by matching each key with its Raw Input event, and when that event is not there yet it uses the keyboard typed on last. The keys Orchard sends itself (Alt for Command) also show up in Raw Input, with no keyboard, and Orchard took them as "the keyboard typed on last". So a Command pressed right after the previous Command + Tab could count as a key from an unknown keyboard and went through unchanged, as the Windows key. Orchard now ignores its own keys there.
- Keys stay in order on a busy PC. Orchard sends Alt for Command with SendInput, which Windows queues behind keys already waiting, so a Tab typed a few milliseconds after Command could overtake Alt. Each key Orchard sends comes back through its hook, tagged, so Orchard knows when some are still queued; a key typed meanwhile is held back and sent right behind them (its key-up too). If Windows did not wait for Orchard and passed Command on as the Windows key, the next key lets go of the Windows key first, and so does the Command key-up.
- Tests: a model of Windows' key queue drives the hook's real code with Command down and Tab 1 to 5 ms later, 400 times per run, 25 runs each on an idle and a busy PC (the hook taking up to 150 ms): every Tab arrives once, with Alt, never with the Windows key. With Windows sometimes not waiting for the hook, Windows + Tab only happens where Windows decided before Orchard could act.
- Diagnostics: the live key list says when a key was sent behind Orchard's own keys.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver for the cable, use the Keyboard tab; for Bluetooth, see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.4] - 2026-12-06

Preview build. The globe key now works over Bluetooth too, and the Keyboard tab says when Orchard is paused.

- Keyboard tab: when Orchard is paused, a notice at the top says so, with a **Resume Orchard** button. While paused every key works as without Orchard, so the layout (for example Command = Alt, Option = Windows key) and the shortcuts do nothing; until now that was only visible on the Devices tab, so a paused Orchard looked like a broken layout. The Devices tab shows the keyboard as "Paused".
- The drop-down crash ("open the Keyboard tab, open a drop-down, Orchard closes"): that is the crash of 0.3.0 and 0.3.1, fixed in 0.3.2. A PC still running 0.3.0 or 0.3.1 has it until it updates. The release check (`Orchard.exe --self-check`) and the tests now open and close every drop-down on the real Keyboard and Trackpad tabs the way a click does, so a build with that crash cannot be released.
- Tests: the Magic Keyboard with USB-C counts as the Apple keyboard over Bluetooth with the globe key driver (its keyboard is the driver's child collection) and over the cable, and the Command = Alt, Option = Windows key layout gives Alt + Tab for Command + Tab with the Mac shortcuts off.
- Globe key driver 1.5.0.0: globe as Left Ctrl (or F24, or nothing) over **Bluetooth**, still with no kernel code and no test signing. The same user-mode driver goes on the keyboard's Bluetooth HID collection in place of Windows' keyboard driver, reads the keyboard's reports from the collection below, takes the Fn bit out and sets Left Ctrl, with the same key-state guard as over the cable. **Run live on 6 December 2026 and works over Bluetooth** (Magic Keyboard USB-C A3203, Windows 11 26200 x64, log `install-20261206-025551.log`): at the confirmation 2 key events came from the Apple keyboard over Bluetooth through the driver and globe gave 1 press of Left Ctrl; the install was confirmed and driver 1.5.0.0 stays installed with globe as Left Ctrl. The first run that night (`install-20261206-012204.log`) was undone only because nobody pressed globe at the confirmation; it left the PC clean.
- Install it with the cable unplugged: `Install-OrchardKeyboardDriver.ps1 -Transport Bluetooth`. Each install covers one transport: after a Bluetooth install the cable runs on Windows' own driver (no globe) until you run the cable install again. Over the cable the driver works exactly as 1.4.0.0. If the keyboard stops typing, plug in the cable; an unconfirmed install undoes itself. See docs/keyboard-driver.md, "Bluetooth".
- The installer is easier to catch: it beeps and shows a Windows notification when it asks for the globe press (and beeps every 20 seconds while it waits), `-ConfirmSeconds` gives a longer wait (up to 600 seconds, the safety task moves out to match), and for Bluetooth it first asks for a Left Shift press to check the keyboard types, before it changes anything. It prints more about the Bluetooth reader if a run fails.
- Keyboard tab: shows the globe key driver as running when it runs on the Bluetooth keyboard, instead of asking for a USB-C cable.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver for the cable, use the Keyboard tab; for Bluetooth, see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.3] - 2026-12-06

Never published as a release. Its changes (globe key driver 1.5.0.0 over Bluetooth) are in 0.3.4.

## [0.3.2] - 2026-12-05

Preview build. Fixes the crash in the settings window and the globe key driver's stuck Left Ctrl.

- Fix: Orchard closed on the first drop-down click or button hover in the settings window or battery panel ("Cannot find non-neutral culture related to 'en-us'"). The release was built without culture data, which WPF needs for every binding. It is built with it again, Orchard checks at start-up that bindings work (and falls back to a culture that does if not), and `Orchard.exe --self-check` runs that check (the release build runs it too). An exception in a window or timer is now written to `%LOCALAPPDATA%\Orchard\logs\orchard.log` and Orchard keeps running, so keys it holds for you cannot be left down by a crash.
- Globe key driver 1.4.0.0 (Magic Keyboard USB-C over the cable): globe works as Left Ctrl both ways, for any length of hold and with any keys. The real cause of the stuck Ctrl: Windows' keyboard driver (kbdhid) cannot translate the Apple Fn bit, and when a report carries it, kbdhid keeps its old key state, so the globe release looked like no change. The failed install of 5 December ran driver 1.2.0.0, which still let that bit through; 1.3.0.0 removed it but was never installed. 1.4.0.0 removes the bit in every mode (also with globe set to Nothing, so no key typed while globe is held can stick), and its key-state check can no longer release Ctrl during a real hold: it acts only on a keyboard whose answers have been proven, only to release keys, and only when two answers agree. Over Bluetooth globe still does nothing: that needs a signed kernel driver. See docs/keyboard-driver.md.
- The stuck-key guard of 0.3.1 waits longer before it steps in (1 s after the key went up, 30 s for keys it cannot see at all). It never releases a key you are holding.
- A switch row in the settings window (for example "Pause Orchard") flips only on a real click on the row, not on a mouse release that began somewhere else.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`. To install the globe key driver, use the Keyboard tab, or see docs/keyboard-driver.md.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.1] - 2026-12-05

Preview build. Fixes keys that stayed held down on a busy PC.

- Fix: on a busy PC a modifier Orchard sends for you (Ctrl for Command, Windows for Control, Alt for the Command+Tab app switcher) could stay held down, so keys stuck or doubled until Orchard was closed. Windows skips a keyboard hook that answers too slowly and can remove it without notice, so Orchard missed the key-up. Orchard now follows the real key state through Raw Input: a key whose key-up the hook missed is released within about half a second (or at once, before the next key is remapped), a key you are really holding is never released, and keys Raw Input cannot vouch for are released after 5 seconds without keyboard input. When Windows got a key-down Orchard meant to swallow, Orchard releases that too. A hook that stops getting events is reinstalled, after releasing every key Orchard holds.
- The keyboard hook thread runs at high priority, reads device details at start-up instead of on the first key press, and warms up its code, so it answers Windows faster.
- "Also work in admin windows" on the Devices tab: a Task Scheduler logon task starts Orchard as administrator in place of the normal autostart, so keys remap in apps run as administrator. Turning it on or off asks for admin once; a normal start hands over to the task, so only one copy runs.
- Keyboard tab: a Globe key section shows whether the globe key driver is installed and running, installs or removes it (elevated, from `drivers\keyboard` next to Orchard.exe), and sets globe to Ctrl, Fn layer (F24) or Nothing.
- The uninstaller also removes the admin logon task.
- Magic Keyboard (USB-C, 2024) battery over USB, read from its WinUSB-bound MI_00 interface; shows on the Devices tab, in the battery panel and in the tooltip. Read-only, and skipped quietly when the interface is not bound.

- Keyboard driver (experimental, USB only): a small user-mode (UMDF 2) driver for the Magic Keyboard USB-C (A3203, PID 0x0320) that makes the globe/Fn key reach Windows as Left Ctrl (or F24 for Orchard's Fn layer, or nothing), switchable without a restart. Every other key passes through unchanged and no key is logged. The install script signs the driver on your PC with a per-PC certificate and deletes its private key; no test signing, Secure Boot untouched. It undoes itself unless you hold globe and press K on the Apple keyboard within 90 seconds, and a safety task removes it after 10 minutes or at the next start-up if the install was never confirmed. See docs/keyboard-driver.md. The win-x64 zip carries it in `drivers/keyboard`.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.3.0] - 2026-12-04

Preview build. A new look, and a battery panel in the tray.

- New settings window, rebuilt in WPF: a sidebar with Devices, Keyboard, Trackpad, Mouse, Diagnostics and About, in black and white, with fills instead of borders. It follows the Windows light or dark setting, title bar included.
- Battery panel: click the tray icon to see every Apple device with its battery level, whether it is charging, and a low-battery warning. It sits against the taskbar on whichever side the taskbar is. Double-click the icon for the settings window; right-click for the menu.
- New logo, Keycap bloom, as the app icon and as tray icons drawn for light and dark taskbars.
- The tray menu and dialogs match the new window.
- The Devices tab says "Looking for devices" until the first scan finishes, instead of "no device".
- Settings, the gesture Apply button and the elevated trackpad driver install, remove and settings flows are the same as in 0.2.0; only their look changed.
- Developers: `Orchard.exe --ui-preview` opens the window with sample devices and no input engine.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.
## [0.2.0] - 2026-12-04

Preview build. Not yet tested with real Apple hardware.

- Trackpad tab: "Install trackpad driver" / "Remove trackpad driver" buttons. These run scripts that download the official MagicTrackpad2ForWindows v2.3 release (GPL-2.0, by Vito Plantamura and Bingxing Wang). The download is pinned and SHA-256 verified, and the scripts run elevated. The driver is not bundled. This is the only network access in Orchard, and it only happens when you press the button. On Windows 10, the self-signed certificate is used only after you explicitly agree.
- Driver settings (click feedback, silent click, palm rejection, ignore near or resting fingers, invert, non-admin access) are saved through an elevated helper.
- Trackpad battery is read from the driver (USB pipe or Bluetooth control device).
- Fn key: real Fn is used only when the keyboard exposes it in a separate HID collection (checked at runtime). Otherwise Orchard uses the Right Option / Right Command / F24 stand-ins.
- Battery and alert state carry over when a driver changes a device's container ID.
- Magic Mouse: the Mouse tab now states plainly that pointer, clicks and battery work and that scrolling needs a driver that isn't signed yet. Adds the protocol library and tests, plus an experimental KMDF filter skeleton (not built, not signed).
- docs/driver-research.md and docs/driver-integration.md.

Install: download the zip for your PC (win-x64 for most PCs, win-arm64 for Arm PCs), unzip it, then run `powershell -ExecutionPolicy Bypass -File install.ps1`.

Not affiliated with Apple Inc. or with Magic Utilities.

## [0.1.0] - 2026-12-04

First preview of Orchard (single-file, self-contained, win-x64).

Not yet tested with real Apple hardware: the key mapping, HID parsing and gesture mapping are covered by unit tests with fake input; device behaviour needs real-device testing.

Not affiliated with Apple Inc. or with Magic Utilities.
