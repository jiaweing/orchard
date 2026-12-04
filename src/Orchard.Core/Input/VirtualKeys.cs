namespace Orchard.Core.Input;

/// <summary>Windows virtual-key codes used by Orchard (subset of winuser.h).</summary>
public static class VirtualKeys
{
    public const ushort Back = 0x08;
    public const ushort Tab = 0x09;
    public const ushort Return = 0x0D;
    public const ushort Shift = 0x10;
    public const ushort Control = 0x11;
    public const ushort Menu = 0x12;
    public const ushort Escape = 0x1B;
    public const ushort Space = 0x20;
    public const ushort Prior = 0x21; // Page Up
    public const ushort Next = 0x22;  // Page Down
    public const ushort End = 0x23;
    public const ushort Home = 0x24;
    public const ushort Left = 0x25;
    public const ushort Up = 0x26;
    public const ushort Right = 0x27;
    public const ushort Down = 0x28;
    public const ushort Snapshot = 0x2C;
    public const ushort Insert = 0x2D;
    public const ushort Delete = 0x2E;
    public const ushort D3 = 0x33;
    public const ushort D4 = 0x34;
    public const ushort D5 = 0x35;
    public const ushort A = 0x41;
    public const ushort H = 0x48;
    public const ushort N = 0x4E;
    public const ushort Q = 0x51;
    public const ushort S = 0x53;
    public const ushort LWin = 0x5B;
    public const ushort RWin = 0x5C;
    public const ushort Apps = 0x5D;
    public const ushort F1 = 0x70;
    public const ushort F2 = 0x71;
    public const ushort F3 = 0x72;
    public const ushort F4 = 0x73;
    public const ushort F5 = 0x74;
    public const ushort F6 = 0x75;
    public const ushort F7 = 0x76;
    public const ushort F8 = 0x77;
    public const ushort F9 = 0x78;
    public const ushort F10 = 0x79;
    public const ushort F11 = 0x7A;
    public const ushort F12 = 0x7B;
    public const ushort F13 = 0x7C;
    public const ushort F19 = 0x82;
    public const ushort F23 = 0x86;
    public const ushort F24 = 0x87;
    public const ushort LShift = 0xA0;
    public const ushort RShift = 0xA1;
    public const ushort LControl = 0xA2;
    public const ushort RControl = 0xA3;
    public const ushort LMenu = 0xA4;  // left Alt / Option
    public const ushort RMenu = 0xA5;  // right Alt / Option (AltGr on some layouts)
    public const ushort VolumeMute = 0xAD;
    public const ushort VolumeDown = 0xAE;
    public const ushort VolumeUp = 0xAF;
    public const ushort MediaNextTrack = 0xB0;
    public const ushort MediaPrevTrack = 0xB1;
    public const ushort MediaStop = 0xB2;
    public const ushort MediaPlayPause = 0xB3;
    public const ushort Oem3 = 0xC0; // ` ~ on US layouts

    /// <summary>
    /// Unassigned virtual key Orchard injects to stop a lone Alt or Win release from opening the
    /// menu bar or Start menu after Orchard re-routed a shortcut (same trick other remappers use).
    /// </summary>
    public const ushort MenuMask = 0xE8;

    public static bool IsModifier(ushort vk) => vk is LShift or RShift or LControl or RControl or LMenu or RMenu or LWin or RWin
        or Shift or Control or Menu;

    public static bool IsFunctionKey(ushort vk) => vk is >= F1 and <= F12;

    /// <summary>Keys that need KEYEVENTF_EXTENDEDKEY when injected.</summary>
    public static bool IsExtended(ushort vk) => vk is Prior or Next or End or Home or Left or Up or Right or Down
        or Insert or Delete or LWin or RWin or Apps or RControl or RMenu or Snapshot
        or VolumeMute or VolumeDown or VolumeUp or MediaNextTrack or MediaPrevTrack or MediaStop or MediaPlayPause;

    public static string Name(ushort vk) => vk switch
    {
        Back => "Backspace",
        Tab => "Tab",
        Return => "Enter",
        Escape => "Esc",
        Space => "Space",
        Prior => "PageUp",
        Next => "PageDown",
        End => "End",
        Home => "Home",
        Left => "Left",
        Up => "Up",
        Right => "Right",
        Down => "Down",
        Insert => "Insert",
        Delete => "Delete",
        LWin => "LWin",
        RWin => "RWin",
        LShift => "LShift",
        RShift => "RShift",
        LControl => "LCtrl",
        RControl => "RCtrl",
        LMenu => "LAlt",
        RMenu => "RAlt",
        VolumeMute => "VolumeMute",
        VolumeDown => "VolumeDown",
        VolumeUp => "VolumeUp",
        MediaNextTrack => "NextTrack",
        MediaPrevTrack => "PrevTrack",
        MediaPlayPause => "PlayPause",
        MenuMask => "Mask",
        >= F1 and <= 0x87 => "F" + (vk - F1 + 1),
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        _ => "0x" + vk.ToString("X2", System.Globalization.CultureInfo.InvariantCulture),
    };
}
