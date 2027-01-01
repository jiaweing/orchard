using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using OpenMagicMouse.Models;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Platform;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Orchard.UI;

internal sealed partial class SettingsWindow
{
    private const string OpenMagicMouseProjectUrl = "https://github.com/haikieudng-cyber/OpenMagicMouse";

    private readonly Button mouseSetup = Btn("Set up Bluetooth scrolling…", "BtnPrimary");
    private readonly TextBlock mouseSetupStatus = Text(string.Empty, "Body");
    private readonly TextBlock mouseSetupResult = Text(string.Empty, "Hint");
    private readonly StackPanel mouseControls = new();
    private MagicMouseRuntime? mouseControlsRuntime;
    private bool mouseSetupRunning;

    private FrameworkElement MousePage()
    {
        TextBlock credit = Text(string.Empty, "Hint");
        credit.Inlines.Add(new Run("Bluetooth scrolling and gestures use "));
        credit.Inlines.Add(Link("OpenMagicMouse", OpenMagicMouseProjectUrl));
        credit.Inlines.Add(new Run(" by the OpenMagicMouse Contributors (MIT). Setup downloads its background service from the official GitHub release."));

        mouseSetup.Click += async (_, _) => await SetUpBluetoothMouseAsync();
        var service = new StackPanel { Margin = new Thickness(20, 10, 20, 10) };
        service.Children.Add(mouseStatus);
        service.Children.Add(WithMargin(mouseSetupStatus, new Thickness(0, 2, 0, 0)));
        mouseSetup.HorizontalAlignment = HorizontalAlignment.Left;
        service.Children.Add(WithMargin(mouseSetup, new Thickness(0, 14, 0, 0)));
        service.Children.Add(WithMargin(mouseSetupResult, new Thickness(0, 10, 0, 0)));
        service.Children.Add(WithMargin(credit, new Thickness(0, 4, 0, 0)));

        return Page(
            "Mouse",
            "Scrolling and gestures for a Bluetooth Magic Mouse.",
            Section("Bluetooth mouse service"),
            CardAround(service),
            mouseControls);
    }

    private bool CanInstallMouseCompanion =>
        RuntimeInformation.OSArchitecture == Architecture.X64 &&
        app.Devices.Any(device => device.Kind == AppleDeviceKind.Mouse &&
            device.ProductId == 0x0269 && device.Transport == DeviceTransport.Bluetooth);

    private void RefreshMouseCompanion()
    {
        MagicMouseRuntime? engine = app.MouseRuntime;
        bool installed = !app.IsPreview && OpenMagicMouseCompanion.IsInstalled;
        mouseSetupStatus.Text = engine is not null
            ? "The OpenMagicMouse service is set up."
            : installed
                ? "OpenMagicMouse is installed. Move its controls into Orchard to use your existing settings."
                : "Pair a Lightning Magic Mouse 2 over Bluetooth on x64 Windows to set up momentum scrolling and gestures.";
        mouseSetup.Content = installed ? "Move mouse controls into Orchard…" : "Set up Bluetooth scrolling…";
        mouseSetup.Visibility = engine is null ? Visibility.Visible : Visibility.Collapsed;
        mouseSetup.IsEnabled = !app.IsPreview && !mouseSetupRunning && (installed || CanInstallMouseCompanion);
        mouseSetupResult.Visibility = string.IsNullOrEmpty(mouseSetupResult.Text) ? Visibility.Collapsed : Visibility.Visible;
        mouseControls.Visibility = engine is null ? Visibility.Collapsed : Visibility.Visible;
        if (engine is not null && mouseControlsRuntime != engine)
        {
            mouseControlsRuntime = engine;
            BuildMouseControls(engine);
        }
    }

    private async Task SetUpBluetoothMouseAsync()
    {
        try
        {
            bool adoptExisting = OpenMagicMouseCompanion.IsInstalled;
            string question = adoptExisting
                ? "Orchard will close the OpenMagicMouse tray app and turn off its sign-in task. Your mouse service, driver and settings will stay available."
                : "Orchard will download a verified release, use or install the Apple mouse driver, and add the OpenMagicMouse background service. The service needs Windows Bluetooth tracing with full Bluetooth payload logging. Restart Windows after setup.";
            if ((!adoptExisting && !CanInstallMouseCompanion) ||
                !Dialog.Confirm(this, "Set up Bluetooth scrolling", question, "Continue", "Cancel"))
            {
                return;
            }

            mouseSetupRunning = true;
            mouseSetupResult.Text = adoptExisting ? "Moving mouse controls into Orchard…" : "Downloading and installing… See the PowerShell window.";
            RefreshMouseCompanion();
            int code = await OpenMagicMouseCompanion.InstallAsync(adoptExisting);
            if (code == DriverScriptResult.Ok && adoptExisting)
            {
                app.RefreshMouseRuntime();
            }

            mouseSetupResult.Text = code switch
            {
                DriverScriptResult.Ok when adoptExisting && app.MouseRuntime is not null => "Your existing mouse settings are ready.",
                DriverScriptResult.Ok when adoptExisting => "Restart Orchard to activate mouse scrolling.",
                DriverScriptResult.Ok => "Mouse service installed. Restart Windows to start Bluetooth scrolling.",
                DriverScriptResult.RebootRequired => "Restart Windows to finish the Apple driver installation, then try setup again.",
                DriverScriptResult.Cancelled => "Setup cancelled.",
                _ => $"Setup exited with code {code}. See the PowerShell window for details.",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            mouseSetupResult.Text = ex.Message;
        }
        finally
        {
            mouseSetupRunning = false;
            RefreshMouseCompanion();
        }
    }

    private void BuildMouseControls(MagicMouseRuntime engine)
    {
        mouseControls.Children.Clear();
        var scrolling = new StackPanel();
        var gestures = new StackPanel();
        mouseControls.Children.Add(Section("Scrolling"));
        mouseControls.Children.Add(CardAround(scrolling));
        mouseControls.Children.Add(Section("Gestures"));
        mouseControls.Children.Add(CardAround(gestures));

        StackPanel rows = scrolling;
        GestureConfig config = engine.Config;
        AddMouseSwitch("Enable scrolling and gestures", config.Enabled, value => config.Enabled = value);
        AddMouseSwitch("Smooth scrolling with momentum", config.SmoothScrollEnabled, value => config.SmoothScrollEnabled = value);
        AddMouseSwitch("Natural scrolling", config.NaturalScroll, value => config.NaturalScroll = value);
        AddMouseSlider("Scroll speed", config.ScrollSpeed, 0.4, 2.2, value => config.ScrollSpeed = value);
        rows = gestures;
        AddMouseSwitch("Natural two-finger swipe", config.NaturalTwoFingerSwipe, value => config.NaturalTwoFingerSwipe = value);
        AddMouseSlider("Gesture sensitivity", config.Sensitivity, 0.5, 2, value => config.Sensitivity = value);
        AddGestureChoice("Two-finger horizontal swipe", config.TwoFingerHorizontalAction, value => config.TwoFingerHorizontalAction = value,
            "VirtualDesktop", "BrowserBackForward", "AltTab");
        AddGestureChoice("Two-finger double tap", config.TwoFingerDoubleTapAction, value => config.TwoFingerDoubleTapAction = value,
            "TaskView", "ShowDesktop", "MiddleClick");
        AddGestureChoice("Two-finger swipe up", config.TwoFingerSwipeUpAction, value => config.TwoFingerSwipeUpAction = value,
            "TaskView", "MaximizeWindow");
        AddGestureChoice("Two-finger swipe down", config.TwoFingerSwipeDownAction, value => config.TwoFingerSwipeDownAction = value,
            "ShowDesktop", "MinimizeWindow");
        AddGestureChoice("One-finger flick", config.OneFingerFastFlickAction, value => config.OneFingerFastFlickAction = value,
            "BrowserBackForward");
        AddGestureChoice("Three-finger tap", config.ThreeFingerTapAction, value => config.ThreeFingerTapAction = value,
            "MiddleClick", "TaskView", "ShowDesktop");
        AddGestureChoice("Three-finger horizontal swipe", config.ThreeFingerHorizontalAction, value => config.ThreeFingerHorizontalAction = value,
            "AltTab", "VirtualDesktop", "BrowserBackForward");

        void AddMouseSwitch(string label, bool initial, Action<bool> update)
        {
            ToggleButton toggle = Switch();
            toggle.IsChecked = initial;
            void Change(object sender, RoutedEventArgs e)
            {
                update(toggle.IsChecked == true);
                engine.ApplySettings();
            }

            toggle.Checked += Change;
            toggle.Unchecked += Change;
            rows.Children.Add(SwitchRow(label, null, toggle));
        }

        void AddMouseSlider(string label, double initial, double min, double max, Action<double> update)
        {
            var slider = new Slider
            {
                Orientation = Orientation.Horizontal, Width = 150, Minimum = min, Maximum = max,
                TickFrequency = 0.1, IsSnapToTickEnabled = true, Value = initial,
            };
            var valueText = Text($"{initial:P0}", "Hint");
            var control = new StackPanel { Orientation = Orientation.Horizontal };
            control.Children.Add(slider);
            control.Children.Add(WithMargin(valueText, new Thickness(8, 0, 0, 0)));
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            slider.ValueChanged += (_, e) =>
            {
                update(e.NewValue);
                valueText.Text = $"{e.NewValue:P0}";
                engine.ApplySettings();
            };
            rows.Children.Add(Row(label, null, control));
        }

        void AddGestureChoice(string label, string initial, Action<string> update, params string[] actions)
        {
            var box = Select(235);
            string[] keys = [.. actions, "None"];
            foreach (string key in keys)
            {
                box.Items.Add(key switch
                {
                    "VirtualDesktop" => "Switch virtual desktops",
                    "BrowserBackForward" => "Browser back or forward",
                    "AltTab" => "Switch apps",
                    "TaskView" => "Task view",
                    "ShowDesktop" => "Show desktop",
                    "MiddleClick" => "Middle click",
                    "MaximizeWindow" => "Maximize window",
                    "MinimizeWindow" => "Minimize window",
                    _ => "Off",
                });
            }

            int selected = Array.FindIndex(keys, key => string.Equals(key, initial, StringComparison.OrdinalIgnoreCase));
            box.SelectedIndex = selected >= 0 ? selected : keys.Length - 1;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0)
                {
                    update(keys[box.SelectedIndex]);
                    engine.ApplySettings();
                }
            };
            rows.Children.Add(Row(label, null, box));
        }
    }
}
