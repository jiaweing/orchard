using Orchard.Core.Settings;

namespace Orchard.Core.Input;

/// <summary>Mac modifier keys, by their Mac names, as physically held on the Apple keyboard.</summary>
[Flags]
public enum MacModifiers
{
    None = 0,
    Command = 1,
    Option = 2,
    Control = 4,
    Shift = 8,
}

public enum ShiftRule
{
    /// <summary>Shift must not be held.</summary>
    Forbidden,

    /// <summary>Shift must be held and is part of the output.</summary>
    Required,

    /// <summary>Shift may be held; if it is, it is added to the output (e.g. Shift+Cmd+Right selects to line end).</summary>
    PassThrough,
}

/// <summary>A Mac shortcut and the Windows keys it turns into.</summary>
/// <param name="Trigger">Virtual key of the non-modifier key.</param>
/// <param name="Modifiers">Mac modifiers that must be held (exactly; Shift handled by <paramref name="Shift"/>).</param>
/// <param name="OutputModifiers">Windows modifiers to hold for the output key.</param>
/// <param name="OutputKey">Windows key to send.</param>
/// <param name="Sticky">Keep the output modifiers down until the Mac modifier is released (Cmd+Tab app switcher).</param>
public sealed record MacShortcut(
    string Name,
    ushort Trigger,
    MacModifiers Modifiers,
    ShiftRule Shift,
    IReadOnlyList<ushort> OutputModifiers,
    ushort OutputKey,
    bool Sticky = false)
{
    public bool Matches(ushort vk, MacModifiers held)
    {
        if (vk != Trigger)
        {
            return false;
        }

        bool shift = held.HasFlag(MacModifiers.Shift);
        if (Shift == ShiftRule.Forbidden && shift)
        {
            return false;
        }

        if (Shift == ShiftRule.Required && !shift)
        {
            return false;
        }

        return (held & ~MacModifiers.Shift) == Modifiers;
    }
}

public static class MacShortcuts
{
    private static readonly ushort[] None = [];
    private static readonly ushort[] Alt = [VirtualKeys.LMenu];
    private static readonly ushort[] Ctrl = [VirtualKeys.LControl];
    private static readonly ushort[] Win = [VirtualKeys.LWin];
    private static readonly ushort[] WinShift = [VirtualKeys.LWin, VirtualKeys.LShift];

    /// <summary>Shortcuts enabled by the given settings, in match order.</summary>
    public static IReadOnlyList<MacShortcut> For(KeyboardSettings s)
    {
        var list = new List<MacShortcut>();
        if (s.ShortcutAppSwitcher)
        {
            list.Add(new("App switcher", VirtualKeys.Tab, MacModifiers.Command, ShiftRule.PassThrough, Alt, VirtualKeys.Tab, Sticky: true));
        }

        if (s.ShortcutQuit)
        {
            list.Add(new("Quit app", VirtualKeys.Q, MacModifiers.Command, ShiftRule.Forbidden, Alt, VirtualKeys.F4));
        }

        if (s.ShortcutSearch)
        {
            list.Add(new("Search", VirtualKeys.Space, MacModifiers.Command, ShiftRule.Forbidden, Win, VirtualKeys.S));
        }

        if (s.ShortcutScreenshot)
        {
            list.Add(new("Screenshot (full)", VirtualKeys.D3, MacModifiers.Command, ShiftRule.Required, WinShift, VirtualKeys.S));
            list.Add(new("Screenshot (area)", VirtualKeys.D4, MacModifiers.Command, ShiftRule.Required, WinShift, VirtualKeys.S));
            list.Add(new("Screenshot (tool)", VirtualKeys.D5, MacModifiers.Command, ShiftRule.Required, WinShift, VirtualKeys.S));
        }

        if (s.ShortcutLineNavigation)
        {
            list.Add(new("Line start", VirtualKeys.Left, MacModifiers.Command, ShiftRule.PassThrough, None, VirtualKeys.Home));
            list.Add(new("Line end", VirtualKeys.Right, MacModifiers.Command, ShiftRule.PassThrough, None, VirtualKeys.End));
            list.Add(new("Document start", VirtualKeys.Up, MacModifiers.Command, ShiftRule.PassThrough, Ctrl, VirtualKeys.Home));
            list.Add(new("Document end", VirtualKeys.Down, MacModifiers.Command, ShiftRule.PassThrough, Ctrl, VirtualKeys.End));
        }

        if (s.ShortcutWordNavigation)
        {
            list.Add(new("Word left", VirtualKeys.Left, MacModifiers.Option, ShiftRule.PassThrough, Ctrl, VirtualKeys.Left));
            list.Add(new("Word right", VirtualKeys.Right, MacModifiers.Option, ShiftRule.PassThrough, Ctrl, VirtualKeys.Right));
            list.Add(new("Delete word", VirtualKeys.Back, MacModifiers.Option, ShiftRule.Forbidden, Ctrl, VirtualKeys.Back));
            list.Add(new("Delete word forward", VirtualKeys.Delete, MacModifiers.Option, ShiftRule.Forbidden, Ctrl, VirtualKeys.Delete));
        }

        return list;
    }
}
