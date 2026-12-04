using Orchard.Core.Gestures;

namespace Orchard.Core.Tests;

public class GestureTests
{
    private sealed class FakeStore : IDwordStore
    {
        public Dictionary<string, int> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int? Get(string name) => Values.TryGetValue(name, out int v) ? v : null;

        public void Set(string name, int value) => Values[name] = value;
    }

    [Fact]
    public void MacPreset_ThreeFingerSwipeSwitchesDesktops()
    {
        var mac = GesturePresets.Get(GesturePreset.MacStyle);
        Assert.Equal(SwipeGesture.SwitchDesktopsAndShowDesktop, mac.ThreeFingerSwipe);
        Assert.Equal(SwipeGesture.SwitchAppsAndShowDesktop, mac.FourFingerSwipe);
        Assert.True(mac.NaturalScrolling);
        Assert.True(mac.TapToClick);
        Assert.True(mac.TwoFingerRightClick);
        Assert.False(mac.RightClickZone);
    }

    [Fact]
    public void MacPresetWritesExpectedRegistryValues()
    {
        var store = new FakeStore();
        TouchpadRegistry.Write(GesturePresets.Get(GesturePreset.MacStyle), store);
        Assert.Equal(2, store.Values["ThreeFingerSlideEnabled"]);
        Assert.Equal(1, store.Values["ThreeFingerTapEnabled"]);
        Assert.Equal(1, store.Values["FourFingerSlideEnabled"]);
        Assert.Equal(2, store.Values["FourFingerTapEnabled"]);
        Assert.Equal(1, store.Values["TapsEnabled"]);
        Assert.Equal(1, store.Values["TwoFingerTapEnabled"]);
        Assert.Equal(0, store.Values["RightClickZoneEnabled"]);
        Assert.Equal(0, store.Values["ScrollDirection"]);
    }

    [Fact]
    public void NaturalScrollingOffWritesScrollDirection1()
    {
        var store = new FakeStore();
        TouchpadRegistry.Write(GesturePresets.Get(GesturePreset.MacStyle) with { NaturalScrolling = false }, store);
        Assert.Equal(1, store.Values["ScrollDirection"]);
    }

    [Fact]
    public void RoundTripsThroughRegistry()
    {
        var store = new FakeStore();
        var config = new TouchpadGestureConfig
        {
            ThreeFingerSwipe = SwipeGesture.ChangeAudioAndVolume,
            ThreeFingerTap = TapGesture.MiddleMouseButton,
            FourFingerSwipe = SwipeGesture.Nothing,
            FourFingerTap = TapGesture.PlayPause,
            NaturalScrolling = false,
            TapToClick = false,
            TwoFingerRightClick = false,
            TapAndDrag = false,
            RightClickZone = true,
            PinchToZoom = false,
            TwoFingerScroll = false,
        };
        TouchpadRegistry.Write(config, store);
        Assert.Equal(config, TouchpadRegistry.Read(store));
    }

    [Fact]
    public void EmptyRegistryReadsAsWindowsDefaults()
    {
        Assert.Equal(GesturePresets.Get(GesturePreset.WindowsDefault), TouchpadRegistry.Read(new FakeStore()));
    }

    [Fact]
    public void LegacyAllOnesValueMeansOn_AndUnknownEnumFallsBack()
    {
        var store = new FakeStore();
        store.Set("TapsEnabled", -1);
        store.Set("ThreeFingerSlideEnabled", 0xFFFF);
        var c = TouchpadRegistry.Read(store);
        Assert.True(c.TapToClick);
        Assert.Equal(SwipeGesture.SwitchAppsAndShowDesktop, c.ThreeFingerSwipe);
    }

    [Fact]
    public void PresetDetection()
    {
        Assert.Equal(GesturePreset.MacStyle, GesturePresets.Detect(GesturePresets.Get(GesturePreset.MacStyle)));
        Assert.Equal(GesturePreset.WindowsDefault, GesturePresets.Detect(GesturePresets.Get(GesturePreset.WindowsDefault)));
        Assert.Equal(GesturePreset.Custom, GesturePresets.Detect(GesturePresets.Get(GesturePreset.MacStyle) with { FourFingerTap = TapGesture.Nothing }));
    }

    [Fact]
    public void TouchpadParametersDecodeStatusBits()
    {
        var buf = new byte[TouchpadParameters.Size];
        buf[0] = 1;            // version
        buf[4] = 5;            // max contacts
        buf[12] = 0b0001_1001; // present, enabled, active
        buf[16] = 0b0000_0100; // tap enabled
        var p = new TouchpadParameters(buf);
        Assert.Equal(1u, p.VersionNumber);
        Assert.Equal(5u, p.MaxSupportedContacts);
        Assert.True(p.TouchpadPresent);
        Assert.False(p.LegacyTouchpadPresent);
        Assert.False(p.ExternalMousePresent);
        Assert.True(p.TouchpadEnabled);
        Assert.True(p.TouchpadActive);
        Assert.True(p.TapEnabled);
        Assert.False(p.ScrollDirectionReversed);
    }

    [Fact]
    public void TouchpadParametersApplyConfig()
    {
        var p = TouchpadParameters.CreateForQuery();
        p.Apply(GesturePresets.Get(GesturePreset.MacStyle) with { NaturalScrolling = false });
        // tap(2) tapdrag(3) twofinger(4) pan(7) zoom(8) reversed(9); rightclickzone(5) off
        uint bits = BitConverter.ToUInt32(p.Buffer, 16);
        Assert.Equal((1u << 2) | (1u << 3) | (1u << 4) | (1u << 7) | (1u << 8) | (1u << 9), bits);
        Assert.Equal(1u, p.VersionNumber);
        Assert.Equal(44, p.Buffer.Length);
    }

    [Fact]
    public void TouchpadParametersRejectsShortBuffer()
    {
        Assert.Throws<ArgumentException>(() => new TouchpadParameters(new byte[10]));
    }

    [Fact]
    public void DescriptionsMentionTaskView()
    {
        Assert.Contains("Task View", GesturePresets.Describe(SwipeGesture.SwitchDesktopsAndShowDesktop), StringComparison.Ordinal);
    }
}
