using System.Globalization;
using System.Text;
using OpenMagicMouse.Models;

namespace OpenMagicMouse.Backend;

public static class TouchWireProtocol
{
    public static string SerializeHello(
        int batteryPercent,
        bool isConnected,
        long decodedFrames = 0,
        long scrubbedPackets = 0,
        long totalEvent402 = 0,
        int maxEvent402Bytes = 0)
        => $"HELLO|OpenMagicMouseService|1.1|{batteryPercent}|{(isConnected ? 1 : 0)}|{decodedFrames}|{scrubbedPackets}|{totalEvent402}|{maxEvent402Bytes}";

    public static bool TryParseHello(string line, out int batteryPercent, out bool isConnected)
        => TryParseHello(line, out batteryPercent, out isConnected, out _, out _, out _, out _);

    public static bool TryParseHello(
        string line,
        out int batteryPercent,
        out bool isConnected,
        out long decodedFrames,
        out long scrubbedPackets,
        out long totalEvent402,
        out int maxEvent402Bytes)
    {
        batteryPercent = -1;
        isConnected = false;
        decodedFrames = 0;
        scrubbedPackets = 0;
        totalEvent402 = 0;
        maxEvent402Bytes = 0;
        if (!line.StartsWith("HELLO|", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = line.Split('|');
        if (parts.Length < 5)
        {
            return false;
        }

        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out batteryPercent))
        {
            batteryPercent = -1;
        }
        isConnected = parts[4] == "1";

        if (parts.Length >= 9)
        {
            long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out decodedFrames);
            long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out scrubbedPackets);
            long.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out totalEvent402);
            int.TryParse(parts[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out maxEvent402Bytes);
        }
        return true;
    }

    public static string SerializeFrame(TouchFrame frame)
    {
        var sb = new StringBuilder(128);
        sb.Append("FRAME|")
          .Append(frame.TimestampMs.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(frame.Clicks.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(frame.Dx.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(frame.Dy.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(frame.BatteryPercent.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(frame.Fingers.Length.ToString(CultureInfo.InvariantCulture)).Append('|');

        for (int i = 0; i < frame.Fingers.Length; i++)
        {
            if (i > 0) sb.Append(';');
            var f = frame.Fingers[i];
            sb.Append(f.Id.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.X.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Y.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.TouchMajor.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.TouchMinor.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Size.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.State.ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    public static bool TryParseFrame(string line, out TouchFrame? frame)
    {
        frame = null;
        if (!line.StartsWith("FRAME|", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = line.Split('|');
        if (parts.Length < 8)
        {
            return false;
        }

        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts) ||
            !byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte clicks) ||
            !short.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out short dx) ||
            !short.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out short dy) ||
            !int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int batt) ||
            !int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
        {
            return false;
        }

        var fingers = count > 0 ? new TouchFinger[count] : [];
        if (count > 0 && !string.IsNullOrEmpty(parts[7]))
        {
            var items = parts[7].Split(';');
            if (items.Length != count)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                var fields = items[i].Split(',');
                if (fields.Length != 7 ||
                    !int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
                    !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                    !int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
                    !byte.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte maj) ||
                    !byte.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte min) ||
                    !byte.TryParse(fields[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte sz) ||
                    !byte.TryParse(fields[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte st))
                {
                    return false;
                }

                fingers[i] = new TouchFinger(id, x, y, maj, min, sz, st);
            }
        }

        frame = new TouchFrame
        {
            TimestampMs = ts,
            Clicks = clicks,
            Dx = dx,
            Dy = dy,
            BatteryPercent = batt,
            IsConnected = true,
            Fingers = fingers
        };
        return true;
    }
}
