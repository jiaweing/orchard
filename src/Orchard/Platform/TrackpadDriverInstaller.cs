using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Orchard.Core.Drivers;

namespace Orchard.Platform;

/// <summary>
/// Runs the embedded trackpad driver scripts (drivers/trackpad) elevated. The driver itself
/// (vitoplantamura/MagicTrackpad2ForWindows, GPL-2.0) is never bundled: the script downloads the
/// pinned official release and checks its SHA-256 and signatures. This is the only part of Orchard
/// that uses the network, and only when the user presses "Install trackpad driver".
///
/// Tamper check: the scripts are written to the user's temp folder, then the elevated PowerShell copies
/// them into a new folder under %SystemRoot%\Temp (not writable by the user), checks the SHA-256 that
/// Orchard computed from its embedded copy, and only then runs them.
/// </summary>
internal static class TrackpadDriverInstaller
{
    public const string InstallScript = "Install-OrchardTrackpadDriver.ps1";
    public const string UninstallScript = "Uninstall-OrchardTrackpadDriver.ps1";
    public const string PinsFile = "driver-pins.json";

    private const int ErrorCancelled = 1223;

    public static bool IsWindows10 => Environment.OSVersion.Version.Build < 22000;

    public static Task<int> InstallAsync(bool allowWindows10SelfSigned) =>
        Task.Run(() => Run(InstallScript, allowWindows10SelfSigned ? "-AllowWindows10SelfSigned" : string.Empty));

    public static Task<int> UninstallAsync() => Task.Run(() => Run(UninstallScript, string.Empty));

    private static int Run(string script, string extraArgs)
    {
        string staging = Path.Combine(Path.GetTempPath(), "orchard-driver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var hashes = new Dictionary<string, string>();
            foreach (string name in new[] { InstallScript, UninstallScript, PinsFile })
            {
                byte[] bytes = ReadResource(name);
                File.WriteAllBytes(Path.Combine(staging, name), bytes);
                hashes[name] = Convert.ToHexString(SHA256.HashData(bytes));
            }

            string command = ElevatedScriptCommand.Build(staging, script, extraArgs, hashes);
            var psi = new ProcessStartInfo("powershell.exe")
            {
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)),
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal,
            };

            using Process? p = Process.Start(psi);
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
        finally
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (IOException)
            {
                // Temp folder; Windows cleans it eventually.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static byte[] ReadResource(string name)
    {
        using Stream s = typeof(TrackpadDriverInstaller).Assembly.GetManifestResourceStream("Orchard.Drivers.Trackpad." + name)
            ?? throw new FileNotFoundException("Embedded driver script missing: " + name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
