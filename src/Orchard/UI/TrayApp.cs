using Orchard.Core.Battery;
using Orchard.Core.Input;
using Orchard.Core.Settings;
using Orchard.Platform;

namespace Orchard.UI;

/// <summary>Tray icon, menu, battery monitoring and the glue between settings and the input engine.</summary>
internal sealed class TrayApp : ApplicationContext, ISettingsHost
{
    private static readonly TimeSpan BatteryInterval = TimeSpan.FromMinutes(5);

    private readonly SettingsStore store;
    private readonly NotifyIcon tray;
    private readonly InputService input;
    private readonly Brightness brightness = new();
    private readonly BatteryAlertTracker alerts = new();
    private readonly SynchronizationContext ui;
    private readonly System.Windows.Forms.Timer batteryTimer;
    private readonly System.Windows.Forms.Timer rescanDebounce;
    private readonly RegisteredWaitHandle showWait;
    private readonly ToolStripMenuItem pauseItem;
    private readonly ToolStripMenuItem fkeysItem;
    private readonly Icon icon;
    private SettingsForm? form;

    public TrayApp(SettingsStore store, EventWaitHandle showEvent, bool openSettings)
    {
        this.store = store;
        Settings = store.Load();
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        icon = AppIcon.Load();

        input = new InputService(Settings.Keyboard);
        input.ActionRequested += a => brightness.Change(a == MacAction.BrightnessUp ? 1 : a == MacAction.BrightnessDown ? -1 : 0);
        input.DevicesChanged += () => ui.Post(_ => ScheduleRescan(), null);
        input.BatteryReport += (name, reading) => ui.Post(_ => OnRawBattery(name, reading), null);
        input.Diagnostic += line => ui.Post(_ => form?.AppendDiagnostic(line), null);
        brightness.Error += msg => ui.Post(_ => form?.AppendDiagnostic(msg), null);
        input.Start();
        input.SetPaused(Settings.Paused);

        pauseItem = new ToolStripMenuItem("Pause Orchard", null, (_, _) => SetPaused(!Settings.Paused)) { Checked = Settings.Paused };
        fkeysItem = new ToolStripMenuItem("Use F1, F2, etc. as standard function keys", null, (_, _) => ToggleFunctionKeys()) { Checked = Settings.Keyboard.UseStandardFunctionKeys };
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(fkeysItem);
        menu.Items.Add(pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()));

        tray = new NotifyIcon { Icon = icon, Text = "Orchard", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowSettings();
            }
        };

        batteryTimer = new System.Windows.Forms.Timer { Interval = (int)BatteryInterval.TotalMilliseconds };
        batteryTimer.Tick += (_, _) => Rescan();
        batteryTimer.Start();
        rescanDebounce = new System.Windows.Forms.Timer { Interval = 1500 };
        rescanDebounce.Tick += (_, _) =>
        {
            rescanDebounce.Stop();
            Rescan();
        };

        showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        // Make the Run key match the setting (also repairs the path if the exe moved).
        TrySetAutoStart(Settings.StartWithWindows);
        Rescan();
        if (openSettings)
        {
            ShowSettings();
        }
    }

    public OrchardSettings Settings { get; }

    public IReadOnlyList<AppleDevice> Devices { get; private set; } = [];

    public bool FnSeen => input.FnSeen;

    public bool HookInstalled => input.HookInstalled;

    public bool IsPreview => false;

    public event Action? DevicesUpdated;

    public bool DiagnosticsEnabled
    {
        get => input.DiagnosticsEnabled;
        set => input.DiagnosticsEnabled = value;
    }

    /// <summary>Persist settings and push them to the engine. Called by the settings window after every change.</summary>
    public void SaveSettings()
    {
        Settings.Normalize();
        store.Save(Settings);
        input.Configure(Settings.Keyboard);
        input.SetPaused(Settings.Paused);
        pauseItem.Checked = Settings.Paused;
        fkeysItem.Checked = Settings.Keyboard.UseStandardFunctionKeys;
        UpdateTooltip();
    }

    public string? TrySetAutoStart(bool enabled)
    {
        try
        {
            AutoStart.Set(enabled);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return ex.Message;
        }
    }

    public void SetPaused(bool paused)
    {
        Settings.Paused = paused;
        SaveSettings();
        form?.RefreshFromSettings();
    }

    public void Rescan()
    {
        Task.Run(DeviceScanner.Scan).ContinueWith(
            t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    foreach (AppleDevice d in t.Result)
                    {
                        // Keep a battery value seen in a live report if a poll could not read one.
                        // Match by container ID, or by product + connection if a driver changed the container.
                        AppleDevice? old = Devices.FirstOrDefault(o => o.Key == d.Key) ?? Devices.FirstOrDefault(o => o.StableKey == d.StableKey);
                        d.Battery ??= old?.Battery;
                    }

                    Devices = t.Result;
                    CheckBatteries();
                    UpdateTooltip();
                    DevicesUpdated?.Invoke();
                }
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    protected override void ExitThreadCore()
    {
        tray.Visible = false;
        form?.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            showWait.Unregister(null);
            batteryTimer.Dispose();
            rescanDebounce.Dispose();
            input.Dispose();
            tray.Dispose();
            icon.Dispose();
            form?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ScheduleRescan()
    {
        rescanDebounce.Stop();
        rescanDebounce.Start();
    }

    private void ToggleFunctionKeys()
    {
        Settings.Keyboard.UseStandardFunctionKeys = !Settings.Keyboard.UseStandardFunctionKeys;
        SaveSettings();
        form?.RefreshFromSettings();
    }

    private void ShowSettings()
    {
        if (form is null || form.IsDisposed)
        {
            form = new SettingsForm(this, icon);
            form.FormClosed += (_, _) =>
            {
                DiagnosticsEnabled = false;
                form = null;
            };
        }

        form.Show();
        if (form.WindowState == FormWindowState.Minimized)
        {
            form.WindowState = FormWindowState.Normal;
        }

        form.Activate();
    }

    private void OnRawBattery(string rawDeviceName, BatteryReading reading)
    {
        if (!Core.Devices.HidDeviceId.TryParse(rawDeviceName, out var id))
        {
            return;
        }

        foreach (AppleDevice d in Devices.Where(d => d.ProductId == id.ProductId && d.Transport == id.Transport))
        {
            d.Battery = reading;
        }

        CheckBatteries();
        UpdateTooltip();
        DevicesUpdated?.Invoke();
    }

    private void CheckBatteries()
    {
        if (!Settings.Battery.LowBatteryNotification)
        {
            return;
        }

        foreach (AppleDevice d in Devices)
        {
            if (d.Battery is { } b && alerts.ShouldAlert(d.StableKey, b, Settings.Battery.LowBatteryPercent))
            {
                tray.ShowBalloonTip(10_000, "Low battery", $"{d.Name} is at {b.Percent}%. Charge it soon.", ToolTipIcon.Warning);
            }
        }
    }

    private void UpdateTooltip() =>
        tray.Text = TrayText.Build(Settings.Paused, Devices.Select(d => (d.Name, d.Battery)));
}
