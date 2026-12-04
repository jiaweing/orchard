namespace Orchard.UI;

/// <summary>Orchard's icons. The artwork is in assets/brand; tools/logo regenerates the .ico files.</summary>
internal static class AppIcon
{
    /// <summary>The app icon (dark tile, light mark), at the small icon size.</summary>
    public static Icon Load() => FromResource("orchard.ico");

    /// <summary>
    /// The tray icon: the bare mark, drawn for the taskbar's colour (dark mark on a light taskbar, light mark on a
    /// dark one). The files hold pixel-snapped 16, 20, 24 and 32 px versions for 100% to 200% display scale.
    /// </summary>
    public static Icon Tray(bool lightTaskbar) => FromResource(lightTaskbar ? "tray-light.ico" : "tray-dark.ico");

    private static Icon FromResource(string name)
    {
        using Stream? s = typeof(AppIcon).Assembly.GetManifestResourceStream("Orchard.Assets." + name);
        return s is null ? (Icon)SystemIcons.Application.Clone() : new Icon(s, SystemInformation.SmallIconSize);
    }
}
