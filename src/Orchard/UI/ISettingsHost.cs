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

    event Action? DevicesUpdated;

    void SaveSettings();

    string? TrySetAutoStart(bool enabled);

    void Rescan();
}
