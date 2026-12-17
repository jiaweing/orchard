using System.Text;
using System.Text.Json;
using Orchard.Core.Settings;

namespace Orchard.Core.Drivers;

/// <summary>Whether the globe key driver (drivers/keyboard) is installed and running on the keyboard.</summary>
public enum KeyboardDriverStatus
{
    NotInstalled,

    /// <summary>Installed, but no connected keyboard runs on it (unplugged, or Windows picked its own driver).</summary>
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

    /// <summary>Transport names in the install state file (state.json "transports").</summary>
    public const string TransportUsb = "Usb";
    public const string TransportBluetooth = "Bluetooth";

    /// <summary>
    /// The status line. <paramref name="transports"/> is what the install state file says was confirmed (see
    /// <see cref="ParseTransports"/>); null when unknown, e.g. an install from before Orchard 0.3.8.
    /// </summary>
    public static string Describe(KeyboardDriverStatus status, bool keyboardOnUsb, IReadOnlyCollection<string>? transports = null)
    {
        string? only = OnlyTransport(transports);
        string onlyText = only is null ? string.Empty
            : only == TransportUsb ? " Set up for the USB-C cable only; install again over Bluetooth to add it."
            : " Set up for Bluetooth only; install again with the cable plugged in to add it.";
        return status switch
        {
            KeyboardDriverStatus.Running => (transports is { Count: > 1 } ? "Installed and running, on the cable and over Bluetooth." : "Installed and running.") + onlyText,
            KeyboardDriverStatus.NotRunning => keyboardOnUsb
                ? "Installed, but the keyboard is not running on it. Windows may have picked its own driver for this USB port; install again."
                : "Installed, not running. Connect the Magic Keyboard with a USB-C cable or over Bluetooth." + onlyText,
            _ => "Not installed.",
        };
    }

    /// <summary>
    /// The driver version in the scripts folder's prebuilt\package.json ("driverVer": "12/08/2026,1.7.0.0"), which an
    /// Orchard update may have replaced with a newer one. Null if missing or unreadable.
    /// </summary>
    public static Version? ParsePackageVersion(string? packageJson)
    {
        if (string.IsNullOrWhiteSpace(packageJson))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(packageJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("driverVer", out JsonElement value) || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string text = value.GetString() ?? string.Empty;
            int comma = text.LastIndexOf(',');
            return Version.TryParse(text[(comma + 1)..].Trim(), out Version? v) ? v : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The installed driver is older than the one in Orchard's folder (after an update): the Keyboard tab offers to
    /// reinstall. Never installed by itself: installing a driver always goes through the Keyboard tab and its prompt.
    /// </summary>
    public static bool NewerDriverAvailable(Version? installed, Version? bundled) =>
        installed is not null && bundled is not null && bundled > installed;

    private static string? OnlyTransport(IReadOnlyCollection<string>? transports) =>
        transports is { Count: 1 } && (transports.Contains(TransportUsb) || transports.Contains(TransportBluetooth)) ? transports.First() : null;

    /// <summary>
    /// The connections a confirmed install covers, from the install state file (%ProgramData%\Orchard\keyboard-driver\state.json):
    /// "Usb", "Bluetooth" or both. Null when the file has no such list (installs before Orchard 0.3.8), is not confirmed, or does not parse.
    /// </summary>
    public static IReadOnlyList<string>? ParseTransports(string? stateJson)
    {
        if (string.IsNullOrWhiteSpace(stateJson))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(stateJson);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("confirmed", out JsonElement confirmed) || confirmed.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("transports", out JsonElement list))
            {
                return null;
            }

            var result = new List<string>();
            IEnumerable<JsonElement> items = list.ValueKind switch
            {
                JsonValueKind.Array => list.EnumerateArray(),
                JsonValueKind.String => [list], // PowerShell 5.1 writes a one-item array as a plain string
                _ => [],
            };
            foreach (JsonElement item in items)
            {
                string? name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                string? known = string.Equals(name, TransportUsb, StringComparison.OrdinalIgnoreCase) ? TransportUsb
                    : string.Equals(name, TransportBluetooth, StringComparison.OrdinalIgnoreCase) ? TransportBluetooth
                    : null;
                if (known is not null && !result.Contains(known))
                {
                    result.Add(known);
                }
            }

            return result.Count > 0 ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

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

    /// <summary>Install arguments: the globe mapping, the lock key and (driver 1.7.0.0) the modifier layout the driver applies.</summary>
    public static string InstallArguments(FnKeyMapping mapping, LockKeyBehavior lockKey, ModifierLayout layout) =>
        KeyboardDriverSettings.InstallArguments(mapping, lockKey, layout);

    /// <summary>Elevated helper: <c>Orchard.exe --set-modifier-layout Native|SwapCommandOption|SwapCommandControl</c> writes ModifierLayout (driver 1.7.0.0).</summary>
    public const string SetModifierLayoutSwitch = "--set-modifier-layout";

    /// <summary>Elevated helper arguments for a modifier layout change.</summary>
    public static string SetModifierLayoutArguments(ModifierLayout layout) => SetModifierLayoutSwitch + " " + KeyboardDriverSettings.ToRegistryString(layout);

    /// <summary>The helper accepts only the three exact names, so nothing else is ever written to the driver's key.</summary>
    public static bool TryParseModifierLayoutArgument(string? argument, out ModifierLayout layout)
    {
        foreach (ModifierLayout value in new[] { ModifierLayout.Native, ModifierLayout.SwapCommandOption, ModifierLayout.SwapCommandControl })
        {
            if (string.Equals(argument, KeyboardDriverSettings.ToRegistryString(value), StringComparison.Ordinal))
            {
                layout = value;
                return true;
            }
        }

        layout = ModifierLayout.Native;
        return false;
    }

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

    /// <summary>
    /// Elevated helper: <c>Orchard.exe --restore-globe-driver-settings LeftCtrl Delete SwapCommandOption</c> writes FnMapping,
    /// LockMapping and ModifierLayout in one go, with one administrator prompt. For a driver whose settings are gone
    /// (a Windows reset keeps the driver but not its settings, #76).
    /// </summary>
    public const string RestoreSettingsSwitch = "--restore-globe-driver-settings";

    /// <summary>Elevated helper arguments to write all three driver settings at once.</summary>
    public static string RestoreSettingsArguments(FnKeyMapping mapping, LockKeyBehavior lockKey, ModifierLayout layout) =>
        $"{RestoreSettingsSwitch} {KeyboardDriverSettings.ToRegistryString(mapping)} {KeyboardDriverSettings.ToRegistryString(lockKey)} {KeyboardDriverSettings.ToRegistryString(layout)}";

    /// <summary>The three values after <see cref="RestoreSettingsSwitch"/>; each must be one of its exact names.</summary>
    public static bool TryParseRestoreArguments(IReadOnlyList<string> args, int switchIndex, out FnKeyMapping mapping, out LockKeyBehavior lockKey, out ModifierLayout layout)
    {
        string? At(int offset) => switchIndex + offset < args.Count ? args[switchIndex + offset] : null;
        bool ok = TryParseMappingArgument(At(1), out mapping);
        ok &= TryParseLockArgument(At(2), out lockKey);
        ok &= TryParseModifierLayoutArgument(At(3), out layout);
        return ok;
    }

    /// <summary>
    /// Offer to write Orchard's settings back into the driver: the driver is installed, a keyboard runs on it, and its
    /// FnMapping value is gone. The install script and every helper always write FnMapping, so a missing value means
    /// the settings were lost (a Windows reset), never that someone chose to leave them out.
    /// </summary>
    public static bool ShouldOfferRestore(KeyboardDriverStatus status, bool settingsMissing) =>
        status == KeyboardDriverStatus.Running && settingsMissing;

    private static string Escape(string s) => s.Replace("'", "''", StringComparison.Ordinal);
}
