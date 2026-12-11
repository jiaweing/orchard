using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;

namespace Orchard.Core.Settings;

/// <summary>Which physical modifier keys swap places on Apple keyboards.</summary>
public enum ModifierLayout
{
    /// <summary>Keys do what Windows makes them do: Control = Ctrl, Option = Alt, Command = Windows key.</summary>
    Native,

    /// <summary>Mac muscle memory: Command acts as Ctrl and Control acts as the Windows key. Option stays Alt.</summary>
    SwapCommandControl,

    /// <summary>Windows key positions: Command acts as Alt and Option acts as the Windows key.</summary>
    SwapCommandOption,
}

/// <summary>
/// A key that acts as Fn. Windows does not pass the Magic Keyboard's Fn key to user-mode apps
/// (it is a vendor bit inside the keyboard report that kbdhid.sys drops), so users can pick a stand-in.
/// </summary>
public enum FnSubstitute
{
    None,
    RightOption,
    RightCommand,
}

/// <summary>What the Eject key (older Apple keyboards) or the lock key does.</summary>
public enum EjectBehavior
{
    Nothing,
    Delete,
}

/// <summary>
/// What the lock key (top right on newer Apple keyboards, the Touch ID key on Touch ID models; HID Consumer 0x019E)
/// does. <see cref="Delete"/> is forward delete (VK_DELETE), not Backspace.
/// </summary>
public enum LockKeyBehavior
{
    Nothing,
    Delete,
}

public sealed class KeyboardSettings
{
    /// <summary>Master switch for keyboard remapping.</summary>
    public bool Enabled { get; set; } = true;

    public ModifierLayout ModifierLayout { get; set; } = ModifierLayout.SwapCommandControl;

    /// <summary>Like macOS "Use F1, F2, etc. keys as standard function keys". Off = top row does media functions, Fn+F-key gives F1-F12.</summary>
    public bool UseStandardFunctionKeys { get; set; }

    public TopRowLayout TopRow { get; set; } = TopRowLayout.Auto;

    /// <summary>Fn+Backspace = Delete, Fn+arrows = Home/End/PgUp/PgDn.</summary>
    public bool FnNavigation { get; set; } = true;

    public EjectBehavior Eject { get; set; } = EjectBehavior.Delete;

    /// <summary>The lock key, when Windows lets Orchard see it (see <see cref="LockKeyBehavior"/>).</summary>
    public LockKeyBehavior LockKey { get; set; } = LockKeyBehavior.Delete;

    /// <summary>Treat F24 from an Apple keyboard as Fn (for a patched Bluetooth descriptor or a driver that reports Fn as F24).</summary>
    public bool TreatF24AsFn { get; set; } = true;

    public FnSubstitute FnSubstitute { get; set; } = FnSubstitute.None;

    public bool ShortcutAppSwitcher { get; set; } = true;   // Cmd+Tab -> Alt+Tab

    public bool ShortcutQuit { get; set; } = true;          // Cmd+Q -> Alt+F4

    public bool ShortcutSearch { get; set; } = true;        // Cmd+Space -> Win+S

    public bool ShortcutScreenshot { get; set; } = true;    // Cmd+Shift+3/4/5 -> Win+Shift+S

    public bool ShortcutLineNavigation { get; set; } = true; // Cmd+arrows -> Home/End, Ctrl+Home/End

    public bool ShortcutWordNavigation { get; set; } = true; // Option+arrows/Backspace -> Ctrl+arrows/Backspace

    /// <summary>
    /// Apply remapping to every keyboard, not just Apple ones. Off by default: Orchard only touches
    /// keys it can attribute to an Apple keyboard.
    /// </summary>
    public bool ApplyToAllKeyboards { get; set; }

    /// <summary>What the globe key driver should make globe do when it is installed (the driver's own value wins once it is).</summary>
    public FnKeyMapping GlobeKey { get; set; } = FnKeyMapping.LeftCtrl;

    public KeyboardSettings Clone() => (KeyboardSettings)MemberwiseClone();
}

public sealed class TrackpadSettings
{
    public GesturePreset Preset { get; set; } = GesturePreset.MacStyle;

    public TouchpadGestureConfig Gestures { get; set; } = GesturePresets.Get(GesturePreset.MacStyle);
}

public sealed class BatterySettings
{
    public bool LowBatteryNotification { get; set; } = true;

    public int LowBatteryPercent { get; set; } = 15;
}

public sealed class OrchardSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public bool StartWithWindows { get; set; } = true;

    /// <summary>
    /// "Also work in admin windows": Orchard starts through an elevated logon task (<see cref="ElevatedStartTask"/>)
    /// instead of the Run key. Only set after the task was registered.
    /// </summary>
    public bool StartAsAdmin { get; set; }

    public bool Paused { get; set; }

    /// <summary>
    /// "Check for updates automatically": every few hours ask GitHub for a newer Orchard release, download it, check its
    /// SHA-256 and install it (see Platform/Updater.cs and UpdateInstaller.cs). Never installs drivers.
    /// </summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// "Mica background": in light mode on Windows 11 the settings window lets the wallpaper tint through. Off by default,
    /// so the window is the same solid grey everywhere. Dark mode stays solid either way.
    /// </summary>
    public bool Mica { get; set; }

    public KeyboardSettings Keyboard { get; set; } = new();

    public TrackpadSettings Trackpad { get; set; } = new();

    public BatterySettings Battery { get; set; } = new();

    /// <summary>Repair values that are out of range after loading a hand-edited or older file.</summary>
    public OrchardSettings Normalize()
    {
        Keyboard ??= new KeyboardSettings();
        Trackpad ??= new TrackpadSettings();
        Trackpad.Gestures ??= GesturePresets.Get(Trackpad.Preset);
        Battery ??= new BatterySettings();
        Battery.LowBatteryPercent = Math.Clamp(Battery.LowBatteryPercent, 1, 50);
        if (!Enum.IsDefined(Keyboard.ModifierLayout))
        {
            Keyboard.ModifierLayout = ModifierLayout.SwapCommandControl;
        }

        if (!Enum.IsDefined(Keyboard.GlobeKey))
        {
            Keyboard.GlobeKey = FnKeyMapping.LeftCtrl;
        }

        if (!Enum.IsDefined(Keyboard.LockKey))
        {
            Keyboard.LockKey = LockKeyBehavior.Delete;
        }

        if (!Enum.IsDefined(Keyboard.TopRow))
        {
            Keyboard.TopRow = TopRowLayout.Auto;
        }

        Version = CurrentVersion;
        return this;
    }
}
