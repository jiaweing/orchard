using Orchard.Core.Hid;

namespace Orchard.Core.Tests;

public class FnProbeTests
{
    private static HidCollectionCaps Col(ushort page, ushort usage, HidUsage[] usages, params byte[] ids) => new(page, usage, usages, ids);

    // Keyboard collection with Fn inside report 1 (Magic Keyboard 2021 BLE descriptor layout).
    private static readonly HidCollectionCaps MagicKeyboardMain =
        Col(0x01, 0x06, [new(0x07, 0x04), new(0x07, 0xE3), new(0xFF01, 0x0003), new(0x0C, 0x019E)], 0x01);

    // Battery collection FF00:0014, report 0x90.
    private static readonly HidCollectionCaps BatteryCollection =
        Col(0xFF00, 0x0014, [new(0x85, 0x0044), new(0x85, 0x0065)], 0x90);

    // Consumer collection (media keys over USB, report 0x52).
    private static readonly HidCollectionCaps ConsumerCollection =
        Col(0x0C, 0x01, [new(0x0C, 0x00E9), new(0x0C, 0x00EA)], 0x52);

    [Fact]
    public void MagicKeyboard_FnIsNotReadable()
    {
        Assert.False(FnProbe.HasSeparateFnCollection([MagicKeyboardMain, BatteryCollection, ConsumerCollection]));
    }

    [Fact]
    public void SeparateVendorCollectionWithFnUsage_IsReadable()
    {
        var vendor = Col(0xFF00, 0x0001, [new(0x00FF, 0x0003)], 0x11);
        Assert.True(FnProbe.HasSeparateFnCollection([MagicKeyboardMain, vendor]));
        Assert.True(FnProbe.CollectionReportsFn(vendor));
    }

    [Fact]
    public void A1314VendorReport11_IsReadable_EvenWithoutDeclaredFnUsage()
    {
        var a1314 = Col(0xFF00, 0x0003, [new(0xFF00, 0x0001)], 0x11, 0x13);
        Assert.True(FnProbe.CollectionReportsFn(a1314));
        Assert.True(FnProbe.CollectionReportsEject(a1314));
    }

    [Fact]
    public void BatteryCollectionIsNotAnFnSource()
    {
        Assert.False(FnProbe.CollectionReportsFn(BatteryCollection));
        Assert.False(FnProbe.CollectionReportsEject(BatteryCollection));
    }

    [Fact]
    public void EjectInSeparateConsumerCollection()
    {
        var consumer = Col(0x0C, 0x01, [new(0x0C, 0x00B8)], 0x52);
        Assert.True(FnProbe.CollectionReportsEject(consumer));
        // Eject inside the keyboard collection (A1843 report 1) is not reachable.
        var keyboard = Col(0x01, 0x06, [new(0x0C, 0x00B8)], 0x01);
        Assert.False(FnProbe.CollectionReportsEject(keyboard));
    }
}
