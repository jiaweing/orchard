using System.Globalization;
using System.Runtime.InteropServices;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Hid;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>What Orchard knows about a Raw Input device handle.</summary>
internal sealed class RawDeviceInfo : IDisposable
{
    public required nint Handle { get; init; }

    public required string Name { get; init; }

    public HidDeviceId? Id { get; init; }

    public uint Type { get; init; }

    public ushort UsagePage { get; init; }

    public ushort Usage { get; init; }

    public HidDecoder? Decoder { get; init; }

    public bool IsApple => Id?.IsApple == true;

    public bool IsAppleKeyboard => IsApple && Type == User32.RIM_TYPEKEYBOARD;

    /// <summary>This collection declares the hid-apple Fn usage, or is the A1314 vendor report.</summary>
    public bool CanReportFn { get; init; }

    /// <summary>This collection declares Consumer Eject (0x0C/0xB8).</summary>
    public bool CanReportEject { get; init; }

    /// <summary>This collection declares the lock key (Consumer 0x0C/0x19E) outside the keyboard collection.</summary>
    public bool CanReportLock { get; init; }

    /// <summary>
    /// The keyboard reaches Windows through Orchard's globe key driver (drivers/keyboard) 1.7.0.0 or later: the device
    /// node above this collection runs it, so its ModifierLayout swap is already in the keys.
    /// </summary>
    public bool ThroughOrchardDriver { get; init; }

    /// <summary>All details were read (see <see cref="RawDeviceDetails.IsComplete"/>); otherwise read again later.</summary>
    public bool Complete { get; init; } = true;

    /// <summary>When the details were read (Environment.TickCount64).</summary>
    public long LoadedAt { get; init; }

    public void Dispose() => Decoder?.Dispose();
}

/// <summary>Caches Raw Input device details by handle (device name, Apple or not, HID decoder).</summary>
internal sealed class RawDeviceRegistry : IDisposable
{
    private readonly Dictionary<nint, RawDeviceInfo> cache = [];

    /// <summary>Number of devices whose details are cached.</summary>
    public int Count => cache.Count;

    /// <summary>Some cached device was read only part way (see <see cref="RawDeviceDetails.IsComplete"/>).</summary>
    public bool HasIncomplete => cache.Values.Any(i => !i.Complete);

    /// <summary>Every cached device.</summary>
    public IEnumerable<RawDeviceInfo> All => cache.Values;

    /// <summary>
    /// The Apple devices Orchard can see, for orchard.log: each keyboard with its connection and whether it runs through
    /// the globe key driver, and each HID collection that reports Fn, eject or lock. No names, paths or keys.
    /// </summary>
    public static string DescribeApple(IEnumerable<RawDeviceInfo> devices)
    {
        var parts = new List<string>();
        foreach (RawDeviceInfo d in devices.Where(d => d.IsApple && d.Id is not null))
        {
            string where = string.Create(CultureInfo.InvariantCulture, $"PID {d.Id!.ProductId:X4} {d.Id.Transport}");
            if (d.Type == User32.RIM_TYPEKEYBOARD)
            {
                parts.Add($"keyboard {where}{(d.ThroughOrchardDriver ? " through the globe key driver" : string.Empty)}{(d.Complete ? string.Empty : " (still starting)")}");
            }
            else
            {
                string[] reports = [.. new[] { (d.CanReportFn, "Fn"), (d.CanReportEject, "eject"), (d.CanReportLock, "lock") }.Where(r => r.Item1).Select(r => r.Item2)];
                if (reports.Length > 0)
                {
                    parts.Add($"{string.Join("/", reports)} reports from {where}");
                }
            }
        }

        parts.Sort(StringComparer.Ordinal);
        return parts.Count == 0 ? "No Apple keyboard found." : "Apple: " + string.Join(", ", parts.Distinct()) + ".";
    }

    public RawDeviceInfo? Get(nint handle)
    {
        if (handle == 0)
        {
            return null;
        }

        long now = Environment.TickCount64;
        if (cache.TryGetValue(handle, out RawDeviceInfo? info))
        {
            // Read only part way (the device is still starting): kept, so the hook does not read it on every key,
            // and read again at most every RawDeviceDetails.RetryIncompleteMs.
            if (!RawDeviceDetails.ShouldReload(info.Complete, info.LoadedAt, now))
            {
                return info;
            }

            cache.Remove(handle);
            info.Dispose();
        }

        info = Load(handle, now);
        if (info is not null)
        {
            cache[handle] = info;
        }

        return info;
    }

    public void Invalidate(nint handle)
    {
        if (cache.Remove(handle, out RawDeviceInfo? info))
        {
            info.Dispose();
        }
    }

    public void Clear()
    {
        foreach (RawDeviceInfo info in cache.Values)
        {
            info.Dispose();
        }

        cache.Clear();
    }

    public void Dispose() => Clear();

    private static RawDeviceInfo? Load(nint handle, long now)
    {
        string? name = GetName(handle);
        if (name is null)
        {
            return null;
        }

        HidDeviceId.TryParse(name, out HidDeviceId? id);
        byte[]? info = GetBytes(handle, User32.RIDI_DEVICEINFO, presetSize: 32);
        uint type = info is { Length: >= 8 } ? BitConverter.ToUInt32(info, 4) : uint.MaxValue;
        ushort page = 0, usage = 0;
        if (type == User32.RIM_TYPEHID && info is { Length: >= 24 })
        {
            page = BitConverter.ToUInt16(info, 20);
            usage = BitConverter.ToUInt16(info, 22);
        }
        else if (type == User32.RIM_TYPEKEYBOARD)
        {
            page = 0x01;
            usage = 0x06;
        }

        HidDecoder? decoder = null;
        bool canFn = false, canEject = false, canLock = false, preparsedRead = false;
        if (type == User32.RIM_TYPEHID && id?.IsApple == true && GetBytes(handle, User32.RIDI_PREPARSEDDATA) is { Length: > 0 } preparsed)
        {
            preparsedRead = true;
            decoder = HidDecoder.FromBytes(preparsed);

            // Only trust Fn/Eject from a collection whose descriptor declares them (runtime probe).
            HidCollectionCaps caps = decoder.DescribeInput();
            canFn = FnProbe.CollectionReportsFn(caps);
            canEject = FnProbe.CollectionReportsEject(caps);
            canLock = FnProbe.CollectionReportsLock(caps);
        }

        bool? throughDriver = id?.IsApple == true && type == User32.RIM_TYPEKEYBOARD ? OrchardDriverAbove(name) : false;
        return new RawDeviceInfo
        {
            Handle = handle,
            Name = name,
            Id = id,
            Type = type,
            UsagePage = page,
            Usage = usage,
            Decoder = decoder,
            CanReportFn = canFn,
            CanReportEject = canEject,
            CanReportLock = canLock,
            ThroughOrchardDriver = throughDriver == true,
            Complete = RawDeviceDetails.IsComplete(type, id?.IsApple == true, preparsedRead, driverKnown: throughDriver is not null),
            LoadedAt = now,
        };
    }

    /// <summary>
    /// Whether the parent (or grandparent) device node of this Raw Input keyboard runs Orchard's keyboard driver in a version
    /// that swaps modifiers (see <see cref="RawDeviceDetails.DriverAppliesLayout"/>); null when that cannot be read yet.
    /// </summary>
    private static bool? OrchardDriverAbove(string name)
    {
        if (RawDeviceDetails.InstanceIdFromInterfacePath(name) is not { } instanceId)
        {
            return false; // not a device interface path: no driver of ours
        }

        try
        {
            if (CfgMgr.CM_Locate_DevNodeW(out uint node, instanceId, 0) != CfgMgr.CR_SUCCESS)
            {
                return null; // still starting, or just gone
            }

            var ancestors = new List<(string? Provider, string? Version)?>(2);
            for (int level = 0; level < 2; level++)
            {
                if (CfgMgr.CM_Get_Parent(out uint parent, node, 0) != CfgMgr.CR_SUCCESS)
                {
                    ancestors.Add(null);
                    break;
                }

                ancestors.Add((CfgMgr.GetDevNodeString(parent, CfgMgr.DEVPKEY_Device_DriverProvider), CfgMgr.GetDevNodeString(parent, CfgMgr.DEVPKEY_Device_DriverVersion)));
                node = parent;
            }

            return RawDeviceDetails.DriverAppliesLayout(ancestors);
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            return null; // read again with the next refresh
        }
    }

    private static string? GetName(nint handle)
    {
        uint size = 0;
        User32.GetRawInputDeviceInfo(handle, User32.RIDI_DEVICENAME, 0, ref size);
        if (size == 0)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal((int)size * 2);
        try
        {
            return User32.GetRawInputDeviceInfo(handle, User32.RIDI_DEVICENAME, buffer, ref size) == uint.MaxValue
                ? null
                : Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static byte[]? GetBytes(nint handle, uint command, uint presetSize = 0)
    {
        uint size = presetSize;
        if (size == 0)
        {
            User32.GetRawInputDeviceInfo(handle, command, 0, ref size);
            if (size == 0)
            {
                return null;
            }
        }

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (command == User32.RIDI_DEVICEINFO)
            {
                Marshal.WriteInt32(buffer, (int)size); // RID_DEVICE_INFO.cbSize
            }

            uint result = User32.GetRawInputDeviceInfo(handle, command, buffer, ref size);
            if (result == uint.MaxValue || result == 0)
            {
                return null;
            }

            var bytes = new byte[result];
            Marshal.Copy(buffer, bytes, 0, (int)result);
            return bytes;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
