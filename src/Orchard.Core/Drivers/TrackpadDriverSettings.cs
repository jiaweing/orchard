using System.Globalization;
using Orchard.Core.Gestures;

namespace Orchard.Core.Drivers;

/// <summary>Click feedback levels offered for the Magic Trackpad driver.</summary>
public enum HapticLevel
{
    /// <summary>Haptics and the force-touch button off (ButtonDisabled = 1).</summary>
    Off,
    Light,
    Medium,

    /// <summary>The driver's default.</summary>
    Firm,
    Maximum,
}

/// <summary>
/// Settings of the MagicTrackpad2ForWindows driver (vitoplantamura, GPL-2.0), which Orchard changes only
/// through the driver's documented interface: DWORD values under the driver's Parameters keys, then a
/// reload request. Value names, defaults and the click-strength encodings are interface facts taken from
/// the driver's own control panel (AmtPtpControlPanel.WinUI3/SettingsService.cs, MainWindow.xaml.cs);
/// no driver code is used. See docs/driver-integration.md.
/// </summary>
public sealed record TrackpadDriverSettings
{
    /// <summary>USB (UMDF) driver parameters, under HKLM.</summary>
    public const string UsbParametersKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm\Parameters";

    /// <summary>Bluetooth (KMDF filter) driver parameters, under HKLM.</summary>
    public const string BluetoothParametersKey = @"SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters";

    public const string UsbServiceKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm";
    public const string BluetoothServiceKey = @"SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter";

    public static readonly IReadOnlyList<string> ValueNames =
    [
        "ButtonDisabled", "FeedbackClick", "FeedbackRelease", "StopPressure", "StopSize",
        "IgnoreButtonFinger", "IgnoreNearFingers", "PalmRejection", "InvertMovement", "AllowNonAdminAccess",
    ];

    // (click, release) encodings per level, as the driver's control panel writes them.
    private static readonly (HapticLevel Level, int Click, int Release)[] Levels =
    [
        (HapticLevel.Light, 0x040415, 0x000010),
        (HapticLevel.Medium, 0x060617, 0x000014),
        (HapticLevel.Firm, 0x08081E, 0x020218),
        (HapticLevel.Maximum, 0xFFFFFF, 0xFFFFFF),
    ];

    public HapticLevel Haptics { get; init; } = HapticLevel.Firm;

    /// <summary>Keep the click but drop the audible part of the haptic pulse (low byte only).</summary>
    public bool SilentClicking { get; init; }

    public bool PalmRejection { get; init; }

    /// <summary>Ignore fingers resting near the edge while another finger moves (driver default on).</summary>
    public bool IgnoreNearFingers { get; init; } = true;

    /// <summary>Ignore a finger resting in the button area.</summary>
    public bool IgnoreButtonFinger { get; init; }

    public bool InvertMovement { get; init; }

    /// <summary>Let non-admin apps (Orchard) talk to the driver's pipe / control device, e.g. for battery.</summary>
    public bool AllowNonAdminAccess { get; init; }

    /// <summary>Pointer stop thresholds; -1 = off. Kept as read, not edited by Orchard.</summary>
    public int StopPressure { get; init; } = -1;

    public int StopSize { get; init; } = -1;

    public IReadOnlyDictionary<string, int> ToValues()
    {
        int click, release, buttonDisabled = 0;
        if (Haptics == HapticLevel.Off)
        {
            buttonDisabled = 1;
            click = 0;
            release = 0;
        }
        else
        {
            (_, click, release) = Levels.First(l => l.Level == Haptics);
            if (SilentClicking && Haptics != HapticLevel.Maximum)
            {
                click &= 0xFF;
                release &= 0xFF;
            }
        }

        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ButtonDisabled"] = buttonDisabled,
            ["FeedbackClick"] = click,
            ["FeedbackRelease"] = release,
            ["StopPressure"] = StopPressure,
            ["StopSize"] = StopSize,
            ["IgnoreButtonFinger"] = IgnoreButtonFinger ? 1 : 0,
            ["IgnoreNearFingers"] = IgnoreNearFingers ? 1 : 0,
            ["PalmRejection"] = PalmRejection ? 1 : 0,
            ["InvertMovement"] = InvertMovement ? 1 : 0,
            ["AllowNonAdminAccess"] = AllowNonAdminAccess ? 1 : 0,
        };
    }

    /// <summary>Read from the driver's values (USB key first, then Bluetooth key, then driver defaults).</summary>
    public static TrackpadDriverSettings FromStores(params IDwordStore?[] stores)
    {
        int Get(string name, int fallback)
        {
            foreach (IDwordStore? s in stores)
            {
                if (s?.Get(name) is { } v)
                {
                    return v;
                }
            }

            return fallback;
        }

        int buttonDisabled = Get("ButtonDisabled", 0);
        int click = Get("FeedbackClick", 0x08081E);
        int release = Get("FeedbackRelease", 0x020218);
        HapticLevel level;
        bool silent = false;
        if (buttonDisabled != 0)
        {
            level = HapticLevel.Off;
        }
        else if (click == 0xFFFFFF && release == 0xFFFFFF)
        {
            level = HapticLevel.Maximum;
        }
        else
        {
            silent = (click & 0xFFFF00) == 0 && (release & 0xFFFF00) == 0;
            level = (click & 0xFF, release & 0xFF) switch
            {
                (0x15, 0x10) => HapticLevel.Light,
                (0x17, 0x14) => HapticLevel.Medium,
                _ => HapticLevel.Firm,
            };
        }

        return new TrackpadDriverSettings
        {
            Haptics = level,
            SilentClicking = silent,
            PalmRejection = Get("PalmRejection", 0) != 0,
            IgnoreNearFingers = Get("IgnoreNearFingers", 1) != 0,
            IgnoreButtonFinger = Get("IgnoreButtonFinger", 0) != 0,
            InvertMovement = Get("InvertMovement", 0) != 0,
            AllowNonAdminAccess = Get("AllowNonAdminAccess", 0) != 0,
            StopPressure = Get("StopPressure", -1),
            StopSize = Get("StopSize", -1),
        };
    }

    /// <summary>Command-line form passed to the elevated helper: "Name=Value;Name=Value".</summary>
    public string ToArgument() =>
        string.Join(";", ToValues().Select(kv => kv.Key + "=" + kv.Value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Parse the elevated helper's argument; only known value names and integers are accepted.</summary>
    public static bool TryParseArgument(string? text, out Dictionary<string, int> values)
    {
        values = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = part.Split('=', 2);
            if (kv.Length != 2 || !ValueNames.Contains(kv[0]) ||
                !int.TryParse(kv[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            {
                return false;
            }

            values[kv[0]] = v;
        }

        return values.Count > 0;
    }
}

/// <summary>The driver's control interfaces (named pipe for USB, control device for Bluetooth).</summary>
public static class TrackpadDriverControl
{
    public const string UsbPipeName = "AmtPtpControlPanelUsbUmInterface";
    public const string BluetoothControlDevice = @"\\.\AmtPtpControlDeviceUm";

    public const byte PipeReload = 0x00;
    public const byte PipeGetBattery = 0x01;
    public const byte StatusOk = 0x00;
    public const byte StatusUnknownCommand = 0xFE;
    public const byte StatusFailed = 0xFF;

    /// <summary>CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_BUFFERED, FILE_ANY_ACCESS).</summary>
    public const uint IoctlReload = (0x22u << 16) | (0x800u << 2);

    /// <summary>CTL_CODE(FILE_DEVICE_UNKNOWN, 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS); output ULONG percent.</summary>
    public const uint IoctlGetBattery = (0x22u << 16) | (0x801u << 2);

    /// <summary>Decode the pipe's 2-byte reply [status][payload]. Returns the payload when status is OK.</summary>
    public static bool TryParsePipeReply(ReadOnlySpan<byte> reply, out byte payload)
    {
        payload = 0;
        if (reply.Length < 2 || reply[0] != StatusOk)
        {
            return false;
        }

        payload = reply[1];
        return true;
    }

    /// <summary>Battery values above 100 are treated as invalid.</summary>
    public static int? BatteryPercent(uint raw) => raw <= 100 ? (int)raw : null;
}
