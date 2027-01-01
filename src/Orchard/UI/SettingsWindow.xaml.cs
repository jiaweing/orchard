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
/// The pages are built in SettingsWindow.Pages.cs from the parts in SettingsWindow.Blocks.cs; the trackpad and globe key logic is in
/// SettingsWindow.Trackpad.cs and SettingsWindow.Globe.cs; the look is in Theme.xaml.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private const int MaxLogLines = 500;

    // Line icons, drawn in a 24 x 24 box.
    private const string IconGeneral = "M14 4a2 2 0 1 0 0 4a2 2 0 1 0 0 -4z M4 6h8 M16 6h4 M8 10a2 2 0 1 0 0 4a2 2 0 1 0 0 -4z M4 12h2 M10 12h10 M17 16a2 2 0 1 0 0 4a2 2 0 1 0 0 -4z M4 18h11 M19 18h1";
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
    private readonly ComboBox hapticsBox = Select(320);
    private readonly Dictionary<string, ToggleButton> driverChecks = [];
    private readonly TextBlock globeStatus = Text(string.Empty, "Body");
    private readonly TextBlock globeResult = Text(string.Empty, "Hint");
    private readonly Button installGlobe = Btn("Install globe key driver…", "BtnPrimary");
    private readonly Button removeGlobe = Btn("Remove globe key driver…", "Btn");
    private readonly ComboBox globeMapping = Select(200);
    private KeyboardDriverInfo globeInfo = new(KeyboardDriverStatus.NotInstalled, false, FnKeyMapping.LeftCtrl, null, false);
    private readonly TextBox log = new() { Style = St("Log") };
    // The empty log says what to do next: turn live events on, then press a key.
    private const string LogOffHint = "Turn on live events to see keys and HID reports here.";
    private const string LogLiveHint = "Press a key. Each key and Apple HID report shows here as it comes in.";
    private readonly TextBlock logPlaceholder = Text(LogOffHint, "Hint");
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
        WindowCaption.Apply(this);
        Icon = LoadIcon();
        VersionText.Text = "Version " + Version;

        AddPage("General", IconGeneral, GeneralPage());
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

    /// <summary>Open the Keyboard page with the globe key driver's install button in view.</summary>
    public void ShowGlobeDriver()
    {
        Nav.SelectedItem = Nav.Items.OfType<ListBoxItem>().First(item => AutomationProperties.GetName(item) == "Keyboard");
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => installGlobe.BringIntoView());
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
    /// UI preview only: save every page as a PNG (devices.png, keyboard.png, ...) in <paramref name="folder"/>,
    /// and each page that scrolls once more, scrolled down (devices-scrolled.png).
    /// Draws the window's content directly, so it works with the screen off or locked. The title bar is not included.
    /// </summary>
    public void SavePages(string folder, double scale)
    {
        Directory.CreateDirectory(folder);
        for (int i = 0; i < pages.Count; i++)
        {
            Nav.SelectedIndex = i;
            UpdateLayout();
            WaitForAnimations();
            string name = ((AutomationProperties.GetName((ListBoxItem)Nav.Items[i]) is { Length: > 0 } n) ? n : "page" + i).ToLowerInvariant();
            SavePage(Path.Combine(folder, name + ".png"), scale);

            // The same page scrolled down, with its top edge fading towards the title bar.
            if (pages[i] is ScrollViewer { ScrollableHeight: > 0 } page)
            {
                page.ScrollToVerticalOffset(130);
                UpdateLayout();
                WaitForAnimations();
                SavePage(Path.Combine(folder, name + "-scrolled.png"), scale);
                page.ScrollToTop();
            }
        }

        Nav.SelectedIndex = 0;
    }

    private void SavePage(string path, double scale)
    {
        int w = (int)Math.Ceiling(Root.ActualWidth * scale);
        int h = (int)Math.Ceiling(Root.ActualHeight * scale);
        var image = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (DrawingContext dc = back.RenderOpen())
        {
            dc.DrawRectangle((System.Windows.Media.Brush)FindResource("Bg"), null, new Rect(0, 0, Root.ActualWidth, Root.ActualHeight));
        }

        image.Render(back);
        image.Render(Root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using FileStream file = File.Create(path);
        png.Save(file);
    }

    // Switches slide their thumb in 0.15 s when a page appears; let that finish before drawing the page.
    private static void WaitForAnimations()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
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

        if (Nav.SelectedItem is ListBoxItem shown)
        {
            AppLog.Step("Settings page " + AutomationProperties.GetName(shown));
        }

        // Live events stop when you leave the Diagnostics page.
        if (liveEvents is { IsChecked: true } && (Nav.SelectedItem is not ListBoxItem selected || AutomationProperties.GetName(selected) != "Diagnostics"))
        {
            liveEvents.IsChecked = false;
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
                AppleDeviceKind.Keyboard => S.Paused ? "Paused" : !S.Keyboard.Enabled ? "Remapping off" : app.HookInstalled ? "Remapping active" : "Keyboard hook failed",
                AppleDeviceKind.Trackpad => d.HasPrecisionTouchpad ? "Precision Touchpad" : "Basic mouse (no driver)",
                AppleDeviceKind.Mouse => "Basic mouse",
                _ => string.Empty,
            };
            deviceList.Children.Add(DeviceRow(d, status));
        }

        if (app.Devices.Count == 0)
        {
            TextBlock empty = Text(app.HasScanned ? "No Apple keyboard, trackpad or mouse found" : "Looking for devices…", "Body");
            empty.Margin = new Thickness(20, 16, 20, 16);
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

        RefreshMouseCompanion();
        LoadGlobeState();
        bool appleKeyboard = app.Devices.Any(d => d.Kind == AppleDeviceKind.Keyboard);
        fnStatus.Text = app.FnSeen
            ? "Fn key detected from your keyboard's HID report."
            : globeInfo.Status == KeyboardDriverStatus.Running
                ? globeInfo.Mapping == FnKeyMapping.F24
                    ? "The globe key driver sends F24 for globe, so the Fn shortcuts here work with globe."
                    : "The globe key driver is running. Set globe to Fn layer (F24) above to use it for these Fn shortcuts."
            : appleKeyboard
                ? "Windows does not pass the Magic Keyboard's Fn key to apps, so Fn shortcuts need a stand-in key above (the aluminium Apple Wireless Keyboard does report Fn)."
                : "Fn status appears here when an Apple keyboard is connected.";
    }

    private Grid DeviceRow(AppleDevice d, string status)
    {
        var grid = new Grid { Margin = new Thickness(20, 8, 20, 8) };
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
        var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(12), Child = Icon24(icon, 19) };
        tile.SetResourceReference(Border.BackgroundProperty, "Tile");
        grid.Children.Add(tile);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        TextBlock name = Text(d.Name, "Body");
        name.FontWeight = FontWeights.Medium;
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
            // A status pill: 22 high, 12 / 500 text on the soft grey.
            var label = new TextBlock { Text = status, FontSize = 12, LineHeight = 16, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, status == "Keyboard hook failed" ? "Danger" : "Fg");
            var pill = new Border { Height = 22, CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = label };
            pill.SetResourceReference(Border.BackgroundProperty, "Tile");
            Grid.SetColumn(pill, 3);
            grid.Children.Add(pill);
        }

        AutomationProperties.SetName(grid, d.Name);
        return grid;
    }
}
