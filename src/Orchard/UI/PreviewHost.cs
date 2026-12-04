using Orchard.Core.Battery;
using Orchard.Core.Devices;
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

    // Example data for screenshots (--sample-devices). Not real devices.
    private static List<AppleDevice> Samples() =>
    [
        Sample("Magic Keyboard with Touch ID", AppleDeviceKind.Keyboard, 0x029A, DeviceTransport.Bluetooth, new BatteryReading(82, false, "sample"), 0x01, 0x06),
        Sample("Magic Trackpad", AppleDeviceKind.Trackpad, 0x0265, DeviceTransport.Usb, new BatteryReading(100, true, "sample"), 0x0D, 0x05),
        Sample("Magic Mouse", AppleDeviceKind.Mouse, 0x0269, DeviceTransport.Bluetooth, new BatteryReading(12, false, "sample"), 0x01, 0x02),
    ];

    private static AppleDevice Sample(string name, AppleDeviceKind kind, ushort pid, DeviceTransport transport, BatteryReading battery, ushort usagePage, ushort usage) => new()
    {
        Key = name,
        Name = name,
        Kind = kind,
        ProductId = pid,
        Transport = transport,
        Battery = battery,
        Collections = [new AppleCollection("sample", new HidDeviceId(0x05AC, pid, transport, null, null), usagePage, usage, 0, 0, new HidCollectionCaps(usagePage, usage, [], []))],
    };
}
