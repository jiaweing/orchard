namespace Orchard.Core.Gestures;

/// <summary>
/// Values Windows' Settings app stores in ThreeFingerSlideEnabled / FourFingerSlideEnabled.
/// These names and numbers are not in Microsoft's documentation; they are the values Windows 10/11
/// Settings writes (see docs/touchpad-settings.md) and need confirming on a real Precision Touchpad.
/// </summary>
public enum SwipeGesture
{
    Nothing = 0,

    /// <summary>Left/right switch apps, up = Task View, down = show desktop.</summary>
    SwitchAppsAndShowDesktop = 1,

    /// <summary>Left/right switch virtual desktops, up = Task View, down = show desktop.</summary>
    SwitchDesktopsAndShowDesktop = 2,

    /// <summary>Left/right previous/next track, up/down volume.</summary>
    ChangeAudioAndVolume = 3,
}

/// <summary>Values for ThreeFingerTapEnabled / FourFingerTapEnabled (same caveat as <see cref="SwipeGesture"/>).</summary>
public enum TapGesture
{
    Nothing = 0,
    OpenSearch = 1,
    NotificationCenter = 2,
    PlayPause = 3,
    MiddleMouseButton = 4,
}

public enum GesturePreset
{
    /// <summary>Closest to a Mac: 3-finger swipe up = Task View (Mission Control), left/right = switch desktops (Spaces).</summary>
    MacStyle,

    /// <summary>Windows 11 defaults.</summary>
    WindowsDefault,

    Custom,
}

public sealed record TouchpadGestureConfig
{
    public SwipeGesture ThreeFingerSwipe { get; init; } = SwipeGesture.SwitchDesktopsAndShowDesktop;

    public TapGesture ThreeFingerTap { get; init; } = TapGesture.OpenSearch;

    public SwipeGesture FourFingerSwipe { get; init; } = SwipeGesture.SwitchAppsAndShowDesktop;

    public TapGesture FourFingerTap { get; init; } = TapGesture.NotificationCenter;

    /// <summary>Content follows the fingers (Windows: "Down motion scrolls up"; macOS: natural scrolling).</summary>
    public bool NaturalScrolling { get; init; } = true;

    public bool TapToClick { get; init; } = true;

    /// <summary>Two-finger tap (or click) = right-click.</summary>
    public bool TwoFingerRightClick { get; init; } = true;

    public bool TapAndDrag { get; init; } = true;

    /// <summary>Press the lower-right corner to right-click (off on a Mac).</summary>
    public bool RightClickZone { get; init; }

    public bool PinchToZoom { get; init; } = true;

    public bool TwoFingerScroll { get; init; } = true;
}

public static class GesturePresets
{
    public static TouchpadGestureConfig Get(GesturePreset preset) => preset switch
    {
        GesturePreset.WindowsDefault => new TouchpadGestureConfig
        {
            ThreeFingerSwipe = SwipeGesture.SwitchAppsAndShowDesktop,
            ThreeFingerTap = TapGesture.OpenSearch,
            FourFingerSwipe = SwipeGesture.SwitchDesktopsAndShowDesktop,
            FourFingerTap = TapGesture.NotificationCenter,
            NaturalScrolling = true,
            TapToClick = true,
            TwoFingerRightClick = true,
            TapAndDrag = true,
            RightClickZone = true,
            PinchToZoom = true,
            TwoFingerScroll = true,
        },

        // Mac style (also used as the starting point for Custom).
        _ => new TouchpadGestureConfig
        {
            ThreeFingerSwipe = SwipeGesture.SwitchDesktopsAndShowDesktop,
            ThreeFingerTap = TapGesture.OpenSearch,
            FourFingerSwipe = SwipeGesture.SwitchAppsAndShowDesktop,
            FourFingerTap = TapGesture.NotificationCenter,
            NaturalScrolling = true,
            TapToClick = true,
            TwoFingerRightClick = true,
            TapAndDrag = true,
            RightClickZone = false,
            PinchToZoom = true,
            TwoFingerScroll = true,
        },
    };

    /// <summary>Which preset a configuration equals, or Custom.</summary>
    public static GesturePreset Detect(TouchpadGestureConfig config)
    {
        foreach (GesturePreset p in new[] { GesturePreset.MacStyle, GesturePreset.WindowsDefault })
        {
            if (Get(p) == config)
            {
                return p;
            }
        }

        return GesturePreset.Custom;
    }

    /// <summary>Plain-language description of a swipe setting for each direction, for the settings page.</summary>
    public static string Describe(SwipeGesture g) => g switch
    {
        SwipeGesture.SwitchAppsAndShowDesktop => "Left/right: switch apps · Up: Task View · Down: show desktop",
        SwipeGesture.SwitchDesktopsAndShowDesktop => "Left/right: switch desktops · Up: Task View · Down: show desktop",
        SwipeGesture.ChangeAudioAndVolume => "Left/right: previous/next track · Up/down: volume",
        _ => "Nothing",
    };
}
