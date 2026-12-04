using System.Diagnostics;
using Orchard.Core.Devices;
using Orchard.Core.Gestures;
using Orchard.Core.Settings;
using Orchard.Platform;

namespace Orchard.UI;

/// <summary>The settings window. Keyboard and general changes save immediately; trackpad changes apply on "Apply".</summary>
internal sealed class SettingsForm : Form
{
    private const int MaxLogLines = 500;

    private readonly TrayApp app;
    private readonly List<Action> refreshers = [];
    private readonly ListView deviceList = new() { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, Height = 170, Dock = DockStyle.Top };
    private readonly Label trackpadStatus = new() { AutoSize = true, MaximumSize = new Size(640, 0), UseMnemonic = false };
    private readonly Label trackpadResult = new() { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = SystemColors.GrayText };
    private readonly Label mouseStatus = new() { AutoSize = true, MaximumSize = new Size(640, 0), UseMnemonic = false };
    private readonly Label fnStatus = new() { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = SystemColors.GrayText };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
    private readonly ComboBox presetBox = Combo();
    private readonly ComboBox threeSwipe = Combo();
    private readonly ComboBox threeTap = Combo();
    private readonly ComboBox fourSwipe = Combo();
    private readonly ComboBox fourTap = Combo();
    private readonly Dictionary<string, CheckBox> trackpadChecks = [];
    private bool loading;

    public SettingsForm(TrayApp app, Icon icon)
    {
        this.app = app;
        Text = "Orchard";
        Icon = icon;
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 560);
        Size = new Size(760, 640);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(DevicesPage());
        tabs.TabPages.Add(KeyboardPage());
        tabs.TabPages.Add(TrackpadPage());
        tabs.TabPages.Add(MousePage());
        tabs.TabPages.Add(DiagnosticsPage(tabs));
        tabs.TabPages.Add(AboutPage());
        Controls.Add(tabs);

        app.DevicesUpdated += OnDevicesUpdated;
        FormClosed += (_, _) => app.DevicesUpdated -= OnDevicesUpdated;
        RefreshFromSettings();
        OnDevicesUpdated();
        LoadTrackpad();
    }

    public void RefreshFromSettings()
    {
        loading = true;
        foreach (Action r in refreshers)
        {
            r();
        }

        loading = false;
    }

    public void AppendDiagnostic(string line)
    {
        if (log.Lines.Length > MaxLogLines)
        {
            log.Lines = log.Lines[^(MaxLogLines / 2)..];
        }

        log.AppendText(line + Environment.NewLine);
    }

    private OrchardSettings S => app.Settings;

    // ---------- Pages ----------
    private TabPage DevicesPage()
    {
        var page = Page("Devices");
        var flow = Flow();
        flow.Controls.Add(Heading("Apple devices"));
        deviceList.Columns.Add("Device", 240);
        deviceList.Columns.Add("Type", 80);
        deviceList.Columns.Add("Connection", 100);
        deviceList.Columns.Add("Battery", 90);
        deviceList.Columns.Add("Status", 170);
        deviceList.Width = 690;
        flow.Controls.Add(deviceList);
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        refresh.Click += (_, _) => app.Rescan();
        flow.Controls.Add(refresh);
        flow.Controls.Add(Note("Pair a device in Windows Settings > Bluetooth & devices > Add device, or connect it with a USB cable. It appears here automatically."));

        flow.Controls.Add(Heading("General"));
        flow.Controls.Add(Check("Start Orchard when I sign in", () => S.StartWithWindows, v =>
        {
            S.StartWithWindows = v;
            if (app.TrySetAutoStart(v) is { } error)
            {
                MessageBox.Show(this, "Could not change autostart: " + error, "Orchard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }));
        flow.Controls.Add(Check("Pause Orchard (all keys behave as without Orchard)", () => S.Paused, v => S.Paused = v));
        flow.Controls.Add(Check("Notify me when a device battery is low", () => S.Battery.LowBatteryNotification, v => S.Battery.LowBatteryNotification = v));
        var threshold = new NumericUpDown { Minimum = 1, Maximum = 50, Width = 60 };
        refreshers.Add(() => threshold.Value = S.Battery.LowBatteryPercent);
        threshold.ValueChanged += (_, _) => Changed(() => S.Battery.LowBatteryPercent = (int)threshold.Value);
        flow.Controls.Add(Row("Low battery level (%)", threshold));
        page.Controls.Add(flow);
        return page;
    }

    private TabPage KeyboardPage()
    {
        var page = Page("Keyboard");
        var flow = Flow();
        flow.Controls.Add(Check("Use Orchard for Apple keyboards", () => S.Keyboard.Enabled, v => S.Keyboard.Enabled = v));

        flow.Controls.Add(Heading("Modifier keys"));
        flow.Controls.Add(Row("Layout", EnumCombo(
            [(ModifierLayout.SwapCommandControl, "Mac: Command = Ctrl, Control = Windows key"),
             (ModifierLayout.Native, "As Windows sees it: Command = Windows key"),
             (ModifierLayout.SwapCommandOption, "Windows positions: Command = Alt, Option = Windows key")],
            () => S.Keyboard.ModifierLayout, v => S.Keyboard.ModifierLayout = v, 380)));
        flow.Controls.Add(Note("Option is Alt. Changes apply only to keys typed on an Apple keyboard."));

        flow.Controls.Add(Heading("Top row and Fn"));
        flow.Controls.Add(Check("Use F1, F2, etc. as standard function keys (hold Fn for brightness, media and volume)", () => S.Keyboard.UseStandardFunctionKeys, v => S.Keyboard.UseStandardFunctionKeys = v));
        flow.Controls.Add(Row("Top-row symbols", EnumCombo(
            [(TopRowLayout.Auto, "Detect from keyboard model"),
             (TopRowLayout.Classic, "Mission Control, Launchpad (2015 and older)"),
             (TopRowLayout.Modern, "Mission Control, Spotlight, Dictation, Do Not Disturb (2021+)")],
            () => S.Keyboard.TopRow, v => S.Keyboard.TopRow = v, 380)));
        flow.Controls.Add(Check("Fn + Backspace = Delete, Fn + arrows = Home / End / Page Up / Page Down", () => S.Keyboard.FnNavigation, v => S.Keyboard.FnNavigation = v));
        flow.Controls.Add(Row("Key that acts as Fn", EnumCombo(
            [(FnSubstitute.None, "Only the Fn key (when Windows reports it)"),
             (FnSubstitute.RightOption, "Right Option"),
             (FnSubstitute.RightCommand, "Right Command")],
            () => S.Keyboard.FnSubstitute, v => S.Keyboard.FnSubstitute = v, 300)));
        flow.Controls.Add(Check("Treat F24 from an Apple keyboard as Fn (patched descriptor or driver)", () => S.Keyboard.TreatF24AsFn, v => S.Keyboard.TreatF24AsFn = v));
        flow.Controls.Add(Row("Eject key", EnumCombo(
            [(EjectBehavior.Delete, "Delete"), (EjectBehavior.Nothing, "Nothing")],
            () => S.Keyboard.Eject, v => S.Keyboard.Eject = v, 150)));
        flow.Controls.Add(fnStatus);

        flow.Controls.Add(Heading("Mac shortcuts"));
        flow.Controls.Add(Check("Command + Tab switches apps", () => S.Keyboard.ShortcutAppSwitcher, v => S.Keyboard.ShortcutAppSwitcher = v));
        flow.Controls.Add(Check("Command + Q closes the window (Alt + F4)", () => S.Keyboard.ShortcutQuit, v => S.Keyboard.ShortcutQuit = v));
        flow.Controls.Add(Check("Command + Space opens Search", () => S.Keyboard.ShortcutSearch, v => S.Keyboard.ShortcutSearch = v));
        flow.Controls.Add(Check("Command + Shift + 3 / 4 / 5 takes a screenshot (Snipping Tool)", () => S.Keyboard.ShortcutScreenshot, v => S.Keyboard.ShortcutScreenshot = v));
        flow.Controls.Add(Check("Command + arrows jump to line start / end and document top / bottom", () => S.Keyboard.ShortcutLineNavigation, v => S.Keyboard.ShortcutLineNavigation = v));
        flow.Controls.Add(Check("Option + arrows jump by word, Option + Backspace deletes a word", () => S.Keyboard.ShortcutWordNavigation, v => S.Keyboard.ShortcutWordNavigation = v));

        flow.Controls.Add(Heading("Other keyboards"));
        flow.Controls.Add(Check("Also apply these settings to non-Apple keyboards", () => S.Keyboard.ApplyToAllKeyboards, v => S.Keyboard.ApplyToAllKeyboards = v));
        page.Controls.Add(flow);
        return page;
    }

    private TabPage TrackpadPage()
    {
        var page = Page("Trackpad");
        var flow = Flow();
        flow.Controls.Add(Heading("Driver"));
        flow.Controls.Add(trackpadStatus);

        flow.Controls.Add(Heading("Gestures"));
        flow.Controls.Add(Note("Orchard sets Windows' own Precision Touchpad gestures. They need a Precision Touchpad driver for the trackpad."));
        presetBox.Items.AddRange(["Mac style", "Windows default", "Custom"]);
        presetBox.Width = 200;
        presetBox.SelectedIndexChanged += (_, _) =>
        {
            if (loading || presetBox.SelectedIndex == (int)GesturePreset.Custom)
            {
                return;
            }

            ShowGestures(GesturePresets.Get((GesturePreset)presetBox.SelectedIndex));
        };
        flow.Controls.Add(Row("Preset", presetBox));

        foreach (ComboBox c in new[] { threeSwipe, fourSwipe })
        {
            c.Items.AddRange(["Nothing", "Switch apps, Task View, show desktop", "Switch desktops, Task View, show desktop", "Change audio and volume"]);
            c.Width = 330;
        }

        foreach (ComboBox c in new[] { threeTap, fourTap })
        {
            c.Items.AddRange(["Nothing", "Open Search", "Open notification centre", "Play / pause", "Middle mouse button"]);
            c.Width = 330;
        }

        flow.Controls.Add(Row("Three-finger swipe", threeSwipe));
        flow.Controls.Add(Row("Three-finger tap", threeTap));
        flow.Controls.Add(Row("Four-finger swipe", fourSwipe));
        flow.Controls.Add(Row("Four-finger tap", fourTap));

        flow.Controls.Add(Heading("Scrolling and clicking"));
        AddTrackpadCheck(flow, "natural", "Natural scrolling (content moves with your fingers)");
        AddTrackpadCheck(flow, "scroll", "Two-finger scrolling");
        AddTrackpadCheck(flow, "zoom", "Pinch to zoom");
        AddTrackpadCheck(flow, "tap", "Tap to click");
        AddTrackpadCheck(flow, "twofinger", "Two-finger tap or click to right-click");
        AddTrackpadCheck(flow, "drag", "Tap twice and drag to select");
        AddTrackpadCheck(flow, "corner", "Press the lower-right corner to right-click");

        foreach (ComboBox c in new[] { threeSwipe, threeTap, fourSwipe, fourTap })
        {
            c.SelectedIndexChanged += (_, _) => UpdatePresetFromControls();
        }

        var apply = new Button { Text = "Apply", AutoSize = true };
        apply.Click += (_, _) => ApplyTrackpad();
        var windows = new LinkLabel { Text = "Open Windows touchpad settings", AutoSize = true, Margin = new Padding(12, 8, 3, 3) };
        windows.LinkClicked += (_, _) => OpenUri("ms-settings:devices-touchpad");
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.Add(apply);
        buttons.Controls.Add(windows);
        flow.Controls.Add(buttons);
        flow.Controls.Add(trackpadResult);
        page.Controls.Add(flow);
        return page;
    }

    private TabPage MousePage()
    {
        var page = Page("Mouse");
        var flow = Flow();
        flow.Controls.Add(Heading("Magic Mouse"));
        flow.Controls.Add(mouseStatus);
        flow.Controls.Add(Note("Windows uses Magic Mouse as a basic two-button mouse: clicking and pointing work, but touch scrolling and swipes need a driver. Driver support is being worked on; this page will gain settings when it lands."));
        page.Controls.Add(flow);
        return page;
    }

    private TabPage DiagnosticsPage(TabControl tabs)
    {
        var page = Page("Diagnostics");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(8) };
        var live = new CheckBox { Text = "Show live key and HID events", AutoSize = true };
        live.CheckedChanged += (_, _) => app.DiagnosticsEnabled = live.Checked;
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab != page && live.Checked)
            {
                live.Checked = false;
            }
        };
        var copy = new Button { Text = "Copy", AutoSize = true };
        copy.Click += (_, _) =>
        {
            if (log.TextLength > 0)
            {
                Clipboard.SetText(log.Text);
            }
        };
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => log.Clear();
        top.Controls.Add(live);
        top.Controls.Add(copy);
        top.Controls.Add(clear);
        top.Controls.Add(Note("Shows which device each key came from and the raw Apple HID reports, to help add support for new devices. Nothing here is saved or sent anywhere; it stops when you leave this tab."));
        page.Controls.Add(log);
        page.Controls.Add(top);
        return page;
    }

    private static TabPage AboutPage()
    {
        var page = Page("About");
        var flow = Flow();
        string version = typeof(SettingsForm).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        flow.Controls.Add(Heading("Orchard " + version));
        flow.Controls.Add(Note("Free, open-source support for Apple Magic Keyboard, Magic Trackpad and Magic Mouse on Windows 10 and 11. MIT licence."));
        flow.Controls.Add(Note("Orchard is an independent project. It is not affiliated with, endorsed by or sponsored by Apple Inc. or by the makers of Magic Utilities. Apple, Magic Keyboard, Magic Trackpad and Magic Mouse are trademarks of Apple Inc."));
        flow.Controls.Add(Note("No telemetry and no network access. Settings are stored in " + SettingsStore.DefaultPath + "."));
        var link = new LinkLabel { Text = "github.com/jiaweing/orchard", AutoSize = true };
        link.LinkClicked += (_, _) => OpenUri("https://github.com/jiaweing/orchard");
        flow.Controls.Add(link);
        page.Controls.Add(flow);
        return page;
    }

    // ---------- Trackpad ----------
    private void AddTrackpadCheck(FlowLayoutPanel flow, string key, string text)
    {
        var box = new CheckBox { Text = text, AutoSize = true };
        box.CheckedChanged += (_, _) => UpdatePresetFromControls();
        trackpadChecks[key] = box;
        flow.Controls.Add(box);
    }

    private void LoadTrackpad()
    {
        TouchpadGestureConfig current;
        try
        {
            current = Touchpad.Read();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            current = S.Trackpad.Gestures;
        }

        ShowGestures(current);
    }

    private void ShowGestures(TouchpadGestureConfig c)
    {
        loading = true;
        threeSwipe.SelectedIndex = (int)c.ThreeFingerSwipe;
        threeTap.SelectedIndex = (int)c.ThreeFingerTap;
        fourSwipe.SelectedIndex = (int)c.FourFingerSwipe;
        fourTap.SelectedIndex = (int)c.FourFingerTap;
        trackpadChecks["natural"].Checked = c.NaturalScrolling;
        trackpadChecks["scroll"].Checked = c.TwoFingerScroll;
        trackpadChecks["zoom"].Checked = c.PinchToZoom;
        trackpadChecks["tap"].Checked = c.TapToClick;
        trackpadChecks["twofinger"].Checked = c.TwoFingerRightClick;
        trackpadChecks["drag"].Checked = c.TapAndDrag;
        trackpadChecks["corner"].Checked = c.RightClickZone;
        presetBox.SelectedIndex = (int)GesturePresets.Detect(c);
        loading = false;
    }

    private TouchpadGestureConfig GesturesFromControls() => new()
    {
        ThreeFingerSwipe = (SwipeGesture)Math.Max(0, threeSwipe.SelectedIndex),
        ThreeFingerTap = (TapGesture)Math.Max(0, threeTap.SelectedIndex),
        FourFingerSwipe = (SwipeGesture)Math.Max(0, fourSwipe.SelectedIndex),
        FourFingerTap = (TapGesture)Math.Max(0, fourTap.SelectedIndex),
        NaturalScrolling = trackpadChecks["natural"].Checked,
        TwoFingerScroll = trackpadChecks["scroll"].Checked,
        PinchToZoom = trackpadChecks["zoom"].Checked,
        TapToClick = trackpadChecks["tap"].Checked,
        TwoFingerRightClick = trackpadChecks["twofinger"].Checked,
        TapAndDrag = trackpadChecks["drag"].Checked,
        RightClickZone = trackpadChecks["corner"].Checked,
    };

    private void UpdatePresetFromControls()
    {
        if (loading)
        {
            return;
        }

        loading = true;
        presetBox.SelectedIndex = (int)GesturePresets.Detect(GesturesFromControls());
        loading = false;
    }

    private void ApplyTrackpad()
    {
        TouchpadGestureConfig config = GesturesFromControls();
        try
        {
            trackpadResult.Text = Touchpad.Apply(config);
            S.Trackpad.Gestures = config;
            S.Trackpad.Preset = GesturePresets.Detect(config);
            app.SaveSettings();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            trackpadResult.Text = "Could not write touchpad settings: " + ex.Message;
        }
    }

    // ---------- Devices ----------
    private void OnDevicesUpdated()
    {
        deviceList.BeginUpdate();
        deviceList.Items.Clear();
        foreach (AppleDevice d in app.Devices)
        {
            string status = d.Kind switch
            {
                AppleDeviceKind.Keyboard => S.Paused || !S.Keyboard.Enabled ? "Remapping off" : app.HookInstalled ? "Remapping active" : "Keyboard hook failed",
                AppleDeviceKind.Trackpad => d.HasPrecisionTouchpad ? "Precision Touchpad" : "Basic mouse (no driver)",
                AppleDeviceKind.Mouse => "Basic mouse",
                _ => string.Empty,
            };
            deviceList.Items.Add(new ListViewItem([d.Name, d.Kind.ToString(), d.TransportText, d.Battery is { } b ? $"{b.Percent}%{(b.Charging == true ? " ⚡" : string.Empty)}" : "—", status]));
        }

        if (app.Devices.Count == 0)
        {
            deviceList.Items.Add(new ListViewItem(["No Apple keyboard, trackpad or mouse found", string.Empty, string.Empty, string.Empty, string.Empty]));
        }

        deviceList.EndUpdate();

        var trackpads = app.Devices.Where(d => d.Kind == AppleDeviceKind.Trackpad).Select(d => new TrackpadProbe(d.Name, d.HasPrecisionTouchpad)).ToList();
        bool windowsPtp = false;
        try
        {
            windowsPtp = Touchpad.WindowsHasPrecisionTouchpad();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Leave as false.
        }

        trackpadStatus.Text = TrackpadStatus.Describe(TrackpadStatus.Evaluate(trackpads), windowsPtp);

        var mice = app.Devices.Where(d => d.Kind == AppleDeviceKind.Mouse).ToList();
        mouseStatus.Text = mice.Count == 0
            ? "No Magic Mouse found."
            : string.Join(Environment.NewLine, mice.Select(m => $"{m.Name} connected over {m.TransportText}" + (m.Battery is { } b ? $", battery {b.Percent}%" : string.Empty) + "."));

        bool appleKeyboard = app.Devices.Any(d => d.Kind == AppleDeviceKind.Keyboard);
        fnStatus.Text = app.FnSeen
            ? "Fn key detected from your keyboard's HID report."
            : appleKeyboard
                ? "Windows does not pass the Magic Keyboard's Fn key to apps, so Fn shortcuts need a stand-in key above (the aluminium Apple Wireless Keyboard does report Fn)."
                : "Fn status appears here when an Apple keyboard is connected.";
    }

    // ---------- Helpers ----------
    private void Changed(Action apply)
    {
        if (loading)
        {
            return;
        }

        apply();
        app.SaveSettings();
    }

    private CheckBox Check(string text, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Text = text, AutoSize = true, MaximumSize = new Size(680, 0) };
        refreshers.Add(() => box.Checked = get());
        box.CheckedChanged += (_, _) => Changed(() => set(box.Checked));
        return box;
    }

    private ComboBox EnumCombo<T>(IReadOnlyList<(T Value, string Text)> items, Func<T> get, Action<T> set, int width)
        where T : struct, Enum
    {
        ComboBox box = Combo();
        box.Width = width;
        foreach ((T _, string text) in items)
        {
            box.Items.Add(text);
        }

        refreshers.Add(() =>
        {
            T current = get();
            box.SelectedIndex = Math.Max(0, items.ToList().FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current)));
        });
        box.SelectedIndexChanged += (_, _) => Changed(() => set(items[Math.Max(0, box.SelectedIndex)].Value));
        return box;
    }

    private static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList };

    private static TabPage Page(string text) => new(text) { Padding = new Padding(8), UseVisualStyleBackColor = true };

    private static FlowLayoutPanel Flow() => new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(8),
    };

    private static Label Heading(string text) => new()
    {
        Text = text,
        AutoSize = true,
        UseMnemonic = false,
        Font = new Font(SystemFonts.MessageBoxFont ?? Control.DefaultFont, FontStyle.Bold),
        Margin = new Padding(0, 12, 0, 4),
    };

    private static Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(680, 0),
        ForeColor = SystemColors.GrayText,
        UseMnemonic = false,
        Margin = new Padding(0, 2, 0, 6),
    };

    private static FlowLayoutPanel Row(string label, Control control)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        row.Controls.Add(new Label { Text = label, AutoSize = false, Width = 150, TextAlign = ContentAlignment.MiddleLeft, Height = control.Height });
        row.Controls.Add(control);
        return row;
    }

    private static void OpenUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing registered for the URI.
        }
    }
}
