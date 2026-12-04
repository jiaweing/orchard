using System.Buffers.Binary;

namespace Orchard.Core.Gestures;

/// <summary>
/// Encoder/decoder for the TOUCHPAD_PARAMETERS (version 1) structure used by
/// SystemParametersInfo(SPI_GETTOUCHPADPARAMETERS / SPI_SETTOUCHPADPARAMETERS), Windows 11 24H2+.
/// Layout (44 bytes): versionNumber, maxSupportedContacts, legacyTouchpadFeatures,
/// a DWORD of status bits, a DWORD of setting bits, sensitivityLevel, cursorSpeed,
/// feedbackIntensity, clickForceSensitivity, rightClickZoneWidth, rightClickZoneHeight.
/// </summary>
public sealed class TouchpadParameters
{
    public const int Size = 44;
    public const uint Version1 = 1;

    private const int StatusOffset = 12;
    private const int SettingsOffset = 16;

    // Status bits (read-only).
    private const uint TouchpadPresentBit = 1u << 0;
    private const uint LegacyTouchpadPresentBit = 1u << 1;
    private const uint ExternalMousePresentBit = 1u << 2;
    private const uint TouchpadEnabledBit = 1u << 3;
    private const uint TouchpadActiveBit = 1u << 4;

    // Setting bits.
    private const uint TapEnabledBit = 1u << 2;
    private const uint TapAndDragEnabledBit = 1u << 3;
    private const uint TwoFingerTapEnabledBit = 1u << 4;
    private const uint RightClickZoneEnabledBit = 1u << 5;
    private const uint PanEnabledBit = 1u << 7;
    private const uint ZoomEnabledBit = 1u << 8;
    private const uint ScrollDirectionReversedBit = 1u << 9;

    private readonly byte[] data;

    public TouchpadParameters(byte[] data)
    {
        if (data.Length < Size)
        {
            throw new ArgumentException($"TOUCHPAD_PARAMETERS needs {Size} bytes.", nameof(data));
        }

        this.data = data;
    }

    /// <summary>A zeroed buffer with versionNumber = 1, ready for SPI_GETTOUCHPADPARAMETERS.</summary>
    public static TouchpadParameters CreateForQuery()
    {
        var p = new TouchpadParameters(new byte[Size]);
        BinaryPrimitives.WriteUInt32LittleEndian(p.data, Version1);
        return p;
    }

    public byte[] Buffer => data;

    public uint VersionNumber => BinaryPrimitives.ReadUInt32LittleEndian(data);

    public uint MaxSupportedContacts => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));

    public bool TouchpadPresent => Status(TouchpadPresentBit);

    public bool LegacyTouchpadPresent => Status(LegacyTouchpadPresentBit);

    public bool ExternalMousePresent => Status(ExternalMousePresentBit);

    public bool TouchpadEnabled => Status(TouchpadEnabledBit);

    public bool TouchpadActive => Status(TouchpadActiveBit);

    public bool TapEnabled { get => Setting(TapEnabledBit); set => SetSetting(TapEnabledBit, value); }

    public bool TapAndDragEnabled { get => Setting(TapAndDragEnabledBit); set => SetSetting(TapAndDragEnabledBit, value); }

    public bool TwoFingerTapEnabled { get => Setting(TwoFingerTapEnabledBit); set => SetSetting(TwoFingerTapEnabledBit, value); }

    public bool RightClickZoneEnabled { get => Setting(RightClickZoneEnabledBit); set => SetSetting(RightClickZoneEnabledBit, value); }

    public bool PanEnabled { get => Setting(PanEnabledBit); set => SetSetting(PanEnabledBit, value); }

    public bool ZoomEnabled { get => Setting(ZoomEnabledBit); set => SetSetting(ZoomEnabledBit, value); }

    public bool ScrollDirectionReversed { get => Setting(ScrollDirectionReversedBit); set => SetSetting(ScrollDirectionReversedBit, value); }

    /// <summary>Copy the SPI-settable parts of a gesture configuration into this structure.</summary>
    public void Apply(TouchpadGestureConfig c)
    {
        TapEnabled = c.TapToClick;
        TapAndDragEnabled = c.TapAndDrag;
        TwoFingerTapEnabled = c.TwoFingerRightClick;
        RightClickZoneEnabled = c.RightClickZone;
        PanEnabled = c.TwoFingerScroll;
        ZoomEnabled = c.PinchToZoom;
        ScrollDirectionReversed = !c.NaturalScrolling;
    }

    private bool Status(uint bit) => (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(StatusOffset)) & bit) != 0;

    private bool Setting(uint bit) => (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(SettingsOffset)) & bit) != 0;

    private void SetSetting(uint bit, bool on)
    {
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(SettingsOffset));
        v = on ? v | bit : v & ~bit;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(SettingsOffset), v);
    }
}
