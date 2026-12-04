using Orchard.Core.Settings;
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

        if (args.Contains("--ui-preview", StringComparer.OrdinalIgnoreCase))
        {
            // Developer switch: only the settings window, no input engine, tray icon, autostart or real settings file.
            return UiPreview.Run(args);
        }

        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // Already running: ask the running copy to show its settings window.
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? show))
            {
                using (show)
                {
                    show.Set();
                }
            }

            return 0;
        }

        ApplicationConfiguration.Initialize();
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var store = new SettingsStore(SettingsStore.DefaultPath);
        bool background = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        using var app = new TrayApp(store, showEvent, openSettings: !background);
        Application.Run(app);
        return 0;
    }
}
