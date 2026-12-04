using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Orchard.Core.Settings;

namespace Orchard.Platform;

/// <summary>
/// "Also work in admin windows": registers or removes the elevated logon task (<see cref="ElevatedStartTask"/>)
/// through schtasks.exe. Changing it runs Orchard elevated once (<see cref="ElevatedStartTask.HelperSwitch"/>);
/// starting the task needs no prompt, because Windows lets the task's own user run it.
/// </summary>
internal static class ElevatedStart
{
    private const int ErrorCancelled = 1223;

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static string CurrentUserSid
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? string.Empty;
        }
    }

    /// <summary>Register (on) or remove (off) the task, asking for administrator permission once. -1 if declined.</summary>
    public static Task<int> SetAsync(bool enable) => Task.Run(() =>
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = ElevatedStartTask.HelperArguments(enable, CurrentUserSid),
                Verb = "runas",
                UseShellExecute = true,
            });
            if (p is null)
            {
                return 1;
            }

            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return -1;
        }
    });

    /// <summary>Runs in the elevated helper: write the task XML to a file only this process can change, then schtasks.</summary>
    public static int ApplyFromArguments(string[] args, int switchIndex)
    {
        if (!ElevatedStartTask.TryParseHelperArguments(args, switchIndex, out bool enable, out string sid))
        {
            return 2;
        }

        if (!enable)
        {
            // Already gone counts as done.
            return Schtasks(ElevatedStartTask.QueryArguments()) != 0 ? 0 : Schtasks(ElevatedStartTask.DeleteArguments());
        }

        string xml = ElevatedStartTask.BuildXml(Environment.ProcessPath!, sid);
        string file = Path.Combine(Path.GetTempPath(), "orchard-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            // Held open with read-only sharing while schtasks reads it, so nothing can swap the content in between.
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
            stream.Write(bytes);
            stream.Flush();
            return Schtasks(ElevatedStartTask.CreateArguments(file));
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Start the elevated task now (no prompt). False if it is not registered or would not start.</summary>
    public static bool TryRunTask() => Schtasks(ElevatedStartTask.RunArguments()) == 0;

    private static int Schtasks(string arguments)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null)
            {
                return 1;
            }

            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(30_000) ? p.ExitCode : 1;
        }
        catch (Win32Exception)
        {
            return 1;
        }
    }
}
