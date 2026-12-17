namespace Orchard.Core.Settings;

/// <summary>
/// The settings file as it is on disk: there or not, last write time and size. Orchard keeps the stamp of the file it
/// last loaded or saved and reads the file again when the stamp changes. After a Windows reset the old AppData can be
/// copied back after Orchard has already started on defaults; without this Orchard kept the defaults until the next
/// start (#76).
/// </summary>
public readonly record struct SettingsFileStamp(bool Exists, DateTime LastWriteUtc, long Length)
{
    public static SettingsFileStamp Missing => default;

    public static SettingsFileStamp Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new SettingsFileStamp(true, file.LastWriteTimeUtc, file.Length) : Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Missing;
        }
    }

    /// <summary>
    /// Read the file again: it is there and is not the copy Orchard last loaded or saved. A file that disappears is
    /// ignored (Orchard keeps the settings it has).
    /// </summary>
    public static bool ShouldReload(SettingsFileStamp known, SettingsFileStamp now) => now.Exists && now != known;
}
