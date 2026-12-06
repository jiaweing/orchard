using Orchard.Core.Hid;
using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>The lock key (Consumer 0x019E, top right on newer Apple keyboards) as forward delete.</summary>
public class LockKeyTests
{
    private static KeyRemapEngine Engine(Action<KeyboardSettings>? configure = null)
    {
        var s = new KeyboardSettings();
        configure?.Invoke(s);
        return new KeyRemapEngine(s);
    }

    [Fact]
    public void LockKey_SendsForwardDelete_DownWhileHeld_UpOnRelease()
    {
        KeyRemapEngine e = Engine();
        Assert.Equal("pass [Delete↓]", e.LockKey(true).ToString());
        Assert.True(e.LockKey(true).IsPassThrough); // the same report again while held
        Assert.Equal("pass [Delete↑]", e.LockKey(false).ToString());
        Assert.True(e.LockKey(false).IsPassThrough);
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void LockKey_IsDelete_NotBackspace_AndBackspaceIsUntouched()
    {
        KeyRemapEngine e = Engine();
        Assert.DoesNotContain(e.LockKey(true).Keys, k => k.Vk == Back);
        e.LockKey(false);

        Assert.Equal("pass", e.Process(KeyInput.Down(Back), KeySource.Apple).ToString());
        Assert.Equal("pass", e.Process(KeyInput.Up(Back), KeySource.Apple).ToString());
    }

    [Fact]
    public void LockKey_Nothing_SendsNothing()
    {
        KeyRemapEngine e = Engine(s => s.LockKey = LockKeyBehavior.Nothing);
        Assert.True(e.LockKey(true).IsPassThrough);
        Assert.True(e.LockKey(false).IsPassThrough);
    }

    [Fact]
    public void LockKey_TurnedOffWhileHeld_StillLetsGoOfDelete()
    {
        KeyRemapEngine e = Engine();
        e.LockKey(true);
        e.Configure(new KeyboardSettings { LockKey = LockKeyBehavior.Nothing });
        Assert.Equal("pass [Delete↑]", e.LockKey(false).ToString());
    }

    [Fact]
    public void LockKey_WithCommandAsAlt_KeepsTheModifiersWindowsHolds()
    {
        KeyRemapEngine e = Engine(s => s.ModifierLayout = ModifierLayout.SwapCommandOption);
        Assert.Equal("suppress [LAlt↓]", e.Process(KeyInput.Down(LWin), KeySource.Apple).ToString());
        Assert.Equal("pass [Delete↓]", e.LockKey(true).ToString());
        Assert.Equal("pass [Delete↑]", e.LockKey(false).ToString());
    }

    [Fact]
    public void LockKey_IsReleasedOnPause()
    {
        KeyRemapEngine e = Engine();
        e.LockKey(true);
        Assert.Equal("Delete↑", string.Join(" ", e.ReleaseAll()));
    }

    [Fact]
    public void EjectMapping_IsUnchanged()
    {
        KeyRemapEngine e = Engine();
        Assert.Equal("pass [Delete↓]", e.Eject(true).ToString());
        Assert.Equal("pass [Delete↑]", e.Eject(false).ToString());
        Assert.True(Engine(s => s.Eject = EjectBehavior.Nothing).Eject(true).IsPassThrough);
    }

    [Fact]
    public void LockUsage_IsDecodedApartFromEjectAndFn()
    {
        AppleKeyState locked = AppleHidReports.FromUsages([new HidUsage(0x0C, 0x019E)]);
        Assert.Equal(new AppleKeyState(false, false, true), locked);

        AppleKeyState eject = AppleHidReports.FromUsages([new HidUsage(0x0C, 0x00B8)]);
        Assert.Equal(new AppleKeyState(false, true, false), eject);
    }

    [Fact]
    public void LockKey_IsReadable_OnlyOutsideTheKeyboardCollection()
    {
        var keyboard = new HidCollectionCaps(0x01, 0x06, [new(0x07, 0x04), new(0xFF01, 0x0003), new(0x0C, 0x019E)], [0x01]);
        var consumer = new HidCollectionCaps(0x0C, 0x01, [new(0x0C, 0x00CD), new(0x0C, 0x019E)], [0x52]);
        Assert.False(FnProbe.CollectionReportsLock(keyboard)); // Magic Keyboard USB-C: report 1, kbdhid only
        Assert.True(FnProbe.CollectionReportsLock(consumer));
    }

    /// <summary>
    /// Globe key driver 1.6.0.0 turns the A3203's lock key into a real Delete key in the keyboard report, so Orchard
    /// sees it as VK_DELETE from the Apple keyboard. It must reach Windows unchanged in every layout.
    /// </summary>
    [Theory]
    [InlineData(ModifierLayout.SwapCommandControl)]
    [InlineData(ModifierLayout.Native)]
    [InlineData(ModifierLayout.SwapCommandOption)]
    public void DriverDelete_FromTheLockKey_PassesThroughUntouched(ModifierLayout layout)
    {
        KeyRemapEngine e = Engine(s => s.ModifierLayout = layout);
        Assert.Equal("pass", e.Process(KeyInput.Down(Delete), KeySource.Apple).ToString());
        Assert.Equal("pass", e.Process(KeyInput.Up(Delete), KeySource.Apple).ToString());
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void Settings_LockKeyDefaultsToDelete_AndRoundTrips()
    {
        Assert.Equal(LockKeyBehavior.Delete, new OrchardSettings().Keyboard.LockKey);

        // A settings file from 0.3.5 has no lockKey: Delete.
        OrchardSettings old = SettingsStore.Deserialize("""{ "keyboard": { "eject": "Delete" } }""");
        Assert.Equal(LockKeyBehavior.Delete, old.Keyboard.LockKey);
        Assert.Equal(EjectBehavior.Delete, old.Keyboard.Eject);

        var s = new OrchardSettings();
        s.Keyboard.LockKey = LockKeyBehavior.Nothing;
        string json = SettingsStore.Serialize(s);
        Assert.Contains("\"lockKey\": \"Nothing\"", json, StringComparison.Ordinal);
        Assert.Equal(LockKeyBehavior.Nothing, SettingsStore.Deserialize(json).Keyboard.LockKey);
    }
}
