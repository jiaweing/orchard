using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Orchard.Core.Drivers;
using Orchard.Core.Settings;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>What the Keyboard tab shows about the globe key driver.</summary>
internal sealed record KeyboardDriverInfo(
    KeyboardDriverStatus Status,
    bool KeyboardOnUsb,
    FnKeyMapping Mapping,
    string? ScriptsFolder,
    bool Supported,
    LockKeyBehavior LockKey = LockKeyBehavior.Delete,
    ModifierLayout DriverModifierLayout = ModifierLayout.Native,
    IReadOnlyList<string>? Transports = null,
    bool DriverAppliesLayout = false,
    Version? InstalledVersion = null,
    Version? BundledVersion = null,
    bool SettingsMissing = false)
{
    /// <summary>An Orchard update brought a newer driver than the one installed: the Keyboard tab offers to reinstall.</summary>
    public bool NewerDriverAvailable => KeyboardDriverControl.NewerDriverAvailable(InstalledVersion, BundledVersion);
}

/// <summary>
/// The app side of the globe key driver in drivers/keyboard (owned by its own scripts): reads its status and
/// mapping, runs its install and uninstall scripts elevated, and writes the mapping through an elevated helper.
/// </summary>
internal static class KeyboardDriverClient
{
    /// <summary>Returned when the scripts are not next to Orchard.exe or in the repository.</summary>
    public const int ScriptsMissing = -2;

    private const int ErrorCancelled = 1223;

    /// <summary>
    /// Windows 11, and a prebuilt driver for this CPU in the scripts folder (prebuilt\x64, prebuilt\arm64). Without
    /// the folder this is just the Windows check; the install script makes the final call.
    /// </summary>
    public static bool Supported
    {
        get
        {
            if (Environment.OSVersion.Version.Build < 22000)
            {
                return false;
            }

            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => string.Empty,
            };
            return arch.Length > 0 && (ScriptsFolder is not { } folder || Directory.Exists(Path.Combine(folder, "prebuilt", arch)));
        }
    }

    public static string? ScriptsFolder =>
        KeyboardDriverControl.FindScripts(AppContext.BaseDirectory, File.Exists);

    public static KeyboardDriverInfo Read()
    {
        bool installed = false, running = false, onUsb = false, appliesLayout = false, settingsMissing = false;
        FnKeyMapping mapping = FnKeyMapping.LeftCtrl;
        LockKeyBehavior lockKey = LockKeyBehavior.Delete;
        ModifierLayout driverLayout = ModifierLayout.Native;
        IReadOnlyList<string>? transports = null;
        Version? installedVersion = null;
        try
        {
            using (RegistryKey? service = Registry.LocalMachine.OpenSubKey(KeyboardDriverControl.ServiceKey))
            {
                installed = service is not null;
            }

            using (RegistryKey? parameters = Registry.LocalMachine.OpenSubKey(KeyboardDriverSettings.ParametersKey))
            {
                mapping = KeyboardDriverSettings.Parse(parameters?.GetValue(KeyboardDriverSettings.MappingValueName));
                lockKey = KeyboardDriverSettings.ParseLock(parameters?.GetValue(KeyboardDriverSettings.LockValueName));
                driverLayout = KeyboardDriverSettings.ParseModifierLayout(parameters?.GetValue(KeyboardDriverSettings.ModifierLayoutValueName));
                settingsMissing = parameters?.GetValue(KeyboardDriverSettings.MappingValueName) is null;
            }

            string stateFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), KeyboardDriverSettings.StateFile);
            if (File.Exists(stateFile))
            {
                installed = true;
                transports = KeyboardDriverControl.ParseTransports(File.ReadAllText(stateFile));
            }

            foreach (string hardwareId in KeyboardDriverSettings.HardwareIds)
            {
                foreach (uint node in PresentDevices(hardwareId))
                {
                    onUsb = true;
                    bool ours = string.Equals(CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverProvider), KeyboardDriverControl.DriverProvider, StringComparison.OrdinalIgnoreCase);
                    bool started = CfgMgr.CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == CfgMgr.CR_SUCCESS
                        && (status & CfgMgr.DN_STARTED) != 0 && problem == 0;
                    running |= ours && started;
                    string? driverVersion = ours ? CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverVersion) : null;
                    appliesLayout |= ours && started && KeyboardDriverSettings.AppliesModifierLayout(driverVersion);
                    installedVersion = Oldest(installedVersion, driverVersion);
                }
            }

            // Over Bluetooth the driver runs on the keyboard's Bluetooth collection.
            foreach (string hardwareId in KeyboardDriverSettings.BluetoothHardwareIds)
            {
                foreach (uint node in PresentDevices(hardwareId))
                {
                    bool ours = string.Equals(CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverProvider), KeyboardDriverControl.DriverProvider, StringComparison.OrdinalIgnoreCase);
                    bool started = CfgMgr.CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == CfgMgr.CR_SUCCESS
                        && (status & CfgMgr.DN_STARTED) != 0 && problem == 0;
                    running |= ours && started;
                    string? driverVersion = ours ? CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverVersion) : null;
                    appliesLayout |= ours && started && KeyboardDriverSettings.AppliesModifierLayout(driverVersion);
                    installedVersion = Oldest(installedVersion, driverVersion);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Leave what was read so far.
        }

        string? scripts = ScriptsFolder;
        return new KeyboardDriverInfo(KeyboardDriverControl.Evaluate(installed, running), onUsb, mapping, scripts, Supported, lockKey, driverLayout, transports, appliesLayout, installedVersion, BundledVersion(scripts), installed && settingsMissing);
    }

    /// <summary>
    /// The ModifierLayout value the driver applies (driver 1.7.0.0), Native when the driver or the value is missing.
    /// The input hook reads this so it never swaps a second time what the driver already swapped.
    /// </summary>
    public static ModifierLayout ReadDriverModifierLayout()
    {
        try
        {
            using RegistryKey? parameters = Registry.LocalMachine.OpenSubKey(KeyboardDriverSettings.ParametersKey);
            return KeyboardDriverSettings.ParseModifierLayout(parameters?.GetValue(KeyboardDriverSettings.ModifierLayoutValueName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return ModifierLayout.Native;
        }
    }

    public static Task<int> InstallAsync(FnKeyMapping mapping, LockKeyBehavior lockKey, ModifierLayout layout) =>
        Task.Run(() => RunScript(KeyboardDriverControl.InstallScript, KeyboardDriverControl.InstallArguments(mapping, lockKey, layout)));

    public static Task<int> UninstallAsync() =>
        Task.Run(() => RunScript(KeyboardDriverControl.UninstallScript, string.Empty));

    /// <summary>Write the mapping through Orchard started elevated. 0 on success, -1 if declined, 3 if the driver is not installed.</summary>
    public static Task<int> SetMappingElevatedAsync(FnKeyMapping mapping) => RunHelperElevatedAsync(KeyboardDriverControl.SetMappingArguments(mapping));

    /// <summary>Write LockMapping (driver 1.6.0.0) through Orchard started elevated. Same codes as <see cref="SetMappingElevatedAsync"/>.</summary>
    public static Task<int> SetLockElevatedAsync(LockKeyBehavior lockKey) => RunHelperElevatedAsync(KeyboardDriverControl.SetLockArguments(lockKey));

    /// <summary>Write ModifierLayout (driver 1.7.0.0) through Orchard started elevated. Same codes as <see cref="SetMappingElevatedAsync"/>.</summary>
    public static Task<int> SetModifierLayoutElevatedAsync(ModifierLayout layout) => RunHelperElevatedAsync(KeyboardDriverControl.SetModifierLayoutArguments(layout));

    /// <summary>Write FnMapping, LockMapping and ModifierLayout through Orchard started elevated (one prompt). Same codes as <see cref="SetMappingElevatedAsync"/>.</summary>
    public static Task<int> RestoreSettingsElevatedAsync(FnKeyMapping mapping, LockKeyBehavior lockKey, ModifierLayout layout) =>
        RunHelperElevatedAsync(KeyboardDriverControl.RestoreSettingsArguments(mapping, lockKey, layout));

    /// <summary>Runs in the elevated helper: write all three driver settings (see <see cref="WriteParameter"/>). 2 for a bad argument.</summary>
    public static int ApplyRestoreFromArguments(string[] args, int switchIndex)
    {
        if (!KeyboardDriverControl.TryParseRestoreArguments(args, switchIndex, out FnKeyMapping mapping, out LockKeyBehavior lockKey, out ModifierLayout layout))
        {
            return 2;
        }

        int code = WriteParameter(KeyboardDriverSettings.MappingValueName, KeyboardDriverSettings.ToRegistryString(mapping));
        if (code == 0)
        {
            code = WriteParameter(KeyboardDriverSettings.LockValueName, KeyboardDriverSettings.ToRegistryString(lockKey));
        }

        if (code == 0)
        {
            code = WriteParameter(KeyboardDriverSettings.ModifierLayoutValueName, KeyboardDriverSettings.ToRegistryString(layout));
        }

        return code;
    }

    /// <summary>Runs in the elevated helper: set ModifierLayout (see <see cref="WriteParameter"/>). The driver applies it at once.</summary>
    public static int ApplyModifierLayoutFromArgument(string? argument) =>
        KeyboardDriverControl.TryParseModifierLayoutArgument(argument, out ModifierLayout layout)
            ? WriteParameter(KeyboardDriverSettings.ModifierLayoutValueName, KeyboardDriverSettings.ToRegistryString(layout))
            : 2;

    /// <summary>Runs in the elevated helper: set LockMapping (see <see cref="WriteParameter"/>).</summary>
    public static int ApplyLockFromArgument(string? argument) =>
        KeyboardDriverControl.TryParseLockArgument(argument, out LockKeyBehavior lockKey)
            ? WriteParameter(KeyboardDriverSettings.LockValueName, KeyboardDriverSettings.ToRegistryString(lockKey))
            : 2;

    /// <summary>
    /// One value under the driver's Parameters key: 0 when written, 3 when the driver is not installed (no service key).
    /// A missing Parameters key under an installed driver is created again: adding a driver package can recreate the
    /// service key without it (seen after the 7 December 2026 install). Driver 1.7.0.0 notices the new key within
    /// 2 seconds; older drivers when the keyboard next starts.
    /// </summary>
    private static int WriteParameter(string name, string value)
    {
        using RegistryKey? service = Registry.LocalMachine.OpenSubKey(KeyboardDriverControl.ServiceKey, writable: true);
        if (service is null)
        {
            return 3;
        }

        using RegistryKey parameters = service.CreateSubKey("Parameters", writable: true);
        parameters.SetValue(name, value, RegistryValueKind.String);
        return 0;
    }

    private static Task<int> RunHelperElevatedAsync(string arguments) => Task.Run(() =>
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = arguments,
                Verb = "runas",
                UseShellExecute = true,
            });
            if (p is null)
            {
                return 1;
            }

            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return DriverScriptResult.Cancelled;
        }
    });

    /// <summary>Runs in the elevated helper: set FnMapping (see <see cref="WriteParameter"/>). The driver picks it up at once.</summary>
    public static int ApplyMappingFromArgument(string? argument) =>
        KeyboardDriverControl.TryParseMappingArgument(argument, out FnKeyMapping mapping)
            ? WriteParameter(KeyboardDriverSettings.MappingValueName, KeyboardDriverSettings.ToRegistryString(mapping))
            : 2;

    private static int RunScript(string script, string arguments)
    {
        if (ScriptsFolder is not { } folder)
        {
            return ScriptsMissing;
        }

        string command = KeyboardDriverControl.ElevatedCommand(Path.Combine(folder, script), arguments);
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("powershell.exe")
            {
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)),
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = folder,
                WindowStyle = ProcessWindowStyle.Normal,
            });
            if (p is null)
            {
                return DriverScriptResult.Failure;
            }

            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return DriverScriptResult.Cancelled;
        }
    }

    // The oldest driver version among the keyboard's connections: one connection on an old driver is enough to offer a reinstall.
    private static Version? Oldest(Version? current, string? driverVersion) =>
        Version.TryParse(driverVersion?.Trim(), out Version? v) && (current is null || v < current) ? v : current;

    // The driver version in the scripts folder (prebuilt\package.json), which an Orchard update may have replaced.
    private static Version? BundledVersion(string? scriptsFolder)
    {
        if (scriptsFolder is null)
        {
            return null;
        }

        try
        {
            string package = Path.Combine(scriptsFolder, "prebuilt", "package.json");
            return File.Exists(package) ? KeyboardDriverControl.ParsePackageVersion(File.ReadAllText(package)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Present device nodes for a hardware ID such as USB\VID_05AC&PID_0320&MI_01 (instances listed under Enum).
    private static IEnumerable<uint> PresentDevices(string hardwareId)
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + hardwareId);
        foreach (string instance in key?.GetSubKeyNames() ?? [])
        {
            if (CfgMgr.CM_Locate_DevNodeW(out uint node, hardwareId + @"\" + instance, 0) == CfgMgr.CR_SUCCESS)
            {
                yield return node;
            }
        }
    }
}
