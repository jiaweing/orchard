using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Orchard.Native;

internal static class Kernel32
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    /// <summary>Open a HID interface without read/write access (allowed even for keyboards/mice that Windows holds exclusively).</summary>
    public static SafeFileHandle OpenQueryOnly(string path) =>
        CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);

    public static SafeFileHandle OpenReadWrite(string path) =>
        CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);
}

internal static class SetupApi
{
    public const uint DIGCF_PRESENT = 0x2;
    public const uint DIGCF_DEVICEINTERFACE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nint Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, nint hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiEnumDeviceInterfaces(nint deviceInfoSet, nint deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(nint deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, nint deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, nint deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    public static readonly nint InvalidHandle = -1;

    /// <summary>All present device interface paths of a class.</summary>
    public static List<string> GetInterfacePaths(Guid interfaceClass)
    {
        var result = new List<string>();
        nint set = SetupDiGetClassDevs(ref interfaceClass, null, 0, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == InvalidHandle)
        {
            return result;
        }

        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, 0, ref interfaceClass, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, 0, 0, out uint size, 0);
                if (size == 0)
                {
                    continue;
                }

                nint buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on x64, 6 on x86.
                    Marshal.WriteInt32(buffer, nint.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, size, out _, 0))
                    {
                        string? path = Marshal.PtrToStringUni(buffer + 4);
                        if (!string.IsNullOrEmpty(path))
                        {
                            result.Add(path);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }
}

internal static class CfgMgr
{
    public const int CR_SUCCESS = 0;
    public const uint DEVPROP_TYPE_BYTE = 0x00000003;
    public const uint DEVPROP_TYPE_GUID = 0x0000000D;
    public const uint DEVPROP_TYPE_STRING = 0x00000012;

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(string guid, uint pid)
        {
            fmtid = new Guid(guid);
            this.pid = pid;
        }
    }

    public static readonly DEVPROPKEY DEVPKEY_Device_InstanceId = new("78c34fc8-104a-4aca-9ea4-524d52996e57", 256);
    public static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
    public static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    public static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);

    /// <summary>Undocumented battery level property Windows fills for some Bluetooth devices (0-100, byte).</summary>
    public static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_Device_Interface_PropertyW(string pszDeviceInterface, ref DEVPROPKEY propertyKey, out uint propertyType, byte[]? propertyBuffer, ref uint propertyBufferSize, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_DevNode_PropertyW(uint dnDevInst, ref DEVPROPKEY propertyKey, out uint propertyType, byte[]? propertyBuffer, ref uint propertyBufferSize, uint ulFlags);

    public static readonly DEVPROPKEY DEVPKEY_Device_DriverProvider = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 9);

    /// <summary>The driver version from the INF's DriverVer, e.g. "1.7.0.0".</summary>
    public static readonly DEVPROPKEY DEVPKEY_Device_DriverVersion = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 3);

    /// <summary>DN_STARTED: the device is running.</summary>
    public const uint DN_STARTED = 0x00000008;

    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    public static string? GetInterfaceString(string path, DEVPROPKEY key)
    {
        byte[]? buffer = GetInterfaceProperty(path, key, out uint type);
        return buffer is not null && type == DEVPROP_TYPE_STRING ? DecodeString(buffer) : null;
    }

    public static Guid? GetInterfaceGuid(string path, DEVPROPKEY key)
    {
        byte[]? buffer = GetInterfaceProperty(path, key, out uint type);
        return buffer is { Length: 16 } && type == DEVPROP_TYPE_GUID ? new Guid(buffer) : null;
    }

    public static byte[]? GetDevNodeProperty(uint devInst, DEVPROPKEY key, out uint type)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(devInst, ref key, out type, null, ref size, 0);
        if (size == 0)
        {
            return null;
        }

        var buffer = new byte[size];
        return CM_Get_DevNode_PropertyW(devInst, ref key, out type, buffer, ref size, 0) == CR_SUCCESS ? buffer : null;
    }

    public static string? GetDevNodeString(uint devInst, DEVPROPKEY key)
    {
        byte[]? buffer = GetDevNodeProperty(devInst, key, out uint type);
        return buffer is not null && type == DEVPROP_TYPE_STRING ? DecodeString(buffer) : null;
    }

    private static byte[]? GetInterfaceProperty(string path, DEVPROPKEY key, out uint type)
    {
        uint size = 0;
        CM_Get_Device_Interface_PropertyW(path, ref key, out type, null, ref size, 0);
        if (size == 0)
        {
            return null;
        }

        var buffer = new byte[size];
        return CM_Get_Device_Interface_PropertyW(path, ref key, out type, buffer, ref size, 0) == CR_SUCCESS ? buffer : null;
    }

    private static string DecodeString(byte[] buffer) => System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
}
