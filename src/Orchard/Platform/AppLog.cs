using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Orchard.Platform;

/// <summary>
/// A small error log for the tray app: %LOCALAPPDATA%\Orchard\logs\orchard.log, at most about 1 MB (the
/// older half is kept as orchard.old.log). It records start-up checks and exceptions that Orchard caught
/// instead of crashing. Each error carries the Orchard version, the Windows build and the last few steps
/// (pages opened, settings changed, buttons clicked, devices found), so a report can be traced quickly.
/// Never key presses or report contents. Times are UTC, marked with a Z, so a log reads the same wherever the PC is.
/// </summary>
internal static class AppLog
{
    /// <summary>How many recent steps are kept, in memory only.</summary>
    internal const int MaxSteps = 15;

    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();
    private static readonly Queue<string> Steps = new();
    private static readonly Lazy<string> AboutText = new(() => $"Orchard {AppVersion}, {WindowsText()}");

    /// <summary>Settable for tests only, so they never write to the real log.</summary>
    public static string Folder { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orchard", "logs");

    public static string FilePath => Path.Combine(Folder, "orchard.log");

    public static string AppVersion => typeof(AppLog).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>For example "Orchard 0.5.8, Windows 11 24H2 (build 26100.2605, x64)".</summary>
    public static string About => AboutText.Value;

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes)
                {
                    File.Move(FilePath, Path.Combine(Folder, "orchard.old.log"), overwrite: true);
                }

                File.AppendAllText(
                    FilePath,
                    DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }

    /// <summary>Remember one thing the app did, such as a page opened or a setting changed. Kept in memory, never written on its own.</summary>
    public static void Step(string what)
    {
        lock (Gate)
        {
            Steps.Enqueue(DateTime.UtcNow.ToString("HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " " + what);
            while (Steps.Count > MaxSteps)
            {
                Steps.Dequeue();
            }
        }
    }

    /// <summary>The last <see cref="MaxSteps"/> steps, oldest first.</summary>
    public static IReadOnlyList<string> RecentSteps()
    {
        lock (Gate)
        {
            return Steps.ToArray();
        }
    }

    public static void Error(string where, Exception ex) => Write(FormatError(where, ex, About, RecentSteps()));

    internal static string FormatError(string where, Exception ex, string about, IReadOnlyList<string> steps)
    {
        string recent = steps.Count == 0 ? "none" : string.Join("; ", steps);
        return $"ERROR ({where}) in {about}. Recent steps: {recent}{Environment.NewLine}{ex}";
    }

    /// <summary>"Windows 11 24H2 (build 26100.2605, x64)", from the registry, with the plain OS version as a fallback.</summary>
    private static string WindowsText()
    {
        string build = Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
        string release = string.Empty;
        string full = build;
        bool server = false;
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("CurrentBuild") is string current && current.Length > 0)
            {
                build = current;
                full = current;
            }

            if (key?.GetValue("UBR") is int ubr)
            {
                full = build + "." + ubr.ToString(CultureInfo.InvariantCulture);
            }

            if (key?.GetValue("DisplayVersion") is string display)
            {
                release = display;
            }

            server = key?.GetValue("InstallationType") is string type && type.Equals("Server", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            // Keep the plain OS version.
        }

        bool eleven = int.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 22000;
        string name = server ? "Windows Server" : eleven ? "Windows 11" : "Windows 10";
        string arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        return $"{name}{(release.Length > 0 ? " " + release : string.Empty)} (build {full}, {arch})";
    }
}
