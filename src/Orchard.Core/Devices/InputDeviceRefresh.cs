namespace Orchard.Core.Devices;

/// <summary>
/// When Orchard reads its input devices again. A keyboard that arrives (plugged in, reconnected over Bluetooth, or
/// restarted on another driver by a driver install) can answer Raw Input queries only part way for a moment, so
/// Orchard reads every device again once the changes settle, and does not keep half-read details (see
/// <see cref="RawDeviceDetails.IsComplete"/>). Without this, a keyboard read too early stayed "not an Apple
/// keyboard" until Orchard was restarted.
/// </summary>
public sealed class InputDeviceRefreshSchedule
{
    /// <summary>Wait this long after the last device change before reading every device again.</summary>
    public const long SettleMs = 1_500;

    /// <summary>A steady stream of changes (a driver install restarts several devices) never puts it off longer than this.</summary>
    public const long MaxDelayMs = 5_000;

    private long? firstRequest;
    private long? due;

    /// <summary>A refresh is waiting.</summary>
    public bool Pending => due is not null;

    /// <summary>A device arrived or left, or Orchard changed a driver. Returns the milliseconds until the refresh is due.</summary>
    public long Request(long now)
    {
        firstRequest ??= now;
        due = Math.Min(now + SettleMs, firstRequest.Value + MaxDelayMs);
        return Math.Max(0, due.Value - now);
    }

    /// <summary>Milliseconds until the waiting refresh is due (0 when due now), or null when none is waiting.</summary>
    public long? RemainingMs(long now) => due is { } d ? Math.Max(0, d - now) : null;

    /// <summary>True once (and clears the request) when the waiting refresh is due.</summary>
    public bool TakeDue(long now)
    {
        if (due is not { } d || now < d)
        {
            return false;
        }

        due = null;
        firstRequest = null;
        return true;
    }
}

/// <summary>Which Raw Input device details are worth keeping.</summary>
public static class RawDeviceDetails
{
    /// <summary>RID_DEVICE_INFO.dwType values (winuser.h).</summary>
    public const uint TypeMouse = 0;
    public const uint TypeKeyboard = 1;
    public const uint TypeHid = 2;

    /// <summary>
    /// Whether details read for a device are complete enough to cache: its type was read, and for an Apple HID
    /// collection its report descriptor (preparsed data) too. Incomplete details are used once and read again next time.
    /// </summary>
    public static bool IsComplete(uint type, bool isApple, bool preparsedRead) =>
        (type is TypeMouse or TypeKeyboard or TypeHid) && !(type == TypeHid && isApple && !preparsedRead);

    /// <summary>
    /// The device instance ID behind a Raw Input device name (a device interface path), e.g.
    /// <c>\\?\HID#VID_05AC&amp;PID_0320&amp;MI_01&amp;Col01#8&amp;1a2b&amp;0&amp;0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}</c>
    /// gives <c>HID\VID_05AC&amp;PID_0320&amp;MI_01&amp;Col01\8&amp;1a2b&amp;0&amp;0000</c>. Null when the name is not such a path.
    /// </summary>
    public static string? InstanceIdFromInterfacePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string p = path;
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        int guid = p.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0)
        {
            p = p[..guid];
        }

        if (p.Split('#') is not { Length: 3 } parts || parts.Any(string.IsNullOrEmpty))
        {
            return null;
        }

        return string.Join('\\', parts);
    }
}
