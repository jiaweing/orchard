namespace Orchard.Core.Hid;

/// <summary>What one HID top-level collection declares, read from its descriptor (HidP_GetCaps and friends).</summary>
/// <param name="UsagePage">Top-level collection usage page.</param>
/// <param name="Usage">Top-level collection usage.</param>
/// <param name="InputUsages">Usages declared in input reports (buttons and values, ranges expanded).</param>
/// <param name="InputReportIds">Report IDs used by input reports.</param>
public sealed record HidCollectionCaps(ushort UsagePage, ushort Usage, IReadOnlyList<HidUsage> InputUsages, IReadOnlyList<byte> InputReportIds);

/// <summary>
/// Decides whether a keyboard's Fn key can be read from user mode. Windows holds the keyboard
/// collection (0x01/0x06) exclusively, so Fn is only readable when the descriptor puts the Fn usage
/// (0x0003 on an Apple vendor page) in a separate collection, as the aluminium Apple Wireless Keyboard
/// does with its vendor report 0x11. Magic Keyboards keep Fn inside the keyboard collection: not readable.
/// </summary>
public static class FnProbe
{
    public static bool IsVendorPage(ushort page) =>
        page is AppleHidReports.PageAppleVendorTopCase or AppleHidReports.PageVendorFF00 or AppleHidReports.PageVendorFF01;

    public static bool IsKeyboardCollection(HidCollectionCaps c) =>
        c.UsagePage == AppleHidReports.PageGenericDesktop && c.Usage is 0x06 or 0x07;

    /// <summary>True if this single collection can deliver Fn to user mode.</summary>
    public static bool CollectionReportsFn(HidCollectionCaps c) =>
        !IsKeyboardCollection(c) &&
        (c.InputUsages.Any(AppleHidReports.IsFnUsage) ||
         (IsVendorPage(c.UsagePage) && c.InputReportIds.Contains(AppleHidReports.A1314FnReportId)));

    /// <summary>True if any collection of the device can deliver Fn to user mode.</summary>
    public static bool HasSeparateFnCollection(IEnumerable<HidCollectionCaps> collections) =>
        collections.Any(CollectionReportsFn);

    /// <summary>True if this collection declares Consumer Eject outside the keyboard collection.</summary>
    public static bool CollectionReportsEject(HidCollectionCaps c) =>
        !IsKeyboardCollection(c) &&
        (c.InputUsages.Contains(new HidUsage(AppleHidReports.PageConsumer, AppleHidReports.UsageConsumerEject)) ||
         (IsVendorPage(c.UsagePage) && c.InputReportIds.Contains(AppleHidReports.A1314FnReportId)));

    /// <summary>
    /// True if this collection declares the lock key (Consumer 0x019E) outside the keyboard collection. The Magic
    /// Keyboards seen so far (A3203) keep it in keyboard report 1, which only Windows' keyboard driver can read.
    /// </summary>
    public static bool CollectionReportsLock(HidCollectionCaps c) =>
        !IsKeyboardCollection(c) &&
        c.InputUsages.Contains(new HidUsage(AppleHidReports.PageConsumer, AppleHidReports.UsageConsumerTerminalLock));
}
