using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using Orchard.Platform;

namespace Orchard.Tests;

/// <summary>
/// #96: Orchard runs for weeks, so it follows a time zone that changes meanwhile, and orchard.log is in UTC. The test really
/// changes the zone Windows is set to, so it only runs on the CI machine.
/// </summary>
[Collection("AppLog.Folder")]
public sealed class TimeZoneTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "orchard-zone-test-" + Guid.NewGuid().ToString("N"));
    private readonly string oldFolder = AppLog.Folder;

    public TimeZoneTests() => AppLog.Folder = folder;

    public void Dispose()
    {
        AppLog.Folder = oldFolder;
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void NeverCheckedSaysNothing() => Assert.Equal(string.Empty, Updater.LastCheckedText(null));

    [CiFact]
    public void FollowsTheZoneWhileRunningAndLogsInUtc()
    {
        var checkedAt = new DateTime(2026, 12, 22, 18, 30, 0, DateTimeKind.Utc);
        string before = TzUtil("/g");
        using var heard = new AutoResetEvent(false);
        void OnTimeChanged(object? sender, EventArgs e) => heard.Set();
        SystemEvents.TimeChanged += OnTimeChanged;
        try
        {
            TzUtil("/s", "Tokyo Standard Time");
            Assert.True(heard.WaitOne(TimeSpan.FromSeconds(20)), "Windows did not say that the time zone changed");
            Assert.Equal(" Last checked 23 Dec, 03:30.", Updater.LastCheckedText(checkedAt));
            AssertLogsInUtc("in Tokyo");

            TzUtil("/s", "Pacific Standard Time");
            Assert.True(heard.WaitOne(TimeSpan.FromSeconds(20)), "Windows did not say that the time zone changed again");
            Assert.Equal(" Last checked 22 Dec, 10:30.", Updater.LastCheckedText(checkedAt));
            AssertLogsInUtc("in Seattle");
        }
        finally
        {
            SystemEvents.TimeChanged -= OnTimeChanged;
            TzUtil("/s", before);
            TimeZoneInfo.ClearCachedData();
        }
    }

    private static void AssertLogsInUtc(string what)
    {
        AppLog.Write(what);
        AppLog.Step(what);

        string line = File.ReadAllLines(AppLog.FilePath).Single(l => l.EndsWith("  " + what, StringComparison.Ordinal));
        DateTime logged = DateTime.ParseExact(
            line[..^(what.Length + 2)], "yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Assert.InRange(DateTime.UtcNow - logged, TimeSpan.FromSeconds(-1), TimeSpan.FromMinutes(1));

        string step = AppLog.RecentSteps().Single(s => s.EndsWith(" " + what, StringComparison.Ordinal));
        string now = DateTime.UtcNow.ToString("HH:mm", CultureInfo.InvariantCulture);
        string justBefore = DateTime.UtcNow.AddMinutes(-1).ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Contains(step[..5], new[] { now, justBefore });
        Assert.Equal('Z', step[8]);
    }

    private static string TzUtil(params string[] args)
    {
        var info = new ProcessStartInfo("tzutil.exe") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using Process p = Process.Start(info)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return output;
    }
}

/// <summary>A test that changes a Windows setting: skipped on a PC somebody uses.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class CiFactAttribute : FactAttribute
{
    public CiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Skip = "Changes the time zone of the PC, so it only runs on CI.";
        }
    }
}
