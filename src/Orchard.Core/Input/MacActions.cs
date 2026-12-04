using Orchard.Core.Devices;

namespace Orchard.Core.Input;

/// <summary>Special functions printed on Apple keyboards.</summary>
public enum MacAction
{
    None,
    BrightnessDown,
    BrightnessUp,
    MissionControl,
    Launchpad,
    Spotlight,
    Dictation,
    DoNotDisturb,
    PreviousTrack,
    PlayPause,
    NextTrack,
    Mute,
    VolumeDown,
    VolumeUp,
}

/// <summary>How a <see cref="MacAction"/> is carried out on Windows.</summary>
public enum ActionKind
{
    /// <summary>Orchard handles it itself (brightness through WMI or DDC/CI).</summary>
    Native,

    /// <summary>A single virtual key that follows the physical key (held while held, auto-repeat works).</summary>
    HoldKey,

    /// <summary>A key combination tapped once when the key goes down.</summary>
    Chord,
}

public sealed record ActionBinding(ActionKind Kind, IReadOnlyList<ushort> Modifiers, ushort Key, string Description);

public static class MacActionMap
{
    /// <summary>Windows equivalent of each Mac function.</summary>
    public static ActionBinding Resolve(MacAction action) => action switch
    {
        MacAction.BrightnessDown => new(ActionKind.Native, [], 0, "Display brightness down"),
        MacAction.BrightnessUp => new(ActionKind.Native, [], 0, "Display brightness up"),
        MacAction.MissionControl => new(ActionKind.Chord, [VirtualKeys.LWin], VirtualKeys.Tab, "Task View (Win+Tab)"),
        MacAction.Launchpad => new(ActionKind.Chord, [], VirtualKeys.LWin, "Start menu (Win)"),
        MacAction.Spotlight => new(ActionKind.Chord, [VirtualKeys.LWin], VirtualKeys.S, "Search (Win+S)"),
        MacAction.Dictation => new(ActionKind.Chord, [VirtualKeys.LWin], VirtualKeys.H, "Voice typing (Win+H)"),
        MacAction.DoNotDisturb => new(ActionKind.Chord, [VirtualKeys.LWin], VirtualKeys.N, "Notification centre / Do not disturb (Win+N)"),
        MacAction.PreviousTrack => new(ActionKind.HoldKey, [], VirtualKeys.MediaPrevTrack, "Previous track"),
        MacAction.PlayPause => new(ActionKind.HoldKey, [], VirtualKeys.MediaPlayPause, "Play / pause"),
        MacAction.NextTrack => new(ActionKind.HoldKey, [], VirtualKeys.MediaNextTrack, "Next track"),
        MacAction.Mute => new(ActionKind.HoldKey, [], VirtualKeys.VolumeMute, "Mute"),
        MacAction.VolumeDown => new(ActionKind.HoldKey, [], VirtualKeys.VolumeDown, "Volume down"),
        MacAction.VolumeUp => new(ActionKind.HoldKey, [], VirtualKeys.VolumeUp, "Volume up"),
        _ => new(ActionKind.Native, [], 0, "Nothing"),
    };
}

/// <summary>
/// What the F1-F12 keys mean on each Apple keyboard generation. Mirrors the fn translation
/// tables in Linux drivers/hid/hid-apple.c (apple_fn_keys, magic_keyboard_2015_fn_keys,
/// magic_keyboard_2021_and_2024_fn_keys); see docs/apple-hid-reference.md.
/// </summary>
public static class TopRow
{
    private static readonly MacAction[] Classic =
    [
        MacAction.BrightnessDown, // F1
        MacAction.BrightnessUp,   // F2
        MacAction.MissionControl, // F3
        MacAction.Launchpad,      // F4
        MacAction.None,           // F5 (keyboard backlight on laptops; blank on Magic Keyboard)
        MacAction.None,           // F6
        MacAction.PreviousTrack,  // F7
        MacAction.PlayPause,      // F8
        MacAction.NextTrack,      // F9
        MacAction.Mute,           // F10
        MacAction.VolumeDown,     // F11
        MacAction.VolumeUp,       // F12
    ];

    private static readonly MacAction[] Modern =
    [
        MacAction.BrightnessDown, // F1
        MacAction.BrightnessUp,   // F2
        MacAction.MissionControl, // F3
        MacAction.Spotlight,      // F4
        MacAction.Dictation,      // F5
        MacAction.DoNotDisturb,   // F6
        MacAction.PreviousTrack,  // F7
        MacAction.PlayPause,      // F8
        MacAction.NextTrack,      // F9
        MacAction.Mute,           // F10
        MacAction.VolumeDown,     // F11
        MacAction.VolumeUp,       // F12
    ];

    public static MacAction ActionFor(ushort vk, TopRowLayout layout)
    {
        if (!VirtualKeys.IsFunctionKey(vk))
        {
            return MacAction.None;
        }

        MacAction[] table = layout == TopRowLayout.Modern ? Modern : Classic;
        return table[vk - VirtualKeys.F1];
    }
}
