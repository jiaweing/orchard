namespace Orchard.Core.Input;

/// <summary>
/// Keeps Orchard's own key-downs from getting stuck when the low-level hook misses a key-up.
/// <para>
/// On a busy PC Windows skips a WH_KEYBOARD_LL hook that does not answer within LowLevelHooksTimeout
/// (the event goes on to Windows unchanged) and, on Windows 7 and later, may remove the hook without
/// telling the app. Orchard then never sees the key-up of a key it remapped, and the key it injected
/// for it (Ctrl for Command, Alt for the Command+Tab app switcher) stays down.
/// </para>
/// <para>
/// Raw Input reports every physical key-down and key-up whatever the hook does, so the guard keeps the
/// physical state from it and compares it with what the engine believes is held. A key is released only
/// when Raw Input saw it go up after the hook saw it go down; a key Raw Input shows as down is never
/// released. Keys Raw Input knows nothing about are released after <see cref="IdleReleaseMs"/> without
/// any keyboard input. The guard also notices a hook that no longer gets events while Raw Input does.
/// Pure logic with no Windows calls; the host feeds it events and a timer.
/// </para>
/// </summary>
public sealed class StuckKeyGuard
{
    private const int InitialReinstallBackoffMs = 2_000;
    private const int MaxReinstallBackoffMs = 60_000;

    // Hook calls this close to a raw event count as covering it (the two can arrive in either order).
    private const long HookRawSlackMs = 200;

    private readonly Dictionary<ushort, PhysicalKey> physical = [];

    // Physical key -> the raw sequence number current when the hook last saw it go down.
    private readonly Dictionary<ushort, long> holds = [];

    private long sequence;
    private long lastInput;
    private long lastHookCall;
    private int rawWithoutHook;
    private long firstRawWithoutHook;
    private long reinstallBackoffMs = InitialReinstallBackoffMs;
    private long nextReinstallAllowed;

    // A safety net only: a key is released by the timer only after Raw Input saw it go up (plus the delay for the
    // hook's own key-up), or, for keys Raw Input never saw at all, after half a minute without any keyboard
    // input. A key Raw Input shows as held is never released, however long it is held.
    public StuckKeyGuard(long releaseDelayMs = 1_000, long idleReleaseMs = 30_000, long hookSilenceMs = 1_500)
    {
        ReleaseDelayMs = releaseDelayMs;
        IdleReleaseMs = idleReleaseMs;
        HookSilenceMs = hookSilenceMs;
    }

    /// <summary>How long after Raw Input's key-up the timer waits for the hook's own key-up.</summary>
    public long ReleaseDelayMs { get; }

    /// <summary>Without any keyboard input this long, keys Raw Input cannot vouch for are released.</summary>
    public long IdleReleaseMs { get; }

    /// <summary>Raw Input key events this old with no hook call since mean the hook is gone.</summary>
    public long HookSilenceMs { get; }

    /// <summary>Sequence number of the latest counted Raw Input key event.</summary>
    public long LastSequence => sequence;

    /// <summary>
    /// The virtual key the hook reports for a Raw Input key event: Raw Input gives generic Shift, Ctrl
    /// and Alt, the hook gives the left or right one.
    /// </summary>
    public static ushort HookVk(RawKeyEvent raw) => raw.Vk switch
    {
        VirtualKeys.Shift => raw.MakeCode == 0x36 ? VirtualKeys.RShift : VirtualKeys.LShift,
        VirtualKeys.Control => raw.E0 ? VirtualKeys.RControl : VirtualKeys.LControl,
        VirtualKeys.Menu => raw.E0 ? VirtualKeys.RMenu : VirtualKeys.LMenu,
        _ => raw.Vk,
    };

    /// <summary>Feed a Raw Input key event. Returns its sequence number, or 0 if it is not a physical key (injected input has no device).</summary>
    public long OnRawKey(RawKeyEvent raw)
    {
        ushort vk = HookVk(raw);
        if (raw.Device == 0 || vk is 0 or 0xFF)
        {
            return 0;
        }

        long seq = ++sequence;
        if (!physical.TryGetValue(vk, out PhysicalKey? key))
        {
            key = new PhysicalKey();
            physical[vk] = key;
        }

        key.Device = raw.Device;
        if (raw.IsUp)
        {
            key.UpSeq = seq;
            key.UpTime = raw.Time;
        }
        else
        {
            key.DownSeq = seq;
        }

        lastInput = Math.Max(lastInput, raw.Time);
        if (raw.Time - lastHookCall > HookRawSlackMs && rawWithoutHook++ == 0)
        {
            firstRawWithoutHook = raw.Time;
        }

        return seq;
    }

    /// <summary>Feed every hook call (injected ones too: they prove the hook is alive).</summary>
    public void OnHookKey(KeyInput input, long now)
    {
        lastHookCall = now;
        rawWithoutHook = 0;
        reinstallBackoffMs = InitialReinstallBackoffMs;
        if (input.IsInjected)
        {
            return;
        }

        lastInput = Math.Max(lastInput, now);
        if (input.IsUp)
        {
            holds.Remove(input.Vk);
        }
        else
        {
            holds[input.Vk] = sequence;
        }
    }

    /// <summary>A keyboard went away: whatever was held on it is up now.</summary>
    public void OnDeviceRemoved(nint device, long now)
    {
        foreach (PhysicalKey key in physical.Values)
        {
            if (key.Device == device && key.DownSeq > key.UpSeq)
            {
                key.UpSeq = ++sequence;
                key.UpTime = now - ReleaseDelayMs;
            }
        }
    }

    /// <summary>
    /// Called in the hook before the engine handles an event whose Raw Input twin has sequence
    /// <paramref name="currentSeq"/>. The hook gets events in the order they happened, so a key-up Raw
    /// Input saw before this event, that the hook never delivered, was skipped: release it now, before
    /// the new key is handled with a modifier that is no longer held.
    /// </summary>
    public IReadOnlyList<KeyOutput> CheckBeforeEvent(KeyRemapEngine engine, long currentSeq)
    {
        if (currentSeq <= 0 || !engine.HoldsAnything)
        {
            return [];
        }

        List<ushort>? missed = null;
        foreach (ushort vk in engine.HeldPhysicalKeys)
        {
            if (ReleasedAfterHold(vk) is { } key && key.UpSeq < currentSeq)
            {
                (missed ??= []).Add(vk);
            }
        }

        return Release(engine, missed, includeEject: false);
    }

    /// <summary>Periodic check (every 200 to 300 ms).</summary>
    public IReadOnlyList<KeyOutput> CheckOnTimer(KeyRemapEngine engine, long now)
    {
        if (!engine.HoldsAnything)
        {
            return [];
        }

        bool idle = now - lastInput >= IdleReleaseMs;
        List<ushort>? missed = null;
        foreach (ushort vk in engine.HeldPhysicalKeys)
        {
            if (ReleasedAfterHold(vk) is { } key)
            {
                if (now - key.UpTime >= ReleaseDelayMs)
                {
                    (missed ??= []).Add(vk);
                }
            }
            else if (idle && !IsPhysicallyDown(vk))
            {
                (missed ??= []).Add(vk);
            }
        }

        return Release(engine, missed, includeEject: idle);
    }

    /// <summary>
    /// When the hook answers too late, Windows has already passed the original key-down on, so it holds
    /// a key Orchard meant to swallow (Ctrl from the Control key, say, besides the Windows key Orchard sent
    /// for it), and Orchard will swallow its key-up. Returns the key-ups that let go of such keys.
    /// </summary>
    /// <param name="windowsHolds">Whether Windows holds a key now (GetAsyncKeyState).</param>
    public static IReadOnlyList<KeyOutput> ReleaseStrayDowns(KeyRemapEngine engine, Func<ushort, bool> windowsHolds)
    {
        if (!engine.HoldsAnything)
        {
            return [];
        }

        List<KeyOutput>? outputs = null;
        foreach (ushort vk in engine.SwallowedHeldKeys)
        {
            if (!windowsHolds(vk))
            {
                continue;
            }

            outputs ??= [];
            if (vk is VirtualKeys.LWin or VirtualKeys.RWin or VirtualKeys.LMenu or VirtualKeys.RMenu)
            {
                // Without a key in between, a lone Windows or Alt key-up opens Start or the menu bar.
                outputs.Add(KeyOutput.Down(VirtualKeys.MenuMask));
                outputs.Add(KeyOutput.Up(VirtualKeys.MenuMask));
            }

            outputs.Add(KeyOutput.Up(vk));
        }

        return outputs ?? (IReadOnlyList<KeyOutput>)[];
    }

    /// <summary>True when Raw Input shows the key down (its last event was a key-down).</summary>
    public bool IsPhysicallyDown(ushort vk) => physical.TryGetValue(vk, out PhysicalKey? key) && key.DownSeq > key.UpSeq;

    /// <summary>
    /// The hook looks dead: physical key events keep arriving through Raw Input but the hook has not been
    /// called for <see cref="HookSilenceMs"/>. Rate-limited, with a growing pause while the hook stays silent.
    /// </summary>
    public bool HookLooksDead(long now) =>
        rawWithoutHook >= 2 && now - firstRawWithoutHook >= HookSilenceMs && now >= nextReinstallAllowed;

    /// <summary>The host reinstalled the hook (after releasing everything).</summary>
    public void OnHookReinstalled(long now)
    {
        rawWithoutHook = 0;
        holds.Clear();
        nextReinstallAllowed = now + reinstallBackoffMs;
        reinstallBackoffMs = Math.Min(reinstallBackoffMs * 2, MaxReinstallBackoffMs);
    }

    // Raw Input saw this key go up after the hook saw it go down, and not down again since.
    private PhysicalKey? ReleasedAfterHold(ushort vk) =>
        holds.TryGetValue(vk, out long holdSeq) && physical.TryGetValue(vk, out PhysicalKey? key) && key.UpSeq > key.DownSeq && key.UpSeq > holdSeq
            ? key
            : null;

    private IReadOnlyList<KeyOutput> Release(KeyRemapEngine engine, List<ushort>? missed, bool includeEject)
    {
        if (missed is null && !includeEject)
        {
            return [];
        }

        missed ??= [];
        foreach (ushort vk in missed)
        {
            holds.Remove(vk);
        }

        return engine.ReleaseMissed(missed, includeEject);
    }

    private sealed class PhysicalKey
    {
        public nint Device { get; set; }

        public long DownSeq { get; set; }

        public long UpSeq { get; set; }

        public long UpTime { get; set; }
    }
}
