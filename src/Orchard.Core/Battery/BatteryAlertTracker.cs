namespace Orchard.Core.Battery;

/// <summary>A battery reading for one device.</summary>
/// <param name="Percent">0-100.</param>
/// <param name="Charging">True if the device reports it is charging (null if unknown).</param>
/// <param name="Source">Where the value came from (for the UI), e.g. "HID report 0x90" or "Bluetooth".</param>
public sealed record BatteryReading(int Percent, bool? Charging, string Source);

/// <summary>
/// Decides when to show a low-battery notification: once when a device drops to the threshold,
/// and again only after it has recovered (charged) at least 5 points above the threshold.
/// </summary>
public sealed class BatteryAlertTracker
{
    private const int Hysteresis = 5;
    private readonly HashSet<string> alerted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns true if a notification should be shown for this reading.</summary>
    public bool ShouldAlert(string deviceKey, BatteryReading reading, int thresholdPercent)
    {
        if (reading.Charging == true || reading.Percent > thresholdPercent + Hysteresis)
        {
            alerted.Remove(deviceKey);
            return false;
        }

        if (reading.Percent <= thresholdPercent && alerted.Add(deviceKey))
        {
            return true;
        }

        return false;
    }

    public void Forget(string deviceKey) => alerted.Remove(deviceKey);
}
