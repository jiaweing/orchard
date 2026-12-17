namespace Orchard.Core.Settings;

/// <summary>One line for orchard.log with the settings that change how keys behave, so a log shows which ones were in use.</summary>
public static class SettingsSummary
{
    public static string Describe(OrchardSettings s)
    {
        KeyboardSettings k = s.Keyboard;
        bool[] shortcuts =
        [
            k.ShortcutAppSwitcher, k.ShortcutQuit, k.ShortcutSearch, k.ShortcutScreenshot, k.ShortcutLineNavigation, k.ShortcutWordNavigation,
        ];
        return $"layout {k.ModifierLayout}, standard F keys {OnOff(k.UseStandardFunctionKeys)}, " +
            $"Mac shortcuts {shortcuts.Count(on => on)} of {shortcuts.Length} on, globe key {k.GlobeKey}, lock key {k.LockKey}, " +
            $"Fn substitute {k.FnSubstitute}, all keyboards {OnOff(k.ApplyToAllKeyboards)}, paused {OnOff(s.Paused)}, " +
            $"start with Windows {OnOff(s.StartWithWindows)}, admin windows {OnOff(s.StartAsAdmin)}";
    }

    private static string OnOff(bool value) => value ? "on" : "off";
}
