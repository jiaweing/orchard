using Orchard.Core.Settings;

namespace Orchard.Core.Drivers;

/// <summary>What the Orchard keyboard driver turns the Magic Keyboard's Fn/globe key into.</summary>
public enum FnKeyMapping
{
    /// <summary>The driver's default: globe acts as Left Ctrl.</summary>
    LeftCtrl,

    /// <summary>Globe reports F24, so Orchard's "treat F24 as Fn" layer (<c>TreatF24AsFn</c>) applies.</summary>
    F24,

    /// <summary>Reports pass through unchanged (globe does nothing, as with Windows' own driver).</summary>
    None,
}

/// <summary>
/// Interface to Orchard's own keyboard driver (drivers/keyboard, UMDF 2): where its setting lives and how
/// it reads it. <see cref="Parse(object?)"/> mirrors FnRemapParseMode/FnRemapModeFromNumber in
/// drivers/keyboard/src/FnRemap.c, so Orchard and the driver agree on every value. Writing the value
/// needs administrator rights; the driver applies a change to the next key report, no restart needed.
/// </summary>
public static class KeyboardDriverSettings
{
    /// <summary>Under HKLM. Created by Install-OrchardKeyboardDriver.ps1, removed by the uninstall script.</summary>
    public const string ParametersKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters";

    /// <summary>REG_SZ "LeftCtrl" | "F24" | "None" (REG_DWORD 0 | 1 | 2 is also accepted).</summary>
    public const string MappingValueName = "FnMapping";

    /// <summary>Install state (certificate thumbprint, Driver Store name, confirmed flag), under %ProgramData%.</summary>
    public const string StateFile = @"Orchard\keyboard-driver\state.json";

    /// <summary>USB interfaces the driver package binds to (keep in step with OrchardKeyboard.inf).</summary>
    public static readonly IReadOnlyList<string> HardwareIds = [@"USB\VID_05AC&PID_0320&MI_01"];

    /// <summary>
    /// The Bluetooth keyboard collection the driver binds to after an install with <c>-Transport Bluetooth</c>
    /// (driver 1.5.0.0; keep in step with OrchardKeyboard.inf). One transport per install.
    /// </summary>
    public static readonly IReadOnlyList<string> BluetoothHardwareIds = [@"HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01"];

    /// <summary>Reads a registry value the way the driver does. Unknown or missing values mean LeftCtrl.</summary>
    public static FnKeyMapping Parse(object? value) => value switch
    {
        int n => FromNumber(unchecked((uint)n)),
        uint n => FromNumber(n),
        long n => FromNumber(unchecked((uint)n)),
        string s => ParseText(s),
        _ => FnKeyMapping.LeftCtrl,
    };

    public static string ToRegistryString(FnKeyMapping mapping) => mapping switch
    {
        FnKeyMapping.F24 => "F24",
        FnKeyMapping.None => "None",
        _ => "LeftCtrl",
    };

    /// <summary>The <c>-FnMapping</c> argument for Install-OrchardKeyboardDriver.ps1.</summary>
    public static string InstallArguments(FnKeyMapping mapping) => "-FnMapping " + ToRegistryString(mapping);

    /// <summary>
    /// Driver 1.6.0.0: what the lock key (Consumer 0x019E) becomes. REG_SZ "Delete" | "None" (REG_DWORD 0 | 1 is also
    /// accepted); missing or unknown means Delete. Same key as <see cref="MappingValueName"/>.
    /// </summary>
    public const string LockValueName = "LockMapping";

    /// <summary>The <c>-FnMapping</c> and <c>-LockMapping</c> arguments for Install-OrchardKeyboardDriver.ps1.</summary>
    public static string InstallArguments(FnKeyMapping mapping, LockKeyBehavior lockKey) =>
        InstallArguments(mapping) + " -LockMapping " + ToRegistryString(lockKey);

    public static string ToRegistryString(LockKeyBehavior lockKey) => lockKey == LockKeyBehavior.Nothing ? "None" : "Delete";

    /// <summary>
    /// Reads LockMapping the way the driver does (FnRemapParseLockMode / FnRemapLockModeFromNumber in
    /// drivers/keyboard/src/FnRemap.c): "None", "Off", "Nothing" or 1 mean nothing; anything else, or no value, Delete.
    /// </summary>
    public static LockKeyBehavior ParseLock(object? value) => value switch
    {
        int n => n == 1 ? LockKeyBehavior.Nothing : LockKeyBehavior.Delete,
        uint n => n == 1 ? LockKeyBehavior.Nothing : LockKeyBehavior.Delete,
        long n => unchecked((uint)n) == 1 ? LockKeyBehavior.Nothing : LockKeyBehavior.Delete,
        string s => ParseLockText(s),
        _ => LockKeyBehavior.Delete,
    };

    private static LockKeyBehavior ParseLockText(string text)
    {
        if (text.Length > 30)
        {
            return LockKeyBehavior.Delete;
        }

        string t = text.Trim(' ', '\t');
        return t.Equals("None", StringComparison.OrdinalIgnoreCase) || t.Equals("Off", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Nothing", StringComparison.OrdinalIgnoreCase) || t == "1"
            ? LockKeyBehavior.Nothing
            : LockKeyBehavior.Delete;
    }

    private static FnKeyMapping FromNumber(uint n) => n switch
    {
        1 => FnKeyMapping.F24,
        2 => FnKeyMapping.None,
        _ => FnKeyMapping.LeftCtrl,
    };

    private static FnKeyMapping ParseText(string text)
    {
        // The driver reads at most 30 characters (a 64-byte buffer with room for the terminator) and trims
        // spaces and tabs; anything longer is not a mapping name.
        if (text.Length > 30)
        {
            return FnKeyMapping.LeftCtrl;
        }

        string t = text.Trim(' ', '\t');
        if (t.Equals("F24", StringComparison.OrdinalIgnoreCase) || t == "1")
        {
            return FnKeyMapping.F24;
        }

        if (t.Equals("None", StringComparison.OrdinalIgnoreCase) || t.Equals("Off", StringComparison.OrdinalIgnoreCase) || t == "2")
        {
            return FnKeyMapping.None;
        }

        return FnKeyMapping.LeftCtrl;
    }
}

/// <summary>Exit codes of drivers/keyboard/Install-OrchardKeyboardDriver.ps1 and Uninstall-OrchardKeyboardDriver.ps1.</summary>
public static class KeyboardDriverScriptResult
{
    public const int Ok = 0;
    public const int Failure = 1;
    public const int HashMismatch = 2;
    public const int SigningFailed = 3;
    public const int Conflict = 4;
    public const int Unsupported = 5;
    public const int NeedsAdmin = 6;
    public const int KeyboardNotOnUsb = 8;
    public const int DriverDidNotStart = 9;
    public const int NotConfirmed = 10;
    public const int KeyStuck = 11;

    public static string Describe(int code, bool uninstall = false) => code switch
    {
        Ok => uninstall
            ? "Keyboard driver removed. The Magic Keyboard uses Windows' own driver."
            : "Keyboard driver installed and confirmed from the keyboard.",
        Failure => uninstall
            ? "Some parts of the keyboard driver could not be removed. See the log in %ProgramData%\\Orchard\\keyboard-driver\\logs."
            : "The keyboard driver install failed and was undone. See the log in %ProgramData%\\Orchard\\keyboard-driver\\logs.",
        HashMismatch => "The driver file did not match its recorded SHA-256. Nothing was installed.",
        SigningFailed => "Signing the driver on this PC failed. Nothing was installed.",
        Conflict => "Another keyboard driver or filter is bound to the Magic Keyboard. Remove it first.",
        Unsupported => "The keyboard driver needs Windows 11 on an x64 PC.",
        NeedsAdmin => "Administrator rights are needed.",
        KeyboardNotOnUsb => "Connect the Magic Keyboard with a USB-C data cable first. For Bluetooth, run the install script with -Transport Bluetooth (see docs/keyboard-driver.md).",
        DriverDidNotStart => "Windows did not start the keyboard on the new driver, so it was undone. The log has Windows' reason.",
        NotConfirmed => "The install was not confirmed from the keyboard in time, so it was undone.",
        KeyStuck => "Left Ctrl stayed held after globe was released, so the driver was removed at once and the stuck keys were released. See the log in %ProgramData%\\Orchard\\keyboard-driver\\logs.",
        DriverScriptResult.Cancelled => "Cancelled.",
        _ => $"The script failed (exit code {code}).",
    };
}
