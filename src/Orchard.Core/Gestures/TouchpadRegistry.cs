namespace Orchard.Core.Gestures;

/// <summary>Minimal DWORD store, implemented over the Windows registry in the app and over a dictionary in tests.</summary>
public interface IDwordStore
{
    int? Get(string name);

    void Set(string name, int value);
}

/// <summary>
/// Maps <see cref="TouchpadGestureConfig"/> to the per-user Precision Touchpad values under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad.
/// Documented by Microsoft (touchpad tuning guidelines): TapsEnabled, TwoFingerTapEnabled, TapAndDrag,
/// RightClickZoneEnabled, PanEnabled, ZoomEnabled, ScrollDirection (0 = default, content follows fingers).
/// Not documented, written by Windows Settings: ThreeFingerSlideEnabled, ThreeFingerTapEnabled,
/// FourFingerSlideEnabled, FourFingerTapEnabled.
/// </summary>
public static class TouchpadRegistry
{
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    public const string StatusKeyPath = KeyPath + @"\Status";

    public const string ThreeFingerSlide = "ThreeFingerSlideEnabled";
    public const string ThreeFingerTap = "ThreeFingerTapEnabled";
    public const string FourFingerSlide = "FourFingerSlideEnabled";
    public const string FourFingerTap = "FourFingerTapEnabled";
    public const string Taps = "TapsEnabled";
    public const string TwoFingerTap = "TwoFingerTapEnabled";
    public const string TapAndDrag = "TapAndDrag";
    public const string RightClickZone = "RightClickZoneEnabled";
    public const string Pan = "PanEnabled";
    public const string Zoom = "ZoomEnabled";
    public const string ScrollDirection = "ScrollDirection";

    /// <summary>Windows 11 defaults for values that are absent from the registry.</summary>
    private static readonly TouchpadGestureConfig Defaults = GesturePresets.Get(GesturePreset.WindowsDefault);

    public static void Write(TouchpadGestureConfig c, IDwordStore store)
    {
        store.Set(ThreeFingerSlide, (int)c.ThreeFingerSwipe);
        store.Set(ThreeFingerTap, (int)c.ThreeFingerTap);
        store.Set(FourFingerSlide, (int)c.FourFingerSwipe);
        store.Set(FourFingerTap, (int)c.FourFingerTap);
        store.Set(Taps, Bool(c.TapToClick));
        store.Set(TwoFingerTap, Bool(c.TwoFingerRightClick));
        store.Set(TapAndDrag, Bool(c.TapAndDrag));
        store.Set(RightClickZone, Bool(c.RightClickZone));
        store.Set(Pan, Bool(c.TwoFingerScroll));
        store.Set(Zoom, Bool(c.PinchToZoom));
        store.Set(ScrollDirection, c.NaturalScrolling ? 0 : 1);
    }

    public static TouchpadGestureConfig Read(IDwordStore store) => new()
    {
        ThreeFingerSwipe = Swipe(store.Get(ThreeFingerSlide), Defaults.ThreeFingerSwipe),
        ThreeFingerTap = Tap(store.Get(ThreeFingerTap), Defaults.ThreeFingerTap),
        FourFingerSwipe = Swipe(store.Get(FourFingerSlide), Defaults.FourFingerSwipe),
        FourFingerTap = Tap(store.Get(FourFingerTap), Defaults.FourFingerTap),
        TapToClick = Flag(store.Get(Taps), Defaults.TapToClick),
        TwoFingerRightClick = Flag(store.Get(TwoFingerTap), Defaults.TwoFingerRightClick),
        TapAndDrag = Flag(store.Get(TapAndDrag), Defaults.TapAndDrag),
        RightClickZone = Flag(store.Get(RightClickZone), Defaults.RightClickZone),
        TwoFingerScroll = Flag(store.Get(Pan), Defaults.TwoFingerScroll),
        PinchToZoom = Flag(store.Get(Zoom), Defaults.PinchToZoom),
        NaturalScrolling = store.Get(ScrollDirection) is not { } dir || dir == 0,
    };

    // Older Windows builds wrote 0xFFFFFFFF (-1) for "on"; any non-zero value is on.
    private static bool Flag(int? v, bool fallback) => v is { } x ? x != 0 : fallback;

    private static int Bool(bool b) => b ? 1 : 0;

    private static SwipeGesture Swipe(int? v, SwipeGesture fallback) =>
        v is { } x && Enum.IsDefined((SwipeGesture)x) ? (SwipeGesture)x : fallback;

    private static TapGesture Tap(int? v, TapGesture fallback) =>
        v is { } x && Enum.IsDefined((TapGesture)x) ? (TapGesture)x : fallback;
}
