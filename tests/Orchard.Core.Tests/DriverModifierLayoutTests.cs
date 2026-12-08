using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>
/// Globe key driver 1.7.0.0 swaps the modifier keys itself (ModifierLayout). Orchard then must not swap them a second
/// time: with the driver's layout the same as Orchard's setting, modifier keys pass through as the real key presses
/// (which apps that ignore injected keys, such as Raycast, see, and which anti-cheat does not flag).
/// </summary>
public class DriverModifierLayoutTests
{
    private static readonly ushort[] Modifiers = [LControl, RControl, LMenu, RMenu, LWin, RWin, LShift, RShift];

    private static readonly ModifierLayout[] Layouts = [ModifierLayout.Native, ModifierLayout.SwapCommandControl, ModifierLayout.SwapCommandOption];

    private static KeyRemapEngine Engine(ModifierLayout setting, ModifierLayout driver, Action<KeyboardSettings>? configure = null)
    {
        var s = new KeyboardSettings { ModifierLayout = setting };
        configure?.Invoke(s);
        return new KeyRemapEngine(s) { HardwareLayout = driver };
    }

    private static string Press(KeyRemapEngine e, ushort vk) => e.Process(KeyInput.Down(vk), KeySource.Apple).ToString();

    private static string Release(KeyRemapEngine e, ushort vk) => e.Process(KeyInput.Up(vk), KeySource.Apple).ToString();

    /// <summary>
    /// Every driver layout, every setting, every physical modifier key: Windows ends up with exactly the key the setting
    /// asks for, and when the driver already sent that key, Orchard lets it through untouched.
    /// </summary>
    [Fact]
    public void NoDoubleSwap_WindowsGetsWhatTheSettingAsksFor()
    {
        foreach (ModifierLayout driver in Layouts)
        {
            foreach (ModifierLayout setting in Layouts)
            {
                foreach (ushort physical in Modifiers)
                {
                    KeyRemapEngine e = Engine(setting, driver);
                    ushort arrives = KeyRemapEngine.MapModifier(physical, driver);
                    ushort wanted = KeyRemapEngine.MapModifier(physical, setting);
                    string down = Press(e, arrives);
                    string up = Release(e, arrives);
                    string because = $"driver {driver}, setting {setting}, physical {Name(physical)}";
                    if (wanted == arrives)
                    {
                        Assert.True(down == "pass", because + ": " + down);
                        Assert.True(up == "pass", because + ": " + up);
                    }
                    else
                    {
                        Assert.True(down == $"suppress [{Name(wanted)}↓]", because + ": " + down);
                        Assert.True(up == $"suppress [{Name(wanted)}↑]", because + ": " + up);
                    }

                    Assert.False(e.HoldsAnything, because);
                }
            }
        }
    }

    /// <summary>The user's settings (8 December 2026): Command = Alt, Option = Windows key, Right Option = Fn, globe = Left Ctrl.</summary>
    private static KeyRemapEngine UsersSetup(ModifierLayout driver) => Engine(ModifierLayout.SwapCommandOption, driver, s =>
    {
        s.FnSubstitute = FnSubstitute.RightOption;
        s.TreatF24AsFn = true;
    });

    [Fact]
    public void ThroughTheDriver_LoneOptionTap_IsTheRealWindowsKey()
    {
        // The driver sends physical Left Option as Left Windows: Orchard lets the real key down and up through, so Start opens.
        KeyRemapEngine e = UsersSetup(ModifierLayout.SwapCommandOption);
        Assert.Equal("pass", Press(e, LWin));
        Assert.Equal("pass", Release(e, LWin));
        Assert.Empty(e.EmittedModifiers);
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void ThroughTheDriver_CommandTab_IsRealAltTab()
    {
        KeyRemapEngine e = UsersSetup(ModifierLayout.SwapCommandOption);
        Assert.Equal("pass", Press(e, LMenu));   // physical Command, already Alt
        Assert.Equal("pass", Press(e, Tab));
        Assert.Equal("pass", Release(e, Tab));
        Assert.Equal("pass", Release(e, LMenu));
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void ThroughTheDriver_CommandShortcuts_StillKnowItIsCommand()
    {
        // Orchard's Mac shortcuts go by the physical key: Command + Q arrives as Alt + Q and is still Command + Q.
        KeyRemapEngine e = UsersSetup(ModifierLayout.SwapCommandOption);
        Assert.Equal("pass", Press(e, LMenu));
        string q = Press(e, 'Q');
        Assert.StartsWith("suppress", q, StringComparison.Ordinal);
        Assert.Contains("F4↓", q, StringComparison.Ordinal);
        Release(e, 'Q');
        Release(e, LMenu);
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void ThroughTheDriver_RightOptionIsStillFn()
    {
        // Physical Right Option arrives as Right Windows from the driver; Orchard still knows it is Right Option.
        KeyRemapEngine e = UsersSetup(ModifierLayout.SwapCommandOption);
        Assert.Equal("suppress", Press(e, RWin));
        Assert.True(e.FnDown);
        Assert.Equal("suppress [Delete↓]", Press(e, Back));
        Assert.Equal("suppress [Delete↑]", Release(e, Back));
        Assert.Equal("suppress", Release(e, RWin));
        Assert.False(e.FnDown);

        // Physical Right Command arrives as Right Alt and is not Fn.
        Assert.Equal("pass", Press(e, RMenu));
        Assert.False(e.FnDown);
        Assert.Equal("pass", Release(e, RMenu));
        Assert.False(e.HoldsAnything);
    }

    [Fact]
    public void WithoutTheDriver_SameSettingsSwapInOrchardAsBefore()
    {
        KeyRemapEngine e = UsersSetup(ModifierLayout.Native);
        Assert.Equal("suppress [LWin↓]", Press(e, LMenu));
        Assert.Equal("suppress [LWin↑]", Release(e, LMenu));
        Assert.Equal("suppress [LAlt↓]", Press(e, LWin));
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));
        Assert.Equal("suppress", Press(e, RMenu)); // Right Option = Fn
        Assert.True(e.FnDown);
        Assert.Equal("suppress", Release(e, RMenu));
    }

    [Fact]
    public void OtherKeyboards_AreNeverAffectedByTheDriverLayout()
    {
        KeyRemapEngine e = UsersSetup(ModifierLayout.SwapCommandOption);
        Assert.Equal("pass", e.Process(KeyInput.Down(LWin), KeySource.Other).ToString());
        Assert.Equal("pass", e.Process(KeyInput.Up(LWin), KeySource.Other).ToString());
        Assert.Equal("pass", e.Process(KeyInput.Down(RWin), KeySource.Other).ToString());
        Assert.False(e.FnDown);
        Assert.Equal("pass", e.Process(KeyInput.Up(RWin), KeySource.Other).ToString());
    }

    [Fact]
    public void LayoutChangesWhileAKeyIsHeld_ItsReleaseMatchesItsPress()
    {
        // The driver's layout is read per key; a key pressed under one layout is released as what it was pressed as.
        KeyRemapEngine e = Engine(ModifierLayout.SwapCommandOption, ModifierLayout.Native);
        Assert.Equal("suppress [LAlt↓]", Press(e, LWin));
        e.HardwareLayout = ModifierLayout.SwapCommandOption;
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));
        Assert.False(e.HoldsAnything);
        Assert.Empty(e.ReleaseAll());
    }
}
