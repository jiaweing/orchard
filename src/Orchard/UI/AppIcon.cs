namespace Orchard.UI;

internal static class AppIcon
{
    public static Icon Load()
    {
        using Stream? s = typeof(AppIcon).Assembly.GetManifestResourceStream("Orchard.Assets.orchard.ico");
        return s is null ? (Icon)SystemIcons.Application.Clone() : new Icon(s, SystemInformation.SmallIconSize);
    }
}
