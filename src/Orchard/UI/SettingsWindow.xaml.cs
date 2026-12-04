using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Core.Settings;
using Orchard.Platform;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// The settings window. Keyboard and general changes save immediately; trackpad gestures apply on "Apply";
/// trackpad driver settings go through the elevated helper on "Save driver settings".
/// The pages are built in SettingsWindow.Pages.cs; the look is in Theme.xaml.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private const int MaxLogLines = 500;

    // Line icons, drawn in a 24 x 24 box.
    private const string IconDevices = "M5 4h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1z M15 4h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1z M5 14h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1z M15 14h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1z";
    private const string IconKeyboard = "M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-8a2 2 0 0 1 2 -2z M6.5 10h0.01 M10.2 10h0.01 M13.8 10h0.01 M17.5 10h0.01 M8 14h8";
    private const string IconTrackpad = "M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-12a2 2 0 0 1 2 -2z M3 15h18 M12 15v5";
    private const string IconMouse = "M12 2a6 6 0 0 1 6 6v8a6 6 0 0 1 -12 0v-8a6 6 0 0 1 6 -6z M12 6v4";
    private const string IconDiagnostics = "M3 12h4l3 -8l4 16l3 -8h4";
    private const string IconAbout = "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0 -18z M12 11v5 M12 8h0.01";

    private readonly ISettingsHost app;
    private readonly List<Action> refreshers = [];
    private readonly List<FrameworkElement> pages = [];
    private readonly StackPanel deviceList = new();
    private readonly TextBlock trackpadStatus = Text(string.Empty, "Body");
    private readonly TextBlock trackpadResult = Text(string.Empty, "Hint");
    private readonly TextBlock mouseStatus = Text(string.Empty, "Body");
    private readonly TextBlock driverStatus = Text(string.Empty, "Body");
    private readonly TextBlock driverResult = Text(string.Empty, "Hint");
    private readonly TextBlock fnStatus = Text(string.Empty, "Hint");
    private readonly Button installDriver = Btn("Install trackpad driver…", "BtnPrimary");
    private readonly Button removeDriver = Btn("Remove trackpad driver…", "Btn");
    private readonly StackPanel driverSettingsPanel = new();
    private readonly ComboBox hapticsBox = Select(300);
    private readonly Dictionary<string, ToggleButton> driverChecks = [];
    private readonly TextBox log = new() { Style = St("Log") };
    private readonly TextBlock logPlaceholder = Text("Turn on live events to see keys and HID reports here.", "Hint");
    private readonly ComboBox presetBox = Select(200);
    private readonly ComboBox threeSwipe = Select(330);
    private readonly ComboBox threeTap = Select(330);
    private readonly ComboBox fourSwipe = Select(330);
    private readonly ComboBox fourTap = Select(330);
    private readonly Dictionary<string, ToggleButton> trackpadChecks = [];
    private ToggleButton? liveEvents;
    private TrackpadDriverSettings loadedDriverSettings = new();
    private int logLineCount;
    private bool loading;

    public SettingsWindow(ISettingsHost app)
    {
        this.app = app;
        Theme.EnsureLoaded();
        InitializeComponent();
        Icon = LoadIcon();
        VersionText.Text = "Version " + Version;

        AddPage("Devices", IconDevices, DevicesPage());
        AddPage("Keyboard", IconKeyboard, KeyboardPage());
        AddPage("Trackpad", IconTrackpad, TrackpadPage());
        AddPage("Mouse", IconMouse, MousePage());
        AddPage("Diagnostics", IconDiagnostics, DiagnosticsPage());
        AddPage("About", IconAbout, AboutPage());
        Nav.SelectionChanged += (_, _) => ShowSelectedPage();
        Nav.SelectedIndex = 0;

        // Orchard runs a WinForms message loop (tray icon): let this WPF window get its keyboard input from it.
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        SourceInitialized += (_, _) =>
        {
            Theme.ApplyTitleBar(this);
            Theme.HideCaptionText(this);
        };
        Theme.Changed += OnThemeChanged;
        app.DevicesUpdated += OnDevicesUpdated;
        Closed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            app.DevicesUpdated -= OnDevicesUpdated;
        };

        RefreshFromSettings();
        OnDevicesUpdated();
        LoadTrackpad();
        LoadDriverState();
    }

    private static string Version => typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    private OrchardSettings S => app.Settings;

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
        if (logLineCount > MaxLogLines)
        {
            string[] lines = log.Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            log.Text = string.Join(Environment.NewLine, lines[^Math.Min(lines.Length, MaxLogLines / 2)..]) + Environment.NewLine;
            logLineCount = MaxLogLines / 2;
        }

        log.AppendText(line + Environment.NewLine);
        logLineCount++;
        log.ScrollToEnd();
        logPlaceholder.Visibility = Visibility.Collapsed;
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    /// <summary>UI preview only: draw everything larger, as Windows does at a higher display scale.</summary>
    public void SetPreviewScale(double scale)
    {
        Root.LayoutTransform = new ScaleTransform(scale, scale);
        Width *= scale;
        Height *= scale;
        MinWidth *= scale;
        MinHeight *= scale;
    }

    /// <summary>
    /// UI preview only: save every page as a PNG (devices.png, keyboard.png, ...) in <paramref name="folder"/>.
    /// Draws the window's content directly, so it works with the screen off or locked. The title bar is not included.
    /// </summary>
    public void SavePages(string folder, double scale)
    {
        Directory.CreateDirectory(folder);
        for (int i = 0; i < pages.Count; i++)
        {
            Nav.SelectedIndex = i;
            UpdateLayout();
            int w = (int)Math.Ceiling(Root.ActualWidth * scale);
            int h = (int)Math.Ceiling(Root.ActualHeight * scale);
            var image = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen())
            {
                dc.DrawRectangle(Background, null, new Rect(0, 0, Root.ActualWidth, Root.ActualHeight));
            }

            image.Render(back);
            image.Render(Root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            string name = ((AutomationProperties.GetName((ListBoxItem)Nav.Items[i]) is { Length: > 0 } n) ? n : "page" + i).ToLowerInvariant();
            using FileStream file = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(file);
        }

        Nav.SelectedIndex = 0;
    }

    private void OnThemeChanged() => Theme.ApplyTitleBar(this);

    // ---------- Navigation ----------
    private void AddPage(string name, string icon, FrameworkElement page)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(Icon24(icon, 18));
        content.Children.Add(new TextBlock { Text = name, Margin = new Thickness(11, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        var item = new ListBoxItem { Content = content };
        AutomationProperties.SetName(item, name);
        Nav.Items.Add(item);

        page.Visibility = Visibility.Collapsed;
        pages.Add(page);
        Pages.Children.Add(page);
    }

    private void ShowSelectedPage()
    {
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        }

        // Live events stop when you leave the Diagnostics page.
        if (liveEvents is { IsChecked: true } && Nav.SelectedIndex != 4)
        {
            liveEvents.IsChecked = false;
        }
    }

    // ---------- Building blocks ----------
    private static Style St(string key)
    {
        Theme.EnsureLoaded();
        return (Style)WpfApplication.Current.FindResource(key);
    }

    private static TextBlock Text(string text, string style)
    {
        Theme.EnsureLoaded();
        return new TextBlock { Text = text, Style = St(style) };
    }

    private static Button Btn(string text, string style)
    {
        Theme.EnsureLoaded();
        return new Button { Content = text, Style = St(style) };
    }

    private static ComboBox Select(double width)
    {
        Theme.EnsureLoaded();
        return new ComboBox { Style = St("Select"), Width = width };
    }

    private static ToggleButton Switch() => new() { Style = St("Switch") };

    private static FrameworkElement Icon24(string data, double size)
    {
        var path = new ShapePath
        {
            Data = Geometry.Parse(data),
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A scrolling page: title, one line of description, then the content.</summary>
    private static FrameworkElement Page(string title, string description, params UIElement[] content)
    {
        var stack = new StackPanel { Margin = new Thickness(28, 22, 20, 28) };
        stack.Children.Add(Text(title, "H1"));
        stack.Children.Add(Text(description, "Desc"));
        foreach (UIElement e in content)
        {
            stack.Children.Add(e);
        }

        // The content column grows to 760 and then stays left, so rows do not stretch across a wide window.
        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.0001, GridUnitType.Star) });
        column.Children.Add(stack);
        return new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static TextBlock Section(string text) => Text(text, "Section");

    private static TextBlock Note(string text)
    {
        TextBlock t = Text(text, "Hint");
        t.Margin = new Thickness(4, 10, 4, 0);
        return t;
    }

    /// <summary>A group of rows on a soft fill. Rows are separated by spacing, never by lines.</summary>
    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (UIElement r in rows)
        {
            stack.Children.Add(r);
        }

        return CardAround(stack);
    }

    private static Border CardAround(UIElement child)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(0, 7, 0, 7), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        return card;
    }

    /// <summary>Label and optional hint on the left, the control on the right.</summary>
    private static Grid Row(string label, string? hint, FrameworkElement control)
    {
        var grid = new Grid { Margin = new Thickness(18, 8, 18, 8), MinHeight = 36 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(label, "Body"));
        if (hint is not null)
        {
            text.Children.Add(Text(hint, "Hint"));
        }

        control.Margin = new Thickness(20, 0, 0, 0);
        Grid.SetColumn(control, 1);
        AutomationProperties.SetName(control, label);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>A row with a switch. Clicking anywhere on the row flips it.</summary>
    private static Grid SwitchRow(string label, string? hint, ToggleButton toggle)
    {
        Grid row = Row(label, hint, toggle);
        row.Background = System.Windows.Media.Brushes.Transparent;
        row.Cursor = Cursors.Hand;
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (toggle.IsEnabled)
            {
                toggle.IsChecked = toggle.IsChecked != true;
            }
        };
        return row;
    }

    private Grid Check(string label, string? hint, Func<bool> get, Action<bool> set)
    {
        ToggleButton toggle = Switch();
        refreshers.Add(() => toggle.IsChecked = get());
        void OnChanged(object sender, RoutedEventArgs e) => Changed(() => set(toggle.IsChecked == true));
        toggle.Checked += OnChanged;
        toggle.Unchecked += OnChanged;
        return SwitchRow(label, hint, toggle);
    }

    private ComboBox EnumSelect<T>(IReadOnlyList<(T Value, string Text)> items, Func<T> get, Action<T> set, double width)
        where T : struct, Enum
    {
        ComboBox box = Select(width);
        foreach ((T _, string text) in items)
        {
            box.Items.Add(text);
        }

        refreshers.Add(() =>
        {
            T current = get();
            box.SelectedIndex = Math.Max(0, items.ToList().FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current)));
        });
        box.SelectionChanged += (_, _) => Changed(() => set(items[Math.Max(0, box.SelectedIndex)].Value));
        return box;
    }

    private static StackPanel Buttons(params UIElement[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (UIElement b in buttons)
        {
            if (panel.Children.Count > 0 && b is FrameworkElement f)
            {
                f.Margin = new Thickness(8, 0, 0, 0);
            }

            panel.Children.Add(b);
        }

        return panel;
    }

    private static Hyperlink Link(string text, string uri)
    {
        var link = new Hyperlink(new Run(text));
        link.Click += (_, _) => OpenUri(uri);
        return link;
    }

    private void Changed(Action apply)
    {
        if (loading)
        {
            return;
        }

        apply();
        app.SaveSettings();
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

    private static ImageSource? LoadIcon()
    {
        using Stream? s = typeof(SettingsWindow).Assembly.GetManifestResourceStream("Orchard.Assets.orchard.ico");
        return s is null ? null : BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private void CopyLog()
    {
        if (log.Text.Length == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(log.Text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another app holds the clipboard.
        }
    }

    private void ClearLog()
    {
        log.Clear();
        logLineCount = 0;
        logPlaceholder.Visibility = Visibility.Visible;
    }

    // ---------- Devices ----------
    private void OnDevicesUpdated()
    {
        deviceList.Children.Clear();
        foreach (AppleDevice d in app.Devices)
        {
            string status = d.Kind switch
            {
                AppleDeviceKind.Keyboard => S.Paused || !S.Keyboard.Enabled ? "Remapping off" : app.HookInstalled ? "Remapping active" : "Keyboard hook failed",
                AppleDeviceKind.Trackpad => d.HasPrecisionTouchpad ? "Precision Touchpad" : "Basic mouse (no driver)",
                AppleDeviceKind.Mouse => "Basic mouse",
                _ => string.Empty,
            };
            deviceList.Children.Add(DeviceRow(d, status));
        }

        if (app.Devices.Count == 0)
        {
            TextBlock empty = Text(app.HasScanned ? "No Apple keyboard, trackpad or mouse found" : "Looking for devices…", "Body");
            empty.Margin = new Thickness(18, 16, 18, 16);
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            deviceList.Children.Add(empty);
        }

        var trackpads = app.Devices.Where(d => d.Kind == AppleDeviceKind.Trackpad).Select(d => new TrackpadProbe(d.Name, d.HasPrecisionTouchpad)).ToList();
        bool windowsPtp = false;
        try
        {
            windowsPtp = app.WindowsHasPrecisionTouchpad();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Leave as false.
        }

        trackpadStatus.Text = TrackpadStatus.Describe(TrackpadStatus.Evaluate(trackpads), windowsPtp);

        var mice = app.Devices.Where(d => d.Kind == AppleDeviceKind.Mouse).ToList();
        mouseStatus.Text = mice.Count == 0
            ? app.HasScanned ? "No Magic Mouse found." : "Looking for devices…"
            : string.Join(Environment.NewLine, mice.Select(m => $"{m.Name} connected over {m.TransportText}" + (m.Battery is { } b ? $", battery {b.Percent}%" : string.Empty) + "."));

        bool appleKeyboard = app.Devices.Any(d => d.Kind == AppleDeviceKind.Keyboard);
        fnStatus.Text = app.FnSeen
            ? "Fn key detected from your keyboard's HID report."
            : appleKeyboard
                ? "Windows does not pass the Magic Keyboard's Fn key to apps, so Fn shortcuts need a stand-in key above (the aluminium Apple Wireless Keyboard does report Fn)."
                : "Fn status appears here when an Apple keyboard is connected.";
    }

    private Grid DeviceRow(AppleDevice d, string status)
    {
        var grid = new Grid { Margin = new Thickness(18, 9, 18, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string icon = d.Kind switch
        {
            AppleDeviceKind.Keyboard => IconKeyboard,
            AppleDeviceKind.Trackpad => IconTrackpad,
            AppleDeviceKind.Mouse => IconMouse,
            _ => IconDevices,
        };
        var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Child = Icon24(icon, 19) };
        tile.SetResourceReference(Border.BackgroundProperty, "Control");
        grid.Children.Add(tile);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        TextBlock name = Text(d.Name, "Body");
        name.FontWeight = FontWeights.SemiBold;
        text.Children.Add(name);
        text.Children.Add(Text($"{d.Kind}, {d.TransportText}", "Hint"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        TextBlock battery = Text(
            d.Battery is { } b ? $"{b.Percent}%{(b.Charging == true ? ", charging" : string.Empty)}" : "No battery reading",
            d.Battery is null ? "Hint" : "Body");
        battery.VerticalAlignment = VerticalAlignment.Center;
        battery.Margin = new Thickness(16, 0, 0, 0);
        Typography.SetNumeralAlignment(battery, FontNumeralAlignment.Tabular);
        if (d.Battery is { } reading && reading.Charging != true && reading.Percent <= S.Battery.LowBatteryPercent)
        {
            battery.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        }

        Grid.SetColumn(battery, 2);
        grid.Children.Add(battery);

        if (status.Length > 0)
        {
            TextBlock label = Text(status, "Hint");
            label.SetResourceReference(TextBlock.ForegroundProperty, status == "Keyboard hook failed" ? "Danger" : "Fg");
            var pill = new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = label };
            pill.SetResourceReference(Border.BackgroundProperty, "Control");
            Grid.SetColumn(pill, 3);
            grid.Children.Add(pill);
        }

        AutomationProperties.SetName(grid, d.Name);
        return grid;
    }

    // ---------- Trackpad gestures ----------
    private void LoadTrackpad()
    {
        TouchpadGestureConfig current;
        try
        {
            current = app.ReadGestures();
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
        trackpadChecks["natural"].IsChecked = c.NaturalScrolling;
        trackpadChecks["scroll"].IsChecked = c.TwoFingerScroll;
        trackpadChecks["zoom"].IsChecked = c.PinchToZoom;
        trackpadChecks["tap"].IsChecked = c.TapToClick;
        trackpadChecks["twofinger"].IsChecked = c.TwoFingerRightClick;
        trackpadChecks["drag"].IsChecked = c.TapAndDrag;
        trackpadChecks["corner"].IsChecked = c.RightClickZone;
        presetBox.SelectedIndex = (int)GesturePresets.Detect(c);
        loading = false;
    }

    private TouchpadGestureConfig GesturesFromControls() => new()
    {
        ThreeFingerSwipe = (SwipeGesture)Math.Max(0, threeSwipe.SelectedIndex),
        ThreeFingerTap = (TapGesture)Math.Max(0, threeTap.SelectedIndex),
        FourFingerSwipe = (SwipeGesture)Math.Max(0, fourSwipe.SelectedIndex),
        FourFingerTap = (TapGesture)Math.Max(0, fourTap.SelectedIndex),
        NaturalScrolling = trackpadChecks["natural"].IsChecked == true,
        TwoFingerScroll = trackpadChecks["scroll"].IsChecked == true,
        PinchToZoom = trackpadChecks["zoom"].IsChecked == true,
        TapToClick = trackpadChecks["tap"].IsChecked == true,
        TwoFingerRightClick = trackpadChecks["twofinger"].IsChecked == true,
        TapAndDrag = trackpadChecks["drag"].IsChecked == true,
        RightClickZone = trackpadChecks["corner"].IsChecked == true,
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
        if (app.IsPreview)
        {
            trackpadResult.Text = "UI preview: nothing was changed.";
            return;
        }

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

    // ---------- Trackpad driver ----------
    private void LoadDriverState()
    {
        bool installed = false;
        try
        {
            (installed, loadedDriverSettings) = app.ReadTrackpadDriver();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            loadedDriverSettings = new TrackpadDriverSettings();
        }

        driverStatus.Text = installed
            ? "MagicTrackpad2ForWindows driver is installed."
            : "The Magic Trackpad Precision Touchpad driver is not installed. Install it to get gestures, tap to click and smooth scrolling.";
        installDriver.Content = installed ? "Reinstall or update trackpad driver…" : "Install trackpad driver…";
        installDriver.Style = St(installed ? "Btn" : "BtnPrimary");
        removeDriver.IsEnabled = installed;
        driverSettingsPanel.IsEnabled = installed;

        hapticsBox.SelectedIndex = (int)loadedDriverSettings.Haptics;
        driverChecks["silent"].IsChecked = loadedDriverSettings.SilentClicking;
        driverChecks["palm"].IsChecked = loadedDriverSettings.PalmRejection;
        driverChecks["near"].IsChecked = loadedDriverSettings.IgnoreNearFingers;
        driverChecks["button"].IsChecked = loadedDriverSettings.IgnoreButtonFinger;
        driverChecks["invert"].IsChecked = loadedDriverSettings.InvertMovement;
        driverChecks["nonadmin"].IsChecked = loadedDriverSettings.AllowNonAdminAccess || !installed;
    }

    private async Task SaveDriverSettingsAsync()
    {
        TrackpadDriverSettings s = loadedDriverSettings with
        {
            Haptics = (HapticLevel)Math.Max(0, hapticsBox.SelectedIndex),
            SilentClicking = driverChecks["silent"].IsChecked == true,
            PalmRejection = driverChecks["palm"].IsChecked == true,
            IgnoreNearFingers = driverChecks["near"].IsChecked == true,
            IgnoreButtonFinger = driverChecks["button"].IsChecked == true,
            InvertMovement = driverChecks["invert"].IsChecked == true,
            AllowNonAdminAccess = driverChecks["nonadmin"].IsChecked == true,
        };
        if (app.IsPreview)
        {
            driverResult.Text = "UI preview: nothing was changed.";
            return;
        }

        Cursor = Cursors.Wait;
        int code = await TrackpadDriverClient.SaveElevatedAsync(s);
        Cursor = null;
        driverResult.Text = code switch
        {
            0 => "Driver settings saved and reloaded.",
            -1 => "Cancelled.",
            3 => "The trackpad driver is not installed.",
            _ => $"Could not save driver settings (code {code}).",
        };
        LoadDriverState();
    }

    private async Task InstallDriverAsync()
    {
        string question =
            "Orchard will download the MagicTrackpad2ForWindows driver (about 60 MB, GPL-2.0) from its official GitHub release, " +
            "check its pinned SHA-256 and Microsoft signature, and install it. Windows will ask for administrator permission." +
            Environment.NewLine + Environment.NewLine +
            "Remove other trackpad drivers or utilities (Magic Utilities, Trackpad++, Apple's driver) first.";
        if (!Dialog.Confirm(this, "Install trackpad driver", question, "Continue", "Cancel"))
        {
            return;
        }

        bool allowSelfSigned = false;
        if (TrackpadDriverInstaller.IsWindows10)
        {
            string consent =
                "On Windows 10 this driver's package is signed with the maintainer's own certificate " +
                "(CN=MagicTrackpad2ForWindows, code signing only, thumbprint 6119E05384DB4B3656B7F3D69436B3C8BE629906). " +
                "Installing it adds that certificate to this PC's Trusted Root and Trusted Publishers stores. " +
                "Removing the driver from Orchard removes the certificate again.";
            if (!Dialog.Confirm(this, "Windows 10: trust driver certificate", consent, "Trust and install", "Cancel", defaultToCancel: true))
            {
                driverResult.Text = "Cancelled: the driver needs that certificate on Windows 10.";
                return;
            }

            allowSelfSigned = true;
        }

        if (app.IsPreview)
        {
            driverResult.Text = "UI preview: nothing was installed.";
            return;
        }

        await RunDriverScriptAsync(TrackpadDriverInstaller.InstallAsync(allowSelfSigned), uninstall: false);
    }

    private async Task RemoveDriverAsync()
    {
        if (!Dialog.Confirm(this, "Remove trackpad driver", "Remove the Magic Trackpad driver that Orchard installed? The trackpad goes back to working as a basic mouse.", "Remove", "Cancel"))
        {
            return;
        }

        if (app.IsPreview)
        {
            driverResult.Text = "UI preview: nothing was removed.";
            return;
        }

        await RunDriverScriptAsync(TrackpadDriverInstaller.UninstallAsync(), uninstall: true);
    }

    private async Task RunDriverScriptAsync(Task<int> run, bool uninstall)
    {
        installDriver.IsEnabled = removeDriver.IsEnabled = false;
        driverResult.Text = uninstall ? "Removing…" : "Downloading and installing… (see the PowerShell window)";
        int code = await run;
        driverResult.Text = DriverScriptResult.Describe(code, uninstall);
        installDriver.IsEnabled = true;
        LoadDriverState();
        app.Rescan();
    }
}
