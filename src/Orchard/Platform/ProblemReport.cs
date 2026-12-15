using System.Diagnostics;
using System.Text;

namespace Orchard.Platform;

/// <summary>
/// Settings > General > Report a problem: a new GitHub issue filled in with the Orchard and Windows versions, the
/// devices, the recent steps and the end of the log. It opens in the browser, so the person reads all of it before
/// anything is sent. The user folder shows as %USERPROFILE%; the log never has key presses.
/// </summary>
internal static class ProblemReport
{
    public const string NewIssueUrl = "https://github.com/jiaweing/orchard/issues/new";

    /// <summary>Longer links fail on GitHub and in some browsers, so the oldest log lines are left out first.</summary>
    public const int MaxUrlLength = 7000;

    internal const int MaxLogLines = 60;
    internal const int MaxLineLength = 200;

    /// <summary>Open the filled-in issue in the browser.</summary>
    public static void Open(IEnumerable<string> devices)
    {
        AppLog.Step("Report a problem");
        string url = Url(AppLog.About, devices, AppLog.RecentSteps(), ReadLog(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Show orchard.log in File Explorer, or its folder if nothing has been logged yet.</summary>
    public static void ShowLogFile()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        string args = File.Exists(AppLog.FilePath) ? $"/select,\"{AppLog.FilePath}\"" : $"\"{AppLog.Folder}\"";
        Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }

    /// <summary>The new-issue link, at most <see cref="MaxUrlLength"/> long while there are log lines or steps to drop.</summary>
    public static string Url(string about, IEnumerable<string> devices, IReadOnlyList<string> steps, IReadOnlyList<string> logLines, string userProfile)
    {
        List<string> deviceList = [.. devices.Select(d => Clean(d, userProfile))];
        List<string> recent = [.. steps.Select(s => Clean(s, userProfile))];
        List<string> log = [.. logLines.Where(l => l.Trim().Length > 0).TakeLast(MaxLogLines).Select(l => Clean(l, userProfile))];
        while (true)
        {
            string url = NewIssueUrl + "?body=" + Uri.EscapeDataString(Body(about, deviceList, recent, log));
            if (url.Length <= MaxUrlLength || (log.Count == 0 && recent.Count == 0))
            {
                return url;
            }

            if (log.Count > 0)
            {
                log.RemoveAt(0);
            }
            else
            {
                recent.RemoveAt(0);
            }
        }
    }

    internal static string Body(string about, IReadOnlyList<string> devices, IReadOnlyList<string> steps, IReadOnlyList<string> log)
    {
        var b = new StringBuilder();
        void Line(string text = "") => b.Append(text).Append('\n');

        Line("### What happened");
        Line();
        Line("<!-- What did you do, and what went wrong? -->");
        Line();
        Line();
        Line("### Setup");
        Line();
        Line("- " + about);
        Line("- Devices: " + (devices.Count == 0 ? "none found" : string.Join("; ", devices)));
        Block("Recent steps", steps);
        Block("End of orchard.log", log);
        return b.ToString();

        void Block(string title, IReadOnlyList<string> lines)
        {
            Line();
            Line("### " + title);
            Line();
            if (lines.Count == 0)
            {
                Line("None.");
                return;
            }

            Line("```text");
            foreach (string l in lines)
            {
                Line(l);
            }

            Line("```");
        }
    }

    /// <summary>One line for the report: the user folder hidden, no code fence that could end the block early, not too long.</summary>
    internal static string Clean(string line, string userProfile)
    {
        string text = line.TrimEnd();
        if (userProfile.Length > 0)
        {
            text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        text = text.Replace("```", "'''", StringComparison.Ordinal);
        return text.Length <= MaxLineLength ? text : text[..(MaxLineLength - 3)] + "...";
    }

    /// <summary>Every line of orchard.log, read while Orchard may still be writing it. Empty when there is none.</summary>
    internal static IReadOnlyList<string> ReadLog()
    {
        try
        {
            using var stream = new FileStream(AppLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Start(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Error("report a problem", ex);
        }
    }
}
