using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Core.Settings;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;

namespace Orchard.UI;

/// <summary>The seven pages of the settings window, one builder each.</summary>
internal sealed partial class SettingsWindow
{
    private FrameworkElement DevicesPage()
    {
        Button refresh = Btn("Refresh", "Btn");
        refresh.Click += (_, _) =>
        {
            app.Rescan();
            app.RefreshInputDevices();
        };
        refresh.HorizontalAlignment = HorizontalAlignment.Right;
        refresh.VerticalAlignment = VerticalAlignment.Top;
        refresh.Margin = new Thickness(0, 16, 0, 0);
        var header = new Grid();
        header.Children.Add(Section("Apple devices"));
        header.Children.Add(refresh);

        var threshold = new Slider { Style = St("Slider"), Minimum = 1, Maximum = 50, Width = 170, SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true, TickFrequency = 1 };
        TextBlock thresholdText = Text(string.Empty, "Body");
        thresholdText.Width = 40;
        thresholdText.TextAlignment = TextAlignment.Right;
        thresholdText.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(thresholdText, FontNumeralAlignment.Tabular);
        refreshers.Add(() =>
        {
            threshold.Value = S.Battery.LowBatteryPercent;
            thresholdText.Text = S.Battery.LowBatteryPercent + "%";
        });
        threshold.ValueChanged += (_, _) =>
        {
            thresholdText.Text = (int)threshold.Value + "%";
            Changed(() => S.Battery.LowBatteryPercent = (int)threshold.Value);
        };
        AutomationProperties.SetName(threshold, "Low battery level");
        var thresholdControl = new StackPanel { Orientation = Orientation.Horizontal };
        thresholdControl.Children.Add(threshold);
        thresholdControl.Children.Add(thresholdText);

        return Page("Devices", "Apple keyboards, trackpads and mice connected to this PC.",
            header,
            CardAround(deviceList),
            Note("Pair it in Windows Settings > Bluetooth & devices, or plug it in."),
            Section("Battery"),
            Card(
                Check("Notify me when a device battery is low", null, () => S.Battery.LowBatteryNotification, v => S.Battery.LowBatteryNotification = v),
                Row("Low battery level", null, thresholdControl)));
    }

    /// <summary>Orchard itself: pause, how it starts, and how the window looks.</summary>
    private FrameworkElement GeneralPage()
    {
        List<UIElement> content =
        [
            Spacer(22),
            Card(Check("Pause Orchard", "All keys behave as without Orchard.", () => S.Paused, v =>
            {
                S.Paused = v;

                // After the save: the Keyboard tab's paused notice and the keyboard's status follow.
                Dispatcher.BeginInvoke(() =>
                {
                    RefreshFromSettings();
                    OnDevicesUpdated();
                });
            })),
            Section("Startup"),
            Card(StartRows()),
        ];

        // Mica needs Windows 11 22H2 or later; older Windows has nothing to switch, so the row is left out there.
        if (Theme.MicaSupported)
        {
            content.Add(Section("Appearance"));
            content.Add(Card(Check("Mica background", "Lets your wallpaper tint the window.", () => S.Mica, v =>
            {
                S.Mica = v;
                Theme.MicaEnabled = v;
            })));
        }

        content.Add(Section("Help"));
        content.Add(HelpCard());
        return Page("General", "How Orchard starts and looks, and how to report a problem.", [.. content]);
    }

    /// <summary>Report a problem (a copied report and a new GitHub issue to paste it into) and the log file to attach to it.</summary>
    private Border HelpCard()
    {
        Button report = Btn("Copy and open GitHub", "Btn");
        report.Click += (_, _) =>
        {
            if (!Platform.ProblemReport.CopyAndOpen(app.Devices.Select(d => $"{d.Name} ({d.TransportText}, {d.ProductId:X4})")))
            {
                Dialog.Inform(this, "Orchard", "Another app is using the clipboard. Try again in a moment.");
            }
        };
        Button showLog = Btn("Show in folder", "Btn");
        showLog.Click += (_, _) => Platform.ProblemReport.ShowLogFile();
        return Card(
            Row("Report a problem", "Copies your Orchard and Windows versions, devices and recent log, then opens a new GitHub issue to paste them into. Nothing leaves this PC until you submit it.", report),
            Row("Log file", "Errors Orchard caught and what it did just before. No key presses.", showLog));
    }

    /// <summary>"Start Orchard when I sign in" and "Also work in admin windows" (the elevated logon task replaces the Run key).</summary>
    private StackPanel StartRows()
    {
        ToggleButton start = Switch();
        ToggleButton admin = Switch();
        refreshers.Add(() =>
        {
            start.IsChecked = S.StartWithWindows || S.StartAsAdmin;
            start.IsEnabled = !S.StartAsAdmin;
            admin.IsChecked = S.StartAsAdmin;
        });

        void OnStart(object sender, RoutedEventArgs e) => Changed(() =>
        {
            S.StartWithWindows = start.IsChecked == true;
            if (app.TrySetAutoStart(S.StartWithWindows) is { } error)
            {
                Dialog.Inform(this, "Orchard", "Could not change autostart: " + error);
            }
        });
        start.Checked += OnStart;
        start.Unchecked += OnStart;

        async void OnAdmin(object sender, RoutedEventArgs e)
        {
            if (!loading)
            {
                await SetStartAsAdminAsync(admin);
            }
        }

        admin.Checked += OnAdmin;
        admin.Unchecked += OnAdmin;

        var rows = new StackPanel();
        rows.Children.Add(SwitchRow("Start Orchard when I sign in", null, start));
        rows.Children.Add(SwitchRow("Also work in admin windows", "Starts Orchard as administrator when you sign in, so keys also remap in apps run as administrator. Windows asks for permission when you change this.", admin));
        return rows;
    }

    private FrameworkElement KeyboardPage()
    {
        installGlobe.Click += async (_, _) => await InstallGlobeAsync();
        removeGlobe.Click += async (_, _) => await RemoveGlobeAsync();
        foreach ((FnKeyMapping _, string text) in KeyboardDriverControl.MappingChoices)
        {
            globeMapping.Items.Add(text);
        }

        globeMapping.SelectionChanged += async (_, _) =>
        {
            if (!loading)
            {
                await SetGlobeMappingAsync();
            }
        };

        var globe = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        globe.Children.Add(globeStatus);
        globe.Children.Add(WithMargin(Text("A small driver for the Magic Keyboard with USB-C (2024), over its cable or Bluetooth, so the globe key reaches Windows.", "Hint"), new Thickness(0, 2, 0, 0)));
        globe.Children.Add(WithMargin(Buttons(installGlobe, removeGlobe), new Thickness(0, 14, 0, 0)));
        globe.Children.Add(WithMargin(globeResult, new Thickness(0, 10, 0, 0)));
        globeResult.Visibility = Visibility.Collapsed;

        return KeyboardPageContent(globe);
    }

    private FrameworkElement KeyboardPageContent(FrameworkElement globe) => Page(
        "Keyboard",
        "Make an Apple keyboard behave on Windows the way it does on a Mac.",
        PausedNotice(),
        Spacer(22),
        Card(Check("Use Orchard for Apple keyboards", null, () => S.Keyboard.Enabled, v => S.Keyboard.Enabled = v)),

        Section("Modifier keys"),
        Card(Row("Layout", null, EnumSelect(
            [(ModifierLayout.SwapCommandControl, "Mac: Command = Ctrl, Control = Windows key"),
             (ModifierLayout.Native, "As Windows sees it: Command = Windows key"),
             (ModifierLayout.SwapCommandOption, "Windows positions: Command = Alt, Option = Windows key")],
            () => S.Keyboard.ModifierLayout, v => { S.Keyboard.ModifierLayout = v; _ = SetDriverModifierLayoutAsync(v); }, 420))),
        Note("Applies to Apple keyboards while Orchard runs. With the globe key driver, the driver swaps the keys, so it works in every app, even when paused. Changing the layout then needs admin permission."),

        Section("Globe key"),
        Card(globe, Row("Globe key acts as", "Fn layer sends F24, which Orchard turns into Fn.", globeMapping)),
        Note("Installing asks for administrator permission and sets up the cable and Bluetooth in one go. Follow the PowerShell window: press globe on its own when it asks (within 90 seconds), then plug in or unplug the cable for the other connection and press globe again. A step that is not confirmed undoes itself, and it is undone at once if Ctrl stays held."),

        Section("Top row and Fn"),
        Card(
            Check("Use F1, F2, etc. as standard function keys", "Hold Fn for brightness, media and volume.", () => S.Keyboard.UseStandardFunctionKeys, v => S.Keyboard.UseStandardFunctionKeys = v),
            Row("Top-row symbols", null, EnumSelect(
                [(TopRowLayout.Auto, "Detect from keyboard model"),
                 (TopRowLayout.Classic, "Mission Control, Launchpad (2015 and older)"),
                 (TopRowLayout.Modern, "Mission Control, Spotlight, Dictation, Do Not Disturb (2021+)")],
                () => S.Keyboard.TopRow, v => S.Keyboard.TopRow = v, 430)),
            Check("Fn + Backspace = Delete, Fn + arrows = Home / End / Page Up / Page Down", null, () => S.Keyboard.FnNavigation, v => S.Keyboard.FnNavigation = v),
            Row("Key that acts as Fn", null, EnumSelect(
                [(FnSubstitute.None, "Only the Fn key (when Windows reports it)"),
                 (FnSubstitute.RightOption, "Right Option"),
                 (FnSubstitute.RightCommand, "Right Command")],
                () => S.Keyboard.FnSubstitute, v => S.Keyboard.FnSubstitute = v, 320)),
            Check("Treat F24 from an Apple keyboard as Fn", "For a patched descriptor or driver.", () => S.Keyboard.TreatF24AsFn, v => S.Keyboard.TreatF24AsFn = v),
            Row("Eject key", null, EnumSelect(
                [(EjectBehavior.Delete, "Delete"), (EjectBehavior.Nothing, "Nothing")],
                () => S.Keyboard.Eject, v => S.Keyboard.Eject = v, 150)),
            Row("Lock key", "Top right on newer keyboards. Delete is forward delete, not Backspace. On the Magic Keyboard with USB-C the globe key driver sends it, so changing it there asks for administrator permission.", EnumSelect(
                [(LockKeyBehavior.Delete, "Delete"), (LockKeyBehavior.Nothing, "Nothing")],
                () => S.Keyboard.LockKey, v => { S.Keyboard.LockKey = v; _ = SetDriverLockAsync(v); }, 150))),
        WithMargin(fnStatus, new Thickness(4, 10, 4, 0)),

        Section("Mac shortcuts"),
        Card(
            Check("Command + Tab switches apps", null, () => S.Keyboard.ShortcutAppSwitcher, v => S.Keyboard.ShortcutAppSwitcher = v),
            Check("Command + Q closes the window", "Sends Alt + F4.", () => S.Keyboard.ShortcutQuit, v => S.Keyboard.ShortcutQuit = v),
            Check("Command + Space opens Search", null, () => S.Keyboard.ShortcutSearch, v => S.Keyboard.ShortcutSearch = v),
            Check("Command + Shift + 3 / 4 / 5 takes a screenshot", "Opens Snipping Tool.", () => S.Keyboard.ShortcutScreenshot, v => S.Keyboard.ShortcutScreenshot = v),
            Check("Command + arrows jump to line start / end and document top / bottom", null, () => S.Keyboard.ShortcutLineNavigation, v => S.Keyboard.ShortcutLineNavigation = v),
            Check("Option + arrows jump by word, Option + Backspace deletes a word", null, () => S.Keyboard.ShortcutWordNavigation, v => S.Keyboard.ShortcutWordNavigation = v)),

        Section("Other keyboards"),
        Card(Check("Also apply these settings to non-Apple keyboards", null, () => S.Keyboard.ApplyToAllKeyboards, v => S.Keyboard.ApplyToAllKeyboards = v)));

    /// <summary>
    /// "Orchard is paused" at the top of the Keyboard tab, with a Resume button. While paused every key behaves as
    /// without Orchard, so the layout and shortcuts below do nothing; this says so where people set them.
    /// </summary>
    private Border PausedNotice()
    {
        TextBlock title = Text("Orchard is paused", "Body");
        title.FontWeight = FontWeights.SemiBold;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(Text("Every key works as without Orchard, so the settings on this tab do nothing until you resume.", "Hint"));

        Button resume = Btn("Resume Orchard", "BtnPrimary");
        resume.VerticalAlignment = VerticalAlignment.Center;
        resume.Margin = new Thickness(20, 0, 0, 0);
        resume.Click += (_, _) =>
        {
            Changed(() => S.Paused = false);
            RefreshFromSettings();
            OnDevicesUpdated();
        };
        Grid.SetColumn(resume, 1);

        var grid = new Grid { Margin = new Thickness(20, 10, 20, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);
        grid.Children.Add(resume);

        Border notice = CardAround(grid);
        notice.Margin = new Thickness(0, 22, 0, 0);
        AutomationProperties.SetName(notice, "Orchard is paused");
        refreshers.Add(() => notice.Visibility = S.Paused ? Visibility.Visible : Visibility.Collapsed);
        return notice;
    }

    private FrameworkElement TrackpadPage()
    {
        // Driver
        installDriver.Click += async (_, _) => await InstallDriverAsync();
        removeDriver.Click += async (_, _) => await RemoveDriverAsync();
        TextBlock credit = Text(string.Empty, "Hint");
        credit.Inlines.Add(new Run("Driver: "));
        credit.Inlines.Add(Link("MagicTrackpad2ForWindows", "https://github.com/vitoplantamura/MagicTrackpad2ForWindows"));
        credit.Inlines.Add(new Run(" by Vito Plantamura and Bingxing Wang (GPL-2.0), downloaded from its official GitHub release, not bundled with Orchard."));
        var driver = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        driver.Children.Add(trackpadStatus);
        driver.Children.Add(WithMargin(driverStatus, new Thickness(0, 2, 0, 0)));
        driver.Children.Add(WithMargin(Buttons(installDriver, removeDriver), new Thickness(0, 14, 0, 0)));
        driver.Children.Add(WithMargin(driverResult, new Thickness(0, 10, 0, 0)));
        driver.Children.Add(WithMargin(credit, new Thickness(0, 4, 0, 0)));

        // Driver settings (the driver's own, saved through the elevated helper)
        foreach (string item in new[] { "Off (also disables the force-touch button)", "Light", "Medium", "Firm (driver default)", "Maximum (very loud)" })
        {
            hapticsBox.Items.Add(item);
        }

        driverSettingsPanel.Children.Add(Row("Click feedback", null, hapticsBox));
        foreach ((string key, string text, string? hint) in new (string, string, string?)[]
                 {
                     ("silent", "Silent clicking", "Keep the click feel, drop the sound."),
                     ("palm", "Palm rejection", null),
                     ("near", "Ignore fingers resting near the edge while another finger moves", null),
                     ("button", "Ignore a finger resting in the click area", null),
                     ("invert", "Invert pointer movement", null),
                     ("nonadmin", "Let Orchard read the trackpad battery without administrator rights", null),
                 })
        {
            ToggleButton toggle = Switch();
            driverChecks[key] = toggle;
            driverSettingsPanel.Children.Add(SwitchRow(text, hint, toggle));
        }

        Button save = Btn("Save driver settings…", "Btn");
        save.Click += async (_, _) => await SaveDriverSettingsAsync();
        var saveArea = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        saveArea.Children.Add(save);
        saveArea.Children.Add(WithMargin(
            Text("These settings belong to the driver and are stored for all users, so Windows asks for administrator permission when you save.", "Hint"),
            new Thickness(0, 10, 0, 0)));
        driverSettingsPanel.Children.Add(saveArea);

        // Gestures (Windows' own Precision Touchpad settings, written on Apply)
        foreach (string item in new[] { "Mac style", "Windows default", "Custom" })
        {
            presetBox.Items.Add(item);
        }

        presetBox.SelectionChanged += (_, _) =>
        {
            if (loading || presetBox.SelectedIndex == (int)GesturePreset.Custom)
            {
                return;
            }

            ShowGestures(GesturePresets.Get((GesturePreset)presetBox.SelectedIndex));
        };

        foreach (ComboBox c in new[] { threeSwipe, fourSwipe })
        {
            foreach (string item in new[] { "Nothing", "Switch apps, Task View, show desktop", "Switch desktops, Task View, show desktop", "Change audio and volume" })
            {
                c.Items.Add(item);
            }
        }

        foreach (ComboBox c in new[] { threeTap, fourTap })
        {
            foreach (string item in new[] { "Nothing", "Open Search", "Open notification centre", "Play / pause", "Middle mouse button" })
            {
                c.Items.Add(item);
            }
        }

        Border scrolling = Card(
            TrackpadCheck("natural", "Natural scrolling", "Content moves with your fingers."),
            TrackpadCheck("scroll", "Two-finger scrolling", null),
            TrackpadCheck("zoom", "Pinch to zoom", null),
            TrackpadCheck("tap", "Tap to click", null),
            TrackpadCheck("twofinger", "Two-finger tap or click to right-click", null),
            TrackpadCheck("drag", "Tap twice and drag to select", null),
            TrackpadCheck("corner", "Press the lower-right corner to right-click", null));

        foreach (ComboBox c in new[] { threeSwipe, threeTap, fourSwipe, fourTap })
        {
            c.SelectionChanged += (_, _) => UpdatePresetFromControls();
        }

        Button apply = Btn("Apply", "BtnPrimary");
        apply.Click += (_, _) => ApplyTrackpad();
        Button windows = Btn("Open Windows touchpad settings", "BtnGhost");
        windows.Click += (_, _) => OpenUri("ms-settings:devices-touchpad");

        return Page(
            "Trackpad",
            "Gestures, scrolling and clicking for a Magic Trackpad.",
            Section("Driver"),
            CardAround(driver),
            Section("Trackpad driver settings"),
            CardAround(driverSettingsPanel),
            Section("Gestures"),
            Card(
                Row("Preset", null, presetBox),
                Row("Three-finger swipe", null, threeSwipe),
                Row("Three-finger tap", null, threeTap),
                Row("Four-finger swipe", null, fourSwipe),
                Row("Four-finger tap", null, fourTap)),
            Note("Orchard sets Windows' own Precision Touchpad gestures. They need a Precision Touchpad driver for the trackpad."),
            Section("Scrolling and clicking"),
            scrolling,
            WithMargin(Buttons(apply, windows), new Thickness(0, 18, 0, 0)),
            WithMargin(trackpadResult, new Thickness(4, 10, 4, 0)));
    }

    private Grid TrackpadCheck(string key, string text, string? hint)
    {
        ToggleButton toggle = Switch();
        void OnChanged(object sender, RoutedEventArgs e) => UpdatePresetFromControls();
        toggle.Checked += OnChanged;
        toggle.Unchecked += OnChanged;
        trackpadChecks[key] = toggle;
        return SwitchRow(text, hint, toggle);
    }

    private FrameworkElement MousePage()
    {
        var status = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        status.Children.Add(mouseStatus);
        return Page(
            "Mouse",
            "What Orchard does for a Magic Mouse.",
            Section("Magic Mouse"),
            CardAround(status),
            Section("Supported"),
            Card(Paragraph("Pointer, left and right click, battery level.")),
            Section("Not supported"),
            Card(Paragraph("Scrolling, swipes and middle click.")));
    }

    private FrameworkElement DiagnosticsPage()
    {
        liveEvents = Switch();
        void OnLive(object sender, RoutedEventArgs e)
        {
            app.DiagnosticsEnabled = liveEvents.IsChecked == true;
            logPlaceholder.Text = liveEvents.IsChecked == true ? LogLiveHint : LogOffHint;
        }

        liveEvents.Checked += OnLive;
        liveEvents.Unchecked += OnLive;
        Button copy = Btn("Copy", "Btn");
        copy.Click += (_, _) => CopyLog();
        Button clear = Btn("Clear", "Btn");
        clear.Click += (_, _) => ClearLog();

        var grid = new Grid { Margin = new Thickness(28, 22, 20, 28), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        void Add(UIElement e, int row)
        {
            Grid.SetRow(e, row);
            grid.Children.Add(e);
        }

        Add(Text("Diagnostics", "H1"), 0);
        Add(Text("See which device each key came from and the raw Apple HID reports, to help add support for new devices.", "Desc"), 1);
        Add(WithMargin(Card(SwitchRow("Show live key and HID events", "Nothing here is saved or sent anywhere; it stops when you leave this tab.", liveEvents)), new Thickness(0, 22, 0, 0)), 2);
        Add(WithMargin(Buttons(copy, clear), new Thickness(0, 12, 0, 12)), 3);

        Typography.SetNumeralAlignment(log, FontNumeralAlignment.Tabular);
        AutomationProperties.SetName(log, "Events");
        logPlaceholder.Margin = new Thickness(18, 14, 18, 0);
        logPlaceholder.IsHitTestVisible = false;
        var logArea = new Grid { MinHeight = 120 };
        logArea.Children.Add(log);
        logArea.Children.Add(logPlaceholder);
        Add(logArea, 4);
        return grid;
    }

    private FrameworkElement AboutPage()
    {
        var mark = new ShapePath { Width = 44, Height = 44, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 16) };
        mark.SetResourceReference(ShapePath.DataProperty, "OrchardMark");
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Fg");

        var links = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        TextBlock website = Text(string.Empty, "Body");
        website.Inlines.Add(Link("orchard.jiaweing.com", "https://orchard.jiaweing.com"));
        TextBlock changelog = Text(string.Empty, "Body");
        changelog.Margin = new Thickness(0, 6, 0, 0);
        changelog.Inlines.Add(Link("What changed in each version", "https://github.com/jiaweing/orchard/blob/main/CHANGELOG.md"));
        TextBlock project = Text(string.Empty, "Body");
        project.Margin = new Thickness(0, 6, 0, 0);
        project.Inlines.Add(Link("github.com/jiaweing/orchard", "https://github.com/jiaweing/orchard"));
        TextBlock driverLink = Text(string.Empty, "Body");
        driverLink.Margin = new Thickness(0, 6, 0, 0);
        driverLink.Inlines.Add(Link("github.com/vitoplantamura/MagicTrackpad2ForWindows", "https://github.com/vitoplantamura/MagicTrackpad2ForWindows"));
        links.Children.Add(website);
        links.Children.Add(changelog);
        links.Children.Add(project);
        links.Children.Add(driverLink);

        var stack = new StackPanel { Margin = new Thickness(28, 22, 20, 28) };
        stack.Children.Add(mark);
        stack.Children.Add(Text("Orchard " + Version, "H1"));
        stack.Children.Add(Text("Free, open-source support for Apple Magic Keyboard, Magic Trackpad and Magic Mouse on Windows 10 and 11. MIT licence.", "Desc"));
        stack.Children.Add(Section("Updates"));
        stack.Children.Add(UpdatesCard());
        stack.Children.Add(Section("Independent project"));
        stack.Children.Add(Card(Paragraph("Not affiliated with Apple Inc. Apple, Magic Keyboard, Magic Trackpad and Magic Mouse are trademarks of Apple Inc.")));
        stack.Children.Add(Section("Privacy"));
        stack.Children.Add(Card(Paragraph("No telemetry, no account. Orchard only goes online to check GitHub for updates and to download the trackpad driver when you install it. Settings are in " + app.SettingsPathText + ".")));
        stack.Children.Add(Section("Trackpad driver"));
        stack.Children.Add(Card(Paragraph("MagicTrackpad2ForWindows by Vito Plantamura and Bingxing Wang (GPL-2.0, based on imbushuo's mac-precision-touchpad). Downloaded from its official release when you install it, and checked before use.")));
        stack.Children.Add(Section("Links"));
        stack.Children.Add(CardAround(links));

        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.0001, GridUnitType.Star) });
        column.Children.Add(stack);
        return new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>
    /// "Check for updates automatically", what the updater is doing, and Check now / Restart to update. Each button shows
    /// only when it can do something: Check now needs an installed copy, Restart to update a downloaded update.
    /// </summary>
    private Border UpdatesCard()
    {
        TextBlock status = Text(string.Empty, "Hint");
        status.TextWrapping = TextWrapping.Wrap;
        Button checkNow = Btn("Check now", "Btn");
        checkNow.Click += (_, _) => app.CheckForUpdatesNow();
        Button restart = Btn("Restart to update", "BtnPrimary");
        restart.Click += (_, _) => app.RestartToUpdate();

        StackPanel buttons = Buttons(restart, checkNow);
        void Show()
        {
            status.Text = app.UpdateStatus;
            checkNow.Visibility = app.CanUpdate && !app.UpdateReady ? Visibility.Visible : Visibility.Collapsed;
            checkNow.IsEnabled = !app.UpdateBusy;
            restart.Visibility = app.UpdateReady ? Visibility.Visible : Visibility.Collapsed;
            buttons.Visibility = checkNow.Visibility == Visibility.Visible || app.UpdateReady ? Visibility.Visible : Visibility.Collapsed;
        }

        app.UpdateChanged += Show;
        Closed += (_, _) => app.UpdateChanged -= Show;
        refreshers.Add(Show);

        var panel = new StackPanel { Margin = new Thickness(20, 6, 20, 10) };
        panel.Children.Add(status);
        panel.Children.Add(WithMargin(buttons, new Thickness(0, 10, 0, 0)));
        return Card(
            Check(
                "Check for updates automatically",
                "Installs new releases from GitHub while you are away, then restarts. Drivers are not updated this way.",
                () => S.CheckForUpdates,
                v => S.CheckForUpdates = v),
            panel);
    }
}
