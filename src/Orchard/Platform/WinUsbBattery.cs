using System.ComponentModel;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Orchard.Core.Battery;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>
/// Reads the battery of an Apple keyboard over USB from its MI_00 interface, when that interface is bound to
/// Microsoft's WinUSB driver (see <see cref="AppleUsbBattery"/>). The interface is opened for a moment, asked for
/// its report descriptor and report 0x90, and closed. Anything missing or failing means "no reading", quietly.
/// </summary>
internal static class WinUsbBattery
{
    private const uint ControlTimeoutMs = 1000;

    public static BatteryReading? Read(ushort productId)
    {
        try
        {
            foreach (string path in InterfacePaths(productId))
            {
                if (ReadFrom(path) is { } reading)
                {
                    return reading;
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            // WinUSB not available or the registry not readable: no reading.
        }

        return null;
    }

    private static IEnumerable<string> InterfacePaths(ushort productId)
    {
        // The interface GUID is whatever the WinUSB bind wrote to the device's "Device Parameters" key.
        var values = new List<object?>();
        using (RegistryKey? device = Registry.LocalMachine.OpenSubKey(AppleUsbBattery.EnumKey(productId)))
        {
            foreach (string instance in device?.GetSubKeyNames() ?? [])
            {
                using RegistryKey? parameters = device!.OpenSubKey(instance + @"\Device Parameters");
                values.Add(parameters?.GetValue("DeviceInterfaceGUIDs"));
                values.Add(parameters?.GetValue("DeviceInterfaceGUID"));
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Guid guid in AppleUsbBattery.InterfaceGuids([.. values]))
        {
            foreach (string path in SetupApi.GetInterfacePaths(guid))
            {
                if (AppleUsbBattery.IsBatteryInterfacePath(path, productId) && seen.Add(path))
                {
                    yield return path;
                }
            }
        }
    }

    private static BatteryReading? ReadFrom(string path)
    {
        // WinUSB needs read/write access and an overlapped handle; it allows one open handle at a time,
        // so this fails (quietly) while another app has the interface open.
        using SafeFileHandle file = Kernel32.CreateFile(
            path,
            Kernel32.GENERIC_READ | Kernel32.GENERIC_WRITE,
            Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE,
            0,
            Kernel32.OPEN_EXISTING,
            WinUsb.FILE_ATTRIBUTE_NORMAL | WinUsb.FILE_FLAG_OVERLAPPED,
            0);
        if (file.IsInvalid || !WinUsb.WinUsb_Initialize(file, out nint usb))
        {
            return null;
        }

        try
        {
            uint timeout = ControlTimeoutMs;
            WinUsb.WinUsb_SetPipePolicy(usb, 0x00, WinUsb.PIPE_TRANSFER_TIMEOUT, sizeof(uint), ref timeout);
            byte interfaceNumber = WinUsb.WinUsb_QueryInterfaceSettings(usb, 0, out WinUsb.USB_INTERFACE_DESCRIPTOR desc) ? desc.bInterfaceNumber : (byte)0;

            UsbBatteryLayout layout = Control(usb, AppleUsbBattery.GetReportDescriptor(interfaceNumber)) is { } descriptor
                ? AppleUsbBattery.LayoutFrom(descriptor)
                : AppleUsbBattery.DefaultLayout;
            return Control(usb, AppleUsbBattery.GetBatteryReport(interfaceNumber)) is { } report && AppleUsbBattery.TryParse(report, layout, out BatteryReading reading)
                ? reading
                : null;
        }
        finally
        {
            WinUsb.WinUsb_Free(usb);
        }
    }

    private static byte[]? Control(nint usb, AppleUsbBattery.ControlRequest request)
    {
        var setup = new WinUsb.WINUSB_SETUP_PACKET
        {
            RequestType = request.RequestType,
            Request = request.Request,
            Value = request.Value,
            Index = request.Index,
            Length = request.Length,
        };
        var buffer = new byte[request.Length];
        return WinUsb.WinUsb_ControlTransfer(usb, setup, buffer, (uint)buffer.Length, out uint got, 0) && got > 0
            ? buffer[..(int)got]
            : null;
    }
}
