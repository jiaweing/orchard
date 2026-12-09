namespace Orchard.Core.Updates;

/// <summary>When Orchard checks for, and installs, an update. The rules only: the app supplies the clock and idle time.</summary>
public static class UpdatePolicy
{
    /// <summary>At most one check per this interval, kept across restarts (GitHub allows 60 anonymous API calls an hour).</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    /// <summary>The first check after Orchard starts waits this long, so it never competes with sign-in.</summary>
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(2);

    /// <summary>A downloaded update installs by itself once nobody has touched the keyboard or mouse for this long.</summary>
    public static readonly TimeSpan IdleBeforeRestart = TimeSpan.FromMinutes(5);

    /// <summary>Largest zip Orchard downloads (a release zip is about 65 MB).</summary>
    public const long MaxZipBytes = 400L * 1024 * 1024;

    /// <summary>Largest file Orchard unpacks from the zip.</summary>
    public const long MaxEntryBytes = 300L * 1024 * 1024;

    /// <summary>
    /// Whether a check is due. Never checked, or the last check is <see cref="CheckInterval"/> old. A last check in the
    /// future (the clock was moved back) also counts as due, so a wrong clock cannot stop updates for good.
    /// </summary>
    public static bool IsCheckDue(DateTime? lastCheckUtc, DateTime nowUtc) =>
        lastCheckUtc is not { } last || nowUtc - last >= CheckInterval || last - nowUtc > TimeSpan.FromHours(1);

    /// <summary>Install a downloaded update now, without asking: nobody is using the PC and no settings window is open.</summary>
    public static bool CanRestartQuietly(TimeSpan idle, bool settingsWindowOpen) =>
        !settingsWindowOpen && idle >= IdleBeforeRestart;
}
