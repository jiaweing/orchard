using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>
/// "When I alt tab too fast it triggers Windows + Tab instead" (Jia Wei, 6 December 2026, Orchard 0.3.4, Magic
/// Keyboard over Bluetooth, Command = Alt, Option = Windows key).
/// <para>
/// A small model of how Windows delivers keys, driving the same <see cref="KeyHookProcessor"/> the app's hook runs:
/// keys wait in one queue and pass the hook one at a time; a key Orchard sends with SendInput joins the end of the
/// queue, behind keys typed while the hook was busy; Raw Input (which tells the keyboards apart) arrives before or
/// after the hook sees a key, or not at all for a swallowed key, and injected keys come with no device; on a busy PC
/// the hook takes up to tens of milliseconds and Windows sometimes does not wait for it at all and passes the
/// original key on. Command goes down and Tab follows 1 to 5 ms later, hundreds of times.
/// </para>
/// </summary>
public class FastCommandTabTests
{
    private const nint Apple = 0x1111;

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

    /// <summary>Windows always waits for the hook, which is quick or, on a busy PC, sometimes slow (up to the given ms).</summary>
    [Theory]
    [InlineData(3)]     // idle PC
    [InlineData(40)]    // busy PC: keys typed meanwhile queue up ahead of Orchard's own
    [InlineData(150)]
    public void FastCommandTab_IsAltTabEveryTime_WhenWindowsWaitsForTheHook(int maxHookMs)
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            Simulation sim = Run(JiaWeiSettings(), seed, skip: 0, maxHookMs, rounds: 400);

            Assert.True(sim.WinTab == 0, $"seed {seed}\n" + sim.Around("!!"));
            Assert.True(sim.TabPresses == sim.AltTab, $"seed {seed}: {sim.TabPresses} Tabs, {sim.AltTab} with Alt\n" + sim.Around("@@"));
            Assert.Equal(sim.TabPresses, sim.TabsSeen); // each Tab reached Windows exactly once
            Assert.Empty(sim.StillDown);
        }
    }

    /// <summary>As above, and when the hook is slow Windows sometimes passes the original key on without it.</summary>
    [Theory]
    [InlineData(0.3, 60)]
    [InlineData(0.8, 150)]
    public void FastCommandTab_NeverWindowsTab_WhenWindowsSometimesSkipsTheHook(double skip, int maxHookMs)
    {
        int skippedCommands = 0;
        for (int seed = 1; seed <= 25; seed++)
        {
            Simulation sim = Run(JiaWeiSettings(), seed, skip, maxHookMs, rounds: 400);

            // Every Tab the hook gets to decide on reaches Windows without the Windows key. Only a Tab Windows passed on
            // without the hook, or one Orchard had already queued before Windows passed a Command on without the hook,
            // can still meet the Windows key; Orchard lets go of that key at the next Tab or at Command up.
            Assert.True(sim.WinTab == sim.WinTabUnavoidable, $"seed {seed}\n" + sim.Around("!!"));
            Assert.Empty(sim.StillDown);
            skippedCommands += sim.SkippedCommands;
        }

        Assert.True(skippedCommands > 100, $"the model should really skip the hook ({skippedCommands})");
    }

    [Fact]
    public void OrchardsOwnKeys_DoNotMakeTheNextCommandCountAsAnotherKeyboard()
    {
        // Command, Tab, release: Orchard sends Alt down and up, whose Raw Input events have no device. Then
        // Command again, before its own Raw Input event is there: it must still count as the Apple keyboard.
        var correlator = new KeyDeviceCorrelator();
        var processor = new KeyHookProcessor(new KeyRemapEngine(JiaWeiSettings()), correlator, new StuckKeyGuard(), d => d == Apple ? KeySource.Apple : KeySource.Other, _ => true);
        processor.OnRaw(new RawKeyEvent(Apple, 0x1E, 'A', false, 10));
        processor.OnRaw(new RawKeyEvent(0, 0x38, Menu, false, 11)); // Orchard's Alt down
        processor.OnRaw(new RawKeyEvent(0, 0x38, Menu, true, 12));  // Orchard's Alt up

        HookOutcome command = processor.OnHook(KeyInput.Down(LWin, 0x5B), 13);
        Assert.Equal(KeySource.Apple, command.Source);
        Assert.Equal("suppress [LAlt↓]", command.Result.ToString());

        // A stale injected Alt never matches a real Option key either.
        processor.OnRaw(new RawKeyEvent(0, 0x38, Menu, false, 14));
        HookOutcome option = processor.OnHook(KeyInput.Down(LMenu, 0x38), 15);
        Assert.Equal(KeySource.Apple, option.Source);
    }

    [Fact]
    public void Tab_WhileWindowsStillHoldsTheWindowsKey_IsSentAgainAfterReleasingIt()
    {
        // Windows passed Command on as the Windows key (it did not wait for the hook); Orchard sent Alt.
        var down = new HashSet<ushort> { LWin, LMenu };
        var engine = new KeyRemapEngine(JiaWeiSettings());
        var processor = new KeyHookProcessor(engine, new KeyDeviceCorrelator(), new StuckKeyGuard(), _ => KeySource.Apple, down.Contains);
        processor.OnHook(KeyInput.Down(LWin, 0x5B), 1);
        processor.OnAnswered(KeyInput.Down(LWin, 0x5B), late: true); // so late that Windows could stop waiting

        HookOutcome tab = processor.OnHook(KeyInput.Down(Tab, 0x0F), 2);
        Assert.True(tab.Reordered);
        Assert.Equal("suppress [Mask↓ Mask↑ LWin↑ Tab↓]", tab.Result.ToString());
    }

    [Fact]
    public void Tab_BeforeOrchardsAltReachedWindows_IsSentAgainBehindIt()
    {
        var down = new HashSet<ushort>(); // Alt is still waiting in the queue
        var processor = new KeyHookProcessor(new KeyRemapEngine(JiaWeiSettings()), new KeyDeviceCorrelator(), new StuckKeyGuard(), _ => KeySource.Apple, down.Contains);
        processor.OnHook(KeyInput.Down(LWin, 0x5B), 1);

        Assert.Equal("suppress [Tab↓]", processor.OnHook(KeyInput.Down(Tab, 0x0F), 2).Result.ToString());
        Assert.Equal("suppress [Tab↑]", processor.OnHook(KeyInput.Up(Tab, 0x0F), 3).Result.ToString()); // its key-up follows it

        down.Add(LMenu); // once Alt is there, Tab goes straight through
        Assert.Equal("pass", processor.OnHook(KeyInput.Down(Tab, 0x0F), 4).Result.ToString());
        Assert.Equal("pass", processor.OnHook(KeyInput.Up(Tab, 0x0F), 5).Result.ToString());
    }

    [Fact]
    public void NoReorder_InNormalTyping()
    {
        var down = new HashSet<ushort>();
        var processor = new KeyHookProcessor(new KeyRemapEngine(JiaWeiSettings()), new KeyDeviceCorrelator(), new StuckKeyGuard(), _ => KeySource.Apple, down.Contains);
        foreach (ushort vk in "HELLO".Select(c => (ushort)c))
        {
            Assert.Equal("pass", processor.OnHook(KeyInput.Down(vk), 1).Result.ToString());
            Assert.Equal("pass", processor.OnHook(KeyInput.Up(vk), 2).Result.ToString());
        }
    }

    private static Simulation Run(KeyboardSettings settings, int seed, double skip, int maxHookMs, int rounds)
    {
        var sim = new Simulation(settings, new Random(seed), skip, maxHookMs);
        long t = 0;
        sim.Type(t, 'A', 5); // something typed on the Apple keyboard first
        t = 50;
        for (int i = 0; i < rounds; i++)
        {
            long tabDown = t + sim.Rng.Next(1, 6);              // Tab 1 to 5 ms after Command
            long tabUp = tabDown + sim.Rng.Next(8, 40);
            long commandUp = tabUp + sim.Rng.Next(3, 30);
            sim.Schedule(t, LWin, up: false);
            sim.Schedule(tabDown, Tab, up: false);
            sim.Schedule(tabUp, Tab, up: true);
            if (sim.Rng.Next(4) == 0)
            {
                // A second Tab while Command is still held (move on in the app switcher).
                long second = tabUp + sim.Rng.Next(2, 10);
                sim.Schedule(second, Tab, up: false);
                sim.Schedule(second + sim.Rng.Next(5, 20), Tab, up: true);
                commandUp = second + 25;
            }

            sim.Schedule(commandUp, LWin, up: true);
            t = commandUp + sim.Rng.Next(15, 150);               // the next Command + Tab comes quickly
        }

        sim.RunAll();
        return sim;
    }

    private sealed class Simulation
    {
        private readonly KeyHookProcessor processor;
        private readonly double skip;
        private readonly int maxHookMs;
        private readonly SortedList<(long Time, int Order), (ushort Vk, bool Up)> schedule = [];
        private readonly LinkedList<Event> queue = new();
        private readonly List<(int DueHook, RawKeyEvent Raw)> raws = [];
        private readonly HashSet<ushort> windows = [];
        private int order;
        private int hooks;
        private long clock;
        private int lastSkippedCommand = -1;

        public Simulation(KeyboardSettings settings, Random rng, double skip, int maxHookMs)
        {
            Rng = rng;
            this.skip = skip;
            this.maxHookMs = maxHookMs;
            processor = new KeyHookProcessor(new KeyRemapEngine(settings), new KeyDeviceCorrelator(), new StuckKeyGuard(), d => d == Apple ? KeySource.Apple : KeySource.Other, windows.Contains);
        }

        public Random Rng { get; }

        public List<string> Trace { get; } = [];

        public string Around(string marker)
        {
            int i = Trace.FindIndex(l => l.Contains(marker, StringComparison.Ordinal));
            return i < 0 ? string.Join("\n", Trace.TakeLast(25)) : string.Join("\n", Trace.Skip(Math.Max(0, i - 25)).Take(27));
        }

        public int TabPresses { get; private set; }

        public int TabsSeen { get; private set; }

        public int AltTab { get; private set; }

        public int WinTab { get; private set; }

        public int WinTabUnavoidable { get; private set; }

        public int SkippedCommands { get; private set; }

        public IReadOnlyCollection<ushort> StillDown => windows;

        public void Type(long t, ushort vk, int holdMs)
        {
            Schedule(t, vk, up: false);
            Schedule(t + holdMs, vk, up: true);
        }

        public void Schedule(long t, ushort vk, bool up)
        {
            schedule.Add((t, order++), (vk, up));
            if (vk == Tab && !up)
            {
                TabPresses++;
            }
        }

        public void RunAll()
        {
            while (schedule.Count > 0 || queue.Count > 0)
            {
                Arrive();
                if (queue.Count == 0)
                {
                    clock = schedule.Keys[0].Time;
                    continue;
                }

                Event e = queue.First!.Value;
                queue.RemoveFirst();
                Hook(e);
            }

            // The app's 250 ms timer: a key Windows holds that Orchard swallowed is let go.
            foreach (KeyOutput k in processor.ReleaseStrayDowns())
            {
                Apply(new Event(k.Vk, k.IsUp, Injected: true), skipped: false);
            }
        }

        private void Arrive()
        {
            while (schedule.Count > 0 && schedule.Keys[0].Time <= clock)
            {
                (ushort vk, bool up) = schedule.Values[0];
                schedule.RemoveAt(0);
                queue.AddLast(new Event(vk, up, Injected: false));
            }
        }

        private void Hook(Event e)
        {
            // Raw Input for this key: sometimes already there when the hook runs, otherwise after it.
            nint device = e.Injected ? 0 : Apple;
            var raw = new RawKeyEvent(device, Scan(e.Vk), RawVk(e.Vk), e.Up, clock) { E0 = e.Vk is LWin or RWin };
            // Raw Input keeps its order: delivering this key's event first delivers every earlier one too.
            bool rawFirst = !e.Injected && Rng.Next(3) == 0;
            if (rawFirst)
            {
                raws.Add((hooks, raw));
                DeliverRaw(int.MaxValue, upTo: raws.Count);
            }
            else
            {
                DeliverRaw(hooks, upTo: raws.Count);
            }

            // Usually the hook answers in a millisecond or two; on a busy PC now and then it takes much longer,
            // and when it takes too long Windows may stop waiting and pass the original key on.
            bool spike = Rng.Next(5) == 0;
            int cost = spike ? Rng.Next(Math.Min(5, maxHookMs), maxHookMs + 1) : Rng.Next(0, 3);
            bool skipped = !e.Injected && spike && cost * 2 >= maxHookMs && Rng.NextDouble() < skip;
            clock += cost;
            HookOutcome outcome = processor.OnHook(new KeyInput(e.Vk, Scan(e.Vk), e.Up, e.Injected, e.Injected ? KeyInput.OrchardSignature : 0), clock);
            processor.OnAnswered(new KeyInput(e.Vk, Scan(e.Vk), e.Up, e.Injected), late: skipped || cost >= KeyHookProcessor.LateAnswerMs);
            bool passes = e.Injected || skipped || !outcome.Result.Suppress;
            if (!e.Injected && e.Vk == LWin && !e.Up && skipped)
            {
                lastSkippedCommand = hooks;
                SkippedCommands++;
            }
            Trace.Add($"#{hooks} t={clock} {(e.Injected ? "inj" : "phy")} {VirtualKeys.Name(e.Vk)}{(e.Up ? "U" : "D")}{(skipped ? " SKIPPED" : string.Empty)}{(rawFirst ? " rawfirst" : string.Empty)} src={outcome.Source} -> {outcome.Result} rel=[{string.Join(" ", outcome.Released)}] win=[{string.Join(" ", windows.Select(VirtualKeys.Name))}]");

            // Otherwise Raw Input comes now or a little later (also for keys the hook swallowed).
            if (!rawFirst)
            {
                raws.Add((hooks + Rng.Next(0, 3), raw));
            }

            if (passes)
            {
                Apply(e, skipped);
            }

            // Keys typed while the hook was busy are already queued; Orchard's SendInput keys go behind them.
            Arrive();
            int sent = 0;
            foreach (KeyOutput k in outcome.Released.Concat(outcome.Result.Keys))
            {
                queue.AddLast(new Event(k.Vk, k.IsUp, Injected: true, SentAt: hooks));
                sent++;
            }

            processor.OnSent(sent, clock);

            hooks++;
        }

        // Deliver queued Raw Input events from the front, in order, while they are due.
        private void DeliverRaw(int dueBy, int upTo)
        {
            int delivered = 0;
            while (raws.Count > 0 && delivered < upTo && raws[0].DueHook <= dueBy)
            {
                processor.OnRaw(raws[0].Raw);
                raws.RemoveAt(0);
                delivered++;
            }
        }

        private void Apply(Event e, bool skipped)
        {
            if (e.Up)
            {
                windows.Remove(e.Vk);
                return;
            }

            if (e.Vk == Tab)
            {
                TabsSeen++;
                bool win = windows.Contains(LWin) || windows.Contains(RWin);
                if (win)
                {
                    WinTab++;
                    // Out of Orchard's hands: Windows passed this Tab on without the hook, or a Tab Orchard had
                    // already sent was still queued when Windows passed a Command on without the hook.
                    if ((!e.Injected && skipped) || (e.Injected && lastSkippedCommand > e.SentAt))
                    {
                        WinTabUnavoidable++;
                        Trace.Add("WIN+TAB that Windows decided before Orchard could act");
                    }
                    else
                    {
                        Trace.Add("!! WIN+TAB");
                    }
                }
                else if (windows.Contains(LMenu))
                {
                    AltTab++;
                }
                else
                {
                    Trace.Add("@@ TAB WITHOUT ALT");
                }
            }

            if (e.Vk != MenuMask)
            {
                windows.Add(e.Vk);
            }
        }

        private static ushort Scan(ushort vk) => vk switch
        {
            LWin => 0x5B,
            Tab => 0x0F,
            LMenu => 0x38,
            'A' => 0x1E,
            _ => 0,
        };

        private static ushort RawVk(ushort vk) => vk == LMenu ? Menu : vk;

        private readonly record struct Event(ushort Vk, bool Up, bool Injected, int SentAt = -1);
    }
}
