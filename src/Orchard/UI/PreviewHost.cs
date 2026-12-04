using Orchard.Core.Battery;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Core.Hid;
using Orchard.Core.Settings;
using Orchard.Platform;

namespace Orchard.UI;

/// <summary>
/// Developer stand-in for the tray app (<c>Orchard.exe --ui-preview</c>): shows the settings window with no input engine,
/// no tray icon, no autostart change and a throwaway settings file, so the UI can be worked on without touching the PC.
/// </summary>
internal sealed class PreviewHost : ISettingsHost
{
    private readonly SettingsStore store;
    private readonly bool sampleDevices;

    /// <param name="sampleDevices">Show example devices and an installed trackpad driver; false scans the real devices (read only).</param>
    public PreviewHost(bool sampleDevices)
    {
        this.sampleDevices = sampleDevices;
        store = new SettingsStore(Path.Combine(Path.GetTempPath(), "Orchard.UiPreview", "settings.json"));
        Settings = new OrchardSettings();
        Devices = sampleDevices ? Samples() : [];
    }

    public OrchardSettings Settings { get; }

    public IReadOnlyList<AppleDevice> Devices { get; private set; }

    public bool FnSeen => false;

    public bool HookInstalled => true;

    public bool DiagnosticsEnabled { get; set; }

    public bool IsPreview => true;

    // Never the real path: preview screenshots must not show a user name.
    public string SettingsPathText => @"%APPDATA%\Orchard\settings.json";

    public event Action? DevicesUpdated;

    public void SaveSettings()
    {
        Settings.Normalize();
        store.Save(Settings);
    }

    public string? TrySetAutoStart(bool enabled) => null;

    public void Rescan()
    {
        if (sampleDevices)
        {
            DevicesUpdated?.Invoke();
            return;
        }

        // Reading the device list is safe (no hooks, nothing written).
        Task.Run(DeviceScanner.Scan).ContinueWith(
            t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    Devices = t.Result;
                    DevicesUpdated?.Invoke();
                }
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    public TouchpadGestureConfig ReadGestures() => sampleDevices ? GesturePresets.Get(GesturePreset.MacStyle) : Touchpad.Read();

    public bool WindowsHasPrecisionTouchpad() => sampleDevices || Touchpad.WindowsHasPrecisionTouchpad();

    public (bool Installed, TrackpadDriverSettings Settings) ReadTrackpadDriver()
    {
        if (sampleDevices)
        {
            return (true, new TrackpadDriverSettings());
        }

        bool installed = TrackpadDriverClient.IsInstalled();
        return (installed, installed ? TrackpadDriverClient.ReadSettings() : new TrackpadDriverSettings());
    }

    // Example data for the preview and its screenshots. Not real devices.
    private static List<AppleDevice> Samples() =>
    [
        Sample("Magic Keyboard", AppleDeviceKind.Keyboard, 0x029C, 87, 0x01, 0x06),
        Sample("Magic Trackpad", AppleDeviceKind.Trackpad, 0x0265, 64, 0x0D, 0x05),
        Sample("Magic Mouse", AppleDeviceKind.Mouse, 0x0269, 41, 0x01, 0x02),
    ];

    private static AppleDevice Sample(string name, AppleDeviceKind kind, ushort pid, int battery, ushort usagePage, ushort usage) => new()
    {
        Key = name,
        Name = name,
        Kind = kind,
        ProductId = pid,
        Transport = DeviceTransport.Bluetooth,
        Battery = new BatteryReading(battery, false, "sample"),
        Collections = [new AppleCollection("sample", new HidDeviceId(0x004C, pid, DeviceTransport.Bluetooth, null, null), usagePage, usage, 0, 0, new HidCollectionCaps(usagePage, usage, [], []))],
    };
}
