namespace Orchard.MagicMouse.Protocol;

/// <summary>
/// Apple vendor and product IDs for the Magic devices.
/// Source: Linux drivers/hid/hid-ids.h (USB_DEVICE_ID_APPLE_*), checked 2026-12-04.
/// Over Bluetooth the vendor is 0x004C (Bluetooth SIG company ID for Apple),
/// shown by Windows as "VID&amp;0001004c" (the leading 0001 is the vendor-ID source).
/// The first-generation Magic Mouse/Trackpad use 0x05AC over Bluetooth instead.
/// </summary>
public static class AppleIds
{
    public const ushort UsbVendorApple = 0x05AC;
    public const ushort BluetoothVendorApple = 0x004C;

    public const ushort MagicMouse1 = 0x030D;          // 2009, Bluetooth only, VID 05AC
    public const ushort MagicMouse2 = 0x0269;          // 2015, Lightning
    public const ushort MagicMouseUsbC = 0x0323;       // 2024, USB-C (A3204)

    public const ushort MagicTrackpad1 = 0x030E;
    public const ushort MagicTrackpad2 = 0x0265;       // 2015, Lightning
    public const ushort MagicTrackpadUsbC = 0x0324;    // 2024, USB-C (A3120)

    public const ushort MagicKeyboard2015 = 0x0267;
    public const ushort MagicKeyboardNumpad2015 = 0x026C;
    public const ushort MagicKeyboard2021 = 0x029C;
    public const ushort MagicKeyboardTouchId2021 = 0x029A;
    public const ushort MagicKeyboardNumpad2021 = 0x029F;
    public const ushort MagicKeyboard2024 = 0x0320;
    public const ushort MagicKeyboardTouchId2024 = 0x0321;
    public const ushort MagicKeyboardNumpad2024 = 0x0322;

    public static bool IsMagicMouse(ushort productId) =>
        productId is MagicMouse1 or MagicMouse2 or MagicMouseUsbC;
}
