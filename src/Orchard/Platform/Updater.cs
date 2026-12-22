using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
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
/// (<see cref="UpdatePackage"/>) into %LOCALAPPDATA%\Orchard\updates, and check the new exe's version
/// (<see cref="UpdateDownloader"/>).</item>
/// <item>Show a small "Restart to update" prompt. When the user picks it, when nobody is using the PC, or at the next
/// start, rename the running exe aside, put the new one in its place, refresh the driver files, and start the new
/// version (<see cref="UpdateInstaller"/>).</item>
/// </list>
/// Drivers are never installed here: an update only replaces the driver's files next to Orchard.exe, and the
/// Keyboard tab offers the reinstall behind its usual prompt. Releases are not Authenticode-signed today, so the
/// checksums (and GitHub's build attestation, which people can check with "gh attestation verify") are the check.
/// This class is the state the tray and the About page show; the files are in <see cref="UpdateFiles"/>.
/// </summary>
internal sealed class Updater : IDisposable
{
    private readonly UpdateDownloader downloader = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? error;
    private Version? downloading;

    public Updater()
    {
        Stage = IsInstalledCopy ? UpdateStage.Idle : UpdateStage.NotInstalledCopy;
        if (Stage == UpdateStage.Idle && UpdateFiles.ReadReady() is { } ready && ready.Version > CurrentVersion && UpdateFiles.StagedExeMatches(ready))
        {
            Stage = UpdateStage.Ready;
            ReadyVersion = ready.Version;
        }
    }

    /// <summary>Raised on a background thread when <see cref="Stage"/> or <see cref="StatusText"/> changes.</summary>
    public event Action? Changed;

    public static Version CurrentVersion { get; } =
        ReleaseFeed.Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static bool IsInstalledCopy => UpdatePackage.IsInstalledCopy(Environment.ProcessPath, UpdateFiles.LocalAppData);

    /// <summary>The release zip for the build that is running (an x64 build on an Arm PC stays x64).</summary>
    public static string RuntimeId => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    /// <summary>A check is due (throttled across restarts by %LOCALAPPDATA%\Orchard\updates\last-check.txt).</summary>
    public static bool CheckIsDue => UpdatePolicy.IsCheckDue(UpdateFiles.LastCheckUtc, DateTime.UtcNow);

    public UpdateStage Stage { get; private set; }

    public Version? ReadyVersion { get; private set; }

    public string StatusText => Stage switch
    {
        UpdateStage.NotInstalledCopy => "This copy of Orchard does not run from its install folder, so it does not update itself. Install it with Orchard-Setup from orchard.jiaweing.com to get updates.",
        UpdateStage.Checking => "Checking for updates…",
        UpdateStage.Downloading => $"Downloading Orchard {downloading?.ToString(3)}…",
        UpdateStage.Ready => $"Orchard {ReadyVersion?.ToString(3)} is downloaded and checked. It installs the next time you are away from the PC for a few minutes, or restart Orchard now.",
        UpdateStage.UpToDate => "Orchard is up to date." + LastCheckedText(UpdateFiles.LastCheckUtc),
        UpdateStage.Failed => $"Could not update: {error} Orchard tries again in a few hours.",
        _ => UpdateFiles.LastCheckUtc is null ? "Not checked yet." : "No update found." + LastCheckedText(UpdateFiles.LastCheckUtc),
    };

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
            UpdateFiles.WriteLastCheck();
            string json = await downloader.GetReleasesAsync().ConfigureAwait(false);
            UpdateCandidate? candidate = ReleaseFeed.FindNewer(json, CurrentVersion, RuntimeId);
            if (candidate is null)
            {
                SetStage(UpdateStage.UpToDate);
                return;
            }

            if (UpdateFiles.ReadReady() is { } ready && ready.Version == candidate.Version && UpdateFiles.StagedExeMatches(ready))
            {
                ReadyVersion = ready.Version;
                SetStage(UpdateStage.Ready);
                return;
            }

            downloading = candidate.Version;
            SetStage(UpdateStage.Downloading);
            await downloader.StageAsync(candidate).ConfigureAwait(false);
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

    /// <summary>
    /// Install the downloaded update (see <see cref="UpdateInstaller.TryInstallStaged"/>); on failure say so instead of
    /// retrying. True: the caller exits and starts the new version.
    /// </summary>
    public bool TryInstall()
    {
        if (Stage != UpdateStage.Ready)
        {
            return false;
        }

        if (UpdateInstaller.TryInstallStaged(out _))
        {
            return true;
        }

        error = "the new Orchard.exe could not be put in place (see the log).";
        ReadyVersion = null;
        SetStage(UpdateStage.Failed);
        return false;
    }

    public void Dispose()
    {
        downloader.Dispose();
        gate.Dispose();
    }

    /// <summary>
    /// " Last checked 23 Dec, 03:30.", in the PC's time zone as it is now. .NET reads the zone once and keeps it for as long
    /// as the app runs, and Orchard runs for weeks, so it is read again here.
    /// </summary>
    internal static string LastCheckedText(DateTime? utc)
    {
        if (utc is not { } t)
        {
            return string.Empty;
        }

        TimeZoneInfo.ClearCachedData();
        return " Last checked " + t.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) + ".";
    }

    private void SetStage(UpdateStage stage)
    {
        Stage = stage;
        Changed?.Invoke();
    }
}
