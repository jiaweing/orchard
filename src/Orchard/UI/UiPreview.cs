using System.Globalization;

namespace Orchard.UI;

/// <summary>
/// Entry point for <c>Orchard.exe --ui-preview</c>, a developer switch for working on the UI. It shows the settings window
/// with example devices and no input engine, tray icon, autostart or real settings file (see <see cref="PreviewHost"/>).
/// Options: <c>--theme light|dark</c>, <c>--scale 1.5</c>, <c>--scan-devices</c> (list the real devices instead of the
/// examples), <c>--tray-menu</c> (show only the tray menu).
/// </summary>
internal static class UiPreview
{
    public static int Run(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? theme = Value(args, "--theme");
        if (theme is not null)
        {
            Theme.ForceDark = theme.Equals("dark", StringComparison.OrdinalIgnoreCase);
        }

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
        var window = new SettingsWindow(host);
        if (double.TryParse(Value(args, "--scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale is > 0.5 and < 4)
        {
            window.SetPreviewScale(scale);
        }

        window.Closed += (_, _) => context.ExitThread();
        window.ShowAndActivate();
        host.Rescan();
        Application.Run(context);
        return 0;
    }

    private static string? Value(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
