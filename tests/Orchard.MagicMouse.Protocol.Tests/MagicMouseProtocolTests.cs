using Orchard.MagicMouse.Protocol;

namespace Orchard.MagicMouse.Protocol.Tests;

/// <summary>Assertion helpers matching the original dependency-free runner (message as last argument).</summary>
internal static class Check
{
    public static void Equal<T>(T expected, T actual, string what = "") =>
        Assert.True(EqualityComparer<T>.Default.Equals(expected, actual), $"{what} expected <{expected}> but was <{actual}>");

    public static void True(bool condition, string what) => Assert.True(condition, what);

    public static void Bytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string what) =>
        Assert.True(expected.SequenceEqual(actual), $"{what} expected {Convert.ToHexString(expected)} but was {Convert.ToHexString(actual)}");
}
/// <summary>
/// Sample reports are built by hand from the byte layout documented in Linux
/// drivers/hid/hid-magicmouse.c. The comment on each one shows how the bytes were derived,
/// so the expected values do not come from the code under test. None of these were captured
/// from real hardware: no Magic Mouse was available.
/// </summary>
public class MagicMouseProtocolTests
{
    // Touch A: id 3, x = 100, y = 500, major 32, minor 24, size 10, orientation 0, state drag.
    //   x = 100  = 0x064 (12-bit)      -> t0 = 0x64, low nibble of t1 = 0x0
    //   y = 500  -> raw = -500 = 0xE0C -> high nibble of t1 = 0xC, t2 = 0xE0  => t1 = 0xC0
    //   t3 = major 0x20, t4 = minor 0x18
    //   id 3: low 2 bits go in t5 bits 6-7, high 2 bits in t6 bits 0-1; size 10 in t5 bits 0-5
    //     => t5 = 0xC0 | 0x0A = 0xCA
    //   orientation 0 -> t6 >> 2 = 32 -> t6 = 0x80 | (3 >> 2) = 0x80
    //   t7 = 0x40 (drag)
    internal static readonly byte[] TouchA = [0x64, 0xC0, 0xE0, 0x20, 0x18, 0xCA, 0x80, 0x40];

    // Touch B: id 15, x = -1100 (documented minimum), y = 2047 (maximum), size 63, orientation +5, start.
    //   x = -1100 -> 0xBB4 -> t0 = 0xB4, t1 low nibble = 0xB
    //   y = 2047  -> raw = -2047 = 0x801 -> t1 high nibble = 0x1, t2 = 0x80 => t1 = 0x1B
    //   t5 = 0xC0 (id bits 0-1 = 3) | 0x3F (size 63) = 0xFF
    //   orientation 5 -> t6 >> 2 = 37 -> t6 = (37 << 2) | 3 (id bits 2-3) = 0x97
    //   t3 = 0x30, t4 = 0x28, t7 = 0x30 (start)
    internal static readonly byte[] TouchB = [0xB4, 0x1B, 0x80, 0x30, 0x28, 0xFF, 0x97, 0x30];

    // Magic Mouse 2 header (14 bytes): ID 0x12, buttons = 1 (left), dx = +5, dy = -3 (int16 LE),
    // bytes 6-10 unknown (zero), timestamp bytes 11-13. Timestamp 0x15 = 21:
    //   ts = d11 >> 6 | d12 << 2 | d13 << 10 -> d11 = 0x40 (1), d12 = 0x05 (20) => 21
    internal static readonly byte[] Mouse2Header =
        [0x12, 0x01, 0x05, 0x00, 0xFD, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40, 0x05, 0x00];

    [Fact]
    public static void DecodesTouchA()
    {
        var t = MagicMouseReportParser.DecodeTouch(TouchA);
        Check.Equal(3, t.Id, "id");
        Check.Equal(100, t.X, "x");
        Check.Equal(500, t.Y, "y");
        Check.Equal(32, t.TouchMajor, "major");
        Check.Equal(24, t.TouchMinor, "minor");
        Check.Equal(10, t.Size, "size");
        Check.Equal(0, t.Orientation, "orientation");
        Check.Equal(MouseTouch.StateDrag, t.State, "state");
        Check.True(t.Down && t.IsStartOrDrag, "touch should be down");
    }

    [Fact]
    public static void DecodesTouchBWithNegativeXAndMaxima()
    {
        var t = MagicMouseReportParser.DecodeTouch(TouchB);
        Check.Equal(15, t.Id, "id");
        Check.Equal(-1100, t.X, "x");
        Check.Equal(2047, t.Y, "y");
        Check.Equal(63, t.Size, "size");
        Check.Equal(5, t.Orientation, "orientation");
        Check.Equal(MouseTouch.StateStart, t.State, "state");
    }

    [Fact]
    public static void StateNoneIsNotDown()
    {
        byte[] lifted = [.. TouchA[..7], 0x00];
        var t = MagicMouseReportParser.DecodeTouch(lifted);
        Check.True(!t.Down && !t.IsStartOrDrag, "state 0x00 must not be down");
    }

    [Fact]
    public static void LowNibbleOfStateByteIsIgnored()
    {
        byte[] noisy = [.. TouchA[..7], 0x4F];
        Check.Equal(MouseTouch.StateDrag, MagicMouseReportParser.DecodeTouch(noisy).State, "state");
    }

    [Fact]
    public static void ParsesMouse2ReportWithOneTouch()
    {
        byte[] report = [.. Mouse2Header, .. TouchA];          // 14 + 8 = 22 bytes
        Check.True(MagicMouseReportParser.TryParse(report, out var r), "should parse");
        Check.Equal(MagicMouseGeneration.MagicMouse2, r!.Generation, "generation");
        Check.True(r.LeftButton && !r.RightButton, "left button only");
        Check.Equal(5, r.DeltaX, "dx");
        Check.Equal(-3, r.DeltaY, "dy");
        Check.Equal(21u, r.Timestamp, "timestamp");
        Check.Equal(1, r.Touches.Count, "touch count");
        Check.Equal(100, r.Touches[0].X, "touch x");
    }

    [Fact]
    public static void ParsesMouse2ReportWithTwoTouches()
    {
        byte[] report = [.. Mouse2Header, .. TouchA, .. TouchB]; // 30 bytes
        Check.True(MagicMouseReportParser.TryParse(report, out var r), "should parse");
        Check.Equal(2, r!.Touches.Count, "touch count");
        Check.Equal(3, r.Touches[0].Id, "first id");
        Check.Equal(15, r.Touches[1].Id, "second id");
    }

    [Fact]
    public static void ParsesPlainEightByteMouse2Report()
    {
        // Plain report as declared in the descriptor: ID, buttons, X int16, Y int16, 2 padding bytes.
        // Right button (bit 1), dx = -256 (0xFF00), dy = +258 (0x0102).
        byte[] report = [0x12, 0x02, 0x00, 0xFF, 0x02, 0x01, 0x00, 0x00];
        Check.True(MagicMouseReportParser.TryParse(report, out var r), "should parse");
        Check.True(r!.RightButton && !r.LeftButton, "right button only");
        Check.Equal(-256, r.DeltaX, "dx");
        Check.Equal(258, r.DeltaY, "dy");
        Check.Equal(0, r.Touches.Count, "touch count");
    }

    [Fact]
    public static void AcceptsBluetoothInterruptHeader()
    {
        byte[] report = [0xA1, .. Mouse2Header, .. TouchA];
        Check.True(MagicMouseReportParser.TryParse(report, out var r), "should parse with 0xA1 prefix");
        Check.Equal(1, r!.Touches.Count, "touch count");
    }

    [Fact]
    public static void RejectsSizesLinuxRejects()
    {
        Check.True(!MagicMouseReportParser.TryParse(Mouse2Header[..13], out _), "13 bytes");
        Check.True(!MagicMouseReportParser.TryParse([.. Mouse2Header, 0x00], out _), "15 bytes");
        Check.True(!MagicMouseReportParser.TryParse([.. Mouse2Header, .. TouchA[..7]], out _), "21 bytes");

        var sixteenTouches = new List<byte>(Mouse2Header);
        for (int i = 0; i < 16; i++)
        {
            sixteenTouches.AddRange(TouchA);
        }

        Check.True(!MagicMouseReportParser.TryParse(sixteenTouches.ToArray(), out _), "16 touches");
        Check.True(!MagicMouseReportParser.TryParse([0x47, 0x00], out _), "unknown report id");
        Check.True(!MagicMouseReportParser.TryParse([], out _), "empty");
    }

    [Fact]
    public static void AcceptsFifteenTouchesMaximum()
    {
        var report = new List<byte>(Mouse2Header);
        for (int i = 0; i < 15; i++)
        {
            report.AddRange(TouchA);
        }

        Check.Equal(MagicMouseReportParser.MaxReportSize, report.Count, "max size");
        Check.True(MagicMouseReportParser.TryParse(report.ToArray(), out var r), "15 touches");
        Check.Equal(15, r!.Touches.Count, "touch count");
    }

    [Fact]
    public static void ParsesMouse1Report()
    {
        // First-generation report 0x29, 6-byte header:
        //   dx = -2 as 10 bits = 0x3FE -> d1 = 0xFE, high bits (0b11) in d3 bits 2-3 (0x0C)
        //   dy = +3 -> d2 = 0x03, d3 bits 4-5 = 0
        //   buttons: right = bit 1 -> d3 |= 0x02 => d3 = 0x0E
        //   timestamp bytes d4, d5 = 0
        byte[] report = [0x29, 0xFE, 0x03, 0x0E, 0x00, 0x00, .. TouchA];
        Check.True(MagicMouseReportParser.TryParse(report, out var r), "should parse");
        Check.Equal(MagicMouseGeneration.MagicMouse1, r!.Generation, "generation");
        Check.Equal(-2, r.DeltaX, "dx");
        Check.Equal(3, r.DeltaY, "dy");
        Check.True(r.RightButton && !r.LeftButton, "right button");
        Check.Equal(1, r.Touches.Count, "touch count");
        Check.Equal(500, r.Touches[0].Y, "touch y");
    }

    [Fact]
    public static void BuildsBluetoothEnableCommand()
    {
        var packet = MagicMouseCommands.BuildBluetoothSetFeature(MagicMouseCommands.EnableMultitouchMouse2);
        Check.Bytes([0x53, 0xF1, 0x02, 0x01], packet, "MM2 enable on control channel");

        var mm1 = MagicMouseCommands.BuildBluetoothSetFeature(MagicMouseCommands.EnableMultitouchFor(AppleIds.MagicMouse1));
        Check.Bytes([0x53, 0xD7, 0x01], mm1, "MM1 enable on control channel");

        Check.Bytes(MagicMouseCommands.EnableMultitouchMouse2,
            MagicMouseCommands.EnableMultitouchFor(AppleIds.MagicMouseUsbC), "USB-C model uses the MM2 command");
        Check.True(MagicMouseCommands.EnableMultitouchFor(AppleIds.MagicTrackpad2).IsEmpty, "not a mouse");
    }

    [Fact]
    public static void IoctlCodesMatchPublicH()
    {
        // Values computed by hand from CTL_CODE(0x8000, fn, METHOD_BUFFERED, access).
        Check.Equal(0x80006000u, FilterProtocol.IoctlGetVersion, "GET_VERSION");
        Check.Equal(0x80006004u, FilterProtocol.IoctlReadFrames, "READ_FRAMES");
        Check.Equal(0x8000A008u, FilterProtocol.IoctlSetMultitouch, "SET_MULTITOUCH");
        Check.Equal(0x8000600Cu, FilterProtocol.IoctlGetDevices, "GET_DEVICES");
    }

    [Fact]
    public static void FilterFramesRoundTripAndFeedTheParser()
    {
        byte[] report = [.. Mouse2Header, .. TouchA, .. TouchB];
        var a = new FilterFrame(0, 123456789UL, AppleIds.MagicMouseUsbC, 0, report);
        var b = new FilterFrame(1, 123456999UL, AppleIds.MagicMouse2, FilterProtocol.FrameFlagFramesDroppedBefore, Mouse2Header[..8]);
        byte[] buffer = [.. a.ToBytes(), .. b.ToBytes()];
        Check.Equal(320, buffer.Length, "two frames");

        var frames = FilterFrame.ParseMany(buffer);
        Check.Equal(2, frames.Count, "frame count");
        Check.Equal(AppleIds.MagicMouseUsbC, frames[0].ProductId, "product");
        Check.Equal(123456789UL, frames[0].InterruptTime100ns, "time");
        Check.Equal(FilterProtocol.FrameFlagFramesDroppedBefore, frames[1].Flags, "flags");
        Check.True(MagicMouseReportParser.TryParse(frames[0].Data, out var r), "frame data parses");
        Check.Equal(2, r!.Touches.Count, "touches via frame");
    }
}
