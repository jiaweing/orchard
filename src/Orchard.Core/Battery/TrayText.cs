using System.Globalization;
using System.Text;

namespace Orchard.Core.Battery;

public static class TrayText
{
    /// <summary>Windows limits NotifyIcon.Text to 127 characters.</summary>
    public const int MaxLength = 127;

    /// <summary>Tooltip such as "Orchard\nMagic Keyboard: 80%\nMagic Trackpad 2: 45% (charging)".</summary>
    public static string Build(bool paused, IEnumerable<(string Name, BatteryReading? Battery)> devices)
    {
        var sb = new StringBuilder(paused ? "Orchard (paused)" : "Orchard");
        int count = 0;
        foreach ((string name, BatteryReading? battery) in devices)
        {
            count++;
            sb.Append('\n').Append(Shorten(name));
            if (battery is not null)
            {
                sb.Append(": ").Append(battery.Percent.ToString(CultureInfo.InvariantCulture)).Append('%');
                if (battery.Charging == true)
                {
                    sb.Append(" (charging)");
                }
            }
        }

        if (count == 0)
        {
            sb.Append("\nNo Apple device connected");
        }

        string text = sb.ToString();
        return text.Length <= MaxLength ? text : text[..(MaxLength - 1)] + "…";
    }

    private static string Shorten(string name) =>
        name.Replace("Magic Keyboard with Touch ID and Numeric Keypad", "Magic Keyboard (Touch ID, numpad)", StringComparison.Ordinal)
            .Replace("Magic Keyboard with Touch ID", "Magic Keyboard (Touch ID)", StringComparison.Ordinal)
            .Replace("Magic Keyboard with Numeric Keypad", "Magic Keyboard (numpad)", StringComparison.Ordinal);
}
