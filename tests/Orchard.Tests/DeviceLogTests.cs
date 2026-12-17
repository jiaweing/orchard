using Orchard.Core.Devices;
using Orchard.Native;
using Orchard.Platform;

namespace Orchard.Tests;

/// <summary>#76: orchard.log names the Apple devices Orchard sees, so a report shows whether the keyboard and its driver were found.</summary>
public class DeviceLogTests
{
    [Fact]
    public void NamesKeyboardsDriverAndFnReportsButNoPaths()
    {
        const string path = @"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01#secret";
        RawDeviceInfo[] devices =
        [
            new() { Handle = 1, Name = path, Id = new HidDeviceId(0x004C, 0x0320, DeviceTransport.Bluetooth, 1, null), Type = User32.RIM_TYPEKEYBOARD, ThroughOrchardDriver = true },
            new() { Handle = 2, Name = path, Id = new HidDeviceId(0x004C, 0x0320, DeviceTransport.Bluetooth, 3, null), Type = User32.RIM_TYPEHID, CanReportFn = true, CanReportLock = true },
            new() { Handle = 3, Name = path, Id = new HidDeviceId(0x004C, 0x0320, DeviceTransport.Bluetooth, 4, null), Type = User32.RIM_TYPEHID },
            new() { Handle = 4, Name = @"\\?\HID#VID_046D&PID_C52B", Id = new HidDeviceId(0x046D, 0xC52B, DeviceTransport.Usb, null, null), Type = User32.RIM_TYPEKEYBOARD },
        ];

        string line = RawDeviceRegistry.DescribeApple(devices);

        Assert.Equal("Apple: Fn/lock reports from PID 0320 Bluetooth, keyboard PID 0320 Bluetooth through the globe key driver.", line);
        Assert.DoesNotContain("secret", line, StringComparison.Ordinal);
        Assert.DoesNotContain("C52B", line, StringComparison.Ordinal);
    }

    [Fact]
    public void SaysSoWhenNoAppleKeyboardIsThere() =>
        Assert.Equal("No Apple keyboard found.", RawDeviceRegistry.DescribeApple([]));
}
