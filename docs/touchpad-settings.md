# Windows Precision Touchpad settings used by Orchard

Orchard does not process trackpad gestures itself. It configures Windows' own Precision Touchpad
settings, which apply to any Precision Touchpad, including an Apple trackpad running a PTP driver.

## Per-user registry values

Key: `HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad`, all DWORD.

Documented by Microsoft in the touchpad tuning guidelines
(<https://learn.microsoft.com/en-us/windows-hardware/design/component-guidelines/touchpad-tuning-guidelines>):

| Value | Range (default) | Orchard setting |
|---|---|---|
| TapsEnabled | 0-1 (1) | Tap to click |
| TwoFingerTapEnabled | 0-1 (1) | Two-finger tap to right-click |
| TapAndDrag | 0-1 (1) | Tap twice and drag |
| RightClickZoneEnabled | 0-1 (1) | Lower-right corner right-click |
| PanEnabled | 0-1 (1) | Two-finger scrolling |
| ZoomEnabled | 0-1 (1) | Pinch to zoom |
| ScrollDirection | 0-1 (0) | 0 = content follows fingers ("Down motion scrolls up", natural); 1 = reversed |

The mapping of `ScrollDirection` 0 to the Settings label "Down motion scrolls up" is an inference from
Microsoft's wording ("upwards motion of contacts results in content scrolling downward") and needs a real
touchpad to confirm.

**Not documented by Microsoft** (values written by the Windows Settings app; meanings below are the
commonly reported ones and need confirming on a real Precision Touchpad):

| Value | Values |
|---|---|
| ThreeFingerSlideEnabled, FourFingerSlideEnabled | 0 nothing, 1 switch apps + Task View + show desktop, 2 switch desktops + Task View + show desktop, 3 audio and volume |
| ThreeFingerTapEnabled, FourFingerTapEnabled | 0 nothing, 1 Search, 2 notification centre, 3 play/pause, 4 middle mouse button |

Windows' per-direction "advanced gestures" values are not used.

## Live apply (Windows 11 24H2+)

`SystemParametersInfo(SPI_GETTOUCHPADPARAMETERS 0x00AE / SPI_SETTOUCHPADPARAMETERS 0x00AF)` with
`TOUCHPAD_PARAMETERS` version 1 (44 bytes)
(<https://github.com/MicrosoftDocs/sdk-api/blob/docs/sdk-api-src/content/winuser/ns-winuser-touchpad_parameters.md>,
Windows SDK 10.0.26100 `WinUser.h`).
Orchard uses it to read `touchpadPresent` and to push tap, scroll, zoom and right-click settings without
sign-out. The struct codec is unit-tested (`TouchpadParameters`). On older Windows the registry values are
written and a sign-out may be needed. 3- and 4-finger values are registry-only.

## Presets

| | Mac style | Windows default |
|---|---|---|
| 3-finger swipe | Switch desktops (up = Task View like Mission Control, left/right = desktops like Spaces) | Switch apps |
| 3-finger tap | Search | Search |
| 4-finger swipe | Switch apps | Switch desktops |
| 4-finger tap | Notification centre | Notification centre |
| Natural scrolling, tap to click, two-finger right-click | On | On |
| Lower-right corner right-click | Off | On |
