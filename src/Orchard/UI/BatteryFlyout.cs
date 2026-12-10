using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Orchard.Core.Battery;
using Orchard.Core.Devices;
using Orchard.Platform;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// The small panel that opens above the tray icon on a left click: every connected Apple device with its battery
/// level, and a way into the settings. Same look as the settings window. It closes when you click elsewhere or press Esc.
/// </summary>
internal sealed class BatteryFlyout : TrayCard
{
    private const string IconKeyboard = "M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-8a2 2 0 0 1 2 -2z M6.5 10h0.01 M10.2 10h0.01 M13.8 10h0.01 M17.5 10h0.01 M8 14h8";
    private const string IconTrackpad = "M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-12a2 2 0 0 1 2 -2z M3 15h18 M12 15v5";
    private const string IconMouse = "M12 2a6 6 0 0 1 6 6v8a6 6 0 0 1 -12 0v-8a6 6 0 0 1 6 -6z M12 6v4";
    private const string IconBolt = "M13 2 L4.5 13.5 H11 L10 22 L19.5 9.5 H13 Z";
    private const string IconArrow = "M9 6l6 6l-6 6";

    private readonly ISettingsHost app;
    private readonly bool stayOpen;
    private readonly StackPanel rows = new();
    private readonly Border paused;
    private DateTime hiddenAt = DateTime.MinValue;

    /// <param name="stayOpen">UI preview only: do not close when the panel loses focus.</param>
    public BatteryFlyout(ISettingsHost app, Action openSettings, bool stayOpen = false)
        : base("Orchard devices")
    {
        this.app = app;
        this.stayOpen = stayOpen;

        // Header: the mark and the name, and "Paused" when Orchard is paused.
        var pausedText = new TextBlock { Text = "Paused", FontSize = 12, LineHeight = 16, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        pausedText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        paused = new Border { Height = 22, CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Child = pausedText };
        paused.SetResourceReference(Border.BackgroundProperty, "Tile");
        var header = new Grid { Margin = new Thickness(12, 8, 12, 8) };
        header.Children.Add(Brand("Orchard"));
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
        CardContent = stack;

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

        ShowAgainstTaskbar(cursor, activate: true);
        app.Rescan();
    }

    protected override void Refresh()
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

    private void HideFlyout()
    {
        if (!IsVisible)
        {
            return;
        }

        hiddenAt = DateTime.UtcNow;
        HideCard();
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
            Refresh();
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
        var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = Glyph(icon, 19, fill: false, "Fg") };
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

        // Bar: a 6 high pill, filled to the level. Empty when the device reports no level.
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 6, 0, 5) };
        track.SetResourceReference(Border.BackgroundProperty, "SwitchOff");
        var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        fill.SetResourceReference(Border.BackgroundProperty, low ? "Danger" : "Primary");
        var bar = new Grid();
        bar.Children.Add(track);
        bar.Children.Add(fill);
        fill.Margin = track.Margin;
        int value = Math.Clamp(battery?.Percent ?? 0, 0, 100);
        bar.SizeChanged += (_, _) => fill.Width = value == 0 ? 0 : Math.Max(6, bar.ActualWidth * value / 100);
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
}
