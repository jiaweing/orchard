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
internal sealed record KeyboardDriverInfo(KeyboardDriverStatus Status, bool KeyboardOnUsb, FnKeyMapping Mapping, string? ScriptsFolder, bool Supported, LockKeyBehavior LockKey = LockKeyBehavior.Delete);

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
        bool installed = false, running = false, onUsb = false;
        FnKeyMapping mapping = FnKeyMapping.LeftCtrl;
        LockKeyBehavior lockKey = LockKeyBehavior.Delete;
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
            }

            installed |= File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), KeyboardDriverSettings.StateFile));

            foreach (string hardwareId in KeyboardDriverSettings.HardwareIds)
            {
                foreach (uint node in PresentDevices(hardwareId))
                {
                    onUsb = true;
                    bool ours = string.Equals(CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverProvider), KeyboardDriverControl.DriverProvider, StringComparison.OrdinalIgnoreCase);
                    bool started = CfgMgr.CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == CfgMgr.CR_SUCCESS
                        && (status & CfgMgr.DN_STARTED) != 0 && problem == 0;
                    running |= ours && started;
                }
            }

            // After a Bluetooth install the driver runs on the keyboard's Bluetooth collection instead.
            foreach (string hardwareId in KeyboardDriverSettings.BluetoothHardwareIds)
            {
                foreach (uint node in PresentDevices(hardwareId))
                {
                    bool ours = string.Equals(CfgMgr.GetDevNodeString(node, CfgMgr.DEVPKEY_Device_DriverProvider), KeyboardDriverControl.DriverProvider, StringComparison.OrdinalIgnoreCase);
                    bool started = CfgMgr.CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == CfgMgr.CR_SUCCESS
                        && (status & CfgMgr.DN_STARTED) != 0 && problem == 0;
                    running |= ours && started;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Leave what was read so far.
        }

        return new KeyboardDriverInfo(KeyboardDriverControl.Evaluate(installed, running), onUsb, mapping, ScriptsFolder, Supported, lockKey);
    }

    public static Task<int> InstallAsync(FnKeyMapping mapping, LockKeyBehavior lockKey) =>
        Task.Run(() => RunScript(KeyboardDriverControl.InstallScript, KeyboardDriverControl.InstallArguments(mapping, lockKey)));

    public static Task<int> UninstallAsync() =>
        Task.Run(() => RunScript(KeyboardDriverControl.UninstallScript, string.Empty));

    /// <summary>Write the mapping through Orchard started elevated. 0 on success, -1 if declined, 3 if the driver is not installed.</summary>
    public static Task<int> SetMappingElevatedAsync(FnKeyMapping mapping) => RunHelperElevatedAsync(KeyboardDriverControl.SetMappingArguments(mapping));

    /// <summary>Write LockMapping (driver 1.6.0.0) through Orchard started elevated. Same codes as <see cref="SetMappingElevatedAsync"/>.</summary>
    public static Task<int> SetLockElevatedAsync(LockKeyBehavior lockKey) => RunHelperElevatedAsync(KeyboardDriverControl.SetLockArguments(lockKey));

    /// <summary>Runs in the elevated helper: set LockMapping, only if the driver's Parameters key exists.</summary>
    public static int ApplyLockFromArgument(string? argument)
    {
        if (!KeyboardDriverControl.TryParseLockArgument(argument, out LockKeyBehavior lockKey))
        {
            return 2;
        }

        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(KeyboardDriverSettings.ParametersKey, writable: true);
        if (key is null)
        {
            return 3;
        }

        key.SetValue(KeyboardDriverSettings.LockValueName, KeyboardDriverSettings.ToRegistryString(lockKey), RegistryValueKind.String);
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

    /// <summary>Runs in the elevated helper: set FnMapping, only if the driver's Parameters key exists. The driver picks it up on the next key press.</summary>
    public static int ApplyMappingFromArgument(string? argument)
    {
        if (!KeyboardDriverControl.TryParseMappingArgument(argument, out FnKeyMapping mapping))
        {
            return 2;
        }

        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(KeyboardDriverSettings.ParametersKey, writable: true);
        if (key is null)
        {
            return 3;
        }

        key.SetValue(KeyboardDriverSettings.MappingValueName, KeyboardDriverSettings.ToRegistryString(mapping), RegistryValueKind.String);
        return 0;
    }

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
