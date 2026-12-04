namespace Orchard.Core.Devices;

public enum TrackpadDriverState
{
    /// <summary>No Apple trackpad is connected.</summary>
    NotConnected,

    /// <summary>Connected, and it exposes a Precision Touchpad (digitizer 0x0D / touch pad 0x05) collection: gestures work.</summary>
    PrecisionTouchpad,

    /// <summary>Connected, but Windows only sees a basic mouse: no multi-finger gestures until a Precision Touchpad driver is installed.</summary>
    BasicMouseOnly,
}

/// <summary>What Orchard knows about one connected Apple trackpad.</summary>
/// <param name="HasTouchPadCollection">A HID collection with usage page 0x0D, usage 0x05 exists for this device.</param>
public sealed record TrackpadProbe(string Name, bool HasTouchPadCollection);

public static class TrackpadStatus
{
    public static TrackpadDriverState Evaluate(IReadOnlyCollection<TrackpadProbe> appleTrackpads)
    {
        if (appleTrackpads.Count == 0)
        {
            return TrackpadDriverState.NotConnected;
        }

        return appleTrackpads.Any(t => t.HasTouchPadCollection)
            ? TrackpadDriverState.PrecisionTouchpad
            : TrackpadDriverState.BasicMouseOnly;
    }

    public static string Describe(TrackpadDriverState state, bool windowsReportsPrecisionTouchpad) => state switch
    {
        TrackpadDriverState.PrecisionTouchpad =>
            "Precision Touchpad driver active. Gestures below are handled by Windows.",
        TrackpadDriverState.BasicMouseOnly =>
            "Apple trackpad connected as a basic mouse. Windows needs a Precision Touchpad driver for gestures, tap-to-click and smooth scrolling.",
        _ => windowsReportsPrecisionTouchpad
            ? "No Apple trackpad found. Another Precision Touchpad is present, so these settings still apply to it."
            : "No Apple trackpad found.",
    };
}
