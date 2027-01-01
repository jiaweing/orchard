using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Orchard.Core.Drivers;

namespace Orchard.Platform;

internal static class OpenMagicMouseCompanion
{
    private const string InstallScript = "Install-OrchardOpenMagicMouse.ps1";

    public static bool IsInstalled => File.Exists(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenMagicMouse", "OpenMagicMouse.exe"));

    public static Task<int> InstallAsync(bool adoptExisting) => Task.Run(() => Install(adoptExisting));

    private static int Install(bool adoptExisting)
    {
        using Stream resource = typeof(OpenMagicMouseCompanion).Assembly
            .GetManifestResourceStream("Orchard.Drivers.OpenMagicMouse." + InstallScript)
            ?? throw new FileNotFoundException("The embedded OpenMagicMouse installer is missing.");
        using var content = new MemoryStream();
        resource.CopyTo(content);
        byte[] script = content.ToArray();
        using var staging = new TemporaryDirectory();
        File.WriteAllBytes(Path.Combine(staging.Path, InstallScript), script);
        var hashes = new Dictionary<string, string> { [InstallScript] = Convert.ToHexString(SHA256.HashData(script)) };
        string args = adoptExisting ? "-AdoptExisting" : "-InstallAppleDriver";
        string command = ElevatedScriptCommand.Build(staging.Path, InstallScript, args, hashes);

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo("powershell.exe")
            {
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(command)),
                Verb = "runas",
                UseShellExecute = true,
            });
            if (process is null)
            {
                return DriverScriptResult.Failure;
            }

            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return DriverScriptResult.Cancelled;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("orchard-openmagicmouse-").FullName;

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The temporary directory can be cleaned up by Windows.
            }
        }
    }
}
