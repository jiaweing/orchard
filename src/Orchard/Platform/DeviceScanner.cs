using System.Text;
using Microsoft.Win32.SafeHandles;
using Orchard.Core.Battery;
using Orchard.Core.Devices;
using Orchard.Core.Hid;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>One HID top-level collection of an Apple device.</summary>
internal sealed record AppleCollection(string Path, HidDeviceId Id, ushort UsagePage, ushort Usage, ushort InputLength, ushort FeatureLength, HidCollectionCaps Caps);

/// <summary>A physical Apple device (all its collections grouped by container ID).</summary>
internal sealed class AppleDevice
{
    public required string Key { get; init; }

    public required string Name { get; init; }

    public required AppleDeviceKind Kind { get; init; }

    public required ushort ProductId { get; init; }

    public required DeviceTransport Transport { get; init; }

    public required IReadOnlyList<AppleCollection> Collections { get; init; }

    public BatteryReading? Battery { get; set; }

    /// <summary>Identity that survives a driver changing the container ID (product + connection).</summary>
    public string StableKey => $"{ProductId:X4}-{Transport}";

    /// <summary>Fn can be read from user mode: a separate collection declares the Fn usage (runtime probe).</summary>
    public bool FnReadable => FnProbe.HasSeparateFnCollection(Collections.Select(c => c.Caps));

    /// <summary>A Precision Touchpad collection (digitizer page 0x0D, usage 0x05) exists: a PTP driver is active.</summary>
    public bool HasPrecisionTouchpad => Collections.Any(c => c.UsagePage == 0x0D && c.Usage == 0x05);

    public string TransportText => Transport switch
    {
        DeviceTransport.Usb => "USB",
        DeviceTransport.Bluetooth => "Bluetooth",
        DeviceTransport.BluetoothLe => "Bluetooth LE",
        _ => "unknown connection",
    };
}

/// <summary>Finds Apple HID devices with SetupAPI and reads what it can (name, collections, battery).</summary>
internal static class DeviceScanner
{
    public static List<AppleDevice> Scan()
    {
        Hid.HidD_GetHidGuid(out Guid hidGuid);
        var groups = new Dictionary<string, List<(AppleCollection Col, string? Product)>>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in SetupApi.GetInterfacePaths(hidGuid))
        {
            if (!HidDeviceId.TryParse(path, out HidDeviceId id) || !id.IsApple)
            {
                continue;
            }

            AppleCollection? col = Probe(path, id, out string? product);
            if (col is null)
            {
                continue;
            }

            string key = CfgMgr.GetInterfaceGuid(path, CfgMgr.DEVPKEY_Device_ContainerId)?.ToString()
                ?? $"{id.ProductId:X4}-{id.Transport}";
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
            }

            list.Add((col, product));
        }

        var devices = new List<AppleDevice>();
        foreach ((string key, var cols) in groups)
        {
            AppleCollection first = cols[0].Col;
            ushort pid = first.Id.ProductId;
            AppleDeviceKind kind = AppleDeviceCatalog.Find(pid)?.Kind
                ?? cols.Select(c => AppleDeviceCatalog.ClassifyCollection(c.Col.UsagePage, c.Col.Usage)).FirstOrDefault(k => k != AppleDeviceKind.Unknown);
            string name = AppleDeviceCatalog.Find(pid)?.Name
                ?? cols.Select(c => c.Product).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))
                ?? $"Apple device {pid:X4}";

            var device = new AppleDevice
            {
                Key = key,
                Name = name,
                Kind = kind,
                ProductId = pid,
                Transport = first.Id.Transport,
                Collections = cols.Select(c => c.Col).ToList(),
            };
            device.Battery = ReadBattery(device);
            devices.Add(device);
        }

        return devices.OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
    }

    private static AppleCollection? Probe(string path, HidDeviceId id, out string? product)
    {
        product = null;
        using SafeFileHandle h = Kernel32.OpenQueryOnly(path);
        if (h.IsInvalid)
        {
            return null;
        }

        if (!Hid.HidD_GetPreparsedData(h, out nint pp))
        {
            return null;
        }

        using HidDecoder decoder = HidDecoder.FromHandle(pp);
        Hid.HIDP_CAPS caps = decoder.Caps;
        var buffer = new byte[256];
        if (Hid.HidD_GetProductString(h, buffer, buffer.Length))
        {
            product = Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        }

        return new AppleCollection(path, id, caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.FeatureReportByteLength, decoder.DescribeInput());
    }

    /// <summary>
    /// Battery: (1) Apple report 0x90 from the vendor collection FF00:0014, read as an input or feature
    /// report (that collection is not opened exclusively by Windows); (2) over USB, the keyboard's WinUSB-bound
    /// MI_00 interface or the trackpad driver; (3) the Bluetooth battery device property.
    /// </summary>
    public static BatteryReading? ReadBattery(AppleDevice device)
    {
        foreach (AppleCollection col in device.Collections.OrderByDescending(c => AppleHidReports.IsBatteryCollection(c.UsagePage, c.Usage)))
        {
            if (col.UsagePage is 0x01 && col.Usage is 0x02 or 0x06)
            {
                continue; // mouse/keyboard collections are held exclusively by Windows
            }

            if (TryReadBatteryReport(col) is { } reading)
            {
                return reading;
            }
        }

        // Magic Keyboard over USB: the battery report comes on interface MI_00, readable when it is bound to WinUSB.
        if (device.Kind == AppleDeviceKind.Keyboard && device.Transport == DeviceTransport.Usb && WinUsbBattery.Read(device.ProductId) is { } usb)
        {
            return usb;
        }

        // Magic Trackpad with the MagicTrackpad2ForWindows driver: ask the driver (USB pipe / Bluetooth control device).
        if (device.Kind == AppleDeviceKind.Trackpad && device.HasPrecisionTouchpad && TrackpadDriverClient.ReadBattery() is { } driverPercent)
        {
            return new BatteryReading(driverPercent, null, "Trackpad driver");
        }

        foreach (AppleCollection col in device.Collections)
        {
            if (ReadBluetoothBatteryProperty(col.Path) is { } bt)
            {
                return bt;
            }
        }

        return null;
    }

    private static BatteryReading? TryReadBatteryReport(AppleCollection col)
    {
        using SafeFileHandle h = Kernel32.OpenReadWrite(col.Path);
        if (h.IsInvalid)
        {
            return null;
        }

        foreach ((ushort length, bool feature) in new[] { (col.InputLength, false), (col.FeatureLength, true) })
        {
            if (length < 3)
            {
                continue;
            }

            var report = new byte[length];
            report[0] = AppleHidReports.BatteryReportId;
            bool ok = feature ? Hid.HidD_GetFeature(h, report, report.Length) : Hid.HidD_GetInputReport(h, report, report.Length);
            if (!ok)
            {
                continue;
            }

            if (Hid.HidD_GetPreparsedData(h, out nint pp))
            {
                using HidDecoder dec = HidDecoder.FromHandle(pp);
                Hid.HIDP_REPORT_TYPE type = feature ? Hid.HIDP_REPORT_TYPE.Feature : Hid.HIDP_REPORT_TYPE.Input;
                if (AppleHidReports.BatteryFromUsages(dec.AbsoluteStateOfCharge(report, type), dec.Charging(report, type)) is { } decoded)
                {
                    return decoded;
                }
            }

            if (AppleHidReports.TryParseBatteryReport(report, out BatteryReading reading))
            {
                return reading;
            }
        }

        return null;
    }

    private static BatteryReading? ReadBluetoothBatteryProperty(string interfacePath)
    {
        string? instanceId = CfgMgr.GetInterfaceString(interfacePath, CfgMgr.DEVPKEY_Device_InstanceId);
        if (instanceId is null || CfgMgr.CM_Locate_DevNodeW(out uint node, instanceId, 0) != CfgMgr.CR_SUCCESS)
        {
            return null;
        }

        // The property sits on the Bluetooth device node; walk up a few parents from the HID collection.
        for (int depth = 0; depth < 4; depth++)
        {
            byte[]? value = CfgMgr.GetDevNodeProperty(node, CfgMgr.DEVPKEY_Bluetooth_Battery, out uint type);
            if (value is { Length: >= 1 } && type == CfgMgr.DEVPROP_TYPE_BYTE && value[0] <= 100)
            {
                return new BatteryReading(value[0], null, "Bluetooth");
            }

            if (CfgMgr.CM_Get_Parent(out uint parent, node, 0) != CfgMgr.CR_SUCCESS)
            {
                break;
            }

            node = parent;
        }

        return null;
    }
}
