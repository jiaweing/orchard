using Orchard.Core.Hid;

namespace Orchard.Core.Battery;

/// <summary>Where the charge and the charging flag sit in battery report 0x90.</summary>
public sealed record UsbBatteryLayout(HidInputField Charge, HidInputField? Charging);

/// <summary>
/// Battery over USB for Apple keyboards whose battery reports come on USB interface MI_00 ("Device Management"),
/// such as the Magic Keyboard with USB-C (2024, PID 0x0320). When that interface is bound to Microsoft's WinUSB
/// driver, Orchard asks it for input report 0x90 with a HID GET_REPORT control request. Read-only: Orchard sends
/// only GET_DESCRIPTOR and GET_REPORT.
/// </summary>
public static class AppleUsbBattery
{
    /// <summary>The DeviceInterfaceGUID the WinUSB bind gives MI_00 (Orchard also reads whatever GUID the device's registry entry names).</summary>
    public static readonly Guid InterfaceGuid = new("6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21");

    public const byte ReportId = AppleHidReports.BatteryReportId;

    /// <summary>Report 0x90 on the A3203, as its descriptor declares it: flags in byte 1 (bit 1 = charging), charge in byte 2.</summary>
    public static readonly UsbBatteryLayout DefaultLayout = new(
        new HidInputField(ReportId, 16, 8, AppleHidReports.PageBatterySystem, AppleHidReports.UsageBatteryAbsoluteStateOfCharge),
        new HidInputField(ReportId, 9, 1, AppleHidReports.PageBatterySystem, AppleHidReports.UsageBatteryCharging));

    /// <summary>Request type, request, value, index and length of a USB control transfer.</summary>
    public readonly record struct ControlRequest(byte RequestType, byte Request, ushort Value, ushort Index, ushort Length);

    /// <summary>Standard GET_DESCRIPTOR for the interface's HID report descriptor (type 0x22).</summary>
    public static ControlRequest GetReportDescriptor(byte interfaceNumber) => new(0x81, 0x06, 0x2200, interfaceNumber, 1024);

    /// <summary>HID class GET_REPORT for input report 0x90 (report type 1 = input).</summary>
    public static ControlRequest GetBatteryReport(byte interfaceNumber) => new(0xA1, 0x01, 0x0100 | ReportId, interfaceNumber, 64);

    /// <summary>Charge and charging positions from the interface's report descriptor; the A3203 layout if it does not declare them.</summary>
    public static UsbBatteryLayout LayoutFrom(ReadOnlySpan<byte> descriptor)
    {
        if (HidReportDescriptor.FindInput(descriptor, ReportId, AppleHidReports.PageBatterySystem, AppleHidReports.UsageBatteryAbsoluteStateOfCharge) is not { } charge)
        {
            return DefaultLayout;
        }

        HidInputField? charging = HidReportDescriptor.FindInput(descriptor, ReportId, AppleHidReports.PageBatterySystem, AppleHidReports.UsageBatteryCharging);
        return new UsbBatteryLayout(charge, charging);
    }

    /// <summary>Decodes report 0x90. False if it is another report, too short, or the charge is not a percentage.</summary>
    public static bool TryParse(ReadOnlySpan<byte> report, UsbBatteryLayout layout, out BatteryReading reading)
    {
        reading = null!;
        if (report.Length < 2 || report[0] != ReportId || layout.Charge.Read(report) is not { } charge || charge > 100)
        {
            return false;
        }

        bool? charging = layout.Charging is { } c && c.Read(report) is { } bit ? bit != 0 : null;
        reading = new BatteryReading((int)charge, charging, "USB");
        return true;
    }

    /// <summary>True for a device interface path of an Apple device's MI_00 with this product ID.</summary>
    public static bool IsBatteryInterfacePath(string path, ushort productId) =>
        path.Contains($"vid_05ac&pid_{productId:x4}&mi_00", StringComparison.OrdinalIgnoreCase);

    /// <summary>The registry key under HKLM\SYSTEM\CurrentControlSet\Enum that holds the device's MI_00 instances.</summary>
    public static string EnumKey(ushort productId) => $@"SYSTEM\CurrentControlSet\Enum\USB\VID_05AC&PID_{productId:X4}&MI_00";

    /// <summary>
    /// GUIDs from a DeviceInterfaceGUIDs (REG_MULTI_SZ) or DeviceInterfaceGUID (REG_SZ) value, plus
    /// <see cref="InterfaceGuid"/>. Bad entries are skipped.
    /// </summary>
    public static IReadOnlyList<Guid> InterfaceGuids(params object?[] registryValues)
    {
        var result = new List<Guid> { InterfaceGuid };
        foreach (object? value in registryValues)
        {
            IEnumerable<string> texts = value switch
            {
                string s => [s],
                string[] many => many,
                _ => [],
            };
            foreach (string text in texts)
            {
                if (Guid.TryParse(text?.Trim(), out Guid g) && !result.Contains(g))
                {
                    result.Add(g);
                }
            }
        }

        return result;
    }
}
