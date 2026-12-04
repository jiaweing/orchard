using Orchard.Core.Drivers;
using Orchard.Core.Gestures;

namespace Orchard.Core.Tests;

public class TrackpadDriverTests
{
    private sealed class Store(Dictionary<string, int> values) : IDwordStore
    {
        public int? Get(string name) => values.TryGetValue(name, out int v) ? v : null;

        public void Set(string name, int value) => values[name] = value;
    }

    [Fact]
    public void EmptyRegistryGivesDriverDefaults()
    {
        var s = TrackpadDriverSettings.FromStores(new Store([]));
        Assert.Equal(HapticLevel.Firm, s.Haptics);
        Assert.False(s.SilentClicking);
        Assert.True(s.IgnoreNearFingers);
        Assert.False(s.PalmRejection);
        Assert.Equal(-1, s.StopPressure);
        var v = s.ToValues();
        Assert.Equal(0x08081E, v["FeedbackClick"]);
        Assert.Equal(0x020218, v["FeedbackRelease"]);
        Assert.Equal(0, v["ButtonDisabled"]);
    }

    [Theory]
    [InlineData(HapticLevel.Light, false, 0x040415, 0x000010, 0)]
    [InlineData(HapticLevel.Medium, false, 0x060617, 0x000014, 0)]
    [InlineData(HapticLevel.Firm, false, 0x08081E, 0x020218, 0)]
    [InlineData(HapticLevel.Maximum, false, 0xFFFFFF, 0xFFFFFF, 0)]
    [InlineData(HapticLevel.Off, false, 0, 0, 1)]
    [InlineData(HapticLevel.Light, true, 0x15, 0x10, 0)]
    [InlineData(HapticLevel.Firm, true, 0x1E, 0x18, 0)]
    public void HapticEncodingRoundTrips(HapticLevel level, bool silent, int click, int release, int disabled)
    {
        var s = new TrackpadDriverSettings { Haptics = level, SilentClicking = silent };
        var v = s.ToValues();
        Assert.Equal(click, v["FeedbackClick"]);
        Assert.Equal(release, v["FeedbackRelease"]);
        Assert.Equal(disabled, v["ButtonDisabled"]);

        var back = TrackpadDriverSettings.FromStores(new Store(new Dictionary<string, int>(v)));
        Assert.Equal(level, back.Haptics);
        Assert.Equal(silent && level is not HapticLevel.Off and not HapticLevel.Maximum, back.SilentClicking);
    }

    [Fact]
    public void UsbKeyWinsThenBluetoothKey()
    {
        var usb = new Store(new() { ["PalmRejection"] = 1 });
        var bt = new Store(new() { ["PalmRejection"] = 0, ["InvertMovement"] = 1 });
        var s = TrackpadDriverSettings.FromStores(usb, bt);
        Assert.True(s.PalmRejection);
        Assert.True(s.InvertMovement);
    }

    [Fact]
    public void ArgumentRoundTrip_AndRejectsUnknownNames()
    {
        var s = new TrackpadDriverSettings { PalmRejection = true, AllowNonAdminAccess = true, Haptics = HapticLevel.Light };
        Assert.True(TrackpadDriverSettings.TryParseArgument(s.ToArgument(), out var values));
        Assert.Equal(10, values.Count);
        Assert.Equal(1, values["PalmRejection"]);
        Assert.Equal(-1, values["StopSize"]);

        Assert.False(TrackpadDriverSettings.TryParseArgument("Evil=1", out _));
        Assert.False(TrackpadDriverSettings.TryParseArgument("PalmRejection=abc", out _));
        Assert.False(TrackpadDriverSettings.TryParseArgument("", out _));
        Assert.False(TrackpadDriverSettings.TryParseArgument(null, out _));
    }

    [Fact]
    public void ControlInterfaceCodes()
    {
        Assert.Equal(0x00222000u, TrackpadDriverControl.IoctlReload);
        Assert.Equal(0x00222004u, TrackpadDriverControl.IoctlGetBattery);
        Assert.True(TrackpadDriverControl.TryParsePipeReply([0x00, 0x57], out byte pct));
        Assert.Equal(0x57, pct);
        Assert.False(TrackpadDriverControl.TryParsePipeReply([0xFF, 0x00], out _));
        Assert.False(TrackpadDriverControl.TryParsePipeReply([0xFE, 0x00], out _));
        Assert.False(TrackpadDriverControl.TryParsePipeReply([0x00], out _));
        Assert.Equal(87, TrackpadDriverControl.BatteryPercent(87));
        Assert.Null(TrackpadDriverControl.BatteryPercent(255));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(-1, false)]
    public void ScriptExitCodes(int code, bool ok)
    {
        Assert.Equal(ok, DriverScriptResult.Succeeded(code));
        Assert.False(string.IsNullOrWhiteSpace(DriverScriptResult.Describe(code)));
    }

    [Fact]
    public void ConflictMessageNamesTheCulprits()
    {
        Assert.Contains("Magic Utilities", DriverScriptResult.Describe(DriverScriptResult.Conflict), StringComparison.Ordinal);
        Assert.Contains("Restart", DriverScriptResult.Describe(DriverScriptResult.RebootRequired), StringComparison.Ordinal);
    }
}
