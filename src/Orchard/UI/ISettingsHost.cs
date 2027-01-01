using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Core.Settings;
using Orchard.Platform;

namespace Orchard.UI;

/// <summary>What the settings window needs from the app. The tray app is the real one; <see cref="PreviewHost"/> is a stand-in for UI work.</summary>
internal interface ISettingsHost
{
    OrchardSettings Settings { get; }

    IReadOnlyList<AppleDevice> Devices { get; }

    bool FnSeen { get; }

    bool HookInstalled { get; }

    bool DiagnosticsEnabled { get; set; }

    /// <summary>True in the UI preview: the window must not install drivers or write Windows or driver settings.</summary>
    bool IsPreview { get; }

    /// <summary>Where settings are stored, as shown on the About page.</summary>
    string SettingsPathText { get; }

    /// <summary>False until the first device scan has finished (a scan can take several seconds).</summary>
    bool HasScanned { get; }
    MagicMouseRuntime? MouseRuntime => null;
    void RefreshMouseRuntime() { }

    event Action? DevicesUpdated;

    void SaveSettings();

    string? TrySetAutoStart(bool enabled);

    /// <summary>This copy of Orchard runs as administrator.</summary>
    bool IsElevated { get; }

    /// <summary>Quit and start again through the elevated logon task.</summary>
    void RestartElevated();

    /// <summary>What the updater is doing, for the About page (see <see cref="Updater"/>).</summary>
    string UpdateStatus { get; }

    /// <summary>This copy runs from its install folder, so it can update itself; "Check now" is offered only then.</summary>
    bool CanUpdate { get; }

    /// <summary>A check or download is running.</summary>
    bool UpdateBusy { get; }

    /// <summary>A newer version is downloaded and checked: the About page offers "Restart to update".</summary>
    bool UpdateReady { get; }

    /// <summary>Raised on the UI thread when the update status changes.</summary>
    event Action? UpdateChanged;

    /// <summary>Check GitHub now, whatever the time since the last check.</summary>
    void CheckForUpdatesNow();

    /// <summary>Install the downloaded update and start the new version.</summary>
    void RestartToUpdate();

    /// <summary>Register or remove the elevated logon task (one administrator prompt). 0 on success, -1 if declined.</summary>
    Task<int> SetElevatedStartAsync(bool enable) => ElevatedStart.SetAsync(enable);

    /// <summary>The globe key driver: status, the mapping it uses, and where its scripts are.</summary>
    KeyboardDriverInfo ReadKeyboardDriver() => KeyboardDriverClient.Read();

    void Rescan();

    /// <summary>Have the input engine read every keyboard and the globe key driver's settings again (after a driver install or removal).</summary>
    void RefreshInputDevices();

    /// <summary>The gestures Windows has now (HKCU Precision Touchpad settings).</summary>
    TouchpadGestureConfig ReadGestures() => Touchpad.Read();

    bool WindowsHasPrecisionTouchpad() => Touchpad.WindowsHasPrecisionTouchpad();

    /// <summary>Whether the trackpad driver is installed and, if so, its current settings.</summary>
    (bool Installed, TrackpadDriverSettings Settings) ReadTrackpadDriver()
    {
        bool installed = TrackpadDriverClient.IsInstalled();
        return (installed, installed ? TrackpadDriverClient.ReadSettings() : new TrackpadDriverSettings());
    }
}
