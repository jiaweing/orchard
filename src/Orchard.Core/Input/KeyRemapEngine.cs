using Orchard.Core.Devices;
using Orchard.Core.Settings;

namespace Orchard.Core.Input;

/// <summary>
/// Turns key events from an Apple keyboard into Mac-like behaviour on Windows: modifier swaps,
/// the Fn layer, top-row media functions and Mac shortcuts. Pure logic with no Windows calls, so it
/// can be driven by fake input in tests. The host feeds every WH_KEYBOARD_LL event in order and
/// applies the returned <see cref="RemapResult"/> (suppress the original, inject <see cref="RemapResult.Keys"/>
/// tagged with <see cref="KeyInput.OrchardSignature"/>, run <see cref="RemapResult.Actions"/>).
/// </summary>
public sealed class KeyRemapEngine
{
    // Modifier vk from the hook -> the physical Apple key it came from (differs when the driver swapped it).
    private readonly Dictionary<ushort, ushort> physicalModifiers = [];

    // Physical modifier vk -> the vk Orchard emitted for it when it went down.
    private readonly Dictionary<ushort, ushort> modifierMap = [];

    // Modifiers the OS currently believes are down because of Orchard-controlled events.
    private readonly Dictionary<ushort, EmittedModifier> emitted = [];

    // Non-modifier keys currently held on the Apple keyboard, and what Orchard did with them.
    private readonly Dictionary<ushort, Binding> heldKeys = [];

    private KeyboardSettings settings;
    private IReadOnlyList<MacShortcut> shortcuts;
    private bool stickyActive;
    private IReadOnlyList<ushort> stickyModifiers = [];
    private bool ejectDown;
    private bool lockDown;
    private bool hidFnDown;
    private readonly HashSet<ushort> fnStandIns = [];

    // Physical keys whose release Orchard already sent on its own (the hook missed their key-up);
    // a late key-up from the hook for one of them is swallowed, a new key-down clears it.
    private readonly HashSet<ushort> releasedEarly = [];
    private bool releasingMissed;

    public KeyRemapEngine(KeyboardSettings settings)
    {
        this.settings = settings.Clone();
        shortcuts = MacShortcuts.For(this.settings);
    }

    /// <summary>Fn key state, fed from the Apple vendor HID report when Windows exposes it.</summary>
    public bool FnDown { get; private set; }

    /// <summary>Product ID of the Apple keyboard that produced the latest key (selects the top-row layout).</summary>
    public ushort? ActiveProductId { get; set; }

    /// <summary>
    /// The modifier swap the keyboard that produced the latest key already applies (the globe key driver's
    /// ModifierLayout, driver 1.7.0.0), Native for every other keyboard. Orchard works out the physical key from it
    /// and only changes what is still different from <see cref="KeyboardSettings.ModifierLayout"/>, so the driver's
    /// swap is never undone or done twice: with both the same, modifier keys pass through as the real key presses.
    /// </summary>
    public ModifierLayout HardwareLayout { get; set; }

    public KeyboardSettings Settings => settings.Clone();

    public TopRowLayout ActiveTopRow => AppleDeviceCatalog.ResolveTopRow(ActiveProductId, settings.TopRow);

    public void Configure(KeyboardSettings newSettings)
    {
        settings = newSettings.Clone();
        shortcuts = MacShortcuts.For(settings);
    }

    /// <summary>Fn state from the Apple vendor HID report (only some keyboards expose it to user mode).</summary>
    public void SetFn(bool down)
    {
        hidFnDown = down;
        FnDown = down || fnStandIns.Count > 0;
    }

    /// <summary>The physical Apple key behind a hook vk: the driver's swap undone (each swap is its own inverse).</summary>
    private ushort Physical(ushort vk) => MapModifier(vk, HardwareLayout);

    private bool IsFnStandIn(ushort hookVk)
    {
        ushort vk = Physical(hookVk);
        return (vk == VirtualKeys.F24 && settings.TreatF24AsFn) ||
            (settings.FnSubstitute == FnSubstitute.RightOption && vk == VirtualKeys.RMenu) ||
            (settings.FnSubstitute == FnSubstitute.RightCommand && vk == VirtualKeys.RWin);
    }

    /// <summary>Eject key (from the Apple vendor or consumer HID report).</summary>
    public RemapResult Eject(bool down)
    {
        if (!settings.Enabled || settings.Eject != EjectBehavior.Delete)
        {
            ejectDown = false;
            return RemapResult.PassThrough;
        }

        var outputs = new List<KeyOutput>();
        if (down && !ejectDown)
        {
            ejectDown = true;
            Sync(outputs, DesiredModifiers());
            outputs.Add(KeyOutput.Down(VirtualKeys.Delete));
            MarkKeyPressed();
        }
        else if (!down && ejectDown)
        {
            ejectDown = false;
            outputs.Add(KeyOutput.Up(VirtualKeys.Delete));
        }

        return outputs.Count == 0 ? RemapResult.PassThrough : new RemapResult(false, outputs, []);
    }

    /// <summary>
    /// The lock key (Consumer 0x019E, top right on newer Apple keyboards), from an Apple HID report Orchard can read.
    /// With <see cref="LockKeyBehavior.Delete"/> it is forward delete (Delete down while held, up on release).
    /// </summary>
    public RemapResult LockKey(bool down)
    {
        if (!settings.Enabled || settings.LockKey != LockKeyBehavior.Delete)
        {
            if (lockDown && !down)
            {
                lockDown = false;
                return new RemapResult(false, [KeyOutput.Up(VirtualKeys.Delete)], []); // turned off while held
            }

            return RemapResult.PassThrough;
        }

        var outputs = new List<KeyOutput>();
        if (down && !lockDown)
        {
            lockDown = true;
            Sync(outputs, DesiredModifiers());
            outputs.Add(KeyOutput.Down(VirtualKeys.Delete));
            MarkKeyPressed();
        }
        else if (!down && lockDown)
        {
            lockDown = false;
            outputs.Add(KeyOutput.Up(VirtualKeys.Delete));
        }

        return outputs.Count == 0 ? RemapResult.PassThrough : new RemapResult(false, outputs, []);
    }

    /// <summary>True when Orchard holds anything down or tracks any physical key as held.</summary>
    public bool HoldsAnything =>
        modifierMap.Count > 0 || heldKeys.Count > 0 || fnStandIns.Count > 0 || emitted.Count > 0 || ejectDown || lockDown;

    /// <summary>
    /// Physical keys (hook virtual-key codes) Orchard believes are held on the keyboard: modifiers it
    /// remapped, keys it substituted or let through, and Fn stand-ins. Non-modifier keys come first.
    /// </summary>
    public IReadOnlyList<ushort> HeldPhysicalKeys
    {
        get
        {
            var keys = new List<ushort>(heldKeys.Count + fnStandIns.Count + modifierMap.Count);
            keys.AddRange(heldKeys.Keys.Order());
            keys.AddRange(fnStandIns.Where(k => !heldKeys.ContainsKey(k)).Order());
            keys.AddRange(modifierMap.Keys.Where(k => !heldKeys.ContainsKey(k) && !fnStandIns.Contains(k)).Order());
            return keys;
        }
    }

    /// <summary>Modifiers Orchard has sent down and not yet up (for example Alt for a held Command key).</summary>
    public IReadOnlyList<ushort> EmittedModifiers => [.. emitted.Keys.Order()];

    /// <summary>
    /// Physical keys held now whose key-down Orchard swallowed (it sent something else instead), so
    /// Windows should not hold them, unless Orchard itself sent them down.
    /// </summary>
    public IReadOnlyList<ushort> SwallowedHeldKeys
    {
        get
        {
            var keys = new List<ushort>();
            foreach ((ushort vk, Binding b) in heldKeys)
            {
                if (b.Kind == BindingKind.Consumed || (b.Kind == BindingKind.Substitute && b.OutputKey != vk))
                {
                    keys.Add(vk);
                }
            }

            keys.AddRange(fnStandIns.Where(vk => !emitted.ContainsKey(vk)));
            keys.AddRange(modifierMap.Where(m => m.Key != m.Value && !emitted.ContainsKey(m.Key)).Select(m => m.Key));
            return keys;
        }
    }

    /// <summary>
    /// The stuck-key guard found that these physical keys are no longer down, although the hook never
    /// reported their release (Windows skipped or removed the hook). Releases them exactly as a key-up
    /// from the hook would (app switcher, restored modifiers), and also injects the key-up the hook would
    /// have let through. A late key-up from the hook for these keys is then swallowed.
    /// </summary>
    /// <param name="physicalKeys">Keys from <see cref="HeldPhysicalKeys"/>.</param>
    /// <param name="includeEject">Also let go of Delete held for the Eject key (no key input for a long time).</param>
    public IReadOnlyList<KeyOutput> ReleaseMissed(IEnumerable<ushort> physicalKeys, bool includeEject = false)
    {
        var outputs = new List<KeyOutput>();
        bool any = false;
        releasingMissed = true;
        try
        {
            foreach (ushort vk in physicalKeys.Distinct().OrderBy(k => VirtualKeys.IsModifier(k) ? 1 : 0).ToList())
            {
                if (!heldKeys.ContainsKey(vk) && !modifierMap.ContainsKey(vk) && !fnStandIns.Contains(vk))
                {
                    continue;
                }

                any = true;
                releasedEarly.Remove(vk);
                RemapResult r = Process(KeyInput.Up(vk), KeySource.Apple);
                outputs.AddRange(r.Keys);
                if (!r.Suppress)
                {
                    // The hook would have let the original key-up through.
                    outputs.Add(KeyOutput.Up(vk));
                }

                releasedEarly.Add(vk);
            }
        }
        finally
        {
            releasingMissed = false;
        }

        if (includeEject && (ejectDown || lockDown))
        {
            any = true;
            ejectDown = false;
            lockDown = false;
            outputs.Add(KeyOutput.Up(VirtualKeys.Delete));
        }

        // Nothing physical is held any more: nothing should stay down.
        if (any && modifierMap.Count == 0 && !ejectDown && !heldKeys.Values.Any(b => b.Kind == BindingKind.Substitute))
        {
            stickyActive = false;
            Sync(outputs, []);
        }

        return outputs;
    }

    /// <summary>Release everything Orchard is holding down (used when pausing or exiting).</summary>
    /// <param name="hookMissedEvents">
    /// The hook was dead and is being reinstalled: swallow the hook's late key-ups for the keys that were
    /// held (Windows never saw their remapped key-downs).
    /// </param>
    public IReadOnlyList<KeyOutput> ReleaseAll(bool hookMissedEvents = false)
    {
        var outputs = new List<KeyOutput>();
        if (hookMissedEvents)
        {
            releasedEarly.UnionWith(HeldPhysicalKeys);
        }
        else
        {
            releasedEarly.Clear();
        }

        foreach (Binding b in heldKeys.Values)
        {
            if (b.Kind == BindingKind.Substitute)
            {
                outputs.Add(KeyOutput.Up(b.OutputKey));
            }
        }

        if (ejectDown || lockDown)
        {
            outputs.Add(KeyOutput.Up(VirtualKeys.Delete));
        }

        if (emitted.Any(m => m.Key is VirtualKeys.LMenu or VirtualKeys.RMenu or VirtualKeys.LWin or VirtualKeys.RWin && !m.Value.KeySinceDown))
        {
            // A lone Alt/Win release would open the menu bar or Start.
            outputs.Add(KeyOutput.Down(VirtualKeys.MenuMask));
            outputs.Add(KeyOutput.Up(VirtualKeys.MenuMask));
        }

        foreach (ushort vk in emitted.Keys.Order())
        {
            outputs.Add(KeyOutput.Up(vk));
        }

        heldKeys.Clear();
        emitted.Clear();
        modifierMap.Clear();
        physicalModifiers.Clear();
        stickyActive = false;
        ejectDown = false;
        lockDown = false;
        hidFnDown = false;
        fnStandIns.Clear();
        FnDown = false;
        return outputs;
    }

    public RemapResult Process(KeyInput input, KeySource source)
    {
        if (input.IsInjected)
        {
            // Our own output (tagged) or another program's injected input: never remap it, which
            // also prevents feedback loops.
            if (!input.IsUp && !VirtualKeys.IsModifier(input.Vk) && !input.IsFromOrchard)
            {
                MarkKeyPressed();
            }

            return RemapResult.PassThrough;
        }

        if (releasedEarly.Count > 0 && !releasingMissed)
        {
            if (input.IsUp && releasedEarly.Remove(input.Vk))
            {
                // Orchard already released this key when the hook missed its key-up; this is the late one.
                return Suppressed([]);
            }

            releasedEarly.Remove(input.Vk);
        }

        if (input.ScanCode == KeyInput.AltGrFakeControlScanCode)
        {
            return RemapResult.PassThrough;
        }

        // A key standing in for Fn (F24 from a patched descriptor or driver, or a chosen substitute).
        if (fnStandIns.Contains(input.Vk) || (source == KeySource.Apple && settings.Enabled && IsFnStandIn(input.Vk)))
        {
            if (input.IsUp)
            {
                fnStandIns.Remove(input.Vk);
                FnDown = hidFnDown || fnStandIns.Count > 0;
            }
            else
            {
                fnStandIns.Add(input.Vk);
                FnDown = true;
            }

            return Suppressed([]);
        }

        return VirtualKeys.IsModifier(input.Vk)
            ? ProcessModifier(input, source)
            : ProcessKey(input, source);
    }

    private RemapResult ProcessModifier(KeyInput input, KeySource source)
    {
        ushort vk = input.Vk;
        var outputs = new List<KeyOutput>();

        if (!input.IsUp)
        {
            if (modifierMap.TryGetValue(vk, out ushort repeatMapped))
            {
                // Auto-repeat of a modifier we already handle.
                return repeatMapped == vk ? RemapResult.PassThrough : Suppressed(outputs);
            }

            if (source != KeySource.Apple || !settings.Enabled)
            {
                return RemapResult.PassThrough;
            }

            ushort physical = Physical(vk);
            ushort mapped = MapModifier(physical, settings.ModifierLayout);
            physicalModifiers[vk] = physical;
            modifierMap[vk] = mapped;
            if (!emitted.ContainsKey(mapped))
            {
                Press(outputs, mapped, userTap: true);
            }

            return Finish(outputs, input);
        }

        if (!modifierMap.Remove(vk, out ushort releasedMapped))
        {
            return RemapResult.PassThrough;
        }

        physicalModifiers.Remove(vk);
        if (stickyActive && !Held().HasFlag(MacModifiers.Command))
        {
            stickyActive = false;
        }

        // While the app switcher is open, keep its modifiers (plus Shift if still held) down.
        // A release Orchard makes up for a missed key-up is never a deliberate lone tap (no Start menu).
        Sync(outputs, stickyActive ? StickyTarget() : DesiredModifiers(), naturalRelease: releasingMissed ? (ushort)0 : releasedMapped);
        return Finish(outputs, input);
    }

    private RemapResult ProcessKey(KeyInput input, KeySource source)
    {
        ushort vk = input.Vk;
        var outputs = new List<KeyOutput>();
        var actions = new List<MacAction>();

        if (input.IsUp)
        {
            if (!heldKeys.Remove(vk, out Binding? released))
            {
                return RemapResult.PassThrough;
            }

            switch (released.Kind)
            {
                case BindingKind.Pass:
                    return RemapResult.PassThrough;
                case BindingKind.Substitute:
                    outputs.Add(KeyOutput.Up(released.OutputKey));
                    if (released.RestoreAfter && !stickyActive)
                    {
                        Sync(outputs, DesiredModifiers());
                    }

                    return Finish(outputs, input);
                default:
                    return Suppressed(outputs);
            }
        }

        if (heldKeys.TryGetValue(vk, out Binding? held))
        {
            // Auto-repeat: repeat whatever the first press did.
            switch (held.Kind)
            {
                case BindingKind.Pass:
                    return RemapResult.PassThrough;
                case BindingKind.Substitute:
                    outputs.Add(KeyOutput.Down(held.OutputKey));
                    return Finish(outputs, input);
                default:
                    if (held.Action is MacAction.BrightnessDown or MacAction.BrightnessUp)
                    {
                        actions.Add(held.Action);
                    }

                    return new RemapResult(true, outputs, actions);
            }
        }

        if (source != KeySource.Apple || !settings.Enabled)
        {
            MarkKeyPressed();
            return RemapResult.PassThrough;
        }

        // Top row: media functions unless (Fn XOR "standard function keys") asks for F1-F12.
        if (VirtualKeys.IsFunctionKey(vk) && settings.UseStandardFunctionKeys == FnDown)
        {
            MacAction action = TopRow.ActionFor(vk, ActiveTopRow);
            if (action != MacAction.None)
            {
                return RunAction(vk, action, outputs, input);
            }
        }

        // Fn layer for navigation.
        if (FnDown && settings.FnNavigation && FnNavigationKey(vk) is { } navKey)
        {
            return Substitute(vk, navKey, DesiredModifiers(), restoreAfter: false, outputs, input);
        }

        MacModifiers mods = Held();
        if (stickyActive && vk == VirtualKeys.Escape)
        {
            // Esc while the app switcher is open cancels it, as on macOS.
            heldKeys[vk] = Binding.Pass;
            return RemapResult.PassThrough;
        }

        foreach (MacShortcut shortcut in shortcuts)
        {
            if (!shortcut.Matches(vk, mods))
            {
                continue;
            }

            var target = new List<ushort>(shortcut.OutputModifiers);
            if (shortcut.Shift == ShiftRule.PassThrough && mods.HasFlag(MacModifiers.Shift))
            {
                target.Add(VirtualKeys.LShift);
            }

            if (shortcut.Sticky)
            {
                stickyActive = true;
                stickyModifiers = shortcut.OutputModifiers;
            }

            return Substitute(vk, shortcut.OutputKey, target, restoreAfter: !shortcut.Sticky, outputs, input);
        }

        // Ordinary key: make sure the OS sees the mapped modifiers, then let it through.
        stickyActive = false;
        return Substitute(vk, vk, DesiredModifiers(), restoreAfter: false, outputs, input);
    }

    private RemapResult RunAction(ushort vk, MacAction action, List<KeyOutput> outputs, KeyInput input)
    {
        ActionBinding binding = MacActionMap.Resolve(action);
        switch (binding.Kind)
        {
            case ActionKind.HoldKey:
                outputs.Add(KeyOutput.Down(binding.Key));
                MarkKeyPressed();
                heldKeys[vk] = Binding.Substitute(binding.Key, restoreAfter: false);
                return Finish(outputs, input);
            case ActionKind.Chord:
                Sync(outputs, binding.Modifiers);
                outputs.Add(KeyOutput.Down(binding.Key));
                outputs.Add(KeyOutput.Up(binding.Key));
                MarkKeyPressed();
                Sync(outputs, DesiredModifiers());
                heldKeys[vk] = Binding.Consumed(action);
                return Suppressed(outputs);
            default:
                heldKeys[vk] = Binding.Consumed(action);
                return new RemapResult(true, outputs, [action]);
        }
    }

    private RemapResult Substitute(ushort vk, ushort outKey, IReadOnlyCollection<ushort> modifiers, bool restoreAfter, List<KeyOutput> outputs, KeyInput input)
    {
        Sync(outputs, modifiers);
        outputs.Add(KeyOutput.Down(outKey));
        MarkKeyPressed();
        heldKeys[vk] = outputs.Count == 1 && outKey == vk
            ? Binding.Pass
            : Binding.Substitute(outKey, restoreAfter);
        return Finish(outputs, input);
    }

    private static ushort? FnNavigationKey(ushort vk) => vk switch
    {
        VirtualKeys.Back => VirtualKeys.Delete,
        VirtualKeys.Left => VirtualKeys.Home,
        VirtualKeys.Right => VirtualKeys.End,
        VirtualKeys.Up => VirtualKeys.Prior,
        VirtualKeys.Down => VirtualKeys.Next,
        _ => null,
    };

    /// <summary>The Windows modifier a physical Apple modifier key produces under a layout.</summary>
    public static ushort MapModifier(ushort vk, ModifierLayout layout) => (layout, vk) switch
    {
        (ModifierLayout.SwapCommandControl, VirtualKeys.LWin) => VirtualKeys.LControl,
        (ModifierLayout.SwapCommandControl, VirtualKeys.RWin) => VirtualKeys.RControl,
        (ModifierLayout.SwapCommandControl, VirtualKeys.LControl) => VirtualKeys.LWin,
        (ModifierLayout.SwapCommandControl, VirtualKeys.RControl) => VirtualKeys.RWin,
        (ModifierLayout.SwapCommandOption, VirtualKeys.LWin) => VirtualKeys.LMenu,
        (ModifierLayout.SwapCommandOption, VirtualKeys.RWin) => VirtualKeys.RMenu,
        (ModifierLayout.SwapCommandOption, VirtualKeys.LMenu) => VirtualKeys.LWin,
        (ModifierLayout.SwapCommandOption, VirtualKeys.RMenu) => VirtualKeys.RWin,
        _ => vk,
    };

    /// <summary>Mac modifiers currently held, by their physical (Mac) meaning.</summary>
    private MacModifiers Held()
    {
        MacModifiers m = MacModifiers.None;
        foreach (ushort vk in physicalModifiers.Values)
        {
            m |= vk switch
            {
                VirtualKeys.LWin or VirtualKeys.RWin => MacModifiers.Command,
                VirtualKeys.LMenu or VirtualKeys.RMenu => MacModifiers.Option,
                VirtualKeys.LControl or VirtualKeys.RControl => MacModifiers.Control,
                VirtualKeys.LShift or VirtualKeys.RShift => MacModifiers.Shift,
                _ => MacModifiers.None,
            };
        }

        return m;
    }

    private List<ushort> DesiredModifiers() => [.. modifierMap.Values.Distinct().Order()];

    private List<ushort> StickyTarget()
    {
        var target = new List<ushort>(stickyModifiers);
        if (Held().HasFlag(MacModifiers.Shift))
        {
            target.Add(VirtualKeys.LShift);
        }

        return target;
    }

    /// <summary>Emit releases/presses so the OS's modifier state equals <paramref name="target"/>.</summary>
    /// <param name="naturalRelease">The modifier whose physical key the user just let go of (its lone tap is intentional).</param>
    private void Sync(List<KeyOutput> outputs, IReadOnlyCollection<ushort> target, ushort naturalRelease = 0)
    {
        foreach (ushort vk in emitted.Keys.Where(k => !target.Contains(k)).Order().ToList())
        {
            Release(outputs, vk, natural: vk == naturalRelease);
        }

        foreach (ushort vk in target)
        {
            if (!emitted.ContainsKey(vk))
            {
                Press(outputs, vk, userTap: false);
            }
        }
    }

    private void Press(List<KeyOutput> outputs, ushort vk, bool userTap)
    {
        outputs.Add(KeyOutput.Down(vk));
        emitted[vk] = new EmittedModifier { UserTap = userTap };
    }

    private void Release(List<KeyOutput> outputs, ushort vk, bool natural)
    {
        EmittedModifier state = emitted[vk];
        bool menuKey = vk is VirtualKeys.LMenu or VirtualKeys.RMenu or VirtualKeys.LWin or VirtualKeys.RWin;
        if (menuKey && !state.KeySinceDown && !(natural && state.UserTap))
        {
            // A lone Alt/Win release would open the menu bar or Start; slip in an unassigned key first.
            outputs.Add(KeyOutput.Down(VirtualKeys.MenuMask));
            outputs.Add(KeyOutput.Up(VirtualKeys.MenuMask));
            MarkKeyPressed();
        }

        outputs.Add(KeyOutput.Up(vk));
        emitted.Remove(vk);
    }

    private void MarkKeyPressed()
    {
        foreach (EmittedModifier m in emitted.Values)
        {
            m.KeySinceDown = true;
            m.UserTap = false;
        }
    }

    /// <summary>If the only output is the original event itself, let the original through instead.</summary>
    private static RemapResult Finish(List<KeyOutput> outputs, KeyInput input)
    {
        if (outputs.Count == 1 && outputs[0].Vk == input.Vk && outputs[0].IsUp == input.IsUp)
        {
            return RemapResult.PassThrough;
        }

        return new RemapResult(true, outputs, []);
    }

    private static RemapResult Suppressed(List<KeyOutput> outputs) => new(true, outputs, []);

    private sealed class EmittedModifier
    {
        public bool KeySinceDown { get; set; }

        public bool UserTap { get; set; }
    }

    private enum BindingKind
    {
        Pass,
        Substitute,
        Consumed,
    }

    private sealed record Binding(BindingKind Kind, ushort OutputKey, bool RestoreAfter, MacAction Action)
    {
        public static readonly Binding Pass = new(BindingKind.Pass, 0, false, MacAction.None);

        public static Binding Substitute(ushort key, bool restoreAfter) => new(BindingKind.Substitute, key, restoreAfter, MacAction.None);

        public static Binding Consumed(MacAction action) => new(BindingKind.Consumed, 0, false, action);
    }
}
