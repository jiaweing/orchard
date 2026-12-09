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

    public bool HasScanned { get; private set; }

    public event Action? DevicesUpdated;

    public void SaveSettings()
    {
        Settings.Normalize();
        store.Save(Settings);
    }

    public string? TrySetAutoStart(bool enabled) => null;

    public bool IsElevated => false;

    public void RestartElevated()
    {
    }

    public Task<int> SetElevatedStartAsync(bool enable) => Task.FromResult(0);

    // The preview never goes online: no checks, no downloads, and no "Check now" button.
    public string UpdateStatus => "UI preview: Orchard does not check for updates here.";

    public bool CanUpdate => false;

    public bool UpdateBusy => false;

    public bool UpdateReady => false;

    public event Action? UpdateChanged
    {
        add { }
        remove { }
    }

    public void CheckForUpdatesNow()
    {
    }

    public void RestartToUpdate()
    {
    }

    public KeyboardDriverInfo ReadKeyboardDriver() => sampleDevices
        ? new KeyboardDriverInfo(KeyboardDriverStatus.Running, KeyboardOnUsb: true, FnKeyMapping.LeftCtrl, ScriptsFolder: "sample", Supported: true)
        : KeyboardDriverClient.Read();

    public void Rescan()
    {
        if (sampleDevices)
        {
            HasScanned = true;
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
                }

                HasScanned = true;
                DevicesUpdated?.Invoke();
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    // No input engine in the preview: nothing to read again.
    public void RefreshInputDevices()
    {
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
        Sample("Magic Keyboard", AppleDeviceKind.Keyboard, 0x029C, DeviceTransport.Bluetooth, new BatteryReading(87, false, "sample"), 0x01, 0x06),
        Sample("Magic Trackpad", AppleDeviceKind.Trackpad, 0x0265, DeviceTransport.Usb, new BatteryReading(64, true, "sample"), 0x0D, 0x05),
        Sample("Magic Mouse", AppleDeviceKind.Mouse, 0x0269, DeviceTransport.Bluetooth, new BatteryReading(12, false, "sample"), 0x01, 0x02),
    ];

    private static AppleDevice Sample(string name, AppleDeviceKind kind, ushort pid, DeviceTransport transport, BatteryReading? battery, ushort usagePage, ushort usage) => new()
    {
        Key = name,
        Name = name,
        Kind = kind,
        ProductId = pid,
        Transport = transport,
        Battery = battery,
        Collections = [new AppleCollection("sample", new HidDeviceId(transport == DeviceTransport.Usb ? (ushort)0x05AC : (ushort)0x004C, pid, transport, null, null), usagePage, usage, 0, 0, new HidCollectionCaps(usagePage, usage, [], []))],
    };
}
