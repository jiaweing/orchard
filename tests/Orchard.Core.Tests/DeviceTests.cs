using Orchard.Core.Devices;

namespace Orchard.Core.Tests;

public class DeviceTests
{
    [Fact]
    public void ParsesUsbMagicKeyboardPath()
    {
        Assert.True(HidDeviceId.TryParse(@"\\?\HID#VID_05AC&PID_0267&MI_01&Col01#8&2d1d6b5&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", out var id));
        Assert.Equal(0x05AC, id.VendorId);
        Assert.Equal(0x0267, id.ProductId);
        Assert.Equal(DeviceTransport.Usb, id.Transport);
        Assert.Equal(1, id.Collection);
        Assert.Equal(1, id.Interface);
        Assert.True(id.IsApple);
    }

    [Fact]
    public void ParsesBluetoothClassicPath_WithBluetoothSigVendor()
    {
        // Same form as the Bluetooth hardware IDs used by Magic Trackpad drivers' INF files.
        Assert.True(HidDeviceId.TryParse(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0265&Col01#9&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", out var id));
        Assert.Equal(0x004C, id.VendorId);
        Assert.Equal(0x0265, id.ProductId);
        Assert.Equal(DeviceTransport.Bluetooth, id.Transport);
        Assert.Equal(1, id.Collection);
        Assert.True(id.IsApple);
    }

    /// <summary>
    /// The keyboards Raw Input names for the Magic Keyboard with USB-C (A3203) on Jia Wei's PC, 6 December 2026: over
    /// Bluetooth with globe key driver 1.5.0.0 Windows' keyboard driver sits on the driver's child collection
    /// (...&amp;Col01&amp;Col01), and over the cable on MI_01. Both must count as the Apple keyboard, or the Command and
    /// Option swap would not apply to them.
    /// </summary>
    [Theory]
    [InlineData(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01&Col01#9&3ad40d2&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", DeviceTransport.Bluetooth)]
    [InlineData(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01#8&1a9f02e7&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", DeviceTransport.Bluetooth)]
    [InlineData(@"\\?\HID#VID_05AC&PID_0320&MI_01&Col01#8&2d1d6b5&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", DeviceTransport.Usb)]
    public void MagicKeyboardUsbC_IsApple_OverBluetoothWithTheGlobeDriver_AndOverTheCable(string path, DeviceTransport transport)
    {
        Assert.True(HidDeviceId.TryParse(path, out var id));
        Assert.True(id.IsApple);
        Assert.Equal(0x0320, id.ProductId);
        Assert.Equal(transport, id.Transport);
        Assert.Equal(1, id.Collection);
    }

    [Fact]
    public void ParsesBluetoothLowEnergyPath()
    {
        Assert.True(HidDeviceId.TryParse(@"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d_PID&b023_REV&0011_d3a1b2c3d4e5&Col01#a&1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", out var id));
        Assert.Equal(0x046D, id.VendorId);
        Assert.Equal(DeviceTransport.BluetoothLe, id.Transport);
        Assert.False(id.IsApple);
    }

    [Fact]
    public void ParsesHardwareIdForm()
    {
        Assert.True(HidDeviceId.TryParse(@"HID\VID_05AC&PID_029C&MI_00", out var id));
        Assert.Equal(0x029C, id.ProductId);
        Assert.Equal(DeviceTransport.Usb, id.Transport);
        Assert.Null(id.Collection);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(@"\\?\ACPI#PNP0303#4&1d401fb5&0#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}")]
    public void RejectsPathsWithoutVendor(string? path)
    {
        Assert.False(HidDeviceId.TryParse(path, out _));
    }

    [Fact]
    public void NonAppleKeyboardIsNotApple()
    {
        Assert.True(HidDeviceId.TryParse(@"\\?\HID#VID_046D&PID_C31C&MI_00#7&1&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", out var id));
        Assert.False(id.IsApple);
    }

    [Theory]
    [InlineData(0x0267, AppleDeviceKind.Keyboard, TopRowLayout.Classic)]
    [InlineData(0x026C, AppleDeviceKind.Keyboard, TopRowLayout.Classic)]
    [InlineData(0x029C, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x029A, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x029F, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x0320, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x0321, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x0322, AppleDeviceKind.Keyboard, TopRowLayout.Modern)]
    [InlineData(0x0255, AppleDeviceKind.Keyboard, TopRowLayout.Classic)]
    [InlineData(0x0265, AppleDeviceKind.Trackpad, TopRowLayout.Classic)]
    [InlineData(0x0324, AppleDeviceKind.Trackpad, TopRowLayout.Classic)]
    [InlineData(0x0269, AppleDeviceKind.Mouse, TopRowLayout.Classic)]
    [InlineData(0x0323, AppleDeviceKind.Mouse, TopRowLayout.Classic)]
    public void CatalogKnowsMagicDevices(int pid, AppleDeviceKind kind, TopRowLayout topRow)
    {
        AppleDeviceModel? model = AppleDeviceCatalog.Find((ushort)pid);
        Assert.NotNull(model);
        Assert.Equal(kind, model.Kind);
        Assert.Equal(topRow, model.TopRow);
    }

    [Fact]
    public void UnknownProductIsClassifiedByCollection()
    {
        Assert.Equal(AppleDeviceKind.Keyboard, AppleDeviceCatalog.Classify(0x0999, 0x01, 0x06));
        Assert.Equal(AppleDeviceKind.Mouse, AppleDeviceCatalog.Classify(0x0999, 0x01, 0x02));
        Assert.Equal(AppleDeviceKind.Trackpad, AppleDeviceCatalog.Classify(0x0999, 0x0D, 0x05));
        Assert.Equal(AppleDeviceKind.Unknown, AppleDeviceCatalog.Classify(0x0999, 0xFF00, 0x14));
        // Known PID wins over the collection (a trackpad also has a mouse collection).
        Assert.Equal(AppleDeviceKind.Trackpad, AppleDeviceCatalog.Classify(0x0265, 0x01, 0x02));
    }

    [Fact]
    public void TopRowResolution()
    {
        Assert.Equal(TopRowLayout.Modern, AppleDeviceCatalog.ResolveTopRow(0x029C, TopRowLayout.Auto));
        Assert.Equal(TopRowLayout.Classic, AppleDeviceCatalog.ResolveTopRow(0x0267, TopRowLayout.Auto));
        Assert.Equal(TopRowLayout.Classic, AppleDeviceCatalog.ResolveTopRow(null, TopRowLayout.Auto));
        Assert.Equal(TopRowLayout.Classic, AppleDeviceCatalog.ResolveTopRow(0x029C, TopRowLayout.Classic));
        Assert.Equal(TopRowLayout.Classic, AppleDeviceCatalog.ResolveTopRow(0x0265, TopRowLayout.Auto)); // trackpad: default
    }

    [Fact]
    public void TrackpadStatusFromProbes()
    {
        Assert.Equal(TrackpadDriverState.NotConnected, TrackpadStatus.Evaluate([]));
        Assert.Equal(TrackpadDriverState.BasicMouseOnly, TrackpadStatus.Evaluate([new TrackpadProbe("Magic Trackpad 2", false)]));
        Assert.Equal(TrackpadDriverState.PrecisionTouchpad, TrackpadStatus.Evaluate([new TrackpadProbe("Magic Trackpad 2", true)]));
        Assert.Contains("Precision Touchpad driver", TrackpadStatus.Describe(TrackpadDriverState.BasicMouseOnly, false), StringComparison.Ordinal);
        Assert.Contains("still apply", TrackpadStatus.Describe(TrackpadDriverState.NotConnected, true), StringComparison.Ordinal);
    }
}
