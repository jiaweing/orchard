using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orchard.Platform;

/// <summary>
/// Settings > General > Report a problem: the Orchard and Windows versions, the devices, the recent steps and the end
/// of the log, copied to the clipboard, then a blank new GitHub issue to paste them into. The report stays on this PC
/// until the person pastes it and submits the issue. The user folder shows as %USERPROFILE%; the log never has key
/// presses.
/// </summary>
internal static class ProblemReport
{
    public const string NewIssueUrl = "https://github.com/jiaweing/orchard/issues/new";

    internal const int MaxLogLines = 60;
    internal const int MaxLineLength = 200;

    /// <summary>The issue form: a heading for what happened and one for the pasted report. No diagnostics in the link.</summary>
    public static readonly string IssueUrl = NewIssueUrl + "?body=" + Uri.EscapeDataString(
        "### What happened\n\n<!-- What did you do, and what went wrong? -->\n\n\n### Report from Orchard\n\n<!-- Orchard copied it for you: paste it here with Ctrl+V. -->\n");

    /// <summary>Copy the report and open the blank issue. False, with nothing opened, when the clipboard is busy.</summary>
    public static bool CopyAndOpen(IEnumerable<string> devices)
    {
        AppLog.Step("Report a problem");
        string report = Text(AppLog.About, devices, AppLog.RecentSteps(), ReadLog(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!Copy(report))
        {
            return false;
        }

        Start(new ProcessStartInfo(IssueUrl) { UseShellExecute = true }, "open the new issue page");
        return true;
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
        Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true }, "show the log file");
    }

    /// <summary>The report to paste: versions, devices, recent steps and the last <see cref="MaxLogLines"/> log lines.</summary>
    public static string Text(string about, IEnumerable<string> devices, IReadOnlyList<string> steps, IReadOnlyList<string> logLines, string userProfile)
    {
        List<string> deviceList = [.. devices.Select(d => Clean(d, userProfile))];
        List<string> recent = [.. steps.Select(s => Clean(s, userProfile))];
        List<string> log = [.. logLines.Where(l => l.Trim().Length > 0).TakeLast(MaxLogLines).Select(l => Clean(l, userProfile))];

        var b = new StringBuilder();
        void Line(string text = "") => b.Append(text).Append('\n');

        Line("- " + Clean(about, userProfile));
        Line("- Devices: " + (deviceList.Count == 0 ? "none found" : string.Join("; ", deviceList)));
        Block("Recent steps", recent);
        Block("End of orchard.log", log);
        return b.ToString();

        void Block(string title, IReadOnlyList<string> lines)
        {
            Line();
            Line("#### " + title);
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

    /// <summary>Another app can hold the clipboard for a moment, so try a few times.</summary>
    private static bool Copy(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(60);
            }
        }

        return false;
    }

    /// <summary>The exception text can hold the whole command line, so only a fixed message and the error code are logged.</summary>
    private static void Start(ProcessStartInfo info, string what)
    {
        try
        {
            Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Write($"ERROR (report a problem) could not {what}, Windows error {ex.NativeErrorCode}, in {AppLog.About}");
        }
    }
}
