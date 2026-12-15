using Orchard.Platform;

namespace Orchard.Tests;

/// <summary>Settings > General > Report a problem (issue #59): what the filled-in GitHub issue holds, and that its link stays short enough.</summary>
public class ProblemReportTests
{
    private const string About = "Orchard 0.5.8, Windows 11 24H2 (build 26100.2605, x64)";
    private const string Profile = @"C:\Users\alex";

    [Fact]
    public void BodyHasVersionsDevicesStepsAndLog()
    {
        string body = Body(ProblemReport.Url(About, ["Magic Keyboard (USB, 029C)"], ["10:00:01 Settings page Keyboard"], ["2026-12-15 10:00:02.000  ERROR (WPF) boom"], Profile));

        Assert.StartsWith(ProblemReport.NewIssueUrl + "?body=", ProblemReport.Url(About, [], [], [], Profile));
        Assert.Contains("- " + About, body);
        Assert.Contains("- Devices: Magic Keyboard (USB, 029C)", body);
        Assert.Contains("10:00:01 Settings page Keyboard", body);
        Assert.Contains("ERROR (WPF) boom", body);
        Assert.Contains("### What happened", body);
    }

    [Fact]
    public void EmptyPartsSayNone()
    {
        string body = Body(ProblemReport.Url(About, [], [], [], Profile));

        Assert.Contains("- Devices: none found", body);
        Assert.Contains("### Recent steps\n\nNone.", body);
        Assert.Contains("### End of orchard.log\n\nNone.", body);
    }

    [Fact]
    public void LongLogKeepsTheNewestLinesWithinTheLinkLimit()
    {
        string[] log = [.. Enumerable.Range(1, 500).Select(i => $"line {i:D3} " + new string('x', 150))];

        string url = ProblemReport.Url(About, ["Magic Trackpad (Bluetooth, 0265)"], ["10:00:00 Started"], log, Profile);
        string body = Body(url);

        Assert.True(url.Length <= ProblemReport.MaxUrlLength, $"link is {url.Length} long");
        Assert.Contains("line 500 ", body);
        Assert.DoesNotContain("line 001 ", body);
        Assert.DoesNotContain("line 440 ", body); // only the last 60 lines are considered at all
    }

    [Fact]
    public void UserFolderIsHiddenAndFencesCannotBreakTheBlock()
    {
        string body = Body(ProblemReport.Url(About, [], [], [@"   at Orchard.Foo() in c:\users\ALEX\AppData\Local\Orchard\x.cs", "```bad```"], Profile));

        Assert.DoesNotContain("alex", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"%USERPROFILE%\AppData\Local\Orchard\x.cs", body);
        Assert.Contains("'''bad'''", body);
        Assert.Equal(2, body.Split("```").Length - 1); // only the log block's own two fences
    }

    [Fact]
    public void VeryLongLinesAreCut()
    {
        string cleaned = ProblemReport.Clean(new string('y', 1000), Profile);

        Assert.Equal(ProblemReport.MaxLineLength, cleaned.Length);
        Assert.EndsWith("...", cleaned);
    }

    [Fact]
    public void ErrorLineCarriesVersionWindowsAndRecentSteps()
    {
        string line = AppLog.FormatError("WPF", new InvalidOperationException("boom"), About, ["10:00:01 Settings page General", "10:00:02 Pause Orchard: on"]);

        Assert.StartsWith($"ERROR (WPF) in {About}. Recent steps: 10:00:01 Settings page General; 10:00:02 Pause Orchard: on", line);
        Assert.Contains("System.InvalidOperationException: boom", line);
        Assert.Contains("Recent steps: none", AppLog.FormatError("x", new InvalidOperationException(), About, []));
    }

    [Fact]
    public void AboutNamesOrchardAndWindows()
    {
        Assert.Matches(@"^Orchard \d+\.\d+\.\d+, Windows (10|11|Server)( \S+)? \(build \d+(\.\d+)?, \w+\)$", AppLog.About);
    }

    [Fact]
    public void OnlyTheLastStepsAreKept()
    {
        for (int i = 0; i < AppLog.MaxSteps + 10; i++)
        {
            AppLog.Step("test step " + i);
        }

        // Other tests may add steps at the same time, so only the count and the newest of ours are checked.
        IReadOnlyList<string> steps = AppLog.RecentSteps();
        Assert.Equal(AppLog.MaxSteps, steps.Count);
        Assert.Contains(steps, s => s.EndsWith(" test step " + (AppLog.MaxSteps + 9), StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.EndsWith(" test step 0", StringComparison.Ordinal));
    }

    private static string Body(string url) => Uri.UnescapeDataString(url[(url.IndexOf("?body=", StringComparison.Ordinal) + 6)..]);
}
