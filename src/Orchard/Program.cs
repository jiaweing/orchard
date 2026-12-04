using Microsoft.Win32.SafeHandles;
using Orchard.Core.Drivers;
using Orchard.Core.Settings;
using Orchard.Native;
using Orchard.Platform;
using Orchard.UI;

namespace Orchard;

internal static class Program
{
    private const string MutexName = @"Local\Orchard.SingleInstance";
    private const string ShowEventName = @"Local\Orchard.ShowSettings";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--unregister", StringComparer.OrdinalIgnoreCase))
        {
            // Used by the uninstaller: remove autostart. Touchpad settings stay as Windows settings.
            AutoStart.Set(false);
            return 0;
        }

        int applyIndex = Array.FindIndex(args, a => a.Equals("--apply-trackpad-driver-settings", StringComparison.OrdinalIgnoreCase));
        if (applyIndex >= 0)
        {
            // Elevated helper started by the Trackpad tab: write the driver's HKLM Parameters and reload it.
            return TrackpadDriverClient.ApplyFromArgument(applyIndex + 1 < args.Length ? args[applyIndex + 1] : null);
        }

        int taskIndex = Array.FindIndex(args, a => a.Equals(ElevatedStartTask.HelperSwitch, StringComparison.OrdinalIgnoreCase));
        if (taskIndex >= 0)
        {
            // Elevated helper started by "Also work in admin windows": register or remove the logon task.
            return ElevatedStart.ApplyFromArguments(args, taskIndex);
        }

        int globeIndex = Array.FindIndex(args, a => a.Equals(KeyboardDriverControl.SetMappingSwitch, StringComparison.OrdinalIgnoreCase));
        if (globeIndex >= 0)
        {
            // Elevated helper started by the Keyboard tab: write the globe key driver's FnMapping value.
            return KeyboardDriverClient.ApplyMappingFromArgument(globeIndex + 1 < args.Length ? args[globeIndex + 1] : null);
        }

        if (args.Contains("--ui-preview", StringComparer.OrdinalIgnoreCase))
        {
            // Developer switch: only the settings window, no input engine, tray icon, autostart or real settings file.
            return UiPreview.Run(args);
        }

        bool background = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        bool elevated = ElevatedStart.IsElevated;
        string? sharedWith = elevated ? ElevatedStart.CurrentUserSid : null;
        SafeWaitHandle mutex = NamedObjects.CreateMutex(MutexName, sharedWith, out bool first);
        if (!first)
        {
            mutex.Dispose();
            AskRunningCopyToShow();
            return 0;
        }

        var store = new SettingsStore(SettingsStore.DefaultPath);
        if (!elevated && !background && store.Load().StartAsAdmin)
        {
            // "Also work in admin windows" is on but this copy was started by hand (Start menu, Explorer): hand over
            // to the elevated logon task, so the copy that runs can reach admin windows. The task itself starts
            // Orchard with --background, so a copy it starts never hands over again.
            mutex.Dispose();
            if (ElevatedStart.TryRunTask())
            {
                AskRunningCopyToShow(waitForIt: true);
                return 0;
            }

            mutex = NamedObjects.CreateMutex(MutexName, null, out first);
            if (!first)
            {
                mutex.Dispose();
                return 0;
            }
        }

        bool restartElevated;
        using (mutex)
        {
            ApplicationConfiguration.Initialize();
            using EventWaitHandle showEvent = NamedObjects.CreateEvent(ShowEventName, sharedWith);
            using var app = new TrayApp(store, showEvent, openSettings: !background);
            Application.Run(app);
            restartElevated = app.RestartElevatedRequested;
        }

        // The settings window asked to restart as administrator: this copy has released the mutex, start the task.
        if (restartElevated && !ElevatedStart.TryRunTask())
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--background") { UseShellExecute = false });
        }

        return 0;
    }

    // Already running: ask the running copy to show its settings window. Right after starting the task, the new
    // copy may need a moment to create the event.
    private static void AskRunningCopyToShow(bool waitForIt = false)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(waitForIt ? 10 : 0);
        do
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? show))
                {
                    using (show)
                    {
                        show.Set();
                    }

                    return;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return; // an elevated copy from an older version, without the shared descriptor
            }

            if (waitForIt)
            {
                Thread.Sleep(250);
            }
        }
        while (DateTime.UtcNow < until);
    }
}
