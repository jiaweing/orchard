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

    /// <summary>All details were read (see <see cref="RawDeviceDetails.IsComplete"/>); otherwise not cached.</summary>
    public bool Complete { get; init; } = true;

    public void Dispose() => Decoder?.Dispose();
}

/// <summary>Caches Raw Input device details by handle (device name, Apple or not, HID decoder).</summary>
internal sealed class RawDeviceRegistry : IDisposable
{
    private readonly Dictionary<nint, RawDeviceInfo> cache = [];

    /// <summary>Number of devices whose details are cached.</summary>
    public int Count => cache.Count;

    public RawDeviceInfo? Get(nint handle)
    {
        if (handle == 0)
        {
            return null;
        }

        if (cache.TryGetValue(handle, out RawDeviceInfo? info))
        {
            return info;
        }

        info = Load(handle);
        // Read only part way (the device is still starting): use it this once and read it again next time. Such
        // details never hold a decoder (that needs the preparsed data), so there is nothing to dispose.
        if (info is { Complete: true })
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

    private static RawDeviceInfo? Load(nint handle)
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
            ThroughOrchardDriver = id?.IsApple == true && type == User32.RIM_TYPEKEYBOARD && OrchardDriverAbove(name),
            Complete = RawDeviceDetails.IsComplete(type, id?.IsApple == true, preparsedRead),
        };
    }

    /// <summary>The parent (or grandparent) device node of this Raw Input device runs Orchard's keyboard driver, a version that swaps modifiers.</summary>
    private static bool OrchardDriverAbove(string name)
    {
        try
        {
            if (RawDeviceDetails.InstanceIdFromInterfacePath(name) is not { } instanceId
                || CfgMgr.CM_Locate_DevNodeW(out uint node, instanceId, 0) != CfgMgr.CR_SUCCESS)
            {
                return false;
            }

            for (int level = 0; level < 2; level++)
            {
                if (CfgMgr.CM_Get_Parent(out uint parent, node, 0) != CfgMgr.CR_SUCCESS)
                {
                    return false;
                }

                if (string.Equals(CfgMgr.GetDevNodeString(parent, CfgMgr.DEVPKEY_Device_DriverProvider), KeyboardDriverControl.DriverProvider, StringComparison.OrdinalIgnoreCase))
                {
                    return KeyboardDriverSettings.AppliesModifierLayout(CfgMgr.GetDevNodeString(parent, CfgMgr.DEVPKEY_Device_DriverVersion));
                }

                node = parent;
            }
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            // Treat as Windows' own driver: the app then swaps the modifiers itself, as before driver 1.7.0.0.
        }

        return false;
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
