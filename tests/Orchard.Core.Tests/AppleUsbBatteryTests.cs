using Orchard.Core.Battery;
using Orchard.Core.Hid;

namespace Orchard.Core.Tests;

/// <summary>Battery report 0x90 from the Magic Keyboard USB-C (A3203) interface MI_00, read over WinUSB.</summary>
public class AppleUsbBatteryTests
{
    // The HID report descriptor of MI_00 on a real A3203 (263 bytes, read with GET_DESCRIPTOR 0x22).
    private const string A3203Descriptor =
        "06 00 FF 09 0B A1 01 06 00 FF 09 0B 15 00 26 FF 00 75 08 96 04 00 85 E0 81 22 09 0B 96 01 00 85 9A 81 22 C0 " +
        "06 00 FF 09 14 A1 01 85 90 05 84 75 01 95 03 15 00 25 01 09 61 05 85 09 44 09 46 81 02 95 05 81 01 75 08 95 01 " +
        "15 00 26 FF 00 09 65 81 02 C0 06 00 FF 09 14 A1 01 85 9B 05 84 75 01 95 03 15 00 25 01 09 61 05 85 09 44 09 46 " +
        "81 02 95 05 81 01 75 08 95 01 15 00 26 FF 00 09 65 81 02 75 08 95 01 15 00 26 FF 00 09 6E 81 02 75 08 95 01 15 " +
        "00 26 FF 00 09 6C 81 02 75 08 95 01 15 00 26 FF 00 09 6D 81 02 75 08 95 04 15 00 26 FF 00 09 6F 81 02 75 08 95 " +
        "04 15 00 26 FF 00 09 70 81 02 C0 06 00 FF 09 14 A1 01 85 9C 05 84 75 08 95 01 15 00 26 FF 00 09 71 81 02 75 08 " +
        "95 04 15 00 26 FF 00 09 73 81 02 75 08 95 01 15 00 26 FF 00 09 72 81 02 75 08 95 04 15 00 26 FF 00 09 74 81 02 C0 " +
        "00 00 00 00";

    private static byte[] Hex(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => Convert.ToByte(b, 16)).ToArray();

    [Fact]
    public void FindsChargeAndChargingInTheRealDescriptor()
    {
        UsbBatteryLayout layout = AppleUsbBattery.LayoutFrom(Hex(A3203Descriptor));

        Assert.Equal(16, layout.Charge.BitOffset);
        Assert.Equal(8, layout.Charge.BitSize);
        Assert.NotNull(layout.Charging);
        Assert.Equal(9, layout.Charging!.Value.BitOffset);
        Assert.Equal(1, layout.Charging.Value.BitSize);
        Assert.Equal(AppleUsbBattery.DefaultLayout, layout);
    }

    [Fact]
    public void ShortUsagesTakeThePageInEffectWhenTheyAppear()
    {
        // 05 84 09 61 05 85 09 44: usage 0x61 is on the Power Device page, 0x44 on the Battery System page.
        IReadOnlyList<HidInputField> fields = HidReportDescriptor.InputFields(Hex(A3203Descriptor));
        HidInputField first = fields.First(f => f.ReportId == 0x90);

        Assert.Equal(AppleHidReports.PagePowerDevice, first.UsagePage);
        Assert.Equal(0x61, first.Usage);
        Assert.Equal(8, first.BitOffset);
    }

    [Fact]
    public void FieldsOfOtherReportsCountTheirOwnBits()
    {
        // Report 0x9B repeats 0x90's layout, then adds more bytes.
        HidInputField? charge = HidReportDescriptor.FindInput(Hex(A3203Descriptor), 0x9B, AppleHidReports.PageBatterySystem, 0x65);
        HidInputField? next = HidReportDescriptor.FindInput(Hex(A3203Descriptor), 0x9B, AppleHidReports.PageBatterySystem, 0x6E);

        Assert.Equal(16, charge?.BitOffset);
        Assert.Equal(24, next?.BitOffset);
    }

    [Theory]
    [InlineData("90 03 5D", 93, true)]   // seen on the dev PC while charging over USB
    [InlineData("90 05 64", 100, false)] // full: bit 2 (fully charged) instead of bit 1
    [InlineData("90 01 00", 0, false)]
    [InlineData("90 02 32 00 00", 50, true)]
    public void ParsesReport90(string report, int percent, bool charging)
    {
        UsbBatteryLayout layout = AppleUsbBattery.LayoutFrom(Hex(A3203Descriptor));

        Assert.True(AppleUsbBattery.TryParse(Hex(report), layout, out BatteryReading reading));
        Assert.Equal(percent, reading.Percent);
        Assert.Equal(charging, reading.Charging);
        Assert.Equal("USB", reading.Source);
    }

    [Theory]
    [InlineData("9B 03 5D 5D 01 00 86 02 00 00 00 00 00 00")] // another report
    [InlineData("90 03")]                                     // too short for the charge byte
    [InlineData("90")]
    [InlineData("")]
    [InlineData("90 03 65")]                                  // 101 is not a percentage
    [InlineData("90 03 FF")]
    public void RejectsOtherOrBrokenReports(string report) =>
        Assert.False(AppleUsbBattery.TryParse(Hex(report), AppleUsbBattery.DefaultLayout, out _));

    [Fact]
    public void FallsBackToTheA3203LayoutWhenTheDescriptorHasNoBatteryReport()
    {
        Assert.Equal(AppleUsbBattery.DefaultLayout, AppleUsbBattery.LayoutFrom([]));
        Assert.Equal(AppleUsbBattery.DefaultLayout, AppleUsbBattery.LayoutFrom(Hex("06 00 FF 09 0B A1 01 85 E0 75 08 95 04 09 0B 81 02 C0")));
    }

    [Fact]
    public void ChargingIsUnknownWhenTheDescriptorDoesNotDeclareIt()
    {
        // Report 0x90 with only a charge byte (usage 0x85:0x65).
        UsbBatteryLayout layout = AppleUsbBattery.LayoutFrom(Hex("05 85 09 65 A1 01 85 90 75 08 95 01 15 00 26 FF 00 09 65 81 02 C0"));

        Assert.Equal(8, layout.Charge.BitOffset);
        Assert.Null(layout.Charging);
        Assert.True(AppleUsbBattery.TryParse(Hex("90 2A"), layout, out BatteryReading reading));
        Assert.Equal(42, reading.Percent);
        Assert.Null(reading.Charging);
    }

    [Fact]
    public void SurvivesTruncatedAndHostileDescriptors()
    {
        byte[] descriptor = Hex(A3203Descriptor);
        for (int length = 0; length < descriptor.Length; length++)
        {
            _ = AppleUsbBattery.LayoutFrom(descriptor.AsSpan(0, length));
        }

        var random = new Random(1234);
        for (int n = 0; n < 2000; n++)
        {
            var junk = new byte[random.Next(0, 300)];
            random.NextBytes(junk);
            _ = HidReportDescriptor.InputFields(junk);
        }

        // Long item, then a huge report count and a usage range that must not run away.
        _ = HidReportDescriptor.InputFields(Hex("FE 02 00 AA BB 05 85 75 20 97 FF FF FF 7F 19 00 2A FF FF 81 02"));
    }

    [Fact]
    public void ControlRequestsAreReadOnlyHidRequests()
    {
        AppleUsbBattery.ControlRequest report = AppleUsbBattery.GetBatteryReport(0);
        AppleUsbBattery.ControlRequest descriptor = AppleUsbBattery.GetReportDescriptor(0);

        // Device-to-host (bit 7 set) only: class GET_REPORT for input report 0x90, standard GET_DESCRIPTOR for 0x22.
        Assert.Equal(new AppleUsbBattery.ControlRequest(0xA1, 0x01, 0x0190, 0, 64), report);
        Assert.Equal(new AppleUsbBattery.ControlRequest(0x81, 0x06, 0x2200, 0, 1024), descriptor);
    }

    [Theory]
    [InlineData(@"\\?\usb#vid_05ac&pid_0320&mi_00#7&261d925a&0&0000#{6e8f2a41-1d7b-4c1e-9b0a-0c4a5f0d3b21}", true)]
    [InlineData(@"\\?\USB#VID_05AC&PID_0320&MI_00#7&261D925A&0&0000#{6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}", true)]
    [InlineData(@"\\?\usb#vid_05ac&pid_0320&mi_01#7&261d925a&0&0001#{6e8f2a41-1d7b-4c1e-9b0a-0c4a5f0d3b21}", false)]
    [InlineData(@"\\?\usb#vid_05ac&pid_0321&mi_00#7&261d925a&0&0000#{6e8f2a41-1d7b-4c1e-9b0a-0c4a5f0d3b21}", false)]
    [InlineData(@"\\?\usb#vid_046d&pid_0320&mi_00#7&261d925a&0&0000#{6e8f2a41-1d7b-4c1e-9b0a-0c4a5f0d3b21}", false)]
    public void MatchesOnlyThatDevicesFirstInterface(string path, bool expected) =>
        Assert.Equal(expected, AppleUsbBattery.IsBatteryInterfacePath(path, 0x0320));

    [Fact]
    public void ReadsInterfaceGuidsFromRegistryValues()
    {
        IReadOnlyList<Guid> guids = AppleUsbBattery.InterfaceGuids(
            new[] { "{6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}", "{11111111-2222-3333-4444-555555555555}", "not a guid" },
            " {AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE} ",
            null,
            42);

        Assert.Equal(
            [AppleUsbBattery.InterfaceGuid, new Guid("11111111-2222-3333-4444-555555555555"), new Guid("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE")],
            guids);
    }
}
