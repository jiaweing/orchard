using Orchard.Core.Battery;
using Orchard.Core.Input;
using Orchard.Core.Settings;
using Orchard.Core.Updates;
using Orchard.Native;
using Orchard.Platform;

namespace Orchard.UI;

/// <summary>Tray icon, menu, battery monitoring and the glue between settings and the input engine.</summary>
internal sealed class TrayApp : ApplicationContext, ISettingsHost
{
    private const string MouseBatterySource = "OpenMagicMouse";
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
    private readonly RegisteredWaitHandle quitWait;
    private readonly ToolStripMenuItem pauseItem;
    private readonly ToolStripMenuItem fkeysItem;
    private readonly ToolStripMenuItem updateItem;
    private readonly Updater updater = new();
    private readonly System.Windows.Forms.Timer updateTimer;
    private readonly DateTime firstUpdateCheckUtc = DateTime.UtcNow + UpdatePolicy.FirstCheckDelay;
    private Action? balloonClicked;
    private Icon icon;
    private SettingsWindow? form;
    private MagicMouseRuntime? mouseRuntime;
    private BatteryFlyout? flyout;
    private UpdatePrompt? updatePrompt;
    private Version? offeredVersion;
    private bool driverRestoreOffered;

    // The settings file as Orchard last loaded or saved it. When it changes on disk (copied back after a Windows reset,
    // restored from a backup, edited by hand) Orchard loads it again (#76).
    private SettingsFileStamp settingsStamp;
    private readonly System.Windows.Forms.Timer settingsWatchTimer;

    // Loads WPF a moment after the start, so the first click on the tray icon does not wait for it either.
    private readonly System.Windows.Forms.Timer wpfTimer;

    // "The globe key driver is not installed" (#95) waits a moment after the start, so it never replaces "Orchard updated".
    private readonly Core.Drivers.DriverNotice driverNotice = new(Path.Combine(UpdateFiles.LocalAppData, "Orchard", "globe-driver-notice.txt"));
    private readonly System.Windows.Forms.Timer driverNoticeTimer;
    private bool driverNoticeReady;

    public TrayApp(SettingsStore store, EventWaitHandle showEvent, EventWaitHandle quitEvent, bool openSettings)
    {
        this.store = store;
        Settings = store.Load();
        settingsStamp = SettingsFileStamp.Read(store.FilePath);
        AppLog.Write($"Settings: {store.LoadNote}. {SettingsSummary.Describe(Settings)}. Running as administrator: {(ElevatedStart.IsElevated ? "yes" : "no")}");
        Theme.MicaEnabled = Settings.Mica;
        ui =SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        icon = AppIcon.Tray(Theme.TaskbarIsLight);

        input = new InputService(Settings.Keyboard);
        input.ActionRequested += a => brightness.Change(a == MacAction.BrightnessUp ? 1 : a == MacAction.BrightnessDown ? -1 : 0);
        input.DevicesChanged += () => ui.Post(_ => ScheduleRescan(), null);
        input.BatteryReport += (name, reading) => ui.Post(_ => OnRawBattery(name, reading), null);
        input.Diagnostic += line => ui.Post(_ => form?.AppendDiagnostic(line), null);
        brightness.Error += msg => ui.Post(_ => form?.AppendDiagnostic(msg), null);
        input.Start();
        input.SetPaused(Settings.Paused);
        RefreshMouseRuntime();

        ContextMenuStrip menu = TrayMenu.Create(
            ShowSettings,
            ToggleFunctionKeys,
            () => SetPaused(!Settings.Paused),
            ExitThread,
            Settings.Keyboard.UseStandardFunctionKeys,
            Settings.Paused,
            out fkeysItem,
            out pauseItem);

        // Shown only while a downloaded update waits (see OnUpdateChanged).
        updateItem = new ToolStripMenuItem("Restart to update", null, (_, _) => RestartToUpdate()) { Visible = false, Padding = new Padding(4, 5, 10, 5) };
        menu.Items.Insert(1, updateItem);

        tray = new NotifyIcon { Icon = icon, Text = "Orchard", ContextMenuStrip = menu, Visible = true };
        tray.BalloonTipClicked += (_, _) => Interlocked.Exchange(ref balloonClicked, null)?.Invoke();
        tray.BalloonTipClosed += (_, _) => balloonClicked = null;
        Theme.Changed += UpdateTrayIcon;
        // Left click: the battery panel. Double click: the settings window. Right click: the menu.
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (flyout is null)
                {
                    WpfCulture.Prepare();
                    flyout = new BatteryFlyout(this, ShowSettings);
                }

                flyout.Toggle(Cursor.Position);
            }
        };
        tray.MouseDoubleClick += (_, e) =>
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

        // Updates: a check at most every few hours (after the first minutes), and a downloaded update installs once
        // nobody is using the PC. The timer only looks; Updater does the work in the background.
        updater.Changed += () => ui.Post(_ => OnUpdateChanged(), null);
        updateTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        updateTimer.Tick += (_, _) => OnUpdateTimer();
        updateTimer.Start();
        settingsWatchTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        settingsWatchTimer.Tick += (_, _) => CheckSettingsFile();
        settingsWatchTimer.Start();
        wpfTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        wpfTimer.Tick += (_, _) =>
        {
            wpfTimer.Stop();
            WpfCulture.Prepare();
        };
        wpfTimer.Start();
        driverNoticeTimer = new System.Windows.Forms.Timer { Interval = 20_000 };
        driverNoticeTimer.Tick += (_, _) =>
        {
            driverNoticeTimer.Stop();
            driverNoticeReady = true;
            CheckDriverNotice();
        };
        driverNoticeTimer.Start();
        Microsoft.Win32.SystemEvents.TimeChanged += OnTimeChanged;
        OnUpdateChanged();
        ShowUpdatedNotice();

        showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        // The installer asks a running copy to exit before it replaces Orchard.exe: exit as from the tray menu, so the
        // input engine lets go of every key it holds.
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) => ui.Post(_ => ExitThread(), null), null, Timeout.Infinite, executeOnlyOnce: true);

        // Make the Run key match the setting (also repairs the path if the exe moved).
        TrySetAutoStart(Settings.StartWithWindows);
        Rescan();
        CheckKeyboardDriver();
        if (openSettings)
        {
            ShowSettings();
        }
    }

    public OrchardSettings Settings { get; private set; }

    public IReadOnlyList<AppleDevice> Devices { get; private set; } = [];

    public bool FnSeen => input.FnSeen;

    public bool HookInstalled => input.HookInstalled;

    public bool IsPreview => false;
    public MagicMouseRuntime? MouseRuntime => mouseRuntime;
    public void RefreshMouseRuntime() =>
        mouseRuntime ??= MagicMouseRuntime.TryStart(() => ui.Post(_ => OnMouseBatteryChanged(), null));

    public string SettingsPathText => SettingsStore.DefaultPath;

    public bool HasScanned { get; private set; }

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
        settingsStamp = SettingsFileStamp.Read(store.FilePath);
        input.Configure(Settings.Keyboard);
        input.SetPaused(Settings.Paused);
        RefreshMouseRuntime();
        pauseItem.Checked = Settings.Paused;
        fkeysItem.Checked = Settings.Keyboard.UseStandardFunctionKeys;
        UpdateTooltip();
    }

    public bool IsElevated { get; } = ElevatedStart.IsElevated;

    /// <summary>Set when the settings window asks to restart as administrator; Program starts the task after exit.</summary>
    public bool RestartElevatedRequested { get; private set; }

    public void RestartElevated()
    {
        RestartElevatedRequested = true;
        ExitThread();
    }

    public string UpdateStatus => updater.StatusText;

    public bool CanUpdate => updater.Stage != UpdateStage.NotInstalledCopy;

    public bool UpdateBusy => updater.Stage is UpdateStage.Checking or UpdateStage.Downloading;

    public bool UpdateReady => updater.Stage == UpdateStage.Ready;

    public event Action? UpdateChanged;

    public void CheckForUpdatesNow() => _ = updater.CheckAsync();

    public void RestartToUpdate()
    {
        if (updater.TryInstall())
        {
            // Start the new version before this copy shuts down. It waits for this process to exit and then takes the
            // single-instance lock, so a slow or failed shutdown cannot stop it (0.3.9 crashed on exit and the 0.3.10
            // it had installed never started).
            UpdateInstaller.StartNewVersion();
            ExitThread();
        }
    }

    /// <summary>The Run key entry. Always off while "Also work in admin windows" is on: the logon task starts Orchard then.</summary>
    public string? TrySetAutoStart(bool enabled)
    {
        try
        {
            AutoStart.Set(enabled && !Settings.StartAsAdmin);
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

    public void RefreshInputDevices() => input.RefreshDevices();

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
                        if (old?.Battery is { Source: not MouseBatterySource } previous)
                        {
                            d.Battery ??= previous;
                        }
                    }

                    string before = string.Join("; ", Devices.Select(o => $"{o.Name} ({o.TransportText})"));
                    string after = string.Join("; ", t.Result.Select(o => $"{o.Name} ({o.TransportText})"));
                    if (after != before)
                    {
                        AppLog.Step("Devices: " + (after.Length == 0 ? "none" : after));
                    }

                    Devices = t.Result;
                    ApplyMouseBattery();
                    CheckBatteries();
                    CheckDriverNotice();
                    UpdateTooltip();
                }

                if (t.IsCompletedSuccessfully || !HasScanned)
                {
                    HasScanned = true;
                    DevicesUpdated?.Invoke();
                }
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    protected override void ExitThreadCore()
    {
        tray.Visible = false;
        flyout?.Close();
        updatePrompt?.Close();
        form?.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.Changed -= UpdateTrayIcon;
            Microsoft.Win32.SystemEvents.TimeChanged -= OnTimeChanged;
            showWait.Unregister(null);
            quitWait.Unregister(null);
            batteryTimer.Dispose();
            updateTimer.Dispose();
            settingsWatchTimer.Dispose();
            wpfTimer.Dispose();
            driverNoticeTimer.Dispose();
            updater.Dispose();
            rescanDebounce.Dispose();
            mouseRuntime?.Dispose();
            input.Dispose();
            tray.Dispose();
            icon.Dispose();
            flyout?.Close();
            updatePrompt?.Close();
            form?.Close();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// The settings file appeared or changed on disk while Orchard runs: load it and apply it at once. A file that cannot
    /// be read yet (still being copied in) is tried again when it next changes; Orchard keeps what it has meanwhile.
    /// </summary>
    private void CheckSettingsFile()
    {
        SettingsFileStamp now = SettingsFileStamp.Read(store.FilePath);
        if (!SettingsFileStamp.ShouldReload(settingsStamp, now))
        {
            return;
        }

        settingsStamp = now;
        if (!store.TryReload(out OrchardSettings? loaded, out string? problem))
        {
            AppLog.Write($"Settings: the settings file changed on disk but is {problem}; keeping the settings in use");
            return;
        }

        Settings = loaded;
        Theme.MicaEnabled = Settings.Mica;
        input.Configure(Settings.Keyboard);
        input.SetPaused(Settings.Paused);
        RefreshMouseRuntime();
        pauseItem.Checked = Settings.Paused;
        fkeysItem.Checked = Settings.Keyboard.UseStandardFunctionKeys;
        TrySetAutoStart(Settings.StartWithWindows);
        UpdateTooltip();
        form?.RefreshFromSettings();
        AppLog.Write($"Settings: the settings file changed on disk, loaded it. {SettingsSummary.Describe(Settings)}");
        CheckKeyboardDriver();
    }

    /// <summary>
    /// Write the globe key driver's state to orchard.log, and when its settings are gone (a Windows reset keeps the driver
    /// but not its settings) offer to write Orchard's settings back, with one administrator prompt.
    /// </summary>
    private void CheckKeyboardDriver()
    {
        Task.Run(KeyboardDriverClient.Read).ContinueWith(
            t =>
            {
                if (!t.IsCompletedSuccessfully)
                {
                    return;
                }

                KeyboardDriverInfo d = t.Result;
                if (d.Status == Core.Drivers.KeyboardDriverStatus.NotInstalled)
                {
                    AppLog.Write("Globe key driver: not installed");
                    return;
                }

                string version = d.InstalledVersion?.ToString() ?? "unknown";
                string values = d.SettingsMissing
                    ? "its settings are missing, so it uses its defaults"
                    : $"globe key {d.Mapping}, lock key {d.LockKey}, modifier layout {d.DriverModifierLayout}";
                AppLog.Write($"Globe key driver: {d.Status}, version {version}, {values}");
                if (!Core.Drivers.KeyboardDriverControl.ShouldOfferRestore(d.Status, d.SettingsMissing) || driverRestoreOffered)
                {
                    return;
                }

                driverRestoreOffered = true;
                balloonClicked = RestoreKeyboardDriverSettings;
                tray.ShowBalloonTip(
                    20_000,
                    "Globe key driver settings are missing",
                    "Windows kept the driver but not its settings. Click here to restore them from Orchard. Windows asks for administrator permission once.",
                    ToolTipIcon.Info);
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// An Apple keyboard that needs the globe key driver is connected and the driver is not installed: say so, once per
    /// keyboard model. A click opens the Keyboard page at the install button. While another notice shows, the next scan tries again.
    /// </summary>
    private void CheckDriverNotice()
    {
        List<ushort> keyboards = [.. Devices.Where(d => d.Kind == Core.Devices.AppleDeviceKind.Keyboard).Select(d => d.ProductId)];
        if (!driverNoticeReady || balloonClicked is not null || !driverNotice.HasNew(keyboards))
        {
            return;
        }

        Task.Run(KeyboardDriverClient.Read).ContinueWith(
            t =>
            {
                if (!t.IsCompletedSuccessfully
                    || balloonClicked is not null
                    || !driverNotice.ShouldShow(t.Result.Status, t.Result.Supported && t.Result.ScriptsFolder is not null, keyboards))
                {
                    return;
                }

                AppLog.Write("Globe key driver: not installed, said so in a tray notice");
                balloonClicked = () =>
                {
                    ShowSettings();
                    form?.ShowGlobeDriver();
                };
                tray.ShowBalloonTip(
                    20_000,
                    "Your globe key needs a driver",
                    "Until it is installed, the globe key and the lock key do nothing. Click here to install it from Settings, Keyboard.",
                    ToolTipIcon.Info);
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async void RestoreKeyboardDriverSettings()
    {
        try
        {
            KeyboardSettings k = Settings.Keyboard;
            int code = await KeyboardDriverClient.RestoreSettingsElevatedAsync(k.GlobeKey, k.LockKey, k.ModifierLayout);
            string result = code switch
            {
                0 => $"settings restored (globe key {k.GlobeKey}, lock key {k.LockKey}, modifier layout {k.ModifierLayout})",
                Core.Drivers.DriverScriptResult.Cancelled => "restoring its settings was cancelled at the administrator prompt",
                3 => "settings not restored: the driver is not installed",
                _ => $"settings not restored (code {code})",
            };
            AppLog.Write("Globe key driver: " + result);
            input.RefreshDevices();
            form?.RefreshFromSettings();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Error("restore globe key driver settings", ex);
        }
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
        if (form is null)
        {
            WpfCulture.Prepare();
            form = new SettingsWindow(this);
            form.Closed += (_, _) =>
            {
                DiagnosticsEnabled = false;
                form = null;
            };
        }

        form.ShowAndActivate();
    }

    private bool ApplyMouseBattery()
    {
        if (mouseRuntime?.BatteryPercent is not int percent || percent < 0)
        {
            return false;
        }

        // The service reports one battery level without a device identifier.
        var mice = Devices.Where(d => d.Kind == Core.Devices.AppleDeviceKind.Mouse &&
            d.ProductId == 0x0269 && d.Transport == Core.Devices.DeviceTransport.Bluetooth).ToArray();
        if (mice.Length != 1)
        {
            return false;
        }

        var reading = new BatteryReading(percent, null, MouseBatterySource);
        if (mice[0].Battery == reading)
        {
            return false;
        }

        mice[0].Battery = reading;
        return true;
    }

    private void OnMouseBatteryChanged()
    {
        if (ApplyMouseBattery())
        {
            CheckBatteries();
            UpdateTooltip();
            DevicesUpdated?.Invoke();
        }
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

        ApplyMouseBattery();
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
                balloonClicked = null;
                tray.ShowBalloonTip(10_000, "Low battery", $"{d.Name} is at {b.Percent}%. Charge it soon.", ToolTipIcon.Warning);
            }
        }
    }

    private void OnUpdateTimer()
    {
        // A card that waited for a locked PC or a full-screen game to end shows now (also when "Check now" found it).
        OfferUpdate();
        if (!Settings.CheckForUpdates)
        {
            return;
        }

        if (updater.Stage == UpdateStage.Ready)
        {
            // Install while nobody is at the PC: no key can be held down, and nobody is mid-task in the settings window.
            if (UpdatePolicy.CanRestartQuietly(User32.IdleTime(), settingsWindowOpen: form is not null))
            {
                RestartToUpdate();
            }
        }
        else if (!UpdateBusy && DateTime.UtcNow >= firstUpdateCheckUtc && Updater.CheckIsDue)
        {
            CheckForUpdatesNow();
        }
    }

    private void OnUpdateChanged()
    {
        updateItem.Visible = UpdateReady;
        updateItem.Text = updater.ReadyVersion is { } v ? $"Restart to update to Orchard {v.ToString(3)}" : "Restart to update";
        UpdateChanged?.Invoke();
        OfferUpdate();
    }

    // The "Restart to update" card by the tray: once per downloaded version, never over a full-screen game, and gone as
    // soon as the update is no longer waiting.
    private void OfferUpdate()
    {
        if (!UpdateReady)
        {
            updatePrompt?.Dismiss();
            return;
        }

        if (!UpdatePolicy.ShouldPrompt(updater.ReadyVersion, offeredVersion, UpdatePrompt.UserIsBusy()))
        {
            return;
        }

        offeredVersion = updater.ReadyVersion!;
        AppLog.Write($"Update: offering Orchard {offeredVersion.ToString(3)} (Restart to update).");
        if (updatePrompt is null)
        {
            WpfCulture.Prepare();
            updatePrompt = new UpdatePrompt(RestartToUpdate);
        }

        updatePrompt.ShowFor(offeredVersion);
    }

    // Started by an update: one small notice. If the update brought a newer globe key driver than the one installed,
    // say where to install it (it is never installed without the Keyboard tab's prompt).
    private void ShowUpdatedNotice()
    {
        if (UpdateInstaller.TakeInstalledNotice() is not { } version)
        {
            return;
        }

        AppLog.Write($"Update: now running Orchard {version.ToString(3)}.");
        Task.Run(() => KeyboardDriverClient.Read().NewerDriverAvailable).ContinueWith(
            t =>
            {
                bool newerDriver = t.IsCompletedSuccessfully && t.Result;
                balloonClicked = ShowSettings;
                tray.ShowBalloonTip(
                    8_000,
                    "Orchard updated",
                    $"Now on version {version.ToString(3)}." + (newerDriver ? " A newer globe key driver came with it: install it from Settings, Keyboard." : string.Empty),
                    ToolTipIcon.Info);
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    // The clock or the time zone changed (travel). .NET keeps the zone it read first, so drop it, and write the times that an
    // open settings window shows again.
    private void OnTimeChanged(object? sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData();
        ui.Post(_ => UpdateChanged?.Invoke(), null);
    }

    // Windows switched between light and dark: the taskbar may have changed colour, so draw the matching mark.
    private void UpdateTrayIcon()
    {
        Icon old = icon;
        icon = AppIcon.Tray(Theme.TaskbarIsLight);
        tray.Icon = icon;
        old.Dispose();
    }

    private void UpdateTooltip() =>
        tray.Text = TrayText.Build(Settings.Paused, Devices.Select(d => (d.Name, d.Battery)));
}
