using Orchard.Core.Battery;
using Orchard.Core.Devices;
using Orchard.Core.Input;
using Orchard.Core.Settings;

namespace Orchard.Core.Tests;

public sealed class SettingsAndBatteryTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "orchard-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DefaultsMatchTheSpec()
    {
        var s = new OrchardSettings();
        Assert.Equal(ModifierLayout.SwapCommandControl, s.Keyboard.ModifierLayout);
        Assert.False(s.Keyboard.ApplyToAllKeyboards);
        Assert.False(s.Keyboard.UseStandardFunctionKeys);
        Assert.True(s.Keyboard.FnNavigation);
        Assert.Equal(EjectBehavior.Delete, s.Keyboard.Eject);
        Assert.True(s.StartWithWindows);
        Assert.Equal(15, s.Battery.LowBatteryPercent);
    }

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var store = new SettingsStore(Path.Combine(dir, "settings.json"));
        Assert.Equal(ModifierLayout.SwapCommandControl, store.Load().Keyboard.ModifierLayout);
    }

    [Fact]
    public void SaveAndLoadRoundTrip()
    {
        var store = new SettingsStore(Path.Combine(dir, "sub", "settings.json"));
        var s = new OrchardSettings();
        s.Keyboard.ModifierLayout = ModifierLayout.Native;
        s.Keyboard.TopRow = TopRowLayout.Modern;
        s.Keyboard.FnSubstitute = FnSubstitute.RightCommand;
        s.Trackpad.Gestures = s.Trackpad.Gestures with { NaturalScrolling = false };
        s.Battery.LowBatteryPercent = 20;
        store.Save(s);

        string json = File.ReadAllText(store.FilePath);
        Assert.Contains("\"modifierLayout\": \"Native\"", json, StringComparison.Ordinal);

        var loaded = store.Load();
        Assert.Equal(ModifierLayout.Native, loaded.Keyboard.ModifierLayout);
        Assert.Equal(TopRowLayout.Modern, loaded.Keyboard.TopRow);
        Assert.Equal(FnSubstitute.RightCommand, loaded.Keyboard.FnSubstitute);
        Assert.False(loaded.Trackpad.Gestures.NaturalScrolling);
        Assert.Equal(20, loaded.Battery.LowBatteryPercent);
    }

    [Fact]
    public void BrokenFileFallsBackToDefaultsAndIsKept()
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ not json");
        var loaded = new SettingsStore(path).Load();
        Assert.Equal(ModifierLayout.SwapCommandControl, loaded.Keyboard.ModifierLayout);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void NormalizeClampsAndRepairs()
    {
        var s = SettingsStore.Deserialize("""{ "battery": { "lowBatteryPercent": 400 }, "keyboard": { "modifierLayout": 42 }, "trackpad": null }""");
        Assert.Equal(50, s.Battery.LowBatteryPercent);
        Assert.Equal(ModifierLayout.SwapCommandControl, s.Keyboard.ModifierLayout);
        Assert.NotNull(s.Trackpad.Gestures);
    }

    [Fact]
    public void LowBatteryAlertsOncePerDischarge()
    {
        var t = new BatteryAlertTracker();
        Assert.False(t.ShouldAlert("kb", new BatteryReading(50, false, "x"), 15));
        Assert.True(t.ShouldAlert("kb", new BatteryReading(15, false, "x"), 15));
        Assert.False(t.ShouldAlert("kb", new BatteryReading(12, false, "x"), 15));
        Assert.False(t.ShouldAlert("kb", new BatteryReading(18, null, "x"), 15)); // inside hysteresis
        Assert.False(t.ShouldAlert("kb", new BatteryReading(14, null, "x"), 15));
        Assert.False(t.ShouldAlert("kb", new BatteryReading(30, false, "x"), 15)); // recharged
        Assert.True(t.ShouldAlert("kb", new BatteryReading(10, false, "x"), 15));
        Assert.True(t.ShouldAlert("mouse", new BatteryReading(5, false, "x"), 15)); // per device
    }

    [Fact]
    public void ChargingResetsTheAlert()
    {
        var t = new BatteryAlertTracker();
        Assert.True(t.ShouldAlert("kb", new BatteryReading(10, false, "x"), 15));
        Assert.False(t.ShouldAlert("kb", new BatteryReading(11, true, "x"), 15));
        Assert.True(t.ShouldAlert("kb", new BatteryReading(10, false, "x"), 15));
    }

    [Fact]
    public void TrayTextListsDevicesAndFitsTheLimit()
    {
        string text = TrayText.Build(false, [("Magic Keyboard (2021)", new BatteryReading(80, null, "x")), ("Magic Trackpad 2", new BatteryReading(45, true, "x")), ("Magic Mouse 2", null)]);
        Assert.Equal("Orchard\nMagic Keyboard (2021): 80%\nMagic Trackpad 2: 45% (charging)\nMagic Mouse 2", text);
        Assert.Equal("Orchard (paused)\nNo Apple device connected", TrayText.Build(true, []));

        var many = Enumerable.Range(0, 20).Select(i => ($"Magic Keyboard with Touch ID and Numeric Keypad {i}", (BatteryReading?)new BatteryReading(i, null, "x")));
        Assert.True(TrayText.Build(false, many).Length <= TrayText.MaxLength);
    }

    [Fact]
    public void MacActionBindings()
    {
        Assert.Equal(ActionKind.Native, MacActionMap.Resolve(MacAction.BrightnessUp).Kind);
        var mc = MacActionMap.Resolve(MacAction.MissionControl);
        Assert.Equal(ActionKind.Chord, mc.Kind);
        Assert.Equal(VirtualKeys.Tab, mc.Key);
        Assert.Equal([VirtualKeys.LWin], mc.Modifiers);
        Assert.Equal(VirtualKeys.VolumeUp, MacActionMap.Resolve(MacAction.VolumeUp).Key);
        Assert.Equal(MacAction.VolumeUp, TopRow.ActionFor(VirtualKeys.F12, TopRowLayout.Classic));
        Assert.Equal(MacAction.None, TopRow.ActionFor(VirtualKeys.Escape, TopRowLayout.Classic));
        Assert.Equal(MacAction.DoNotDisturb, TopRow.ActionFor(VirtualKeys.F6, TopRowLayout.Modern));
    }
}
