using System.Buffers.Binary;

namespace Orchard.MagicMouse.Protocol;

/// <summary>
/// C# mirror of magicmouse/kmdf-filter/Public.h: the control-device name, the IOCTL codes
/// and the ORCHARD_MM_FRAME layout that the OrchardMagicMouse filter uses to pass raw touch
/// frames to the Orchard app. Keep both files in step and bump ProtocolVersion on any change.
/// </summary>
public static class FilterProtocol
{
    public const uint ProtocolVersion = 1;

    /// <summary>Win32 path of the filter's control device.</summary>
    public const string DevicePath = @"\\.\OrchardMagicMouse";

    private const uint DeviceType = 0x8000;   // custom device type range is 0x8000-0xFFFF
    private const uint MethodBuffered = 0;
    private const uint FileReadData = 0x0001;
    private const uint FileWriteData = 0x0002;

    /// <summary>Same formula as the CTL_CODE macro in the Windows headers.</summary>
    public static uint CtlCode(uint deviceType, uint function, uint method, uint access) =>
        (deviceType << 16) | (access << 14) | (function << 2) | method;

    /// <summary>Output: ULONG protocol version.</summary>
    public static readonly uint IoctlGetVersion = CtlCode(DeviceType, 0x800, MethodBuffered, FileReadData);

    /// <summary>Output: one or more ORCHARD_MM_FRAME records. Pends until at least one frame exists.</summary>
    public static readonly uint IoctlReadFrames = CtlCode(DeviceType, 0x801, MethodBuffered, FileReadData);

    /// <summary>Input: ULONG DeviceIndex (0xFFFFFFFF = all), ULONG Enable (0/1).</summary>
    public static readonly uint IoctlSetMultitouch = CtlCode(DeviceType, 0x802, MethodBuffered, FileWriteData);

    /// <summary>Output: ULONG count, then count x { ULONG DeviceIndex; USHORT ProductId; USHORT Flags }.</summary>
    public static readonly uint IoctlGetDevices = CtlCode(DeviceType, 0x803, MethodBuffered, FileReadData);

    public const int FrameSize = 160;
    public const int FrameDataCapacity = 136;
    public const uint FrameFlagFramesDroppedBefore = 0x1;
}

/// <summary>One raw report forwarded by the filter. Data starts at the report ID (no 0xA1 header).</summary>
public sealed record FilterFrame(uint DeviceIndex, ulong InterruptTime100ns, ushort ProductId, uint Flags, byte[] Data)
{
    /// <summary>Parses consecutive ORCHARD_MM_FRAME records from an IOCTL output buffer.</summary>
    public static IReadOnlyList<FilterFrame> ParseMany(ReadOnlySpan<byte> buffer)
    {
        var frames = new List<FilterFrame>();
        while (buffer.Length >= FilterProtocol.FrameSize)
        {
            var f = buffer[..FilterProtocol.FrameSize];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(f);
            if (size != FilterProtocol.FrameSize)
            {
                throw new InvalidDataException($"Unexpected frame size {size}; driver and app protocol versions differ.");
            }

            uint deviceIndex = BinaryPrimitives.ReadUInt32LittleEndian(f[4..]);
            ulong time = BinaryPrimitives.ReadUInt64LittleEndian(f[8..]);
            ushort productId = BinaryPrimitives.ReadUInt16LittleEndian(f[16..]);
            ushort length = BinaryPrimitives.ReadUInt16LittleEndian(f[18..]);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(f[20..]);
            if (length > FilterProtocol.FrameDataCapacity)
            {
                throw new InvalidDataException($"Frame length {length} exceeds capacity.");
            }

            frames.Add(new FilterFrame(deviceIndex, time, productId, flags, f.Slice(24, length).ToArray()));
            buffer = buffer[FilterProtocol.FrameSize..];
        }

        return frames;
    }

    /// <summary>Writes this frame in the driver's layout (used by tests and by a future replay tool).</summary>
    public byte[] ToBytes()
    {
        if (Data.Length > FilterProtocol.FrameDataCapacity)
        {
            throw new InvalidOperationException("Frame data too long.");
        }

        var b = new byte[FilterProtocol.FrameSize];
        BinaryPrimitives.WriteUInt32LittleEndian(b, FilterProtocol.FrameSize);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), DeviceIndex);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), InterruptTime100ns);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), ProductId);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), (ushort)Data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), Flags);
        Data.CopyTo(b, 24);
        return b;
    }
}
