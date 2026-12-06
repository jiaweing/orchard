using Orchard.Core.Battery;

namespace Orchard.Core.Hid;

/// <summary>A HID usage (page + id) that is currently "on" in a report.</summary>
public readonly record struct HidUsage(ushort Page, ushort Id);

/// <summary>Fn, Eject and lock key state decoded from an Apple HID report.</summary>
public readonly record struct AppleKeyState(bool Fn, bool Eject, bool Lock = false);

/// <summary>
/// Decoders for the Apple HID reports Orchard can reach from user mode. Formats and sources are
/// collected in docs/apple-hid-reference.md.
/// </summary>
public static class AppleHidReports
{
    /// <summary>Report ID of the Apple battery report (vendor collection FF00:0014): [0x90][status][charge].</summary>
    public const byte BatteryReportId = 0x90;

    /// <summary>Report ID carrying Fn/Eject on the aluminium Apple Wireless Keyboard (A1314) over Bluetooth.</summary>
    public const byte A1314FnReportId = 0x11;

    /// <summary>Report ID of the A1314 power button report.</summary>
    public const byte A1314PowerReportId = 0x13;

    public const ushort PageGenericDesktop = 0x01;
    public const ushort PageConsumer = 0x0C;
    public const ushort PageBatterySystem = 0x85;
    public const ushort PagePowerDevice = 0x84;
    public const ushort PageAppleVendorTopCase = 0x00FF; // Linux HID_UP_CUSTOM
    public const ushort PageVendorFF00 = 0xFF00;         // Linux HID_UP_MSVENDOR
    public const ushort PageVendorFF01 = 0xFF01;         // Linux HID_UP_HPVENDOR2

    /// <summary>Usage 0x0003 on any of the three vendor pages is Fn (hid-apple.c apple_input_mapping).</summary>
    public const ushort UsageFn = 0x0003;

    public const ushort UsageConsumerEject = 0x00B8;
    /// <summary>AL Terminal Lock: the lock key (Touch ID key) top right on newer Apple keyboards.</summary>
    public const ushort UsageConsumerTerminalLock = 0x019E;
    public const ushort UsageBatteryCharging = 0x0044;
    public const ushort UsageBatteryAbsoluteStateOfCharge = 0x0065;

    /// <summary>Apple battery collection: vendor page 0xFF00, usage 0x0014.</summary>
    public static bool IsBatteryCollection(ushort usagePage, ushort usage) => usagePage == PageVendorFF00 && usage == 0x0014;

    public static bool IsFnUsage(HidUsage u) =>
        u.Id == UsageFn && u.Page is PageAppleVendorTopCase or PageVendorFF00 or PageVendorFF01;

    /// <summary>
    /// Decode Fn/Eject from the list of usages that are on in a report (as returned by HidP_GetUsages
    /// for the report's collection). Works for any descriptor that declares the hid-apple Fn usages.
    /// </summary>
    public static AppleKeyState FromUsages(IEnumerable<HidUsage> usagesOn)
    {
        bool fn = false, eject = false, locked = false;
        foreach (HidUsage u in usagesOn)
        {
            if (IsFnUsage(u))
            {
                fn = true;
            }
            else if (u.Page == PageConsumer && u.Id == UsageConsumerEject)
            {
                eject = true;
            }
            else if (u.Page == PageConsumer && u.Id == UsageConsumerTerminalLock)
            {
                locked = true;
            }
        }

        return new AppleKeyState(fn, eject, locked);
    }

    /// <summary>
    /// A1314 (aluminium Apple Wireless Keyboard) vendor report: <c>11 xx</c>, where bit 0x10 of xx is Fn and
    /// bit 0x08 is Eject. Some stacks deliver the same payload with report ID 0x00.
    /// </summary>
    public static bool TryParseA1314FnReport(ReadOnlySpan<byte> report, out AppleKeyState state)
    {
        state = default;
        if (report.Length < 2 || (report[0] != A1314FnReportId && report[0] != 0x00))
        {
            return false;
        }

        // Report 0x00 is only accepted when nothing but the known bits are set, to avoid misreading other devices.
        if (report[0] == 0x00 && (report[1] & ~0x18) != 0)
        {
            return false;
        }

        state = new AppleKeyState((report[1] & 0x10) != 0, (report[1] & 0x08) != 0);
        return true;
    }

    /// <summary>
    /// Battery report 0x90 = [0x90][status bits][charge]. The charge byte is a percentage on every
    /// device observed (0x64 = 100). Status bit meanings differ between sources, so charging is
    /// only reported when decoded from the descriptor (see <see cref="BatteryFromUsages"/>).
    /// </summary>
    public static bool TryParseBatteryReport(ReadOnlySpan<byte> report, out BatteryReading reading)
    {
        reading = null!;
        if (report.Length < 3 || report[0] != BatteryReportId)
        {
            return false;
        }

        reading = new BatteryReading(Math.Clamp((int)report[2], 0, 100), null, "HID report 0x90");
        return true;
    }

    /// <summary>Battery from descriptor-decoded values: Battery System page AbsoluteStateOfCharge and Charging.</summary>
    public static BatteryReading? BatteryFromUsages(uint? absoluteStateOfCharge, bool? charging)
    {
        if (absoluteStateOfCharge is not { } charge)
        {
            return null;
        }

        return new BatteryReading((int)Math.Min(charge, 100u), charging, "HID battery usage");
    }
}
