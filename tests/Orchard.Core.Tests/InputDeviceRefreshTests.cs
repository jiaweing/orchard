using Orchard.Core.Devices;

namespace Orchard.Core.Tests;

/// <summary>
/// After a driver install or a reconnect Orchard reads its keyboards again (0.3.7 kept details read while the keyboard
/// was still starting, so the layout stopped applying until Orchard was restarted).
/// </summary>
public class InputDeviceRefreshTests
{
    [Fact]
    public void ADeviceChange_RefreshesOnceAfterItSettles()
    {
        var s = new InputDeviceRefreshSchedule();
        Assert.False(s.Pending);
        Assert.False(s.TakeDue(0));

        Assert.Equal(InputDeviceRefreshSchedule.SettleMs, s.Request(1_000));
        Assert.True(s.Pending);
        Assert.False(s.TakeDue(1_000 + InputDeviceRefreshSchedule.SettleMs - 1));
        Assert.True(s.TakeDue(1_000 + InputDeviceRefreshSchedule.SettleMs));
        Assert.False(s.Pending);
        Assert.False(s.TakeDue(10_000)); // once
    }

    [Fact]
    public void MoreChanges_PutItOff_ButNotForever()
    {
        // A driver install restarts several devices one after another: one refresh after the last, at most MaxDelayMs after the first.
        var s = new InputDeviceRefreshSchedule();
        s.Request(0);
        s.Request(1_000);
        Assert.False(s.TakeDue(InputDeviceRefreshSchedule.SettleMs));
        Assert.Equal(1_000 + InputDeviceRefreshSchedule.SettleMs, 1_000 + s.RemainingMs(1_000));

        for (long t = 1_000; t < 20_000; t += 1_000)
        {
            s.Request(t);
            if (s.TakeDue(t))
            {
                Assert.True(t >= InputDeviceRefreshSchedule.MaxDelayMs);
                return;
            }
        }

        Assert.True(s.TakeDue(InputDeviceRefreshSchedule.MaxDelayMs));
    }

    [Fact]
    public void RemainingTime()
    {
        var s = new InputDeviceRefreshSchedule();
        Assert.Null(s.RemainingMs(0));
        s.Request(100);
        Assert.Equal(InputDeviceRefreshSchedule.SettleMs - 50, s.RemainingMs(150));
        Assert.Equal(0, s.RemainingMs(100_000));
    }

    [Theory]
    [InlineData(RawDeviceDetails.TypeKeyboard, true, false, true)]   // a keyboard needs no descriptor
    [InlineData(RawDeviceDetails.TypeKeyboard, false, false, true)]
    [InlineData(RawDeviceDetails.TypeMouse, false, false, true)]
    [InlineData(RawDeviceDetails.TypeHid, true, true, true)]
    [InlineData(RawDeviceDetails.TypeHid, false, false, true)]       // other HID collections are not decoded anyway
    [InlineData(RawDeviceDetails.TypeHid, true, false, false)]       // an Apple collection without its descriptor yet
    [InlineData(uint.MaxValue, true, false, false)]                  // the type could not be read (device still starting)
    [InlineData(7u, false, false, false)]
    public void OnlyCompleteDetailsAreKept(uint type, bool isApple, bool preparsedRead, bool expected) =>
        Assert.Equal(expected, RawDeviceDetails.IsComplete(type, isApple, preparsedRead));

    [Theory]
    [InlineData(@"\\?\HID#VID_05AC&PID_0320&MI_01&Col01#8&1a2b3c4d&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", @"HID\VID_05AC&PID_0320&MI_01&Col01\8&1a2b3c4d&0&0000")]
    [InlineData(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01&Col01#9&3ad40d2&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", @"HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01&Col01\9&3ad40d2&0&0000")]
    [InlineData(@"\??\HID#VID_046D&PID_C52B&MI_00#7&abc&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", @"HID\VID_046D&PID_C52B&MI_00\7&abc&0&0000")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData(@"\\?\HID#broken", null)]
    public void DeviceInstanceFromRawInputName(string? path, string? expected) =>
        Assert.Equal(expected, RawDeviceDetails.InstanceIdFromInterfacePath(path));

    [Theory]
    [InlineData(true, 0, 10_000, false)]    // complete details are kept for good
    [InlineData(false, 0, 999, false)]      // incomplete: not read again on every key from the hook
    [InlineData(false, 0, 1_000, true)]     // ... but once a second
    [InlineData(false, 5_000, 7_500, true)]
    public void IncompleteDetailsAreReadAgainAtMostOnceASecond(bool complete, long loadedAt, long now, bool expected) =>
        Assert.Equal(expected, RawDeviceDetails.ShouldReload(complete, loadedAt, now));

    [Fact]
    public void AppleKeyboardWhoseDriverIsNotKnownYet_IsIncomplete()
    {
        // Not knowing whether the globe key driver swaps would leave the swap done twice or not at all.
        Assert.False(RawDeviceDetails.IsComplete(RawDeviceDetails.TypeKeyboard, isApple: true, preparsedRead: false, driverKnown: false));
        Assert.True(RawDeviceDetails.IsComplete(RawDeviceDetails.TypeKeyboard, isApple: false, preparsedRead: false, driverKnown: false));
    }
}
