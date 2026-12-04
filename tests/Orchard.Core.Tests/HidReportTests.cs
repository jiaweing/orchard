using Orchard.Core.Hid;

namespace Orchard.Core.Tests;

/// <summary>
/// Report samples are taken from the public sources listed in docs/apple-hid-reference.md
/// (AppleWKHelper.ahk / uxsoft AppleWirelessKeyboard for the A1314; mackeys-win observations
/// and the Magic Keyboard 2021 descriptor dump for report 0x90).
/// </summary>
public class HidReportTests
{
    [Theory]
    [InlineData(new byte[] { 0x11, 0x00 }, false, false)]
    [InlineData(new byte[] { 0x11, 0x10 }, true, false)]
    [InlineData(new byte[] { 0x11, 0x08 }, false, true)]
    [InlineData(new byte[] { 0x11, 0x18 }, true, true)]
    [InlineData(new byte[] { 0x00, 0x10 }, true, false)]
    public void A1314FnReport(byte[] report, bool fn, bool eject)
    {
        Assert.True(AppleHidReports.TryParseA1314FnReport(report, out var state));
        Assert.Equal(fn, state.Fn);
        Assert.Equal(eject, state.Eject);
    }

    [Theory]
    [InlineData(new byte[] { 0x13, 0x03 })]           // power button report
    [InlineData(new byte[] { 0x11 })]                 // too short
    [InlineData(new byte[] { 0x00, 0x41 })]           // report 0 with unknown bits: not ours
    [InlineData(new byte[] { 0x01, 0x00, 0x00, 0x04, 0, 0, 0, 0, 0, 0x02 })] // keyboard report 1
    public void A1314FnReport_RejectsOtherReports(byte[] report)
    {
        Assert.False(AppleHidReports.TryParseA1314FnReport(report, out _));
    }

    [Theory]
    [InlineData(new byte[] { 0x90, 0x01, 0x64 }, 100)] // observed over USB
    [InlineData(new byte[] { 0x90, 0x00, 0x64 }, 100)] // observed over Bluetooth
    [InlineData(new byte[] { 0x90, 0x02, 0x2D }, 45)]
    [InlineData(new byte[] { 0x90, 0x00, 0xFF }, 100)] // logical max is 255: clamp
    public void BatteryReport(byte[] report, int percent)
    {
        Assert.True(AppleHidReports.TryParseBatteryReport(report, out var reading));
        Assert.Equal(percent, reading.Percent);
        Assert.Null(reading.Charging);
    }

    [Theory]
    [InlineData(new byte[] { 0x91, 0x00, 0x64 })]
    [InlineData(new byte[] { 0x90, 0x00 })]
    [InlineData(new byte[0])]
    public void BatteryReport_RejectsOthers(byte[] report)
    {
        Assert.False(AppleHidReports.TryParseBatteryReport(report, out _));
    }

    [Fact]
    public void BatteryFromDescriptorUsages()
    {
        var r = AppleHidReports.BatteryFromUsages(80, true);
        Assert.NotNull(r);
        Assert.Equal(80, r.Percent);
        Assert.True(r.Charging);
        Assert.Null(AppleHidReports.BatteryFromUsages(null, false));
        Assert.Equal(100, AppleHidReports.BatteryFromUsages(255, null)!.Percent);
    }

    [Theory]
    [InlineData(0x00FF)] // Linux HID_UP_CUSTOM (USB A1843)
    [InlineData(0xFF00)] // HID_UP_MSVENDOR (Bluetooth A1843)
    [InlineData(0xFF01)] // HID_UP_HPVENDOR2 (Magic Keyboard 2021 BLE descriptor)
    public void FnUsageOnAnyAppleVendorPage(int page)
    {
        var state = AppleHidReports.FromUsages([new HidUsage((ushort)page, 0x0003)]);
        Assert.True(state.Fn);
        Assert.False(state.Eject);
    }

    [Fact]
    public void EjectIsConsumerB8()
    {
        var state = AppleHidReports.FromUsages([new HidUsage(0x0C, 0x00B8), new HidUsage(0x07, 0x04)]);
        Assert.True(state.Eject);
        Assert.False(state.Fn);
    }

    [Fact]
    public void OtherUsagesAreNotFn()
    {
        var state = AppleHidReports.FromUsages([new HidUsage(0xFF00, 0x0004), new HidUsage(0x0C, 0x00E9)]);
        Assert.False(state.Fn);
        Assert.False(state.Eject);
    }

    [Fact]
    public void BatteryCollectionIsFF00_0014()
    {
        Assert.True(AppleHidReports.IsBatteryCollection(0xFF00, 0x0014));
        Assert.False(AppleHidReports.IsBatteryCollection(0xFF00, 0x0001));
    }
}
