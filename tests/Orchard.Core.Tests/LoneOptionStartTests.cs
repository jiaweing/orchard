using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>
/// "Bugged again, the Option key doesn't trigger the Start menu" (Jia Wei, 7 December 2026, Orchard 0.3.5, Magic
/// Keyboard, Command = Alt, Option = Windows key, Right Option = Fn).
/// <para>
/// A lone tap of the key Orchard turns into the Windows key must reach Windows as Windows down, then Windows up, with
/// nothing in between and nothing sent right behind it in the same batch. 0.3.5 asked GetAsyncKeyState at every
/// modifier key-up (and every key-down, and every 250 ms) whether Windows holds the physical key Orchard swallowed;
/// when it said yes for Option, Orchard sent Windows up, Mask, Mask up, Alt up (and the timer could put Mask between
/// Windows down and up), which keeps Start shut. Now that check only counts when the hook answered the key-down so late
/// that Windows could have passed it on without waiting.
/// </para>
/// These tests drive the hook's real code (<see cref="KeyHookProcessor"/>) with no keys sent anywhere: Orchard's own
/// keys come back through the processor as Windows would pass them through the hook.
/// </summary>
public class LoneOptionStartTests
{
    private const nint Cable = 0x2222;     // Magic Keyboard over USB-C
    private const nint Bluetooth = 0x3333; // the same keyboard over Bluetooth (globe driver child collection)
    private const nint Other = 0x4444;     // a non-Apple keyboard

    private static KeyboardSettings JiaWeiSettings() => new()
    {
        ModifierLayout = ModifierLayout.SwapCommandOption,
        FnSubstitute = FnSubstitute.RightOption,
        ShortcutAppSwitcher = false,
        ShortcutQuit = false,
        ShortcutSearch = false,
        ShortcutScreenshot = false,
        ShortcutLineNavigation = false,
        ShortcutWordNavigation = false,
    };

    public static TheoryData<long, bool, bool> Paths() => new()
    {
        // device, Raw Input before the hook, GetAsyncKeyState also shows keys Orchard swallowed
        { Cable, true, false },
        { Cable, false, false },
        { Bluetooth, true, false },
        { Bluetooth, false, false },
        { Cable, true, true },
        { Bluetooth, false, true },
    };

    [Theory]
    [MemberData(nameof(Paths))]
    public void LoneOptionTap_ReachesWindowsAsAWindowsKeyTapAndNothingElse(long device, bool rawFirst, bool asyncShowsSwallowedKeys)
    {
        var desk = new Desk((nint)device, rawFirst, asyncShowsSwallowedKeys);
        desk.Type('A', up: false);
        desk.Type('A', up: true);
        desk.Seen.Clear();

        desk.Type(LMenu, up: false);
        desk.Timer(); // held past a 250 ms tick
        desk.Timer();
        desk.Type(LMenu, up: true);
        desk.Timer();

        Assert.Equal("LWin↓ LWin↑", desk.SeenText);
        Assert.True(desk.OpensStart);
        Assert.Empty(desk.WindowsHolds);
    }

    [Fact]
    public void LoneOptionTap_AfterAFastCommandTab_StillOpensStart()
    {
        var desk = new Desk(Bluetooth, rawFirst: false, asyncShowsSwallowedKeys: true);
        desk.Type('A', up: false); // the keyboard typed on last (Raw Input comes after the hook here)
        desk.Type('A', up: true);
        desk.Seen.Clear();
        desk.Type(LWin, up: false);
        desk.Type(Tab, up: false);
        desk.Type(Tab, up: true);
        desk.Type(LWin, up: true);
        Assert.Equal("LAlt↓ Tab↓ Tab↑ LAlt↑", desk.SeenText); // Alt + Tab, never Windows + Tab
        desk.Seen.Clear();

        desk.Type(LMenu, up: false);
        desk.Type(LMenu, up: true);

        Assert.Equal("LWin↓ LWin↑", desk.SeenText);
        Assert.Empty(desk.WindowsHolds);
    }

    [Theory]
    [InlineData('E', "LWin↓ E↓ E↑ LWin↑")] // File Explorer
    [InlineData('D', "LWin↓ D↓ D↑ LWin↑")] // desktop
    [InlineData(Tab, "LWin↓ Tab↓ Tab↑ LWin↑")] // Task View
    public void OptionShortcuts_StillReachWindowsAsWindowsShortcuts(ushort key, string expected)
    {
        foreach (bool asyncShowsSwallowedKeys in new[] { false, true })
        {
            var desk = new Desk(Cable, rawFirst: true, asyncShowsSwallowedKeys);
            desk.Type(LMenu, up: false);
            desk.Type(key, up: false);
            desk.Type(key, up: true);
            desk.Type(LMenu, up: true);

            Assert.Equal(expected, desk.SeenText);
            Assert.False(desk.OpensStart);
            Assert.Empty(desk.WindowsHolds);
        }
    }

    [Fact]
    public void OptionKeyWindowsReallyGot_BecauseTheHookWasLate_IsStillLetGo()
    {
        // Windows stopped waiting for the hook and passed Option on as Alt; Orchard still sent the Windows key.
        var desk = new Desk(Cable, rawFirst: true, asyncShowsSwallowedKeys: false);
        desk.Type(LMenu, up: false, lateAnswer: true, windowsGotIt: true);
        desk.Type(LMenu, up: true);

        Assert.Equal("LAlt↓ LWin↓ LWin↑ Mask↓ Mask↑ LAlt↑", desk.SeenText);
        Assert.Empty(desk.WindowsHolds); // no Alt left held
    }

    [Fact]
    public void LateAnswer_WithoutWindowsHoldingTheKey_ChangesNothing()
    {
        var desk = new Desk(Cable, rawFirst: true, asyncShowsSwallowedKeys: false);
        desk.Type(LMenu, up: false, lateAnswer: true);
        desk.Timer();
        desk.Type(LMenu, up: true);

        Assert.Equal("LWin↓ LWin↑", desk.SeenText);
    }

    [Fact]
    public void OptionOnAnotherKeyboard_IsLeftAlone()
    {
        var desk = new Desk(Other, rawFirst: true, asyncShowsSwallowedKeys: true);
        desk.Type(LMenu, up: false);
        desk.Type(LMenu, up: true);
        Assert.Equal("LAlt↓ LAlt↑", desk.SeenText);
    }

    [Fact]
    public void RightOption_StaysFn_AndSendsNothing()
    {
        var desk = new Desk(Bluetooth, rawFirst: true, asyncShowsSwallowedKeys: false);
        desk.Type(RMenu, up: false);
        desk.Type(RMenu, up: true);
        Assert.Equal(string.Empty, desk.SeenText);
    }

    [Fact]
    public void KeysThatComeBackDuringSendInput_AreCountedOff()
    {
        // Called from the hook, SendInput can run the hook for Orchard's keys before it returns. The app counts the
        // keys before calling SendInput, so they are counted off as they come back and the next key is not held back.
        var processor = new KeyHookProcessor(new KeyRemapEngine(JiaWeiSettings()), new KeyDeviceCorrelator(), new StuckKeyGuard(), _ => KeySource.Apple, _ => false);
        HookOutcome option = processor.OnHook(KeyInput.Down(LMenu, 0x38), 1);
        processor.OnSent(option.Result.Keys.Count, 1);
        processor.OnHook(new KeyInput(LWin, 0x5B, false, true, KeyInput.OrchardSignature), 1);
        processor.OnHook(KeyInput.Up(LMenu, 0x38), 30);
        processor.OnSent(1, 30);
        processor.OnHook(new KeyInput(LWin, 0x5B, true, true, KeyInput.OrchardSignature), 30);

        Assert.Equal(0, processor.QueuedKeys);
        Assert.Equal("pass", processor.OnHook(KeyInput.Down('A', 0x1E), 40).Result.ToString());
        Assert.Equal("pass", processor.OnHook(KeyInput.Up('A', 0x1E), 50).Result.ToString());
    }

    /// <summary>
    /// Windows in miniature: physical keys go through the hook, Orchard's keys come straight back through it, and
    /// <see cref="Seen"/> lists what got past the hook (what apps and the shell see).
    /// </summary>
    private sealed class Desk
    {
        private readonly KeyHookProcessor processor;
        private readonly nint device;
        private readonly bool rawFirst;
        private readonly bool asyncShowsSwallowedKeys;
        private readonly HashSet<ushort> physicallyDown = [];
        private long now = 1_000;

        public Desk(nint device, bool rawFirst, bool asyncShowsSwallowedKeys)
        {
            this.device = device;
            this.rawFirst = rawFirst;
            this.asyncShowsSwallowedKeys = asyncShowsSwallowedKeys;
            processor = new KeyHookProcessor(
                new KeyRemapEngine(JiaWeiSettings()),
                new KeyDeviceCorrelator(),
                new StuckKeyGuard(),
                d => d is Cable or Bluetooth ? KeySource.Apple : KeySource.Other,
                AsyncKeyState);
        }

        public List<KeyOutput> Seen { get; } = [];

        public HashSet<ushort> WindowsHolds { get; } = [];

        public string SeenText => string.Join(" ", Seen);

        /// <summary>A Windows key down followed straight by its key-up, with nothing in between: Start opens.</summary>
        public bool OpensStart
        {
            get
            {
                for (int i = 0; i + 1 < Seen.Count; i++)
                {
                    if (Seen[i] == KeyOutput.Down(LWin) && Seen[i + 1] == KeyOutput.Up(LWin))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public void Type(ushort vk, bool up, bool lateAnswer = false, bool windowsGotIt = false)
        {
            now += 40;
            if (up)
            {
                physicallyDown.Remove(vk);
            }
            else
            {
                physicallyDown.Add(vk);
            }

            var raw = new RawKeyEvent(device, Scan(vk), vk is LMenu or RMenu ? Menu : vk, up, now) { E0 = vk is LWin or RMenu };
            if (rawFirst)
            {
                processor.OnRaw(raw);
            }

            var input = new KeyInput(vk, Scan(vk), up);
            HookOutcome outcome = processor.OnHook(input, now);
            if (windowsGotIt || !outcome.Result.Suppress)
            {
                Pass(KeyOutput.Down(vk) with { IsUp = up });
            }

            Send([.. outcome.Released, .. outcome.Result.Keys]);
            processor.OnAnswered(input, lateAnswer);
            if (!rawFirst)
            {
                processor.OnRaw(raw);
            }
        }

        /// <summary>The app's 250 ms timer.</summary>
        public void Timer()
        {
            now += 250;
            Send(processor.ReleaseStrayDowns());
        }

        private void Send(IReadOnlyList<KeyOutput> keys)
        {
            processor.OnSent(keys.Count, now);
            foreach (KeyOutput k in keys)
            {
                processor.OnRaw(new RawKeyEvent(0, Scan(k.Vk), k.Vk, k.IsUp, now)); // injected: no device
                HookOutcome back = processor.OnHook(new KeyInput(k.Vk, Scan(k.Vk), k.IsUp, true, KeyInput.OrchardSignature), now);
                Assert.False(back.Result.Suppress);
                Pass(k);
            }
        }

        private void Pass(KeyOutput k)
        {
            Seen.Add(k);
            if (k.IsUp)
            {
                WindowsHolds.Remove(k.Vk);
            }
            else if (k.Vk != MenuMask)
            {
                WindowsHolds.Add(k.Vk);
            }
        }

        // GetAsyncKeyState: what Windows holds, and (if asked) the physical keys too, swallowed or not.
        private bool AsyncKeyState(ushort vk) => WindowsHolds.Contains(vk) || (asyncShowsSwallowedKeys && physicallyDown.Contains(vk));

        private static ushort Scan(ushort vk) => vk switch
        {
            LWin => 0x5B,
            Tab => 0x0F,
            LMenu or RMenu => 0x38,
            'A' => 0x1E,
            'E' => 0x12,
            'D' => 0x20,
            MenuMask => 0,
            _ => 0,
        };
    }
}
