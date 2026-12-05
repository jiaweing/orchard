using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>
/// Drives the stuck-key guard with fake Raw Input and fake hook events. "Hook missed" means the hook
/// never delivered the event (Windows skipped or removed it), while Raw Input still saw it.
/// </summary>
public class StuckKeyGuardTests
{
    private const nint Apple = 0x1234;

    private readonly KeyRemapEngine engine = new(new KeyboardSettings());
    private readonly StuckKeyGuard guard = new(releaseDelayMs: 300, idleReleaseMs: 5_000, hookSilenceMs: 1_500);
    private readonly KeyDeviceCorrelator correlator = new();

    private static ushort Make(ushort vk) => vk switch
    {
        LWin => 0x5B,
        RWin => 0x5C,
        LControl => 0x1D,
        LShift => 0x2A,
        Tab => 0x0F,
        Escape => 0x01,
        Left => 0x4B,
        'C' => 0x2E,
        _ => (ushort)(vk & 0xFF),
    };

    private static ushort RawVk(ushort vk) => vk switch
    {
        LShift or RShift => Shift,
        LControl or RControl => Control,
        LMenu or RMenu => Menu,
        _ => vk,
    };

    /// <summary>Raw Input sees the key (it always does).</summary>
    private void Raw(ushort vk, bool up, long t)
    {
        var raw = new RawKeyEvent(Apple, Make(vk), RawVk(vk), up, t) { E0 = vk is LWin or RWin or RControl or RMenu or Left };
        correlator.AddRaw(raw with { Sequence = guard.OnRawKey(raw) });
    }

    /// <summary>The hook gets the event too, as InputService handles it. Returns what the hook does with it.</summary>
    private string Hook(ushort vk, bool up, long t)
    {
        var input = new KeyInput(vk, Make(vk), up);
        correlator.Resolve(Make(vk), vk, up, t);
        guard.OnHookKey(input, t);
        IReadOnlyList<KeyOutput> missed = guard.CheckBeforeEvent(engine, correlator.LastMatchSequence);
        RemapResult r = engine.Process(input, KeySource.Apple);
        string before = missed.Count > 0 ? "guard [" + string.Join(" ", missed) + "] " : string.Empty;
        return before + r;
    }

    private string Both(ushort vk, bool up, long t)
    {
        Raw(vk, up, t);
        return Hook(vk, up, t);
    }

    private string Timer(long t) => string.Join(" ", guard.CheckOnTimer(engine, t));

    [Fact]
    public void MissedCommandKeyUp_ReleasesControl_AfterTheDelay()
    {
        Assert.Equal("suppress [LCtrl↓]", Both(LWin, false, 1000));
        Raw(LWin, true, 1200); // the hook never sees this key-up

        Assert.Equal(string.Empty, Timer(1250)); // the hook may still be on its way
        Assert.Equal("LCtrl↑", Timer(1500));
        Assert.False(engine.HoldsAnything);
        Assert.Equal(string.Empty, Timer(1750));
    }

    [Fact]
    public void LateKeyUpFromTheHook_AfterTheGuardReleased_IsSwallowed()
    {
        Both(LWin, false, 1000);
        Raw(LWin, true, 1200);
        Assert.Equal("LCtrl↑", Timer(1500));
        Assert.Equal("suppress", Hook(LWin, true, 1600)); // Windows never saw the LWin key-down
        Assert.Equal("suppress [LCtrl↓]", Both(LWin, false, 2000)); // the next press works as usual
        Assert.Equal("suppress [LCtrl↑]", Both(LWin, true, 2100));
    }

    [Fact]
    public void RealHold_IsNeverReleased()
    {
        Both(LWin, false, 1000);
        Both('C', false, 1100);
        Both('C', true, 1200);

        // Command held, nothing else typed (Command+click, say): no auto-repeat, no input for a minute.
        for (long t = 1250; t < 61_000; t += 250)
        {
            Assert.Equal(string.Empty, Timer(t));
        }

        Assert.True(guard.IsPhysicallyDown(LWin));
        Assert.Equal("suppress [LCtrl↑]", Both(LWin, true, 61_000));
    }

    [Fact]
    public void ReleaseThenQuickPressOfAnotherKey_IsNotTakenAsAShortcut()
    {
        Both(LWin, false, 1000);
        Raw(LWin, true, 1100); // hook skipped
        Raw('C', false, 1150);

        // The hook gets C 50 ms later: the guard lets go of Ctrl first, so this is a plain c.
        Assert.Equal("guard [LCtrl↑] pass", Hook('C', false, 1150));
        Assert.Equal("pass", Both('C', true, 1200));
    }

    [Fact]
    public void RawInputArrivingAfterTheHook_DoesNotReleaseARealPress()
    {
        Both(LWin, false, 1000);
        Both(LWin, true, 1100);

        // The hook sees the next press before its Raw Input arrives: the old key-up must not count.
        Assert.Equal("suppress [LCtrl↓]", Hook(LWin, false, 2000));
        Assert.Equal(string.Empty, Timer(2300));
        Raw(LWin, false, 2001);
        Assert.Equal(string.Empty, Timer(9000));

        // And when the key-up of that press is missed, it is still caught.
        Raw(LWin, true, 9100);
        Assert.Equal("LCtrl↑", Timer(9500));
    }

    [Fact]
    public void AppSwitcher_StaysOpenWhileCommandIsHeld_AndClosesWhenItsKeyUpIsMissed()
    {
        Both(LWin, false, 1000);
        Assert.Equal("suppress [LCtrl↑ LAlt↓ Tab↓]", Both(Tab, false, 1100));
        Assert.Equal("pass", Both(Tab, true, 1200));

        // Looking through the switcher with Command held: never closed by the guard.
        for (long t = 1250; t < 20_000; t += 250)
        {
            Assert.Equal(string.Empty, Timer(t));
        }

        // Command let go, hook skipped: Alt is released (the switcher picks the window).
        Raw(LWin, true, 20_000);
        Assert.Equal("LAlt↑", Timer(20_300));
        Assert.False(engine.HoldsAnything);
    }

    [Fact]
    public void AppSwitcher_MissedTabKeyUp_KeepsAltWhileCommandIsHeld()
    {
        Both(LWin, false, 1000);
        Both(Tab, false, 1100);
        Raw(Tab, true, 1200); // missed

        Assert.Equal("Tab↑", Timer(1500)); // Tab let go, Alt stays for the open switcher
        Assert.Equal("suppress [LAlt↑]", Both(LWin, true, 3000));
    }

    [Fact]
    public void MissedKeyUpOfASubstitutedKey_ReleasesTheSubstitute()
    {
        engine.SetFn(true);
        Assert.Equal("suppress [Home↓]", Both(Left, false, 1000));
        Raw(Left, true, 1100);
        Assert.Equal("Home↑", Timer(1400));
    }

    [Fact]
    public void ShortcutWithMissedKeyUp_RestoresTheHeldModifier()
    {
        Both(LWin, false, 1000);
        Assert.Equal("suppress [LCtrl↑ LAlt↓ F4↓]", Both('Q', false, 1100));
        Raw('Q', true, 1200);
        Assert.Equal("F4↑ LAlt↑ LCtrl↓", Timer(1500)); // Command still held: back to Ctrl
    }

    [Fact]
    public void KeyRawInputNeverSaw_IsReleasedOnlyAfterNoInputForAWhile()
    {
        // The hook saw the press, Raw Input did not (no device information).
        Assert.Equal("suppress [LCtrl↓]", Hook(LWin, false, 1000));
        Assert.Equal(string.Empty, Timer(4000));
        Assert.Equal(string.Empty, Timer(5900));
        Assert.Equal("LCtrl↑", Timer(6000));
    }

    [Fact]
    public void KeyboardRemovedWhileAKeyIsHeld_ReleasesIt()
    {
        Both(LWin, false, 1000);
        guard.OnDeviceRemoved(Apple, 2000);
        Assert.Equal("LCtrl↑", Timer(2000));
    }

    [Fact]
    public void ControlMappedToWindows_ReleasedByTheGuard_DoesNotOpenStart()
    {
        Assert.Equal("suppress [LWin↓]", Both(LControl, false, 1000));
        Raw(LControl, true, 1100);
        Assert.Equal("Mask↓ Mask↑ LWin↑", Timer(1400));
    }

    [Fact]
    public void IdentityModifier_ReleasedByTheGuard_InjectsTheKeyUpTheHookWouldHavePassed()
    {
        Assert.Equal("pass", Both(LShift, false, 1000));
        Raw(LShift, true, 1100);
        Assert.Equal("LShift↑", Timer(1400));
    }

    [Fact]
    public void DeadHook_IsDetected_WhenRawInputSeesKeysButTheHookDoesNot()
    {
        Both('C', false, 1000);
        Both('C', true, 1050);
        Raw('A', false, 2000);
        Raw('A', true, 2100);

        Assert.False(guard.HookLooksDead(3000));
        Assert.True(guard.HookLooksDead(3500));

        guard.OnHookReinstalled(3500);
        Assert.False(guard.HookLooksDead(3600));

        // Still silent after the reinstall: retried, but not before the back-off.
        Raw('A', false, 3700);
        Raw('A', true, 3800);
        Assert.False(guard.HookLooksDead(5300));
        Assert.True(guard.HookLooksDead(5500));
    }

    [Fact]
    public void LiveHook_IsNotTakenForDead()
    {
        for (long t = 1000; t < 10_000; t += 100)
        {
            Both('A', t % 200 == 0, t);
            Assert.False(guard.HookLooksDead(t));
        }

        // Raw Input read just after the hook call for the same key (either order is fine).
        guard.OnHookKey(KeyInput.Down('B'), 20_000);
        guard.OnRawKey(new RawKeyEvent(Apple, 0x30, 'B', false, 20_010));
        guard.OnHookKey(KeyInput.Up('B'), 20_050);
        guard.OnRawKey(new RawKeyEvent(Apple, 0x30, 'B', true, 20_060));
        Assert.False(guard.HookLooksDead(30_000));
    }

    [Fact]
    public void InjectedRawInput_IsIgnored()
    {
        Assert.Equal(0, guard.OnRawKey(new RawKeyEvent(0, 0x1D, Control, false, 1000)));
        Assert.False(guard.IsPhysicallyDown(LControl));
    }

    [Fact]
    public void RawInputGenericModifiers_MapToTheHookKeys()
    {
        Assert.Equal(LShift, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x2A, Shift, false, 0)));
        Assert.Equal(RShift, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x36, Shift, false, 0)));
        Assert.Equal(LControl, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x1D, Control, false, 0)));
        Assert.Equal(RControl, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x1D, Control, false, 0) { E0 = true }));
        Assert.Equal(RMenu, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x38, Menu, false, 0) { E0 = true }));
        Assert.Equal(LWin, StuckKeyGuard.HookVk(new RawKeyEvent(Apple, 0x5B, LWin, false, 0) { E0 = true }));
    }

    [Fact]
    public void KeyDownWindowsGotBecauseTheHookWasLate_IsReleasedInWindows()
    {
        Both(LControl, false, 1000); // Orchard sent LWin and swallowed LCtrl...
        Both(LWin, false, 1010);     // ...and sent LCtrl for Command
        var windows = new HashSet<ushort> { LWin, LControl };

        // Both keys are Orchard's own output now: nothing stray.
        Assert.Empty(StuckKeyGuard.ReleaseStrayDowns(engine, windows.Contains));

        Both(LWin, true, 1100);
        windows.Remove(LControl);
        Assert.Empty(StuckKeyGuard.ReleaseStrayDowns(engine, windows.Contains));

        // The hook was too late for the Control key-down: Windows got LCtrl itself.
        windows.Add(LControl);
        Assert.Equal("LCtrl↑", string.Join(" ", StuckKeyGuard.ReleaseStrayDowns(engine, windows.Contains)));
    }

    [Fact]
    public void StrayWindowsKey_IsReleasedWithoutOpeningStart()
    {
        Both(LWin, false, 1000);
        Assert.Empty(StuckKeyGuard.ReleaseStrayDowns(engine, _ => false));
        Assert.Equal("Mask↓ Mask↑ LWin↑", string.Join(" ", StuckKeyGuard.ReleaseStrayDowns(engine, vk => vk == LWin)));
    }

    [Fact]
    public void KeysOrchardLetsThrough_AreNeverStray()
    {
        Both('C', false, 1000);
        Both(LMenu, false, 1010);
        Assert.Empty(StuckKeyGuard.ReleaseStrayDowns(engine, _ => true));
    }

    [Fact]
    public void ReleaseAllAfterADeadHook_SwallowsTheLateKeyUps()
    {
        Both(LWin, false, 1000);
        Assert.Equal("LCtrl↑", string.Join(" ", engine.ReleaseAll(hookMissedEvents: true)));
        Assert.Equal("suppress", Hook(LWin, true, 2000));
    }

    [Fact]
    public void ReleaseAllForPause_ForgetsTheSwallowList()
    {
        Both(LWin, false, 1000);
        engine.ReleaseAll(hookMissedEvents: true);
        engine.ReleaseAll();
        Assert.Equal("pass", Hook(LWin, true, 2000));
    }

    [Fact]
    public void Defaults_GiveTheHookASecond_AndUnvouchedKeysHalfAMinute()
    {
        var defaults = new StuckKeyGuard();
        Assert.Equal(1_000, defaults.ReleaseDelayMs);
        Assert.Equal(30_000, defaults.IdleReleaseMs);
    }

    /// <summary>
    /// Jia Wei's set-up: Option = Windows key, Command = Alt (SwapCommandOption), Right Option = Fn, globe = Left
    /// Ctrl from the keyboard driver. Globe held for ten minutes with Command chords in between, guard timer
    /// every 250 ms with the shipped timings: the guard never lets go of anything that is held, and Left Ctrl
    /// passes through untouched (Orchard does not remap it, so the guard never holds it).
    /// </summary>
    [Fact]
    public void GlobeAsLeftCtrl_HeldForTenMinutes_IsNeverCut()
    {
        var settings = new KeyboardSettings { ModifierLayout = ModifierLayout.SwapCommandOption, FnSubstitute = FnSubstitute.RightOption };
        var e = new KeyRemapEngine(settings);
        var g = new StuckKeyGuard();
        var c = new KeyDeviceCorrelator();
        string Key(ushort vk, bool up, long t)
        {
            var raw = new RawKeyEvent(Apple, Make(vk), RawVk(vk), up, t) { E0 = vk is LWin or RWin or RControl or RMenu };
            c.AddRaw(raw with { Sequence = g.OnRawKey(raw) });
            var input = new KeyInput(vk, Make(vk), up);
            c.Resolve(Make(vk), vk, up, t);
            g.OnHookKey(input, t);
            IReadOnlyList<KeyOutput> missed = g.CheckBeforeEvent(e, c.LastMatchSequence);
            return (missed.Count > 0 ? "guard [" + string.Join(" ", missed) + "] " : string.Empty) + e.Process(input, KeySource.Apple);
        }

        Assert.Equal("pass", Key(LControl, false, 1000)); // globe down: the driver sends Left Ctrl
        for (long t = 1250; t < 601_000; t += 250)
        {
            if (t % 60_000 == 0)
            {
                // Ctrl + Command + C now and then: Command is Alt here, and nothing the guard does on the way.
                Assert.DoesNotContain("guard", Key(LWin, false, t), StringComparison.Ordinal);
                Assert.DoesNotContain("guard", Key('C', false, t + 50), StringComparison.Ordinal);
                Assert.DoesNotContain("guard", Key('C', true, t + 100), StringComparison.Ordinal);
                Assert.DoesNotContain("guard", Key(LWin, true, t + 150), StringComparison.Ordinal);
            }

            Assert.Empty(g.CheckOnTimer(e, t));
        }

        Assert.True(g.IsPhysicallyDown(LControl));
        Assert.Equal("pass", Key(LControl, true, 601_000)); // globe up
    }
}
