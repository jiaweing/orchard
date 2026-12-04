namespace Orchard.MagicMouse.Protocol;

/// <summary>
/// The feature reports that switch a Magic Mouse into multitouch-reporting mode.
/// Byte values from Linux drivers/hid/hid-magicmouse.c, magicmouse_enable_multitouch().
///
/// These cannot be sent from user mode with HidD_SetFeature: report 0xF1 is not declared
/// in the mouse's HID report descriptor, and the mouse collection is opened exclusively by
/// Windows. The OrchardMagicMouse kernel filter sends them as a raw Bluetooth HID SET_REPORT on
/// the L2CAP control channel. They live here so that the C side and the C# side, and the
/// unit tests, share one definition.
/// </summary>
public static class MagicMouseCommands
{
    /// <summary>Magic Mouse 2 and USB-C: feature report 0xF1, payload 02 01.</summary>
    public static ReadOnlySpan<byte> EnableMultitouchMouse2 => [0xF1, 0x02, 0x01];

    /// <summary>
    /// Magic Mouse 2 and USB-C, multitouch off. Not in the Linux driver. One third-party
    /// project reports it works on the USB-C model; that is unverified here.
    /// </summary>
    public static ReadOnlySpan<byte> DisableMultitouchMouse2Unverified => [0xF1, 0x02, 0x00];

    /// <summary>First-generation Magic Mouse: feature report 0xD7, payload 01.</summary>
    public static ReadOnlySpan<byte> EnableMultitouchMouse1 => [0xD7, 0x01];

    /// <summary>
    /// Bluetooth HID Profile transaction header for SET_REPORT (0x5) with report type Feature (0x3).
    /// </summary>
    public const byte BluetoothSetReportFeature = 0x53;

    /// <summary>Bluetooth HID HANDSHAKE result: successful.</summary>
    public const byte BluetoothHandshakeSuccessful = 0x00;

    /// <summary>
    /// Builds the bytes that go on the L2CAP HID control channel (PSM 0x11):
    /// the SET_REPORT(Feature) header followed by the report (report ID first).
    /// </summary>
    public static byte[] BuildBluetoothSetFeature(ReadOnlySpan<byte> reportWithId)
    {
        if (reportWithId.IsEmpty)
        {
            throw new ArgumentException("The report must include its report ID.", nameof(reportWithId));
        }

        var packet = new byte[reportWithId.Length + 1];
        packet[0] = BluetoothSetReportFeature;
        reportWithId.CopyTo(packet.AsSpan(1));
        return packet;
    }

    /// <summary>The enable command for a given product ID, or empty when it is not a Magic Mouse.</summary>
    public static ReadOnlySpan<byte> EnableMultitouchFor(ushort productId) => productId switch
    {
        AppleIds.MagicMouse2 or AppleIds.MagicMouseUsbC => EnableMultitouchMouse2,
        AppleIds.MagicMouse1 => EnableMultitouchMouse1,
        _ => [],
    };
}
