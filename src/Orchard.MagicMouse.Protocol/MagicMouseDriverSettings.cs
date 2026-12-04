namespace Orchard.MagicMouse.Protocol;

/// <summary>What a one-finger action at the centre of the mouse does (registry value MiddleClick).</summary>
public enum MagicMouseMiddleClick
{
    Off = 0,
    /// <summary>A short tap (touch and lift, no click) at the centre is a middle click.</summary>
    Tap = 1,
    /// <summary>A physical click made with one finger at the centre is a middle click (like Linux).</summary>
    Click = 2,
}

/// <summary>
/// Settings of the Orchard Magic Mouse driver (drivers/magicmouse). The driver reads them as DWORD
/// values under <see cref="RegistryKeyPath"/> (HKLM) and applies changes live, except
/// <see cref="WheelResolution"/>, which applies the next time the mouse starts. This mirrors
/// MmSettingsDefaults and MmSettingsApply in drivers/magicmouse/src/MagicMouseCore.c, so Orchard and the
/// driver agree on names, defaults and ranges. Writing the values needs administrator rights.
/// </summary>
public sealed record MagicMouseDriverSettings
{
    public const string RegistryKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardMagicMouse\Parameters";

    public const int ScrollSpeedMin = 25;
    public const int ScrollSpeedMax = 400;

    /// <summary>Scroll speed in percent, 25-400.</summary>
    public int ScrollSpeed { get; init; } = 100;

    /// <summary>Content follows the finger (as on a Mac). Off: the finger works like a wheel.</summary>
    public bool NaturalScrolling { get; init; }

    public bool HorizontalScroll { get; init; } = true;

    /// <summary>Scrolling coasts on after a flick.</summary>
    public bool Inertia { get; init; } = true;

    public MagicMouseMiddleClick MiddleClick { get; init; } = MagicMouseMiddleClick.Tap;

    /// <summary>Two-finger horizontal swipe = Back (right) / Forward (left).</summary>
    public bool SwipeNavigation { get; init; } = true;

    /// <summary>Use the wheel resolution multiplier Windows sets (smooth scrolling in small steps).</summary>
    public bool HighResolution { get; init; } = true;

    /// <summary>Multiplier offered to Windows: a divisor of 120, 1-120.</summary>
    public int WheelResolution { get; init; } = 120;

    public static MagicMouseDriverSettings Default { get; } = new();

    private static readonly int[] ResolutionSteps = [120, 60, 40, 30, 24, 20, 15, 12, 10, 8, 6, 5, 4, 3, 2, 1];

    /// <summary>The registry value names, in the order the driver reads them.</summary>
    public static IReadOnlyList<string> ValueNames { get; } =
    [
        "ScrollSpeed", "NaturalScrolling", "HorizontalScroll", "Inertia", "MiddleClick", "SwipeNavigation",
        "HighResolution", "WheelResolution",
    ];

    /// <summary>Applies one DWORD value as the driver does (case-insensitive name, clamped value).
    /// Unknown names leave the settings unchanged.</summary>
    public MagicMouseDriverSettings With(string name, uint value)
    {
        bool on = value != 0;
        return name.ToLowerInvariant() switch
        {
            "scrollspeed" => this with { ScrollSpeed = (int)Math.Clamp(value, (uint)ScrollSpeedMin, (uint)ScrollSpeedMax) },
            "naturalscrolling" => this with { NaturalScrolling = on },
            "horizontalscroll" => this with { HorizontalScroll = on },
            "inertia" => this with { Inertia = on },
            "middleclick" => this with
            {
                MiddleClick = value == 2 ? MagicMouseMiddleClick.Click : on ? MagicMouseMiddleClick.Tap : MagicMouseMiddleClick.Off,
            },
            "swipenavigation" => this with { SwipeNavigation = on },
            "highresolution" => this with { HighResolution = on },
            "wheelresolution" => this with { WheelResolution = RoundResolution(value) },
            _ => this,
        };
    }

    /// <summary>The DWORD values to write for these settings.</summary>
    public IReadOnlyDictionary<string, uint> ToValues() => new Dictionary<string, uint>
    {
        ["ScrollSpeed"] = (uint)Math.Clamp(ScrollSpeed, ScrollSpeedMin, ScrollSpeedMax),
        ["NaturalScrolling"] = NaturalScrolling ? 1u : 0u,
        ["HorizontalScroll"] = HorizontalScroll ? 1u : 0u,
        ["Inertia"] = Inertia ? 1u : 0u,
        ["MiddleClick"] = (uint)MiddleClick,
        ["SwipeNavigation"] = SwipeNavigation ? 1u : 0u,
        ["HighResolution"] = HighResolution ? 1u : 0u,
        ["WheelResolution"] = (uint)RoundResolution((uint)Math.Max(0, WheelResolution)),
    };

    /// <summary>Largest divisor of 120 that is not above the value (1 for 0).</summary>
    public static int RoundResolution(uint value)
    {
        foreach (int step in ResolutionSteps)
        {
            if (value >= step)
            {
                return step;
            }
        }

        return 1;
    }
}
