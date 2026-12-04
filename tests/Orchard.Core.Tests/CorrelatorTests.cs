using Orchard.Core.Input;

namespace Orchard.Core.Tests;

public class CorrelatorTests
{
    private const nint Apple = 0x1111;
    private const nint Laptop = 0x2222;

    [Fact]
    public void MatchesHookEventToRawEventByScanCode()
    {
        var c = new KeyDeviceCorrelator();
        c.AddRaw(new RawKeyEvent(Laptop, 0x1E, 'A', false, 1000));
        c.AddRaw(new RawKeyEvent(Apple, 0x2E, 'C', false, 1001));
        Assert.Equal(Apple, c.Resolve(0x2E, 'C', false, 1002));
        Assert.Equal(Laptop, c.Resolve(0x1E, 'A', false, 1002));
        Assert.Equal(0, c.PendingCount);
    }

    [Fact]
    public void DirectionMustMatch()
    {
        var c = new KeyDeviceCorrelator();
        c.AddRaw(new RawKeyEvent(Apple, 0x2E, 'C', true, 1000));
        c.AddRaw(new RawKeyEvent(Laptop, 0x2E, 'C', false, 1000));
        Assert.Equal(Laptop, c.Resolve(0x2E, 'C', false, 1001));
        Assert.Equal(Apple, c.Resolve(0x2E, 'C', true, 1001));
    }

    [Fact]
    public void FallsBackToLastActiveKeyboard()
    {
        var c = new KeyDeviceCorrelator();
        Assert.Equal(0, c.Resolve(0x1E, 'A', false, 0));
        c.AddRaw(new RawKeyEvent(Apple, 0x1E, 'A', false, 1000));
        Assert.Equal(Apple, c.Resolve(0x1E, 'A', false, 1001));
        // Hook ran before the raw event for the next key arrived: use the last device.
        Assert.Equal(Apple, c.Resolve(0x30, 'B', false, 1100));
    }

    [Fact]
    public void StaleRawEventsExpire()
    {
        var c = new KeyDeviceCorrelator(windowMs: 100);
        c.AddRaw(new RawKeyEvent(Laptop, 0x1E, 'A', false, 1000));
        c.AddRaw(new RawKeyEvent(Apple, 0x30, 'B', false, 1500));
        Assert.Equal(Apple, c.Resolve(0x1E, 'A', false, 1550)); // stale laptop event dropped, falls back to last
        Assert.Equal(1, c.PendingCount);
    }

    [Fact]
    public void MatchesModifiersByGenericVkWhenNoScanCode()
    {
        var c = new KeyDeviceCorrelator();
        c.AddRaw(new RawKeyEvent(Apple, 0, VirtualKeys.Shift, false, 10));
        Assert.Equal(Apple, c.Resolve(0, VirtualKeys.LShift, false, 11));
    }

    [Fact]
    public void ExtendedScanCodesUseLowByte()
    {
        var c = new KeyDeviceCorrelator();
        c.AddRaw(new RawKeyEvent(Apple, 0x5B, VirtualKeys.LWin, false, 10));
        Assert.Equal(Apple, c.Resolve(0x15B, VirtualKeys.LWin, false, 11));
    }

    [Fact]
    public void CapacityIsBounded()
    {
        var c = new KeyDeviceCorrelator(capacity: 4);
        for (int i = 0; i < 10; i++)
        {
            c.AddRaw(new RawKeyEvent(Apple, (ushort)i, 0, false, 10));
        }

        Assert.Equal(4, c.PendingCount);
    }
}
