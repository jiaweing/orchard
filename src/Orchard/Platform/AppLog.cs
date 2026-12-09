using System.Globalization;

namespace Orchard.Platform;

/// <summary>
/// A small error log for the tray app: %LOCALAPPDATA%\Orchard\logs\orchard.log, at most about 1 MB (the
/// older half is kept as orchard.old.log). It records start-up checks and exceptions that Orchard caught
/// instead of crashing. Never key presses or report contents.
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    /// <summary>Settable for tests only, so they never write to the real log.</summary>
    public static string Folder { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orchard", "logs");

    public static string FilePath => Path.Combine(Folder, "orchard.log");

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
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }

    public static void Error(string where, Exception ex) => Write($"ERROR ({where}): {ex}");
}
