using System.Runtime.InteropServices;
using Orchard.Core.Hid;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>
/// Decodes HID reports with the device's own descriptor (preparsed data), so Orchard does not need
/// to hard-code report layouts: it asks HidP for the usages that are on, and for battery values.
/// </summary>
internal sealed class HidDecoder : IDisposable
{
    private readonly nint preparsed;
    private readonly bool ownsMemory;
    private readonly ushort[] buttonPages;
    private readonly Hid.HIDP_CAPS_COMMON[] buttonCaps;
    private readonly Hid.HIDP_CAPS_COMMON[] valueCaps;

    private HidDecoder(nint preparsed, bool ownsMemory)
    {
        this.preparsed = preparsed;
        this.ownsMemory = ownsMemory;
        Hid.HidP_GetCaps(preparsed, out Hid.HIDP_CAPS caps);
        Caps = caps;

        ushort n = caps.NumberInputButtonCaps;
        var buttons = new Hid.HIDP_CAPS_COMMON[Math.Max((int)n, 1)];
        if (n > 0 && Hid.HidP_GetButtonCaps(Hid.HIDP_REPORT_TYPE.Input, buttons, ref n, preparsed) == Hid.HIDP_STATUS_SUCCESS)
        {
            buttonCaps = buttons.Take(n).ToArray();
            buttonPages = buttonCaps.Select(b => b.UsagePage).Distinct().ToArray();
        }
        else
        {
            buttonCaps = [];
            buttonPages = [];
        }

        ushort v = caps.NumberInputValueCaps;
        var values = new Hid.HIDP_CAPS_COMMON[Math.Max((int)v, 1)];
        valueCaps = v > 0 && Hid.HidP_GetValueCaps(Hid.HIDP_REPORT_TYPE.Input, values, ref v, preparsed) == Hid.HIDP_STATUS_SUCCESS
            ? values.Take(v).ToArray()
            : [];
    }

    public Hid.HIDP_CAPS Caps { get; }

    public IReadOnlyList<ushort> ButtonPages => buttonPages;

    public bool HasInputReportId(byte reportId) => valueCaps.Any(c => c.ReportID == reportId) || buttonCaps.Any(c => c.ReportID == reportId);

    /// <summary>Everything the descriptor declares for input reports, for <see cref="FnProbe"/>.</summary>
    public HidCollectionCaps DescribeInput()
    {
        var usages = new HashSet<HidUsage>();
        foreach (Hid.HIDP_CAPS_COMMON cap in buttonCaps.Concat(valueCaps))
        {
            ushort min = cap.UsageMinOrUsage;
            ushort max = cap.IsRange != 0 ? cap.UsageMax : min;
            for (int u = min; u <= max && u - min < 1024; u++)
            {
                usages.Add(new HidUsage(cap.UsagePage, (ushort)u));
            }
        }

        byte[] ids = buttonCaps.Concat(valueCaps).Select(c => c.ReportID).Distinct().ToArray();
        return new HidCollectionCaps(Caps.UsagePage, Caps.Usage, [.. usages], ids);
    }

    /// <summary>From the RIDI_PREPARSEDDATA bytes returned by GetRawInputDeviceInfo.</summary>
    public static HidDecoder FromBytes(byte[] preparsedData)
    {
        nint mem = Marshal.AllocHGlobal(preparsedData.Length);
        Marshal.Copy(preparsedData, 0, mem, preparsedData.Length);
        return new HidDecoder(mem, ownsMemory: true);
    }

    /// <summary>From HidD_GetPreparsedData (freed with HidD_FreePreparsedData).</summary>
    public static HidDecoder FromHandle(nint preparsedData) => new(preparsedData, ownsMemory: false);

    /// <summary>All button usages that are on in this input report.</summary>
    public List<HidUsage> UsagesOn(byte[] report)
    {
        var result = new List<HidUsage>();
        var list = new ushort[64];
        foreach (ushort page in buttonPages)
        {
            uint length = (uint)list.Length;
            if (Hid.HidP_GetUsages(Hid.HIDP_REPORT_TYPE.Input, page, 0, list, ref length, preparsed, report, (uint)report.Length) == Hid.HIDP_STATUS_SUCCESS)
            {
                for (int i = 0; i < length; i++)
                {
                    result.Add(new HidUsage(page, list[i]));
                }
            }
        }

        // Value-type usages (e.g. a 1-bit vendor field declared as a variable value).
        foreach (Hid.HIDP_CAPS_COMMON cap in valueCaps)
        {
            if (cap.IsRange != 0 || (report.Length > 0 && cap.ReportID != 0 && cap.ReportID != report[0]))
            {
                continue;
            }

            if (Hid.HidP_GetUsageValue(Hid.HIDP_REPORT_TYPE.Input, cap.UsagePage, 0, cap.UsageMinOrUsage, out uint value, preparsed, report, (uint)report.Length) == Hid.HIDP_STATUS_SUCCESS
                && value != 0 && cap.UsagePage is AppleHidReports.PageAppleVendorTopCase or AppleHidReports.PageVendorFF00 or AppleHidReports.PageVendorFF01)
            {
                result.Add(new HidUsage(cap.UsagePage, cap.UsageMinOrUsage));
            }
        }

        return result;
    }

    /// <summary>Battery System page AbsoluteStateOfCharge (0x85/0x65) from an input report, if the descriptor declares it.</summary>
    public uint? AbsoluteStateOfCharge(byte[] report, Hid.HIDP_REPORT_TYPE type = Hid.HIDP_REPORT_TYPE.Input) =>
        Hid.HidP_GetUsageValue(type, AppleHidReports.PageBatterySystem, 0, AppleHidReports.UsageBatteryAbsoluteStateOfCharge, out uint value, preparsed, report, (uint)report.Length) == Hid.HIDP_STATUS_SUCCESS
            ? value
            : null;

    /// <summary>Battery System page Charging (0x85/0x44) button, if declared.</summary>
    public bool? Charging(byte[] report, Hid.HIDP_REPORT_TYPE type = Hid.HIDP_REPORT_TYPE.Input)
    {
        var list = new ushort[16];
        uint length = (uint)list.Length;
        if (Hid.HidP_GetUsages(type, AppleHidReports.PageBatterySystem, 0, list, ref length, preparsed, report, (uint)report.Length) != Hid.HIDP_STATUS_SUCCESS)
        {
            return null;
        }

        return list.Take((int)length).Contains(AppleHidReports.UsageBatteryCharging);
    }

    public void Dispose()
    {
        if (ownsMemory)
        {
            Marshal.FreeHGlobal(preparsed);
        }
        else
        {
            Hid.HidD_FreePreparsedData(preparsed);
        }
    }
}
