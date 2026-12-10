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

/// <summary>The trackpad page's logic: Windows gestures, and the trackpad driver with its elevated helper.</summary>
internal sealed partial class SettingsWindow
{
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
    // ---------- Admin windows ----------
    private async Task SetStartAsAdminAsync(ToggleButton toggle)
    {
        bool want = toggle.IsChecked == true;
        if (want == S.StartAsAdmin)
        {
            return;
        }

        toggle.IsEnabled = false;
        int code = await app.SetElevatedStartAsync(want);
        toggle.IsEnabled = true;
        if (code != 0)
        {
            loading = true;
            toggle.IsChecked = S.StartAsAdmin;
            loading = false;
            if (code != DriverScriptResult.Cancelled)
            {
                Dialog.Inform(this, "Orchard", $"Could not {(want ? "set up" : "remove")} the task that starts Orchard as administrator (schtasks exit code {code}).");
            }

            return;
        }

        S.StartAsAdmin = want;
        app.SaveSettings();
        app.TrySetAutoStart(S.StartWithWindows);
        RefreshFromSettings();
        if (app.IsPreview)
        {
            return;
        }

        if (want && !app.IsElevated)
        {
            if (Dialog.Confirm(this, "Also work in admin windows", "Orchard now starts as administrator when you sign in. Restart it as administrator now?", "Restart now", "Later"))
            {
                app.RestartElevated();
            }
        }
        else if (!want && app.IsElevated)
        {
            Dialog.Inform(this, "Orchard", "Orchard starts normally from your next sign-in. This copy keeps running as administrator until you exit it.");
        }
    }
}
