using System.Buffers.Binary;

namespace Orchard.MagicMouse.Protocol;

/// <summary>One finger on the Magic Mouse surface, decoded from an 8-byte touch block.</summary>
/// <param name="Id">Tracking ID, 0..15. It stays the same while the finger is down.</param>
/// <param name="X">Signed 12-bit position. The documented range is about -1100..1258.</param>
/// <param name="Y">Signed 12-bit position, negated as Linux does (the device's touch Y is inverted relative to pointer motion), so it grows towards the user like pointer Y. The range is about -1589..2047.</param>
/// <param name="TouchMajor">Contact ellipse major axis (raw units).</param>
/// <param name="TouchMinor">Contact ellipse minor axis (raw units).</param>
/// <param name="Size">Contact size, 0..63.</param>
/// <param name="Orientation">Ellipse orientation, -32..31.</param>
/// <param name="State">Raw state nibble (byte 7 &amp; 0xF0). 0x30 = start, 0x40 = drag, 0x00 = none.</param>
public readonly record struct MouseTouch(
    int Id, int X, int Y, int TouchMajor, int TouchMinor, int Size, int Orientation, byte State)
{
    public const byte StateNone = 0x00;
    public const byte StateStart = 0x30;
    public const byte StateDrag = 0x40;

    /// <summary>The Linux definition of a finger being down: any state other than none.</summary>
    public bool Down => State != StateNone;

    /// <summary>The states Linux uses for wheel emulation (start or drag).</summary>
    public bool IsStartOrDrag => State is StateStart or StateDrag;
}

public enum MagicMouseGeneration
{
    /// <summary>2009 Magic Mouse, report 0x29.</summary>
    MagicMouse1,
    /// <summary>Magic Mouse 2 (0x0269) and the USB-C model (0x0323), report 0x12.</summary>
    MagicMouse2,
}

/// <summary>A decoded mouse report: buttons, relative motion and zero or more touches.</summary>
public sealed record MouseReport(
    MagicMouseGeneration Generation,
    int Buttons,
    int DeltaX,
    int DeltaY,
    uint Timestamp,
    IReadOnlyList<MouseTouch> Touches)
{
    public bool LeftButton => (Buttons & 1) != 0;
    public bool RightButton => (Buttons & 2) != 0;
}

/// <summary>
/// Parser for Magic Mouse input reports in multitouch mode.
/// Re-implemented from the formats documented in Linux drivers/hid/hid-magicmouse.c
/// (functions magicmouse_emit_touch and __magicmouse_raw_event). No code was copied;
/// only the byte layout (a fact about the device) is used.
/// </summary>
public static class MagicMouseReportParser
{
    public const byte Mouse1ReportId = 0x29;
    public const byte Mouse2ReportId = 0x12;

    /// <summary>Bluetooth HIDP header for an input report on the interrupt channel (DATA | Input).</summary>
    public const byte BluetoothDataInputHeader = 0xA1;

    public const int TouchBlockSize = 8;
    public const int Mouse1HeaderSize = 6;
    public const int Mouse2HeaderSize = 14;
    public const int Mouse2PlainReportSize = 8;
    public const int MaxTouches = 15;

    /// <summary>The largest valid report: a Magic Mouse 2 report with 15 touches (134 bytes).</summary>
    public const int MaxReportSize = Mouse2HeaderSize + (MaxTouches * TouchBlockSize);

    /// <summary>
    /// Parses one report. The input starts with the report ID, or with the Bluetooth
    /// 0xA1 header followed by the report ID, as an L2CAP filter sees it.
    /// Returns false for unknown IDs and for sizes the Linux driver rejects.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out MouseReport? report)
    {
        report = null;
        if (data.Length >= 2 && data[0] == BluetoothDataInputHeader &&
            (data[1] == Mouse2ReportId || data[1] == Mouse1ReportId))
        {
            data = data[1..];
        }

        if (data.IsEmpty)
        {
            return false;
        }

        return data[0] switch
        {
            Mouse2ReportId => TryParseMouse2(data, out report),
            Mouse1ReportId => TryParseMouse1(data, out report),
            _ => false,
        };
    }

    private static bool TryParseMouse2(ReadOnlySpan<byte> d, out MouseReport? report)
    {
        report = null;

        // The size is either 8 (plain mouse report) or 14 + 8*N.
        int touchCount;
        if (d.Length == Mouse2PlainReportSize)
        {
            touchCount = 0;
        }
        else if (d.Length >= Mouse2HeaderSize && (d.Length - Mouse2HeaderSize) % TouchBlockSize == 0)
        {
            touchCount = (d.Length - Mouse2HeaderSize) / TouchBlockSize;
        }
        else
        {
            return false;
        }

        if (touchCount > MaxTouches)
        {
            return false;
        }

        int buttons = d[1] & 0x03;
        int dx = BinaryPrimitives.ReadInt16LittleEndian(d.Slice(2, 2));
        int dy = BinaryPrimitives.ReadInt16LittleEndian(d.Slice(4, 2));
        uint timestamp = d.Length >= Mouse2HeaderSize
            ? (uint)((d[11] >> 6) | (d[12] << 2) | (d[13] << 10))
            : 0u;

        var touches = new MouseTouch[touchCount];
        for (int i = 0; i < touchCount; i++)
        {
            touches[i] = DecodeTouch(d.Slice(Mouse2HeaderSize + (i * TouchBlockSize), TouchBlockSize));
        }

        report = new MouseReport(MagicMouseGeneration.MagicMouse2, buttons, dx, dy, timestamp, touches);
        return true;
    }

    private static bool TryParseMouse1(ReadOnlySpan<byte> d, out MouseReport? report)
    {
        report = null;

        // Six bytes of header, then N*8 bytes of touch data.
        if (d.Length < Mouse1HeaderSize || (d.Length - Mouse1HeaderSize) % TouchBlockSize != 0)
        {
            return false;
        }

        int touchCount = (d.Length - Mouse1HeaderSize) / TouchBlockSize;
        if (touchCount > MaxTouches)
        {
            return false;
        }

        // 10-bit signed deltas: the low 8 bits in bytes 1 and 2, the high 2 bits in byte 3.
        int dx = (((d[3] & 0x0C) << 28) | (d[1] << 22)) >> 22;
        int dy = (((d[3] & 0x30) << 26) | (d[2] << 22)) >> 22;
        int buttons = d[3] & 0x03;
        uint timestamp = (uint)((d[3] >> 6) | (d[4] << 2) | (d[5] << 10));

        var touches = new MouseTouch[touchCount];
        for (int i = 0; i < touchCount; i++)
        {
            touches[i] = DecodeTouch(d.Slice(Mouse1HeaderSize + (i * TouchBlockSize), TouchBlockSize));
        }

        report = new MouseReport(MagicMouseGeneration.MagicMouse1, buttons, dx, dy, timestamp, touches);
        return true;
    }

    /// <summary>Decodes one 8-byte touch block. The layout is the same for every Magic Mouse model.</summary>
    public static MouseTouch DecodeTouch(ReadOnlySpan<byte> t)
    {
        if (t.Length < TouchBlockSize)
        {
            throw new ArgumentException("A touch block is 8 bytes.", nameof(t));
        }

        int id = ((t[6] << 2) | (t[5] >> 6)) & 0x0F;
        int x = ((t[1] << 28) | (t[0] << 20)) >> 20;      // 12-bit signed: t0 low byte, t1 low nibble
        int y = -(((t[2] << 24) | (t[1] << 16)) >> 20);   // 12-bit signed: t1 high nibble, t2; negated
        int size = t[5] & 0x3F;
        int orientation = (t[6] >> 2) - 32;
        int major = t[3];
        int minor = t[4];
        byte state = (byte)(t[7] & 0xF0);
        return new MouseTouch(id, x, y, major, minor, size, orientation, state);
    }
}
