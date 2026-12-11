using System.Globalization;

namespace Orchard.UI;

/// <summary>
/// Entry point for <c>Orchard.exe --ui-preview</c>, a developer switch for working on the UI. It shows the settings window
/// with example devices and no input engine, tray icon, autostart or real settings file (see <see cref="PreviewHost"/>).
/// Options: <c>--theme light|dark</c>, <c>--scale 1.5</c>, <c>--scan-devices</c> (list the real devices instead of the
/// examples), <c>--paused</c> (as while Orchard is paused), <c>--tray-menu</c> (show only the tray menu), <c>--flyout</c> (show only the tray's battery panel, on a plain backdrop; add <c>--save-png file</c> to save it as an image and quit), <c>--update-prompt</c> (the same for the "Restart to update" card), <c>--solid</c> (the Windows 10 look: no Mica, Orchard's own title bar), <c>--mica</c> (with "Mica background" turned on). <c>--save-png folder</c> without <c>--flyout</c> saves every settings page.
/// </summary>
internal static class UiPreview
{
    public static int Run(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // The tray app gets this from its first WinForms control; the preview may not create one before it scans.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        string? theme = Value(args, "--theme");
        if (theme is not null)
        {
            Theme.ForceDark = theme.Equals("dark", StringComparison.OrdinalIgnoreCase);
        }

        Theme.ForceSolid = args.Contains("--solid", StringComparer.OrdinalIgnoreCase);
        bool mica = args.Contains("--mica", StringComparer.OrdinalIgnoreCase);
        Theme.MicaEnabled = mica;

        using var context = new ApplicationContext();
        if (args.Contains("--tray-menu", StringComparer.OrdinalIgnoreCase))
        {
            ContextMenuStrip menu = TrayMenu.Create(() => { }, () => { }, () => { }, context.ExitThread, functionKeys: true, paused: false, out _, out _);
            menu.AutoClose = false;
            Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
            menu.Show(new Point(area.Left + (area.Width / 2), area.Top + (area.Height / 2)));
            Application.Run(context);
            return 0;
        }

        var host = new PreviewHost(sampleDevices: !args.Contains("--scan-devices", StringComparer.OrdinalIgnoreCase));
        bool updatePrompt = args.Contains("--update-prompt", StringComparer.OrdinalIgnoreCase);
        if (updatePrompt || args.Contains("--flyout", StringComparer.OrdinalIgnoreCase))
        {
            // A plain backdrop the size of a screenshot, with the card on top of it.
            Theme.EnsureLoaded();
            Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
            var backdrop = new System.Windows.Window
            {
                Title = "Orchard",
                WindowStyle = System.Windows.WindowStyle.None,
                ResizeMode = System.Windows.ResizeMode.NoResize,
                Width = 400,
                Height = updatePrompt ? 260 : host.Devices.Count > 1 ? 390 : 250,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                Background = new System.Windows.Media.SolidColorBrush(Theme.IsDark ? System.Windows.Media.Color.FromRgb(0x0A, 0x0A, 0x0A) : System.Windows.Media.Color.FromRgb(0xE5, 0xE5, 0xE5)),
            };
            backdrop.Closed += (_, _) => context.ExitThread();
            backdrop.Show();
            TrayCard panel = updatePrompt ? SamplePrompt() : new BatteryFlyout(host, () => { }, stayOpen: true);
            panel.Owner = backdrop;
            panel.ShowCentredOn(new Point(area.Left + (area.Width / 2), area.Top + (area.Height / 2)));

            // --save-png <file>: once the device scan is done, write the panel to a transparent PNG at 2x and quit.
            string? png = Value(args, "--save-png");
            if (png is not null)
            {
                SaveWhenScanned(host, () =>
                {
                    panel.SaveImage(Path.GetFullPath(png), 2);
                    backdrop.Close();
                });
            }

            host.Rescan();
            Application.Run(context);
            return 0;
        }

        // --paused: show the window as it looks while Orchard is paused.
        host.Settings.Paused = args.Contains("--paused", StringComparer.OrdinalIgnoreCase);
        host.Settings.Mica = mica;
        var window = new SettingsWindow(host);
        if (double.TryParse(Value(args, "--scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale is > 0.5 and < 4)
        {
            window.SetPreviewScale(scale);
        }

        window.Closed += (_, _) => context.ExitThread();
        window.ShowAndActivate();

        // --save-png <folder>: once the device scan is done, write every page to a PNG at 2x and quit.
        string? folder = Value(args, "--save-png");
        if (folder is not null)
        {
            SaveWhenScanned(host, () =>
            {
                window.SavePages(Path.GetFullPath(folder), 2);
                window.Close();
            });
        }

        host.Rescan();
        Application.Run(context);
        return 0;
    }

    // The card as it looks when the next version is ready (a sample number: the preview never goes online).
    private static UpdatePrompt SamplePrompt()
    {
        var prompt = new UpdatePrompt(() => { });
        Version current = Platform.Updater.CurrentVersion;
        prompt.SetVersion(new Version(current.Major, current.Minor, current.Build + 1));
        return prompt;
    }

    // Run once after the first scan has finished, on the UI thread, with a moment for layout and the scan's redraw.
    private static void SaveWhenScanned(PreviewHost host, Action save)
    {
        var done = false;
        void Go()
        {
            if (done)
            {
                return;
            }

            done = true;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                save();
            };
            timer.Start();
        }

        host.DevicesUpdated += () =>
        {
            if (host.HasScanned)
            {
                Go();
            }
        };
    }

    private static string? Value(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
