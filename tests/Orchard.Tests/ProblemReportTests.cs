using Orchard.Platform;

namespace Orchard.Tests;

/// <summary>Settings > General > Report a problem (issue #59): what the copied report holds, and that the issue link carries none of it.</summary>
public class ProblemReportTests
{
    private const string About = "Orchard 0.5.8, Windows 11 24H2 (build 26100.2605, x64)";
    private const string Profile = @"C:\Users\alex";

    [Fact]
    public void ReportHasVersionsDevicesStepsAndLog()
    {
        string text = ProblemReport.Text(About, ["Magic Keyboard (USB, 029C)"], ["10:00:01 Settings page Keyboard"], ["2026-12-15 10:00:02.000  ERROR (WPF) boom"], Profile);

        Assert.StartsWith("- " + About + "\n", text);
        Assert.Contains("- Devices: Magic Keyboard (USB, 029C)", text);
        Assert.Contains("10:00:01 Settings page Keyboard", text);
        Assert.Contains("ERROR (WPF) boom", text);
    }

    [Fact]
    public void IssueLinkCarriesNoDiagnostics()
    {
        string body = Uri.UnescapeDataString(ProblemReport.IssueUrl[(ProblemReport.IssueUrl.IndexOf("?body=", StringComparison.Ordinal) + 6)..]);

        Assert.StartsWith(ProblemReport.NewIssueUrl + "?body=", ProblemReport.IssueUrl);
        Assert.Contains("### What happened", body);
        Assert.Contains("### Report from Orchard", body);
        Assert.DoesNotContain("Orchard 0.", body);
        Assert.DoesNotContain("Devices", body);
        Assert.True(ProblemReport.IssueUrl.Length < 400, $"link is {ProblemReport.IssueUrl.Length} long");
    }

    [Fact]
    public void EmptyPartsSayNone()
    {
        string text = ProblemReport.Text(About, [], [], [], Profile);

        Assert.Contains("- Devices: none found", text);
        Assert.Contains("#### Recent steps\n\nNone.", text);
        Assert.Contains("#### End of orchard.log\n\nNone.", text);
    }

    [Fact]
    public void LongLogKeepsOnlyTheNewestLines()
    {
        string[] log = [.. Enumerable.Range(1, 500).Select(i => $"line {i:D3} " + new string('x', 150))];

        string text = ProblemReport.Text(About, ["Magic Trackpad (Bluetooth, 0265)"], ["10:00:00 Started"], log, Profile);

        Assert.Contains("line 500 ", text);
        Assert.Contains("line 441 ", text);
        Assert.DoesNotContain("line 440 ", text);
        Assert.DoesNotContain("line 001 ", text);
    }

    [Fact]
    public void UserFolderIsHiddenAndFencesCannotBreakTheBlock()
    {
        string text = ProblemReport.Text(About, [], [], [@"   at Orchard.Foo() in c:\users\ALEX\AppData\Local\Orchard\x.cs", "```bad```"], Profile);

        Assert.DoesNotContain("alex", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"%USERPROFILE%\AppData\Local\Orchard\x.cs", text);
        Assert.Contains("'''bad'''", text);
        Assert.Equal(2, text.Split("```").Length - 1); // only the log block's own two fences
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
}
