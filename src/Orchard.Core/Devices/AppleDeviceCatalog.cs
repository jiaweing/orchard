namespace Orchard.Core.Devices;

public enum AppleDeviceKind
{
    Unknown,
    Keyboard,
    Trackpad,
    Mouse,
}

/// <summary>Which symbols are printed on the keyboard's top row (F1-F12).</summary>
public enum TopRowLayout
{
    /// <summary>Pick from the product ID.</summary>
    Auto,

    /// <summary>2007-2015 Apple keyboards and Magic Keyboard (2015): brightness, Mission Control, Launchpad, media, volume.</summary>
    Classic,

    /// <summary>Magic Keyboard 2021 and later: brightness, Mission Control, Spotlight, Dictation, Do Not Disturb, media, volume.</summary>
    Modern,
}

public sealed record AppleDeviceModel(ushort ProductId, string Name, AppleDeviceKind Kind, TopRowLayout TopRow = TopRowLayout.Classic, bool HasNumpad = false, bool HasTouchId = false);

/// <summary>
/// Known Apple input devices. Product IDs come from the Linux kernel's drivers/hid/hid-ids.h
/// (see docs/apple-hid-reference.md). The same product ID is used over USB (vendor 0x05AC)
/// and Bluetooth (vendor 0x004C). Unknown Apple product IDs are still handled: Orchard classifies
/// them by their HID top-level collection (keyboard / mouse / touch pad).
/// </summary>
public static class AppleDeviceCatalog
{
    private static readonly AppleDeviceModel[] Models =
    [
        // Aluminium Wireless Keyboard (A1314), Bluetooth.
        new(0x022C, "Apple Wireless Keyboard (2007, ANSI)", AppleDeviceKind.Keyboard),
        new(0x022D, "Apple Wireless Keyboard (2007, ISO)", AppleDeviceKind.Keyboard),
        new(0x022E, "Apple Wireless Keyboard (2007, JIS)", AppleDeviceKind.Keyboard),
        new(0x0239, "Apple Wireless Keyboard (2009, ANSI)", AppleDeviceKind.Keyboard),
        new(0x023A, "Apple Wireless Keyboard (2009, ISO)", AppleDeviceKind.Keyboard),
        new(0x023B, "Apple Wireless Keyboard (2009, JIS)", AppleDeviceKind.Keyboard),
        new(0x0255, "Apple Wireless Keyboard (2011, ANSI)", AppleDeviceKind.Keyboard),
        new(0x0256, "Apple Wireless Keyboard (2011, ISO)", AppleDeviceKind.Keyboard),
        new(0x0257, "Apple Wireless Keyboard (2011, JIS)", AppleDeviceKind.Keyboard),

        // Aluminium wired keyboards (A1243 with numpad, A1242 mini).
        new(0x0220, "Apple Keyboard (aluminium, ANSI)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x0221, "Apple Keyboard (aluminium, ISO)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x0222, "Apple Keyboard (aluminium, JIS)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x024F, "Apple Keyboard (aluminium, ANSI)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x0250, "Apple Keyboard (aluminium, ISO)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x0251, "Apple Keyboard (aluminium, JIS)", AppleDeviceKind.Keyboard, HasNumpad: true),

        // Magic Keyboard family.
        new(0x0267, "Magic Keyboard (2015)", AppleDeviceKind.Keyboard),
        new(0x026C, "Magic Keyboard with Numeric Keypad (2017)", AppleDeviceKind.Keyboard, HasNumpad: true),
        new(0x029C, "Magic Keyboard (2021)", AppleDeviceKind.Keyboard, TopRowLayout.Modern),
        new(0x029A, "Magic Keyboard with Touch ID (2021)", AppleDeviceKind.Keyboard, TopRowLayout.Modern, HasTouchId: true),
        new(0x029F, "Magic Keyboard with Touch ID and Numeric Keypad (2021)", AppleDeviceKind.Keyboard, TopRowLayout.Modern, HasNumpad: true, HasTouchId: true),
        new(0x0320, "Magic Keyboard (USB-C, 2024)", AppleDeviceKind.Keyboard, TopRowLayout.Modern),
        new(0x0321, "Magic Keyboard with Touch ID (USB-C, 2024)", AppleDeviceKind.Keyboard, TopRowLayout.Modern, HasTouchId: true),
        new(0x0322, "Magic Keyboard with Touch ID and Numeric Keypad (USB-C, 2024)", AppleDeviceKind.Keyboard, TopRowLayout.Modern, HasNumpad: true, HasTouchId: true),

        // Trackpads.
        new(0x030E, "Magic Trackpad", AppleDeviceKind.Trackpad),
        new(0x0265, "Magic Trackpad 2", AppleDeviceKind.Trackpad),
        new(0x0324, "Magic Trackpad (USB-C)", AppleDeviceKind.Trackpad),

        // Mice.
        new(0x030D, "Magic Mouse", AppleDeviceKind.Mouse),
        new(0x0269, "Magic Mouse 2", AppleDeviceKind.Mouse),
        new(0x0323, "Magic Mouse (USB-C)", AppleDeviceKind.Mouse),
    ];

    private static readonly Dictionary<ushort, AppleDeviceModel> ByPid = Models.ToDictionary(m => m.ProductId);

    public static IReadOnlyList<AppleDeviceModel> All => Models;

    public static AppleDeviceModel? Find(ushort productId) => ByPid.GetValueOrDefault(productId);

    /// <summary>Resolve the top-row layout for a keyboard: explicit user choice wins, else the catalog, else Classic.</summary>
    public static TopRowLayout ResolveTopRow(ushort? productId, TopRowLayout preference)
    {
        if (preference != TopRowLayout.Auto)
        {
            return preference;
        }

        if (productId is { } pid && Find(pid) is { Kind: AppleDeviceKind.Keyboard } model)
        {
            return model.TopRow;
        }

        return TopRowLayout.Classic;
    }

    /// <summary>
    /// Classify a device by its HID top-level collection when the product ID is unknown.
    /// Usage page 0x01 usage 0x06 = keyboard, 0x01/0x02 = mouse, 0x0D/0x05 = touch pad.
    /// </summary>
    public static AppleDeviceKind ClassifyCollection(ushort usagePage, ushort usage) => (usagePage, usage) switch
    {
        (0x01, 0x06) or (0x01, 0x07) => AppleDeviceKind.Keyboard,
        (0x01, 0x02) => AppleDeviceKind.Mouse,
        (0x0D, 0x05) => AppleDeviceKind.Trackpad,
        _ => AppleDeviceKind.Unknown,
    };

    public static AppleDeviceKind Classify(ushort productId, ushort usagePage, ushort usage)
    {
        if (Find(productId) is { } model)
        {
            return model.Kind;
        }

        return ClassifyCollection(usagePage, usage);
    }
}
