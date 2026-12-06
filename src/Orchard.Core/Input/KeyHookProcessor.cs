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

    // Physical keys whose key-down the hook answered so late that Windows may have passed it on without waiting.
    private readonly HashSet<ushort> answeredLate = [];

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

    /// <summary>
    /// Orchard is about to hand <paramref name="count"/> keys to SendInput. Call it before SendInput: when SendInput
    /// is called from inside the hook, Windows can run the hook for those keys before SendInput returns, and a key
    /// counted back before it was counted in would leave the count stuck above zero (0.3.5 counted after, so every
    /// key typed within a second of any key Orchard sent was held back and sent again).
    /// </summary>
    public void OnSent(int count, long now)
    {
        if (count > 0)
        {
            queued += count;
            lastSent = now;
        }
    }

    /// <summary>SendInput took fewer keys than <see cref="OnSent"/> announced: the rest never comes back.</summary>
    public void OnNotSent(int count) => queued = Math.Max(0, queued - Math.Max(0, count));

    /// <summary>
    /// A hook answer took this long or longer after the key happened: Windows may have stopped waiting for the hook
    /// and passed the original key on (LowLevelHooksTimeout). Below it, Windows certainly waited.
    /// </summary>
    public const long LateAnswerMs = 50;

    /// <summary>
    /// The hook has answered an event. <paramref name="late"/>: the answer came so late (see <see cref="LateAnswerMs"/>)
    /// that Windows may have passed the original key on. Only for such a key-down does Orchard trust GetAsyncKeyState
    /// when it says Windows holds a key Orchard swallowed. 0.3.5 trusted it always, and then followed the Windows-key
    /// release of a lone Option tap with Mask + Alt-up (and the 250 ms timer could slip Mask in between Windows down
    /// and up), which keeps Start from opening.
    /// </summary>
    public void OnAnswered(KeyInput input, bool late)
    {
        if (input.IsInjected)
        {
            return;
        }

        if (input.IsUp)
        {
            answeredLate.Remove(input.Vk);
        }
        else if (late)
        {
            answeredLate.Add(input.Vk);
        }
    }

    /// <summary>Windows holds this swallowed physical key because it passed its key-down on without the hook.</summary>
    public bool WindowsGotSwallowedKey(ushort vk) => answeredLate.Contains(vk) && windowsHolds(vk);

    /// <summary>
    /// Key-ups for swallowed keys Windows got anyway (the hook answered too late), for the app's 250 ms timer.
    /// </summary>
    public IReadOnlyList<KeyOutput> ReleaseStrayDowns() => StuckKeyGuard.ReleaseStrayDowns(Engine, WindowsGotSwallowedKey);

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
        bool strayUp = input.IsUp && VirtualKeys.IsModifier(input.Vk) && Engine.SwallowedHeldKeys.Contains(input.Vk) && WindowsGotSwallowedKey(input.Vk);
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
            ordered = KeyOrderGuard.Apply(Engine, input, source, result, windowsHolds, WindowsGotSwallowedKey, OrchardKeysQueued(now));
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
    /// <param name="windowsHolds">Whether Windows holds a key now (for Orchard's own keys).</param>
    /// <param name="windowsGotSwallowed">Whether Windows holds a physical key Orchard swallowed, because it passed the key-down on without the hook.</param>
    /// <param name="orchardKeysQueued">Some of Orchard's keys have not passed the hook yet.</param>
    public static RemapResult Apply(KeyRemapEngine engine, KeyInput input, KeySource source, RemapResult result, Func<ushort, bool> windowsHolds, Func<ushort, bool> windowsGotSwallowed, bool orchardKeysQueued)
    {
        if (input.IsInjected || input.IsUp || source != KeySource.Apple || VirtualKeys.IsModifier(input.Vk))
        {
            return result;
        }

        IReadOnlyList<KeyOutput> stray = StuckKeyGuard.ReleaseStrayDowns(engine, windowsGotSwallowed);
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
