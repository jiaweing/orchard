using System.Globalization;
using System.Text.RegularExpressions;

namespace Orchard.Core.Devices;

/// <summary>How the device is attached, as far as we can tell from its Windows device path.</summary>
public enum DeviceTransport
{
    Unknown,
    Usb,
    Bluetooth,
    BluetoothLe,
}

/// <summary>
/// Identity information parsed from a Windows HID device interface path or hardware ID, for example
/// <c>\\?\HID#VID_05AC&amp;PID_0267&amp;MI_01&amp;Col01#...</c> (USB) or
/// <c>\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&amp;0001004c_PID&amp;0267&amp;Col01#...</c> (Bluetooth classic).
/// </summary>
public sealed record HidDeviceId(ushort VendorId, ushort ProductId, DeviceTransport Transport, int? Collection, int? Interface)
{
    /// <summary>USB-IF vendor ID used by Apple on USB.</summary>
    public const ushort AppleUsbVendorId = 0x05AC;

    /// <summary>Bluetooth SIG company identifier used by Apple over Bluetooth.</summary>
    public const ushort AppleBluetoothVendorId = 0x004C;

    // HID-over-GATT (BLE) devices use this service UUID in their HID path.
    private const string HidOverGattUuid = "00001812-0000-1000-8000-00805f9b34fb";

    // Bluetooth classic HID profile service UUID.
    private const string BluetoothHidUuid = "00001124-0000-1000-8000-00805f9b34fb";

    private static readonly Regex UsbVidPid = new(@"VID_(?<vid>[0-9A-F]{4})&PID_(?<pid>[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Bluetooth: "_VID&0001004c_PID&0267". The first four hex digits are the vendor ID source
    // (0001 = Bluetooth SIG, 0002 = USB-IF; BLE paths use two digits, e.g. "02046d"), the last four are the vendor ID.
    private static readonly Regex BtVidPid = new(@"VID&(?<src>[0-9A-F]{2,4}?)(?<vid>[0-9A-F]{4})_PID&(?<pid>[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Col = new(@"&COL(?<n>[0-9A-F]{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Mi = new(@"&MI_(?<n>[0-9A-F]{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when the vendor is Apple (USB 0x05AC or Bluetooth 0x004C).</summary>
    public bool IsApple => VendorId is AppleUsbVendorId or AppleBluetoothVendorId;

    public static bool TryParse(string? path, out HidDeviceId id)
    {
        id = null!;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        ushort vid, pid;
        DeviceTransport transport;

        Match bt = BtVidPid.Match(path);
        if (bt.Success)
        {
            vid = ushort.Parse(bt.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            pid = ushort.Parse(bt.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            transport = path.Contains(HidOverGattUuid, StringComparison.OrdinalIgnoreCase)
                ? DeviceTransport.BluetoothLe
                : DeviceTransport.Bluetooth;
        }
        else
        {
            Match usb = UsbVidPid.Match(path);
            if (!usb.Success)
            {
                return false;
            }

            vid = ushort.Parse(usb.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            pid = ushort.Parse(usb.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            transport = path.Contains(BluetoothHidUuid, StringComparison.OrdinalIgnoreCase) || path.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase)
                ? DeviceTransport.Bluetooth
                : path.Contains("USB", StringComparison.OrdinalIgnoreCase) || path.Contains("HID#VID_", StringComparison.OrdinalIgnoreCase) || path.StartsWith("HID\\VID_", StringComparison.OrdinalIgnoreCase)
                    ? DeviceTransport.Usb
                    : DeviceTransport.Unknown;
        }

        Match col = Col.Match(path);
        Match mi = Mi.Match(path);
        id = new HidDeviceId(
            vid,
            pid,
            transport,
            col.Success ? int.Parse(col.Groups["n"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null,
            mi.Success ? int.Parse(mi.Groups["n"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null);
        return true;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"VID {VendorId:X4} PID {ProductId:X4} ({Transport})");
}
