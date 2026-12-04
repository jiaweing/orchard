using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Orchard.Native;

internal static class Hid
{
    public const int HIDP_STATUS_SUCCESS = 0x00110000;

    public enum HIDP_REPORT_TYPE
    {
        Input = 0,
        Output = 1,
        Feature = 2,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        public fixed ushort Reserved[17];
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    /// <summary>HIDP_BUTTON_CAPS / HIDP_VALUE_CAPS share the leading fields we need; both are 72 bytes.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    public struct HIDP_CAPS_COMMON
    {
        [FieldOffset(0)]
        public ushort UsagePage;

        [FieldOffset(2)]
        public byte ReportID;

        [FieldOffset(3)]
        public byte IsAlias;

        [FieldOffset(4)]
        public ushort BitField;

        [FieldOffset(6)]
        public ushort LinkCollection;

        [FieldOffset(8)]
        public ushort LinkUsage;

        [FieldOffset(10)]
        public ushort LinkUsagePage;

        [FieldOffset(12)]
        public byte IsRange;

        [FieldOffset(13)]
        public byte IsStringRange;

        [FieldOffset(14)]
        public byte IsDesignatorRange;

        [FieldOffset(15)]
        public byte IsAbsolute;

        // Button caps: Range/NotRange union starts at offset 56; value caps: at 56 as well
        // (value caps put HasNull, BitSize, ReportCount, units, logical/physical min/max before it).
        [FieldOffset(56)]
        public ushort UsageMinOrUsage;

        [FieldOffset(58)]
        public ushort UsageMax;
    }

    [DllImport("hid.dll")]
    public static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out nint preparsedData);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_FreePreparsedData(nint preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetInputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll")]
    public static extern int HidP_GetCaps(nint preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll")]
    public static extern int HidP_GetButtonCaps(HIDP_REPORT_TYPE reportType, [Out] HIDP_CAPS_COMMON[] buttonCaps, ref ushort buttonCapsLength, nint preparsedData);

    [DllImport("hid.dll")]
    public static extern int HidP_GetValueCaps(HIDP_REPORT_TYPE reportType, [Out] HIDP_CAPS_COMMON[] valueCaps, ref ushort valueCapsLength, nint preparsedData);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsages(HIDP_REPORT_TYPE reportType, ushort usagePage, ushort linkCollection, [Out] ushort[] usageList, ref uint usageLength, nint preparsedData, byte[] report, uint reportLength);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsageValue(HIDP_REPORT_TYPE reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint usageValue, nint preparsedData, byte[] report, uint reportLength);
}
