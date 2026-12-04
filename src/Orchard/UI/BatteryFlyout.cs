using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Orchard.Core.Battery;
using Orchard.Core.Devices;
using Orchard.Core.Layout;
using Orchard.Platform;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// The small panel that opens above the tray icon on a left click: every connected Apple device with its battery
/// level, and a way into the settings. Same look as the settings window. It closes when you click elsewhere or press Esc.
/// </summary>
internal sealed class BatteryFlyout : Window
{
    // Room around the card for its shadow, and the distance from the card to the screen edge (both in WPF units).
    private const double ShadowRoom = 28;
    private const double EdgeGap = 12;

    private const string IconKeyboard = "M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-8a2 2 0 0 1 2 -2z M6.5 10h0.01 M10.2 10h0.01 M13.8 10h0.01 M17.5 10h0.01 M8 14h8";
    private const string IconTrackpad = "M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-12a2 2 0 0 1 2 -2z M3 15h18 M12 15v5";
    private const string IconMouse = "M12 2a6 6 0 0 1 6 6v8a6 6 0 0 1 -12 0v-8a6 6 0 0 1 6 -6z M12 6v4";
    private const string IconBolt = "M13 2 L4.5 13.5 H11 L10 22 L19.5 9.5 H13 Z";
    private const string IconArrow = "M9 6l6 6l-6 6";

    private readonly ISettingsHost app;
    private readonly bool stayOpen;
    private readonly StackPanel rows = new();
    private readonly Border paused;
    private readonly Border card;
    private readonly TranslateTransform slide = new();
    private DateTime hiddenAt = DateTime.MinValue;

    /// <param name="stayOpen">UI preview only: do not close when the panel loses focus.</param>
    public BatteryFlyout(ISettingsHost app, Action openSettings, bool stayOpen = false)
    {
        this.app = app;
        this.stayOpen = stayOpen;
        Theme.EnsureLoaded();

        Title = "Orchard devices";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontSize = 14;
        SetResourceReference(FontFamilyProperty, "TextFont");
        SetResourceReference(ForegroundProperty, "Fg");

        // Header: the mark and the name, and "Paused" when Orchard is paused.
        var mark = new ShapePath { Width = 18, Height = 18, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        mark.SetResourceReference(ShapePath.DataProperty, "OrchardMark");
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Fg");
        var name = new TextBlock { Text = "Orchard", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        TextBlock pausedText = Styled("Paused", "Hint");
        pausedText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        paused = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 2, 10, 3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Child = pausedText };
        paused.SetResourceReference(Border.BackgroundProperty, "Tile");
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        brand.Children.Add(mark);
        brand.Children.Add(name);
        var header = new Grid { Margin = new Thickness(12, 8, 12, 8) };
        header.Children.Add(brand);
        header.Children.Add(paused);

        // Footer: into the settings window.
        var settingsContent = new Grid();
        settingsContent.Children.Add(new TextBlock { Text = "Open settings", VerticalAlignment = VerticalAlignment.Center });
        FrameworkElement arrow = Glyph(IconArrow, 14, fill: false, "Muted");
        arrow.HorizontalAlignment = HorizontalAlignment.Right;
        settingsContent.Children.Add(arrow);
        var settings = new Button { Content = settingsContent, Style = (Style)WpfApplication.Current.FindResource("FlyoutItem"), Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(settings, "Open settings");
        settings.Click += (_, _) =>
        {
            HideFlyout();
            openSettings();
        };

        // Wide enough for the longest Apple name, "Magic Keyboard (USB-C, 2024)", next to its level.
        var stack = new StackPanel { Width = 352 };
        stack.Children.Add(header);
        stack.Children.Add(rows);
        stack.Children.Add(settings);

        card = new Border
        {
            Margin = new Thickness(ShadowRoom),
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(16),
            Child = stack,
            RenderTransform = slide,
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Direction = 270, Opacity = 0.22, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Flyout");
        Content = card;

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        SourceInitialized += (_, _) =>
        {
            // Keep the panel out of Alt+Tab.
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() | WsExToolWindow));
        };
        Deactivated += (_, _) =>
        {
            if (!this.stayOpen)
            {
                HideFlyout();
            }
        };
        PreviewKeyDown += OnKey;
        app.DevicesUpdated += OnDevicesUpdated;
        Closed += (_, _) => app.DevicesUpdated -= OnDevicesUpdated;
    }

    /// <summary>Open the panel next to the taskbar near <paramref name="cursor"/> (screen pixels), or close it when it is open.</summary>
    public void Toggle(System.Drawing.Point cursor)
    {
        if (IsVisible)
        {
            HideFlyout();
            return;
        }

        // The click on the tray icon that just closed the panel (it lost focus first) must not open it again.
        if (DateTime.UtcNow - hiddenAt < TimeSpan.FromMilliseconds(300))
        {
            return;
        }

        ShowNear(cursor);
        app.Rescan();
    }

    /// <summary>Open the panel with its card centred on a point (screen pixels). Used by the UI preview.</summary>
    public void ShowCentredOn(System.Drawing.Point centre)
    {
        Rebuild();
        Opacity = 1;
        Show();
        UpdateLayout();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (GetWindowRect(hwnd, out Rect r))
        {
            _ = SetWindowPos(hwnd, IntPtr.Zero, centre.X - ((r.Right - r.Left) / 2), centre.Y - ((r.Bottom - r.Top) / 2), 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
    }

    /// <summary>UI preview only: save the panel, shadow included, as a PNG with a transparent background.</summary>
    public void SaveImage(string path, double scale)
    {
        Rebuild();
        UpdateLayout();

        // The window's own root, so the room around the card (its margin, where the shadow falls) is included.
        var content = (FrameworkElement)VisualTreeHelper.GetChild(this, 0);
        var image = new RenderTargetBitmap(
            (int)Math.Ceiling(content.ActualWidth * scale),
            (int)Math.Ceiling(content.ActualHeight * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        image.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using FileStream file = File.Create(path);
        png.Save(file);
    }

    private void ShowNear(System.Drawing.Point cursor)
    {
        Rebuild();
        Screen screen = Screen.FromPoint(cursor);
        Rectangle work = screen.WorkingArea;
        Rectangle bounds = screen.Bounds;

        // Lay out invisibly on the right screen first: the size in pixels depends on that screen's scale.
        Opacity = 0;
        Show();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _ = SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        UpdateLayout();
        if (!GetWindowRect(hwnd, out Rect r))
        {
            Opacity = 1;
            return;
        }

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int shadow = (int)Math.Round(ShadowRoom * scale);
        int gap = (int)Math.Round(EdgeGap * scale);
        (int x, int y) = FlyoutPlacement.Place(
            (cursor.X, cursor.Y),
            (work.Left, work.Top, work.Right, work.Bottom),
            (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            (r.Right - r.Left - (2 * shadow), r.Bottom - r.Top - (2 * shadow)),
            gap);
        _ = SetWindowPos(hwnd, IntPtr.Zero, x - shadow, y - shadow, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

        Activate();
        _ = SetForegroundWindow(hwnd);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    private void HideFlyout()
    {
        if (!IsVisible)
        {
            return;
        }

        hiddenAt = DateTime.UtcNow;
        BeginAnimation(OpacityProperty, null);
        Hide();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideFlyout();
            e.Handled = true;
        }
    }

    private void OnDevicesUpdated()
    {
        if (IsVisible)
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        paused.Visibility = app.Settings.Paused ? Visibility.Visible : Visibility.Collapsed;
        rows.Children.Clear();
        foreach (AppleDevice d in app.Devices)
        {
            rows.Children.Add(DeviceRow(d));
        }

        if (app.Devices.Count == 0)
        {
            TextBlock empty = Styled(app.HasScanned ? "No Apple keyboard, trackpad or mouse connected" : "Looking for devices…", "Body");
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            empty.Margin = new Thickness(12, 10, 12, 14);
            rows.Children.Add(empty);
        }
    }

    private Grid DeviceRow(AppleDevice d)
    {
        BatteryReading? battery = d.Battery;
        bool charging = battery?.Charging == true;
        bool low = battery is not null && !charging && battery.Percent <= app.Settings.Battery.LowBatteryPercent;

        var grid = new Grid { Margin = new Thickness(12, 9, 12, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string icon = d.Kind switch
        {
            AppleDeviceKind.Trackpad => IconTrackpad,
            AppleDeviceKind.Mouse => IconMouse,
            _ => IconKeyboard,
        };
        var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = Glyph(icon, 19, fill: false, "Fg") };
        tile.SetResourceReference(Border.BackgroundProperty, "Tile");
        Grid.SetRowSpan(tile, 3);
        grid.Children.Add(tile);

        TextBlock name = Styled(d.Name, "Body");
        name.FontWeight = FontWeights.Medium;
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = d.Name;
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        // Level: "87%", with a bolt while charging, or "Not reported".
        var level = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (battery is null)
        {
            level.Children.Add(Styled("Not reported", "Hint"));
        }
        else
        {
            if (charging)
            {
                FrameworkElement bolt = Glyph(IconBolt, 12, fill: true, "Fg");
                bolt.Margin = new Thickness(0, 1, 4, 0);
                level.Children.Add(bolt);
            }

            TextBlock percent = Styled(battery.Percent + "%", "Body");
            percent.FontWeight = FontWeights.Medium;
            Typography.SetNumeralAlignment(percent, FontNumeralAlignment.Tabular);
            if (low)
            {
                percent.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            }

            level.Children.Add(percent);
        }

        Grid.SetColumn(level, 2);
        grid.Children.Add(level);

        // Bar: a soft track, filled to the level. Empty when the device reports no level.
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 7, 0, 6) };
        track.SetResourceReference(Border.BackgroundProperty, "SwitchOff");
        var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        fill.SetResourceReference(Border.BackgroundProperty, low ? "Danger" : "Fg");
        var bar = new Grid();
        bar.Children.Add(track);
        bar.Children.Add(fill);
        fill.Margin = track.Margin;
        int value = Math.Clamp(battery?.Percent ?? 0, 0, 100);
        bar.SizeChanged += (_, _) => fill.Width = value == 0 ? 0 : Math.Max(4, bar.ActualWidth * value / 100);
        Grid.SetRow(bar, 1);
        Grid.SetColumn(bar, 1);
        Grid.SetColumnSpan(bar, 2);
        grid.Children.Add(bar);

        TextBlock state = Styled(StateText(d, charging, low), "Hint");
        state.LineHeight = 16;
        Grid.SetRow(state, 2);
        Grid.SetColumn(state, 1);
        Grid.SetColumnSpan(state, 2);
        grid.Children.Add(state);

        AutomationProperties.SetName(grid, $"{d.Name}, {(battery is null ? "battery not reported" : battery.Percent + "%")}");
        return grid;
    }

    private static string StateText(AppleDevice d, bool charging, bool low)
    {
        string state = charging ? "charging"
            : d.Transport == DeviceTransport.Usb ? "plugged in"
            : low ? "low battery"
            : string.Empty;
        return state.Length == 0 ? d.TransportText : $"{d.TransportText}, {state}";
    }

    private static TextBlock Styled(string text, string style) =>
        new() { Text = text, Style = (Style)WpfApplication.Current.FindResource(style) };

    private static FrameworkElement Glyph(string data, double size, bool fill, string brush)
    {
        var path = new ShapePath { Data = Geometry.Parse(data) };
        if (fill)
        {
            path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
        }
        else
        {
            path.StrokeThickness = 1.7;
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeLineJoin = PenLineJoin.Round;
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brush);
        }

        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
