namespace Orchard.UI;

/// <summary>Entry point for <c>--ui-preview</c>. See <see cref="PreviewHost"/>.</summary>
internal static class UiPreview
{
    public static int Run(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var host = new PreviewHost(args.Contains("--sample-devices", StringComparer.OrdinalIgnoreCase));
        using Icon icon = AppIcon.Load();
        using var form = new SettingsForm(host, icon);
        Application.Run(form);
        return 0;
    }
}
