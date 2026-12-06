namespace Orchard.Core.Input;

/// <summary>What the keyboard hook does with one event.</summary>
/// <param name="Result">Suppress or pass the original, and what to inject after <paramref name="Released"/>.</param>
/// <param name="Released">Key-ups the stuck-key guard sends first (keys whose key-up the hook missed).</param>
/// <param name="Device">Raw Input device the event was matched to (0 when unknown or injected).</param>
/// <param name="Source">Apple keyboard or not.</param>
/// <param name="Reordered">The order guard took over the event so it reaches Windows after Orchard's own keys.</param>
public readonly record struct HookOutcome(RemapResult Result, IReadOnlyList<KeyOutput> Released, nint Device, KeySource Source, bool Reordered);

/// <summary>
/// The decision the WH_KEYBOARD_LL hook makes for each event, without any Windows calls, so tests can drive it
/// exactly as the app does: match the event to a keyboard (<see cref="KeyDeviceCorrelator"/>), let the stuck-key
/// guard release missed key-ups, remap (<see cref="KeyRemapEngine"/>), then keep the order right
/// (<see cref="KeyOrderGuard"/>).
/// </summary>
public sealed class KeyHookProcessor
{
    private readonly KeyDeviceCorrelator correlator;
    private readonly StuckKeyGuard guard;
    private readonly Func<nint, KeySource> sourceOf;
    private readonly Func<ushort, bool> windowsHolds;

    // Keys whose key-down the order guard sent again itself; their key-ups follow the same way.
    private readonly HashSet<ushort> resent = [];

    // Keys Orchard sent with SendInput that have not come back through the hook yet (still in Windows' queue).
    private int queued;
    private long lastSent;

    /// <param name="sourceOf">Whether a Raw Input device is an Apple keyboard (or remapping applies to all keyboards).</param>
    /// <param name="windowsHolds">Whether Windows holds a key now (GetAsyncKeyState in the app).</param>
    public KeyHookProcessor(KeyRemapEngine engine, KeyDeviceCorrelator correlator, StuckKeyGuard guard, Func<nint, KeySource> sourceOf, Func<ushort, bool> windowsHolds)
    {
        Engine = engine;
        this.correlator = correlator;
        this.guard = guard;
        this.sourceOf = sourceOf;
        this.windowsHolds = windowsHolds;
    }

    public KeyRemapEngine Engine { get; }

    /// <summary>A Raw Input key event (WM_INPUT, or read from the buffer in the hook).</summary>
    public void OnRaw(RawKeyEvent raw) => correlator.AddRaw(raw with { Sequence = guard.OnRawKey(raw) });

    /// <summary>
    /// After a guess goes wrong (another hook swallowed one of Orchard's keys, say), stop counting keys as queued
    /// this long after the last send.
    /// </summary>
    public const long QueuedExpiryMs = 1_000;

    /// <summary>Orchard's keys still waiting in Windows' input queue (sent, not yet seen by the hook).</summary>
    public int QueuedKeys => queued;

    /// <summary>SendInput put <paramref name="count"/> of Orchard's keys into Windows' input queue.</summary>
    public void OnSent(int count, long now)
    {
        if (count > 0)
        {
            queued += count;
            lastSent = now;
        }
    }

    /// <summary>
    /// A hook event while Orchard is paused: only counts Orchard's own keys coming back (the keys it lets go of
    /// when pausing pass the hook after the pause).
    /// </summary>
    public void OnHookWhilePaused(KeyInput input, long now)
    {
        guard.OnHookKey(input, now);
        CountBack(input);
    }

    /// <summary>One hook event, while Orchard is not paused.</summary>
    public HookOutcome OnHook(KeyInput input, long now)
    {
        if (input.IsInjected)
        {
            guard.OnHookKey(input, now);
            CountBack(input);
            return new HookOutcome(Engine.Process(input, KeySource.Other), [], 0, KeySource.Other, false);
        }

        nint device = correlator.Resolve(input.ScanCode, input.Vk, input.IsUp, now);
        guard.OnHookKey(input, now);

        // A key-up Windows skipped before this event: let go of it before this key is remapped.
        IReadOnlyList<KeyOutput> missed = guard.CheckBeforeEvent(Engine, correlator.LastMatchSequence);
        KeySource source = sourceOf(device);

        // Windows holds this modifier although Orchard swallowed its key-down (it did not wait for the hook then);
        // Orchard swallows the key-up too, so Windows would keep holding it.
        bool strayUp = input.IsUp && VirtualKeys.IsModifier(input.Vk) && Engine.SwallowedHeldKeys.Contains(input.Vk) && windowsHolds(input.Vk);
        RemapResult result = Engine.Process(input, source);
        RemapResult ordered;
        if (strayUp)
        {
            ordered = KeyOrderGuard.AlsoRelease(result, input.Vk);
        }
        else if (input.IsUp && resent.Remove(input.Vk) && !result.Suppress)
        {
            // Orchard sent this key's key-down itself (behind its own keys); its key-up goes the same way, or it
            // could reach Windows before the key-down and leave the key held.
            ordered = new RemapResult(true, [.. result.Keys, KeyOutput.Up(input.Vk)], result.Actions);
        }
        else if (!input.IsUp && !result.Suppress && resent.Contains(input.Vk))
        {
            // Auto-repeat of such a key: same way, so no repeat overtakes the first key-down.
            ordered = new RemapResult(true, [.. result.Keys, KeyOutput.Down(input.Vk)], result.Actions);
        }
        else
        {
            ordered = KeyOrderGuard.Apply(Engine, input, source, result, windowsHolds, OrchardKeysQueued(now));
            if (!input.IsUp && !result.Suppress && ordered.Suppress)
            {
                resent.Add(input.Vk);
            }
        }

        return new HookOutcome(ordered, missed, device, source, !ReferenceEquals(ordered, result));
    }

    private void CountBack(KeyInput input)
    {
        if (input.IsFromOrchard && queued > 0)
        {
            queued--;
        }
    }

    private bool OrchardKeysQueued(long now)
    {
        if (queued > 0 && now - lastSent > QueuedExpiryMs)
        {
            queued = 0;
        }

        return queued > 0;
    }
}

/// <summary>
/// Keeps a shortcut in order when Windows and Orchard race. Orchard swallows a remapped modifier (Command) and
/// sends its replacement (Alt) with SendInput, which Windows queues behind any key already waiting. Two things
/// can then go wrong on a key typed right after the modifier, such as Tab in Command + Tab:
/// <list type="bullet">
/// <item>Windows did not wait for the hook (a busy PC) and passed the original modifier on, so it holds the
/// Windows key: Command + Tab would reach apps as Windows + Tab (Task View).</item>
/// <item>Orchard's keys (Alt down, or Alt up after the last Command + Tab) are still waiting in the queue, and
/// Tab would overtake them. Orchard knows exactly: each key it sends comes back through its hook, tagged.</item>
/// </list>
/// In either case the hook swallows the key and sends it again itself, after letting go of the stray modifier,
/// so Windows sees it behind everything Orchard sent before.
/// </summary>
public static class KeyOrderGuard
{
    /// <param name="orchardKeysQueued">Some of Orchard's keys have not passed the hook yet.</param>
    public static RemapResult Apply(KeyRemapEngine engine, KeyInput input, KeySource source, RemapResult result, Func<ushort, bool> windowsHolds, bool orchardKeysQueued)
    {
        if (input.IsInjected || input.IsUp || source != KeySource.Apple || VirtualKeys.IsModifier(input.Vk))
        {
            return result;
        }

        IReadOnlyList<KeyOutput> stray = StuckKeyGuard.ReleaseStrayDowns(engine, windowsHolds);
        bool behind = !result.Suppress && (orchardKeysQueued || (engine.HoldsAnything && engine.EmittedModifiers.Any(vk => !windowsHolds(vk))));
        if (stray.Count == 0 && !behind)
        {
            return result;
        }

        var keys = new List<KeyOutput>(stray);
        keys.AddRange(result.Keys);
        if (!result.Suppress)
        {
            keys.Add(KeyOutput.Down(input.Vk));
        }

        return new RemapResult(true, keys, result.Actions);
    }

    /// <summary>The key-up of a modifier Windows holds by mistake: let go of it too (after an unassigned key, so no Start menu).</summary>
    public static RemapResult AlsoRelease(RemapResult result, ushort vk)
    {
        if (!result.Suppress)
        {
            return result; // the original key-up goes through anyway
        }

        var keys = new List<KeyOutput>(result.Keys);
        if (vk is VirtualKeys.LWin or VirtualKeys.RWin or VirtualKeys.LMenu or VirtualKeys.RMenu)
        {
            keys.Add(KeyOutput.Down(VirtualKeys.MenuMask));
            keys.Add(KeyOutput.Up(VirtualKeys.MenuMask));
        }

        keys.Add(KeyOutput.Up(vk));
        return new RemapResult(true, keys, result.Actions);
    }
}
