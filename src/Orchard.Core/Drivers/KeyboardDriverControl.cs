using System.Text;
using Orchard.Core.Settings;

namespace Orchard.Core.Drivers;

/// <summary>Whether the globe key driver (drivers/keyboard) is installed and running on the keyboard.</summary>
public enum KeyboardDriverStatus
{
    NotInstalled,

    /// <summary>Installed, but no connected keyboard runs on it (unplugged, on Bluetooth, or Windows picked its own driver).</summary>
    NotRunning,

    Running,
}

/// <summary>
/// The Keyboard tab's side of the globe key driver: status, finding the install and uninstall scripts, the
/// PowerShell that runs them elevated, and the elevated helper that writes <see cref="KeyboardDriverSettings.MappingValueName"/>.
/// The driver and its scripts are in drivers/keyboard; see docs/keyboard-driver.md.
/// </summary>
public static class KeyboardDriverControl
{
    public const string InstallScript = "Install-OrchardKeyboardDriver.ps1";
    public const string UninstallScript = "Uninstall-OrchardKeyboardDriver.ps1";

    /// <summary>Elevated helper: <c>Orchard.exe --set-globe-key LeftCtrl|F24|None</c>.</summary>
    public const string SetMappingSwitch = "--set-globe-key";

    /// <summary>Driver provider name in OrchardKeyboard.inf, as Windows reports it for a device running on the driver.</summary>
    public const string DriverProvider = "Orchard";

    /// <summary>Under HKLM: created when the driver's UMDF service is installed, removed by the uninstall script.</summary>
    public const string ServiceKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard";

    /// <summary>Choices on the Keyboard tab, in order.</summary>
    public static readonly IReadOnlyList<(FnKeyMapping Value, string Text)> MappingChoices =
    [
        (FnKeyMapping.LeftCtrl, "Ctrl"),
        (FnKeyMapping.F24, "Fn layer (F24)"),
        (FnKeyMapping.None, "Nothing"),
    ];

    public static KeyboardDriverStatus Evaluate(bool packageInstalled, bool runningOnKeyboard) =>
        runningOnKeyboard ? KeyboardDriverStatus.Running
        : packageInstalled ? KeyboardDriverStatus.NotRunning
        : KeyboardDriverStatus.NotInstalled;

    public static string Describe(KeyboardDriverStatus status, bool keyboardOnUsb) => status switch
    {
        KeyboardDriverStatus.Running => "Installed and running.",
        KeyboardDriverStatus.NotRunning => keyboardOnUsb
            ? "Installed, but the keyboard is not running on it. Windows may have picked its own driver for this USB port; install again."
            : "Installed, not running. Connect the Magic Keyboard with a USB-C cable, or over Bluetooth after a Bluetooth install.",
        _ => "Not installed.",
    };

    /// <summary>
    /// Where to look for drivers\keyboard: next to Orchard.exe (the release zip and the installed copy), then in
    /// each parent folder (a development build under src\Orchard\bin finds the repository's drivers\keyboard).
    /// </summary>
    public static IEnumerable<string> CandidateFolders(string exeDirectory, int maxParents = 6)
    {
        string? dir = exeDirectory.TrimEnd('\\', '/');
        for (int i = 0; i <= maxParents && !string.IsNullOrEmpty(dir); i++)
        {
            yield return dir + @"\drivers\keyboard";
            int slash = dir.LastIndexOfAny(['\\', '/']);
            dir = slash > 0 ? dir[..slash] : null;
        }
    }

    /// <summary>The first candidate folder that has both scripts, or null.</summary>
    public static string? FindScripts(string exeDirectory, Func<string, bool> fileExists) =>
        CandidateFolders(exeDirectory).FirstOrDefault(d => fileExists(d + @"\" + InstallScript) && fileExists(d + @"\" + UninstallScript));

    /// <summary>
    /// PowerShell run elevated in a visible window: run the script (the install asks for a key press on the
    /// keyboard), keep the window open on failure so the message can be read, and return the script's exit code.
    /// </summary>
    public static string ElevatedCommand(string scriptPath, string arguments)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$host.UI.RawUI.WindowTitle = 'Orchard globe key driver'");
        sb.AppendLine($"& \"$env:SystemRoot\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -ExecutionPolicy Bypass -File '{Escape(scriptPath)}' {arguments}".TrimEnd());
        sb.AppendLine("$code = $LASTEXITCODE");
        sb.AppendLine("if ($code -ne 0) { Write-Host ''; Write-Host 'Press Enter to close.'; [void][Console]::ReadLine() }");
        sb.AppendLine("exit $code");
        return sb.ToString();
    }

    /// <summary>Install arguments: the mapping to start with.</summary>
    public static string InstallArguments(FnKeyMapping mapping) => KeyboardDriverSettings.InstallArguments(mapping);

    /// <summary>Install arguments: the globe mapping and (driver 1.6.0.0) what the lock key does.</summary>
    public static string InstallArguments(FnKeyMapping mapping, LockKeyBehavior lockKey) => KeyboardDriverSettings.InstallArguments(mapping, lockKey);

    /// <summary>Elevated helper: <c>Orchard.exe --set-lock-key Delete|None</c> writes LockMapping (driver 1.6.0.0).</summary>
    public const string SetLockSwitch = "--set-lock-key";

    /// <summary>Elevated helper arguments for a lock key change.</summary>
    public static string SetLockArguments(LockKeyBehavior lockKey) => SetLockSwitch + " " + KeyboardDriverSettings.ToRegistryString(lockKey);

    /// <summary>The helper accepts only "Delete" and "None", so nothing else is ever written to the driver's key.</summary>
    public static bool TryParseLockArgument(string? argument, out LockKeyBehavior lockKey)
    {
        foreach (LockKeyBehavior value in new[] { LockKeyBehavior.Delete, LockKeyBehavior.Nothing })
        {
            if (string.Equals(argument, KeyboardDriverSettings.ToRegistryString(value), StringComparison.Ordinal))
            {
                lockKey = value;
                return true;
            }
        }

        lockKey = LockKeyBehavior.Delete;
        return false;
    }

    /// <summary>Elevated helper arguments for a mapping change.</summary>
    public static string SetMappingArguments(FnKeyMapping mapping) => SetMappingSwitch + " " + KeyboardDriverSettings.ToRegistryString(mapping);

    /// <summary>The helper accepts only the three exact names, so nothing else is ever written to the driver's key.</summary>
    public static bool TryParseMappingArgument(string? argument, out FnKeyMapping mapping)
    {
        foreach ((FnKeyMapping value, string _) in MappingChoices)
        {
            if (string.Equals(argument, KeyboardDriverSettings.ToRegistryString(value), StringComparison.Ordinal))
            {
                mapping = value;
                return true;
            }
        }

        mapping = FnKeyMapping.LeftCtrl;
        return false;
    }

    private static string Escape(string s) => s.Replace("'", "''", StringComparison.Ordinal);
}
