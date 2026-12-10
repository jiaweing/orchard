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

/// <summary>The keyboard page's globe key driver: install, remove and its settings, through the elevated helper.</summary>
internal sealed partial class SettingsWindow
{
    // ---------- Globe key driver ----------
    private void LoadGlobeState()
    {
        globeInfo = app.ReadKeyboardDriver();
        bool installed = globeInfo.Status != KeyboardDriverStatus.NotInstalled;
        string status = KeyboardDriverControl.Describe(globeInfo.Status, globeInfo.KeyboardOnUsb, globeInfo.Transports);
        if (!installed && !globeInfo.Supported)
        {
            status = "Not installed. This driver needs Windows 11 on an x64 or Arm PC.";
        }
        else if (globeInfo.ScriptsFolder is null)
        {
            status += @" Its files (drivers\keyboard) were not found next to Orchard.exe.";
        }
        else if (globeInfo.NewerDriverAvailable)
        {
            // An Orchard update replaced the driver's files, never the driver: installing it stays the user's choice.
            status += $" Version {globeInfo.BundledVersion} came with this Orchard (installed: {globeInfo.InstalledVersion}). Reinstall to use it.";
        }

        globeStatus.Text = status;
        installGlobe.Content = installed ? "Reinstall globe key driver…" : "Install globe key driver…";
        installGlobe.Style = St(installed && !globeInfo.NewerDriverAvailable ? "Btn" : "BtnPrimary");
        installGlobe.IsEnabled = globeInfo.Supported && globeInfo.ScriptsFolder is not null;
        removeGlobe.IsEnabled = installed && globeInfo.ScriptsFolder is not null;

        FnKeyMapping shown = installed ? globeInfo.Mapping : S.Keyboard.GlobeKey;
        bool was = loading;
        loading = true;
        globeMapping.SelectedIndex = Math.Max(0, KeyboardDriverControl.MappingChoices.ToList().FindIndex(c => c.Value == shown));
        loading = was;
    }

    // The result line takes no room until there is something to say.
    private string GlobeResult
    {
        get => globeResult.Text;
        set
        {
            globeResult.Text = value;
            globeResult.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private FnKeyMapping SelectedGlobeMapping => KeyboardDriverControl.MappingChoices[Math.Max(0, globeMapping.SelectedIndex)].Value;

    private async Task SetGlobeMappingAsync()
    {
        FnKeyMapping mapping = SelectedGlobeMapping;
        S.Keyboard.GlobeKey = mapping;
        if (mapping == FnKeyMapping.F24)
        {
            // Globe sends F24: Orchard's Fn layer has to treat it as Fn.
            S.Keyboard.TreatF24AsFn = true;
        }

        app.SaveSettings();
        RefreshFromSettings();
        if (globeInfo.Status == KeyboardDriverStatus.NotInstalled)
        {
            GlobeResult = "Used when you install the driver.";
            return;
        }

        if (app.IsPreview)
        {
            GlobeResult = "UI preview: nothing was changed.";
            return;
        }

        globeMapping.IsEnabled = false;
        int code = await KeyboardDriverClient.SetMappingElevatedAsync(mapping);
        globeMapping.IsEnabled = true;
        GlobeResult = code switch
        {
            0 => "Saved. It applies from the next key press.",
            DriverScriptResult.Cancelled => "Cancelled.",
            3 => "The driver's settings are missing. Install the driver again.",
            _ => $"Could not save (code {code}).",
        };
        LoadGlobeState();
    }

    /// <summary>
    /// The "Lock key" setting changed. With the globe key driver (1.6.0.0) installed, the driver itself turns the lock key
    /// into Delete, so the setting is written to its LockMapping value too (asks for administrator permission).
    /// </summary>
    private async Task SetDriverLockAsync(LockKeyBehavior lockKey)
    {
        if (globeInfo.Status == KeyboardDriverStatus.NotInstalled || globeInfo.LockKey == lockKey)
        {
            return;
        }

        if (app.IsPreview)
        {
            GlobeResult = "UI preview: nothing was changed.";
            return;
        }

        int code = await KeyboardDriverClient.SetLockElevatedAsync(lockKey);
        GlobeResult = code switch
        {
            0 => "Lock key saved in the globe key driver. It applies from the next key press.",
            DriverScriptResult.Cancelled => "Cancelled: the globe key driver keeps its lock key setting.",
            3 => "The driver's settings are missing. Install the driver again.",
            _ => $"Could not save the lock key in the driver (code {code}).",
        };
        LoadGlobeState();
    }

    /// <summary>
    /// The modifier layout changed. With globe key driver 1.7.0.0 installed, the driver swaps the modifier keys itself
    /// (real key presses, which apps that ignore injected keys also see), so the layout is written to its ModifierLayout
    /// value too (asks for administrator permission). Orchard's own swap then has nothing left to do for that keyboard.
    /// </summary>
    private async Task SetDriverModifierLayoutAsync(ModifierLayout layout)
    {
        if (globeInfo.Status == KeyboardDriverStatus.NotInstalled || globeInfo.DriverModifierLayout == layout)
        {
            return;
        }

        if (app.IsPreview)
        {
            GlobeResult = "UI preview: nothing was changed.";
            return;
        }

        int code = await KeyboardDriverClient.SetModifierLayoutElevatedAsync(layout);
        GlobeResult = code switch
        {
            0 when globeInfo.DriverAppliesLayout => "Modifier layout saved in the globe key driver. It applies from the next key press.",
            0 => "Modifier layout saved. Orchard swaps the keys until the globe key driver is reinstalled (driver 1.7.0.0 does it itself).",
            DriverScriptResult.Cancelled => "Cancelled: the globe key driver keeps its layout, and Orchard makes up the difference.",
            3 => "The driver's settings are missing. Install the driver again.",
            _ => $"Could not save the modifier layout in the driver (code {code}). Orchard makes up the difference.",
        };
        LoadGlobeState();
        app.SaveSettings(); // the input engine reads the driver's layout again
    }

    private async Task InstallGlobeAsync()
    {
        string question =
            "Orchard will run the globe key driver's install script as administrator. It signs the driver for this PC only and installs it for the Magic Keyboard on the USB-C cable and over Bluetooth, starting with the connection in use now." +
            Environment.NewLine + Environment.NewLine +
            "Stay at the Apple keyboard and follow the window: it asks you to press Left Shift or globe on its own, and then to plug in or unplug the cable so it can set up the other connection the same way (Esc in the window skips that part). A step that is not confirmed in time undoes itself; the connection confirmed first keeps its driver.";
        if (!Dialog.Confirm(this, "Install globe key driver", question, "Continue", "Cancel"))
        {
            return;
        }

        if (app.IsPreview)
        {
            GlobeResult = "UI preview: nothing was installed.";
            return;
        }

        await RunGlobeScriptAsync(KeyboardDriverClient.InstallAsync(SelectedGlobeMapping, S.Keyboard.LockKey, S.Keyboard.ModifierLayout), uninstall: false);
    }

    private async Task RemoveGlobeAsync()
    {
        if (!Dialog.Confirm(this, "Remove globe key driver", "Remove the globe key driver? The Magic Keyboard goes back to Windows' own driver and globe does nothing again.", "Remove", "Cancel"))
        {
            return;
        }

        if (app.IsPreview)
        {
            GlobeResult = "UI preview: nothing was removed.";
            return;
        }

        await RunGlobeScriptAsync(KeyboardDriverClient.UninstallAsync(), uninstall: true);
    }

    private async Task RunGlobeScriptAsync(Task<int> run, bool uninstall)
    {
        installGlobe.IsEnabled = removeGlobe.IsEnabled = false;
        GlobeResult = uninstall ? "Removing… (see the PowerShell window)" : "Installing… Follow the PowerShell window.";
        int code = await run;
        GlobeResult = code == KeyboardDriverClient.ScriptsMissing
            ? @"The driver files (drivers\keyboard) were not found next to Orchard.exe."
            : KeyboardDriverScriptResult.Describe(code, uninstall);
        LoadGlobeState();
        app.Rescan();

        // The keyboard restarted on another driver: read it again now and once it has settled, so the layout applies
        // without restarting Orchard.
        app.RefreshInputDevices();
    }
}
