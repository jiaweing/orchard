using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Orchard.Core.Updates;

namespace Orchard.Platform;

/// <summary>A downloaded, checked and unpacked update that waits to be installed (ready.json).</summary>
internal sealed record ReadyUpdate(Version Version, string ExeSha256);

/// <summary>
/// Where an update lives on disk between download and install, %LOCALAPPDATA%\Orchard\updates:
/// <c>&lt;version&gt;\files</c> (the unpacked release), <c>ready.json</c> (the version that waits and the SHA-256 of
/// its exe), <c>installed.txt</c> (the version an update just put in place, for one notice) and <c>last-check.txt</c>.
/// Also the few file operations that never throw, shared by the download and the install.
/// </summary>
internal static class UpdateFiles
{
    private const string ReadyFileName = "ready.json";
    private const string InstalledMarkerName = "installed.txt";
    private const string LastCheckName = "last-check.txt";

    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string Root => Path.Combine(LocalAppData, "Orchard", "updates");

    /// <summary>When GitHub was last asked (kept across restarts), or null.</summary>
    public static DateTime? LastCheckUtc
    {
        get
        {
            try
            {
                string file = Path.Combine(Root, LastCheckName);
                return File.Exists(file) && DateTime.TryParse(File.ReadAllText(file).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime t)
                    ? t
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>The folder a version's zip is saved in; its unpacked files are in <see cref="StagedFolder"/>.</summary>
    public static string VersionFolder(Version v) => Path.Combine(Root, v.ToString(3));

    public static string StagedFolder(Version v) => Path.Combine(VersionFolder(v), "files");

    public static void WriteLastCheck()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, LastCheckName), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
    }

    /// <summary>The update that waits to be installed, or null (none, or a ready.json that cannot be read).</summary>
    public static ReadyUpdate? ReadReady()
    {
        try
        {
            string file = Path.Combine(Root, ReadyFileName);
            if (!File.Exists(file))
            {
                return null;
            }

            ReadyFile? ready = JsonSerializer.Deserialize<ReadyFile>(File.ReadAllText(file));
            return ready is not null && Version.TryParse(ready.Version, out Version? v) && Sha256Sums.IsHash(ready.ExeSha256 ?? string.Empty)
                ? new ReadyUpdate(ReleaseFeed.Normalize(v), ready.ExeSha256!.ToLowerInvariant())
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Record that <paramref name="version"/> is unpacked and checked, with the hash of its exe as it is now.</summary>
    public static void WriteReady(Version version)
    {
        var ready = new ReadyFile(version.ToString(3), HashFile(Path.Combine(StagedFolder(version), UpdatePackage.ExeName)));
        File.WriteAllText(Path.Combine(Root, ReadyFileName), JsonSerializer.Serialize(ready));
    }

    /// <summary>The unpacked exe is still the one that was checked after the download.</summary>
    public static bool StagedExeMatches(ReadyUpdate ready)
    {
        try
        {
            string exe = Path.Combine(StagedFolder(ready.Version), UpdatePackage.ExeName);
            return File.Exists(exe) && HashFile(exe) == ready.ExeSha256;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void ClearReady() => TryDelete(Path.Combine(Root, ReadyFileName));

    /// <summary>Forget a download: ready.json and the version's folder.</summary>
    public static void Discard(Version v)
    {
        ClearReady();
        TryDeleteFolder(VersionFolder(v));
    }

    /// <summary>Leave a note for the new version's first start: it shows "Orchard updated" once.</summary>
    public static void WriteInstalledMarker(Version version) =>
        File.WriteAllText(Path.Combine(Root, InstalledMarkerName), version.ToString(3));

    /// <summary>The version the note names, or null. The note is deleted.</summary>
    public static Version? TakeInstalledMarker()
    {
        try
        {
            string marker = Path.Combine(Root, InstalledMarkerName);
            if (!File.Exists(marker))
            {
                return null;
            }

            Version? version = Version.TryParse(File.ReadAllText(marker).Trim(), out Version? v) ? ReleaseFeed.Normalize(v) : null;

            // The notice still shows if the marker cannot be deleted now; CleanUp at the next start tries again.
            TryDelete(marker);
            return version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>SHA-256 of a file, lower-case hex.</summary>
    public static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public static void TryDeleteFolder(string path)
    {
        try
        {
            DeleteFolder(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static IEnumerable<string> SafeFolders(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetDirectories(dir) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private sealed record ReadyFile(string Version, string? ExeSha256);
}
