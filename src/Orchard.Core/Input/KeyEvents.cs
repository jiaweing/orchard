using System.Globalization;

namespace Orchard.Core.Input;

/// <summary>A keyboard event as seen by the low-level keyboard hook.</summary>
/// <param name="Vk">Virtual-key code (left/right specific for modifiers, as WH_KEYBOARD_LL reports them).</param>
/// <param name="ScanCode">Hardware scan code (0x21D marks the fake LCtrl that Windows sends with AltGr).</param>
/// <param name="IsUp">True for key release.</param>
/// <param name="IsInjected">LLKHF_INJECTED was set.</param>
/// <param name="ExtraInfo">dwExtraInfo of the event; Orchard tags its own SendInput events with <see cref="KeyInput.OrchardSignature"/>.</param>
public readonly record struct KeyInput(ushort Vk, ushort ScanCode, bool IsUp, bool IsInjected = false, nuint ExtraInfo = 0)
{
    /// <summary>Value Orchard puts in dwExtraInfo of every event it injects ("ORCH").</summary>
    public const nuint OrchardSignature = 0x4F524348;

    /// <summary>Scan code Windows uses for the synthetic LCtrl that accompanies AltGr.</summary>
    public const ushort AltGrFakeControlScanCode = 0x21D;

    public bool IsFromOrchard => IsInjected && ExtraInfo == OrchardSignature;

    public static KeyInput Down(ushort vk, ushort scan = 0) => new(vk, scan, false);

    public static KeyInput Up(ushort vk, ushort scan = 0) => new(vk, scan, true);
}

/// <summary>A key event Orchard wants to inject with SendInput.</summary>
public readonly record struct KeyOutput(ushort Vk, bool IsUp)
{
    public static KeyOutput Down(ushort vk) => new(vk, false);

    public static KeyOutput Up(ushort vk) => new(vk, true);

    public override string ToString() => VirtualKeys.Name(Vk) + (IsUp ? "↑" : "↓");
}

/// <summary>Where a key event came from, after device attribution.</summary>
public enum KeySource
{
    /// <summary>Another keyboard (or unknown): Orchard leaves it alone.</summary>
    Other,

    /// <summary>An Apple keyboard: Orchard's remapping applies.</summary>
    Apple,
}

/// <summary>What the hook should do with an event.</summary>
public sealed class RemapResult
{
    public static readonly RemapResult PassThrough = new(false, [], []);

    public RemapResult(bool suppress, IReadOnlyList<KeyOutput> keys, IReadOnlyList<MacAction> actions)
    {
        Suppress = suppress;
        Keys = keys;
        Actions = actions;
    }

    /// <summary>True: swallow the original event (return 1 from the hook).</summary>
    public bool Suppress { get; }

    /// <summary>Events to inject, in order.</summary>
    public IReadOnlyList<KeyOutput> Keys { get; }

    /// <summary>Non-keyboard actions to run (for example brightness).</summary>
    public IReadOnlyList<MacAction> Actions { get; }

    public bool IsPassThrough => !Suppress && Keys.Count == 0 && Actions.Count == 0;

    public override string ToString() =>
        (Suppress ? "suppress" : "pass") +
        (Keys.Count > 0 ? " [" + string.Join(" ", Keys) + "]" : string.Empty) +
        (Actions.Count > 0 ? " {" + string.Join(",", Actions.Select(a => a.ToString())) + "}" : string.Empty);

    /// <summary>Compact form of the injected keys, e.g. "LCtrl↓ C↓", used by tests.</summary>
    public string KeysText => string.Join(" ", Keys.Select(k => k.ToString()));
}
