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

    // Set by the installer (installer/Orchard.iss) to close a running copy cleanly before it replaces Orchard.exe.
    private const string QuitEventName = @"Local\Orchard.Quit";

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

        int lockIndex = Array.FindIndex(args, a => a.Equals(KeyboardDriverControl.SetLockSwitch, StringComparison.OrdinalIgnoreCase));
        if (lockIndex >= 0)
        {
            // Elevated helper started by the Keyboard tab: write the globe key driver's LockMapping value (1.6.0.0).
            return KeyboardDriverClient.ApplyLockFromArgument(lockIndex + 1 < args.Length ? args[lockIndex + 1] : null);
        }

        int layoutIndex = Array.FindIndex(args, a => a.Equals(KeyboardDriverControl.SetModifierLayoutSwitch, StringComparison.OrdinalIgnoreCase));
        if (layoutIndex >= 0)
        {
            // Elevated helper started by the Keyboard tab: write the globe key driver's ModifierLayout value (1.7.0.0).
            return KeyboardDriverClient.ApplyModifierLayoutFromArgument(layoutIndex + 1 < args.Length ? args[layoutIndex + 1] : null);
        }

        int restoreIndex = Array.FindIndex(args, a => a.Equals(KeyboardDriverControl.RestoreSettingsSwitch, StringComparison.OrdinalIgnoreCase));
        if (restoreIndex >= 0)
        {
            // Elevated helper started from the tray notice: write all three globe key driver settings back (after a reset).
            return KeyboardDriverClient.ApplyRestoreFromArguments(args, restoreIndex);
        }

        if (args.Contains("--self-check", StringComparer.OrdinalIgnoreCase))
        {
            // Release check: can this build run WPF bindings (the crash of 0.3.0 and 0.3.1)? Exit code 0 = yes.
            return SelfCheck();
        }

        if (args.Contains("--ui-preview", StringComparer.OrdinalIgnoreCase))
        {
            // Developer switch: only the settings window, no input engine, tray icon, autostart or real settings file.
            WpfCulture.Ensure();
            return UiPreview.Run(args);
        }

        // Started by an update: let the copy that installed it exit first, so this one takes over.
        bool afterUpdate = UpdateInstaller.WaitForPreviousCopy(args);

        bool background = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        bool elevated = ElevatedStart.IsElevated;
        string? sharedWith = elevated ? ElevatedStart.CurrentUserSid : null;
        SafeWaitHandle mutex = NamedObjects.CreateMutex(MutexName, sharedWith, out bool first);
        for (int retry = 0; afterUpdate && !first && retry < 20; retry++)
        {
            // The old copy is gone but Windows may not have dropped its lock yet: give it a moment, don't hand over to it.
            mutex.Dispose();
            Thread.Sleep(250);
            mutex = NamedObjects.CreateMutex(MutexName, sharedWith, out first);
        }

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

        // An update downloaded and checked before Orchard last exited installs now, before anything starts, and the new
        // version takes over (usually at sign-in, so nobody sees it).
        if (store.Load().CheckForUpdates && UpdateInstaller.TryInstallStaged(out _))
        {
            mutex.Dispose();
            UpdateInstaller.StartNewVersion(openSettings: !background);
            return 0;
        }

        bool restartElevated;
        using (mutex)
        {
            InstallCrashHandlers();
            CheckWpf();
            ApplicationConfiguration.Initialize();
            using EventWaitHandle showEvent = NamedObjects.CreateEvent(ShowEventName, sharedWith);
            using EventWaitHandle quitEvent = NamedObjects.CreateEvent(QuitEventName, sharedWith);
            using var app = new TrayApp(store, showEvent, quitEvent, openSettings: !background);
            Application.Run(app);
            restartElevated = app.RestartElevatedRequested;

            // "Restart to update" has already started the new version (TrayApp.RestartToUpdate), before shutting down.
        }

        // The settings window asked to restart as administrator: this copy has released the mutex, start the task.
        if (restartElevated && !ElevatedStart.TryRunTask())
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--background") { UseShellExecute = false });
        }

        return 0;
    }

    /// <summary>
    /// Orchard is a tray app that holds keys for you: if it dies while it holds an injected modifier, that key
    /// stays down. So an exception in a window or a timer is logged and the app keeps running. This is a safety
    /// net, not the fix for any known error.
    /// </summary>
    private static void InstallCrashHandlers()
    {
        // WinForms (tray icon, menu, timers): report the exception to ThreadException instead of closing.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppLog.Error("UI thread", e.Exception);

        // WPF (settings window, battery panel) runs on this thread's dispatcher.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            AppLog.Error("WPF", e.Exception);
            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("background task", e.Exception);
            e.SetObserved();
        };

        // Cannot be stopped from here (a background thread failed), but leave a trace.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                AppLog.Error($"FATAL, terminating={e.IsTerminating}", ex);
            }
            else
            {
                AppLog.Write($"FATAL (terminating={e.IsTerminating}) in {AppLog.About}: {e.ExceptionObject}");
            }
        };
    }

    private static void CheckWpf()
    {
        try
        {
            AppLog.Write($"{AppLog.About} starting; {WpfCulture.Ensure()}");
            AppLog.Step("Started");
            if (WpfCulture.CheckBindings() is { } problem)
            {
                AppLog.Write("WPF binding self-check FAILED: " + problem);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("WPF self-check", ex);
        }
    }

    private static int SelfCheck()
    {
        string culture = WpfCulture.Ensure();
        string? problem = WpfCulture.CheckBindings();

        // The crash as people met it: the Keyboard tab, then a drop-down (also the other tabs with drop-downs).
        problem ??= SettingsWindow.CheckDropDownsOnPage("Keyboard") ?? SettingsWindow.CheckDropDownsOnPage("Trackpad");
        string line = problem is null
            ? $"OK: {culture}; WPF bindings work; every drop-down on the Keyboard and Trackpad tabs opens and closes"
            : $"FAILED: {culture}; {problem}";
        try
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
        catch (IOException)
        {
            // No console (a GUI exe started without redirection): the exit code says it.
        }

        return problem is null ? 0 : 1;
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
