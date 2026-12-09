namespace Orchard.Core.Updates;

/// <summary>
/// What an update takes from a release zip and puts in the install folder: the same files install.ps1 copies
/// (Orchard.exe, uninstall.ps1 and the globe key driver's files in drivers\keyboard). Driver files are only copied:
/// a driver is installed or updated only from the Keyboard tab, after the user agrees.
/// </summary>
public static class UpdatePackage
{
    public const string ExeName = "Orchard.exe";

    public const string UninstallScript = "uninstall.ps1";

    /// <summary>Relative to the install folder (and to the zip root).</summary>
    public static readonly string KeyboardDriverFolder = Path.Combine("drivers", "keyboard");

    /// <summary>Whether a zip entry is one the update installs. Entry names use '/' (or '\' from older zip tools).</summary>
    public static bool IsWanted(string entryName)
    {
        string name = entryName.Replace('\\', '/');
        return name == ExeName || name == UninstallScript ||
               (name.StartsWith("drivers/keyboard/", StringComparison.Ordinal) && !name.EndsWith('/'));
    }

    /// <summary>
    /// Where a zip entry goes under <paramref name="root"/>, or false if it would land outside it ("..", a rooted path,
    /// a drive letter or an alternate data stream).
    /// </summary>
    public static bool TryGetTargetPath(string root, string entryName, out string path)
    {
        path = string.Empty;
        string name = entryName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (name.Length == 0 || Path.IsPathRooted(name) || name.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(fullRoot, name));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || full.Length == fullRoot.Length)
        {
            return false;
        }

        path = full;
        return true;
    }

    /// <summary>
    /// The per-user install folder install.ps1 uses (%LOCALAPPDATA%\Programs\Orchard). Only a copy running from there
    /// updates itself: a copy run from a download or a build folder is left alone.
    /// </summary>
    public static string InstallFolder(string localAppData) => Path.Combine(localAppData, "Programs", "Orchard");

    public static bool IsInstalledCopy(string? processPath, string localAppData) =>
        processPath is not null &&
        string.Equals(Path.GetFullPath(processPath), Path.GetFullPath(Path.Combine(InstallFolder(localAppData), ExeName)), StringComparison.OrdinalIgnoreCase);
}
