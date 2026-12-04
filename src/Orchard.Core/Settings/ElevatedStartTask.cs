using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Orchard.Core.Settings;

/// <summary>
/// "Also work in admin windows": a Task Scheduler logon task that starts Orchard with highest privileges, used in
/// place of the normal Run key autostart. Windows only lets an elevated app's keyboard hook and SendInput reach
/// windows that run as administrator. This class builds the task XML and the schtasks.exe arguments; registering
/// and deleting need administrator rights, starting the task does not.
/// </summary>
public static partial class ElevatedStartTask
{
    public const string TaskName = "Orchard start as administrator";

    /// <summary>What the task passes to Orchard.exe: start in the tray without opening the settings window.</summary>
    public const string StartArguments = "--background";

    /// <summary>Switch for the elevated helper: <c>Orchard.exe --set-elevated-start on|off SID</c>.</summary>
    public const string HelperSwitch = "--set-elevated-start";

    private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Task XML: logon trigger and principal for one user, highest privileges, no time limit, normal priority.</summary>
    public static string BuildXml(string exePath, string userSid)
    {
        if (string.IsNullOrWhiteSpace(exePath) || exePath.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("Not a usable program path.", nameof(exePath));
        }

        if (!IsSid(userSid))
        {
            throw new ArgumentException("Not a user SID.", nameof(userSid));
        }

        var sb = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, Encoding = Encoding.Unicode, OmitXmlDeclaration = true };
        using (var w = XmlWriter.Create(sb, settings))
        {
            w.WriteStartElement("Task", TaskNamespace);
            w.WriteAttributeString("version", "1.2");

            w.WriteStartElement("RegistrationInfo", TaskNamespace);
            w.WriteElementString("Author", TaskNamespace, "Orchard");
            w.WriteElementString("Description", TaskNamespace, "Starts Orchard as administrator when you sign in, so its key remapping also works in apps that run as administrator. Turn it off in Orchard: Devices, Also work in admin windows.");
            w.WriteEndElement();

            w.WriteStartElement("Triggers", TaskNamespace);
            w.WriteStartElement("LogonTrigger", TaskNamespace);
            w.WriteElementString("Enabled", TaskNamespace, "true");
            w.WriteElementString("UserId", TaskNamespace, userSid);
            w.WriteEndElement();
            w.WriteEndElement();

            w.WriteStartElement("Principals", TaskNamespace);
            w.WriteStartElement("Principal", TaskNamespace);
            w.WriteAttributeString("id", "Author");
            w.WriteElementString("UserId", TaskNamespace, userSid);
            w.WriteElementString("LogonType", TaskNamespace, "InteractiveToken");
            w.WriteElementString("RunLevel", TaskNamespace, "HighestAvailable");
            w.WriteEndElement();
            w.WriteEndElement();

            w.WriteStartElement("Settings", TaskNamespace);
            w.WriteElementString("MultipleInstancesPolicy", TaskNamespace, "IgnoreNew");
            w.WriteElementString("DisallowStartIfOnBatteries", TaskNamespace, "false");
            w.WriteElementString("StopIfGoingOnBatteries", TaskNamespace, "false");
            w.WriteElementString("AllowHardTerminate", TaskNamespace, "true");
            w.WriteElementString("StartWhenAvailable", TaskNamespace, "false");
            w.WriteElementString("RunOnlyIfNetworkAvailable", TaskNamespace, "false");
            w.WriteStartElement("IdleSettings", TaskNamespace);
            w.WriteElementString("StopOnIdleEnd", TaskNamespace, "false");
            w.WriteElementString("RestartOnIdle", TaskNamespace, "false");
            w.WriteEndElement();
            w.WriteElementString("AllowStartOnDemand", TaskNamespace, "true");
            w.WriteElementString("Enabled", TaskNamespace, "true");
            w.WriteElementString("Hidden", TaskNamespace, "false");
            w.WriteElementString("RunOnlyIfIdle", TaskNamespace, "false");
            w.WriteElementString("WakeToRun", TaskNamespace, "false");
            w.WriteElementString("ExecutionTimeLimit", TaskNamespace, "PT0S"); // run for as long as the session lasts
            w.WriteElementString("Priority", TaskNamespace, "4");              // normal; the default (7) is below normal
            w.WriteEndElement();

            w.WriteStartElement("Actions", TaskNamespace);
            w.WriteAttributeString("Context", "Author");
            w.WriteStartElement("Exec", TaskNamespace);
            w.WriteElementString("Command", TaskNamespace, exePath);
            w.WriteElementString("Arguments", TaskNamespace, StartArguments);
            int slash = exePath.LastIndexOfAny(['\\', '/']);
            if (slash > 0)
            {
                w.WriteElementString("WorkingDirectory", TaskNamespace, exePath[..slash]);
            }

            w.WriteEndElement();
            w.WriteEndElement();

            w.WriteEndElement();
        }

        // schtasks /XML wants UTF-16 text whose declaration says so; the file is written as UTF-16 to match.
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Environment.NewLine + sb;
    }

    public static string CreateArguments(string xmlPath) => $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F";

    public static string DeleteArguments() => $"/Delete /TN \"{TaskName}\" /F";

    public static string RunArguments() => $"/Run /TN \"{TaskName}\"";

    public static string QueryArguments() => $"/Query /TN \"{TaskName}\"";

    /// <summary>Arguments for the elevated helper (Orchard.exe started with "runas").</summary>
    public static string HelperArguments(bool enable, string userSid) =>
        IsSid(userSid) ? $"{HelperSwitch} {(enable ? "on" : "off")} {userSid}" : throw new ArgumentException("Not a user SID.", nameof(userSid));

    /// <summary>Reads the helper's arguments after <see cref="HelperSwitch"/>. False if anything is missing or malformed.</summary>
    public static bool TryParseHelperArguments(IReadOnlyList<string> args, int switchIndex, out bool enable, out string userSid)
    {
        enable = false;
        userSid = string.Empty;
        if (switchIndex < 0 || switchIndex + 2 >= args.Count)
        {
            return false;
        }

        string mode = args[switchIndex + 1];
        if (mode.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            enable = true;
        }
        else if (!mode.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IsSid(args[switchIndex + 2]))
        {
            return false;
        }

        userSid = args[switchIndex + 2];
        return true;
    }

    /// <summary>A user SID in its text form, such as S-1-5-21-1111-2222-3333-1001.</summary>
    public static bool IsSid(string? text) => text is not null && SidPattern().IsMatch(text);

    [GeneratedRegex(@"^S-1-\d{1,3}(-\d{1,10}){1,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex SidPattern();
}
