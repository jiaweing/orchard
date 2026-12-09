using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Orchard.Core.Updates;

namespace Orchard.Platform;

internal enum UpdateStage
{
    /// <summary>Not checked since Orchard started.</summary>
    Idle,
    Checking,
    Downloading,

    /// <summary>A newer version is downloaded, checked and unpacked; it installs when Orchard restarts.</summary>
    Ready,
    UpToDate,
    Failed,

    /// <summary>This copy does not run from the install folder, so it never updates itself.</summary>
    NotInstalledCopy,
}

/// <summary>
/// Updates an installed Orchard (%LOCALAPPDATA%\Programs\Orchard) in the background, with no installer, console or
/// administrator prompt:
/// <list type="number">
/// <item>Every <see cref="UpdatePolicy.CheckInterval"/> at most, ask the GitHub Releases API for jiaweing/orchard
/// (anonymous, read-only) whether a newer release exists (<see cref="ReleaseFeed"/>).</item>
/// <item>Download its zip for this CPU and its SHA256SUMS.txt from the release, and require the zip's SHA-256 to match
/// the checksum file and the digest GitHub reports for the upload. Unpack only the files the installer installs
/// (<see cref="UpdatePackage"/>) into %LOCALAPPDATA%\Orchard\updates, and check the new exe's version.</item>
/// <item>When nobody is using the PC (or the user picks "Restart to update", or at the next start), rename the
/// running exe aside, put the new one in its place, refresh the driver files, and start the new version.</item>
/// </list>
/// Drivers are never installed here: an update only replaces the driver's files next to Orchard.exe, and the
/// Keyboard tab offers the reinstall behind its usual prompt. Releases are not Authenticode-signed today, so the
/// checksums (and GitHub's build attestation, which people can check with "gh attestation verify") are the check.
/// </summary>
internal sealed class Updater : IDisposable
{
    private const string ReadyFileName = "ready.json";
    private const string InstalledMarkerName = "installed.txt";
    private const string LastCheckName = "last-check.txt";
    private const long MaxApiBytes = 4L * 1024 * 1024;
    private const long MaxSumsBytes = 64 * 1024;

    private readonly HttpClient http;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? error;
    private Version? downloading;

    public Updater()
    {
        http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true, // release downloads redirect to GitHub's storage host; HTTPS to HTTP is never followed
            MaxAutomaticRedirections = 5,
        })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Orchard-Updater", CurrentVersion.ToString(3)));
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/jiaweing/orchard)"));

        Stage = IsInstalledCopy ? UpdateStage.Idle : UpdateStage.NotInstalledCopy;
        if (Stage == UpdateStage.Idle && ReadReady() is { } ready && ready.Version > CurrentVersion)
        {
            Stage = UpdateStage.Ready;
            ReadyVersion = ready.Version;
        }
    }

    /// <summary>Raised on a background thread when <see cref="Stage"/> or <see cref="StatusText"/> changes.</summary>
    public event Action? Changed;

    public static Version CurrentVersion { get; } =
        ReleaseFeed.Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static bool IsInstalledCopy => UpdatePackage.IsInstalledCopy(Environment.ProcessPath, LocalAppData);

    /// <summary>The release zip for the build that is running (an x64 build on an Arm PC stays x64).</summary>
    public static string RuntimeId => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    public UpdateStage Stage { get; private set; }

    public Version? ReadyVersion { get; private set; }

    public string StatusText => Stage switch
    {
        UpdateStage.NotInstalledCopy => "This copy of Orchard does not run from its install folder, so it does not update itself. Install it with Orchard-Setup from the releases page to get updates.",
        UpdateStage.Checking => "Checking for updates…",
        UpdateStage.Downloading => $"Downloading Orchard {downloading?.ToString(3)}…",
        UpdateStage.Ready => $"Orchard {ReadyVersion?.ToString(3)} is downloaded and checked. It installs the next time you are away from the PC for a few minutes, or restart Orchard now.",
        UpdateStage.UpToDate => "Orchard is up to date." + LastCheckedText(),
        UpdateStage.Failed => $"Could not update: {error} Orchard tries again in a few hours.",
        _ => LastCheckUtc is null ? "Not checked yet." : "No update found." + LastCheckedText(),
    };

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string Root => Path.Combine(LocalAppData, "Orchard", "updates");

    private static DateTime? LastCheckUtc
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

    /// <summary>A check is due (throttled across restarts by %LOCALAPPDATA%\Orchard\updates\last-check.txt).</summary>
    public static bool CheckIsDue => UpdatePolicy.IsCheckDue(LastCheckUtc, DateTime.UtcNow);

    /// <summary>
    /// Look for a newer release and, if there is one, download, check and unpack it. Never throws: a failure is shown in
    /// <see cref="StatusText"/> and logged. Does nothing while another check runs or when this copy is not installed.
    /// </summary>
    public async Task CheckAsync()
    {
        if (Stage == UpdateStage.NotInstalledCopy || !await gate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            SetStage(UpdateStage.Checking);
            WriteLastCheck();
            string json = await GetTextAsync(ReleaseFeed.ReleasesApi, MaxApiBytes, api: true).ConfigureAwait(false);
            UpdateCandidate? candidate = ReleaseFeed.FindNewer(json, CurrentVersion, RuntimeId);
            if (candidate is null)
            {
                SetStage(UpdateStage.UpToDate);
                return;
            }

            if (ReadReady() is { } ready && ready.Version == candidate.Version && StagedExeMatches(ready))
            {
                ReadyVersion = ready.Version;
                SetStage(UpdateStage.Ready);
                return;
            }

            downloading = candidate.Version;
            SetStage(UpdateStage.Downloading);
            await DownloadAndStageAsync(candidate).ConfigureAwait(false);
            ReadyVersion = candidate.Version;
            AppLog.Write($"Update: Orchard {candidate.Version.ToString(3)} downloaded and checked ({candidate.ZipName}).");
            SetStage(UpdateStage.Ready);
        }
        catch (Exception ex)
        {
            // Everything ends here, even the unexpected: a background check must never stay "Checking" or take Orchard down.
            error = ex switch
            {
                UpdateException => ex.Message,
                HttpRequestException or TaskCanceledException => "GitHub could not be reached.",
                JsonException => "GitHub's list of releases could not be read.",
                _ => "the download could not be saved or unpacked.",
            };
            AppLog.Error("update check", ex);
            SetStage(UpdateStage.Failed);
        }
        finally
        {
            downloading = null;
            gate.Release();
        }
    }

    /// <summary>Install the downloaded update (see <see cref="TryInstallStaged"/>); on failure say so instead of retrying.</summary>
    public bool TryInstall()
    {
        if (Stage != UpdateStage.Ready)
        {
            return false;
        }

        if (TryInstallStaged(out _))
        {
            return true;
        }

        error = "the new Orchard.exe could not be put in place (see the log).";
        ReadyVersion = null;
        SetStage(UpdateStage.Failed);
        return false;
    }

    /// <summary>
    /// Put a downloaded, checked update in place of the running Orchard.exe (renamed aside: Windows lets a running exe be
    /// renamed, not deleted), refresh uninstall.ps1 and the driver files. The caller then exits and starts the new exe.
    /// False if there is nothing newer to install or it could not be put in place (the old files stay).
    /// </summary>
    public static bool TryInstallStaged(out Version? installed)
    {
        installed = null;
        if (!IsInstalledCopy || ReadReady() is not { } ready || ready.Version <= CurrentVersion)
        {
            return false;
        }

        string staged = StagedFolder(ready.Version);
        if (!StagedExeMatches(ready))
        {
            AppLog.Write($"Update: the downloaded Orchard {ready.Version.ToString(3)} no longer matches its checksum; discarded.");
            Discard(ready.Version);
            return false;
        }

        if (!InstallFiles(staged, Path.GetDirectoryName(Environment.ProcessPath!)!))
        {
            return false;
        }

        try
        {
            File.WriteAllText(Path.Combine(Root, InstalledMarkerName), ready.Version.ToString(3));
            File.Delete(Path.Combine(Root, ReadyFileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update marker", ex);
        }

        SetUninstallEntryVersion(ready.Version);
        AppLog.Write($"Update: installed Orchard {ready.Version.ToString(3)} over {CurrentVersion.ToString(3)}; restarting.");
        installed = ready.Version;
        return true;
    }

    /// <summary>
    /// Installed with Orchard-Setup: show the new version in Settings, Apps (the installer's uninstall entry). A copy
    /// installed with install.ps1 has no entry and none is made.
    /// </summary>
    private static void SetUninstallEntryVersion(Version version)
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UpdatePackage.UninstallKey, writable: true);
            if (key is null)
            {
                return;
            }

            key.SetValue("DisplayVersion", version.ToString(3), Microsoft.Win32.RegistryValueKind.String);
            key.SetValue("MajorVersion", version.Major, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("MinorVersion", version.Minor, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Error("update uninstall entry", ex);
        }
    }

    /// <summary>
    /// Copy an unpacked update (<paramref name="staged"/>) into the install folder: the exe first (the running one is
    /// renamed to Orchard.exe.old and put back if the new one cannot take its place), then uninstall.ps1 and the driver
    /// files. False if the exe could not be replaced; the install folder is then as it was.
    /// </summary>
    internal static bool InstallFiles(string staged, string dir)
    {
        string exe = Path.Combine(dir, UpdatePackage.ExeName);
        string incoming = exe + ".new";
        string aside = AsideName(dir);
        try
        {
            File.Copy(Path.Combine(staged, UpdatePackage.ExeName), incoming, overwrite: true);
            File.Move(exe, aside);
            try
            {
                File.Move(incoming, exe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MoveBack(aside, exe);
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update install", ex);
            TryDelete(incoming);
            return false;
        }

        // The exe is in place. The rest is best effort: an old uninstall script or driver folder still works.
        TryCopy(Path.Combine(staged, UpdatePackage.UninstallScript), Path.Combine(dir, UpdatePackage.UninstallScript));
        ReplaceDriverFiles(Path.Combine(staged, UpdatePackage.KeyboardDriverFolder), Path.Combine(dir, UpdatePackage.KeyboardDriverFolder));
        return true;
    }

    /// <summary>
    /// Start the new exe once this process is gone. It waits for this process (<see cref="AfterUpdateSwitch"/>), so it
    /// takes over the single-instance lock; started from an elevated copy it is elevated too, like the copy it replaces.
    /// </summary>
    public static void StartNewVersion(bool openSettings = false)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{(openSettings ? string.Empty : "--background ")}{AfterUpdateSwitch} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!,
            })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Error("update restart", ex);
        }
    }

    /// <summary><c>Orchard.exe --after-update PID</c>: wait for the copy that installed the update to exit, then start as usual.</summary>
    public const string AfterUpdateSwitch = "--after-update";

    public static void WaitForPreviousCopy(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(AfterUpdateSwitch, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
        {
            return;
        }

        try
        {
            using Process previous = Process.GetProcessById(pid);
            previous.WaitForExit(30_000);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// After an update, once at start: the version just installed (for the "Orchard updated" notice), or null. Also clears
    /// what the update left behind: the old exe, the old driver folder and downloads that are not newer than this version.
    /// </summary>
    public static Version? TakeInstalledNotice()
    {
        Version? notice = null;
        try
        {
            string marker = Path.Combine(Root, InstalledMarkerName);
            if (File.Exists(marker))
            {
                if (Version.TryParse(File.ReadAllText(marker).Trim(), out Version? v) && ReleaseFeed.Normalize(v) == CurrentVersion)
                {
                    notice = CurrentVersion;
                }

                File.Delete(marker);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        CleanUp();
        return notice;
    }

    public void Dispose()
    {
        http.Dispose();
        gate.Dispose();
    }

    private static string StagedFolder(Version v) => Path.Combine(Root, v.ToString(3), "files");

    private static string LastCheckedText() =>
        LastCheckUtc is { } t ? " Last checked " + t.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) + "." : string.Empty;

    private static void WriteLastCheck()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, LastCheckName), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
    }

    private void SetStage(UpdateStage stage)
    {
        Stage = stage;
        Changed?.Invoke();
    }

    private async Task DownloadAndStageAsync(UpdateCandidate c)
    {
        string sums = await GetTextAsync(c.SumsUrl, MaxSumsBytes, api: false).ConfigureAwait(false);
        string expected = Sha256Sums.Find(sums, c.ZipName)
            ?? throw new UpdateException($"the release's {ReleaseFeed.SumsAsset} does not list {c.ZipName}.");
        if (c.ZipDigest is { } digest && digest != expected)
        {
            throw new UpdateException($"the checksum in {ReleaseFeed.SumsAsset} and GitHub's checksum for {c.ZipName} differ.");
        }

        string folder = Path.Combine(Root, c.Version.ToString(3));
        Directory.CreateDirectory(folder);
        string zipPath = Path.Combine(folder, c.ZipName);
        string actual = await DownloadAsync(c.ZipUrl, zipPath).ConfigureAwait(false);
        if (actual != expected)
        {
            TryDelete(zipPath);
            throw new UpdateException($"the downloaded {c.ZipName} does not match its published SHA-256, so it was deleted.");
        }

        string files = StagedFolder(c.Version);
        DeleteFolder(files);
        Directory.CreateDirectory(files);
        try
        {
            Unpack(zipPath, files);
        }
        finally
        {
            TryDelete(zipPath);
        }

        string exe = Path.Combine(files, UpdatePackage.ExeName);
        if (!File.Exists(exe))
        {
            throw new UpdateException($"{c.ZipName} has no {UpdatePackage.ExeName}.");
        }

        if (!Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out Version? exeVersion) || ReleaseFeed.Normalize(exeVersion) != c.Version)
        {
            throw new UpdateException($"the {UpdatePackage.ExeName} in {c.ZipName} is not version {c.Version.ToString(3)}.");
        }

        var ready = new ReadyFile(c.Version.ToString(3), HashFile(exe));
        File.WriteAllText(Path.Combine(Root, ReadyFileName), JsonSerializer.Serialize(ready));
    }

    private static void Unpack(string zipPath, string target)
    {
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!UpdatePackage.IsWanted(entry.FullName))
            {
                continue;
            }

            if (entry.Length > UpdatePolicy.MaxEntryBytes || !UpdatePackage.TryGetTargetPath(target, entry.FullName, out string path))
            {
                throw new UpdateException($"the zip has an unexpected entry ({entry.FullName}).");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    private async Task<string> GetTextAsync(Uri url, long maxBytes, bool api)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (api)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException(response.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "GitHub is limiting requests from this network for now."
                : $"GitHub answered {(int)response.StatusCode}.");
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new UpdateException("GitHub sent an unexpectedly large answer.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // Saves the download and returns its SHA-256 (lower-case hex), hashed while it arrives.
    private async Task<string> DownloadAsync(Uri url, string path)
    {
        string part = path + ".part";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException($"the download answered {(int)response.StatusCode}.");
        }

        if (response.Content.Headers.ContentLength > UpdatePolicy.MaxZipBytes)
        {
            throw new UpdateException("the download is larger than an Orchard release can be.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (Stream body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] chunk = new byte[81920];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > UpdatePolicy.MaxZipBytes)
                    {
                        throw new UpdateException("the download is larger than an Orchard release can be.");
                    }

                    hash.AppendData(chunk, 0, read);
                    await file.WriteAsync(chunk.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }

            File.Move(part, path, overwrite: true);
        }
        catch
        {
            TryDelete(part);
            throw;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool StagedExeMatches(ReadyInfo ready)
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

    private static ReadyInfo? ReadReady()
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
                ? new ReadyInfo(ReleaseFeed.Normalize(v), ready.ExeSha256!.ToLowerInvariant())
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // The driver's files (scripts, INF, unsigned DLL) next to Orchard.exe. Swapped as a folder; if the folder is in use,
    // its files are overwritten instead.
    private static void ReplaceDriverFiles(string source, string target)
    {
        if (!File.Exists(Path.Combine(source, Core.Drivers.KeyboardDriverControl.InstallScript)))
        {
            return;
        }

        string fresh = target + ".new";
        string retired = target + ".old";
        try
        {
            DeleteFolder(fresh);
            DeleteFolder(retired);
            CopyFolder(source, fresh);
            if (Directory.Exists(target))
            {
                Directory.Move(target, retired);
            }

            Directory.Move(fresh, target);
            DeleteFolder(retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update driver files", ex);
            try
            {
                if (!Directory.Exists(target) && Directory.Exists(retired))
                {
                    Directory.Move(retired, target);
                }

                CopyFolder(source, target);
                DeleteFolder(fresh);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("update driver files (copy)", again);
            }
        }
    }

    private static void CleanUp()
    {
        if (!IsInstalledCopy)
        {
            return;
        }

        string dir = Path.GetDirectoryName(Environment.ProcessPath!)!;
        foreach (string old in SafeFiles(dir, UpdatePackage.ExeName + "*.old").Append(Path.Combine(dir, UpdatePackage.ExeName + ".new")))
        {
            TryDelete(old);
        }

        string driver = Path.Combine(dir, UpdatePackage.KeyboardDriverFolder);
        TryDeleteFolder(driver + ".old");
        TryDeleteFolder(driver + ".new");

        // Downloads for this version or older are done with. Keep a newer one that is ready.
        foreach (string folder in SafeFolders(Root))
        {
            if (Version.TryParse(Path.GetFileName(folder), out Version? v) && ReleaseFeed.Normalize(v) <= CurrentVersion)
            {
                TryDeleteFolder(folder);
            }
        }

        if (ReadReady() is { } ready && ready.Version <= CurrentVersion)
        {
            TryDelete(Path.Combine(Root, ReadyFileName));
        }
    }

    private static void Discard(Version v)
    {
        TryDelete(Path.Combine(Root, ReadyFileName));
        TryDeleteFolder(Path.Combine(Root, v.ToString(3)));
    }

    // Orchard.exe.old, or Orchard.exe.2.old if an older copy is still running from Orchard.exe.old.
    private static string AsideName(string dir)
    {
        for (int i = 1; ; i++)
        {
            string name = Path.Combine(dir, i == 1 ? UpdatePackage.ExeName + ".old" : $"{UpdatePackage.ExeName}.{i}.old");
            if (!File.Exists(name) || TryDelete(name))
            {
                return name;
            }
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFolders(string dir)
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

    private static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string sub in Directory.GetDirectories(source))
        {
            CopyFolder(sub, Path.Combine(target, Path.GetFileName(sub)));
        }
    }

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            DeleteFolder(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryDelete(string path)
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

    // The new exe could not be put in place: give the old one its name back.
    private static void MoveBack(string aside, string exe)
    {
        try
        {
            File.Move(aside, exe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update rollback", ex);
        }
    }

    private static void TryCopy(string from, string to)
    {
        try
        {
            if (File.Exists(from))
            {
                File.Copy(from, to, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update copy", ex);
        }
    }

    private sealed record ReadyFile(string Version, string? ExeSha256);

    private sealed record ReadyInfo(Version Version, string ExeSha256);

    private sealed class UpdateException(string message) : Exception(message);
}
