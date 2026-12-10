using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Orchard.UI;

/// <summary>
/// The release check for the crash of Orchard 0.3.0 and 0.3.1 ("open the Keyboard tab, open a drop-down, Orchard
/// closes"): build the real settings window with sample devices, show a tab and open and close every drop-down on
/// it the way a mouse click does, through the drop-down's own toggle button.
/// </summary>
internal sealed partial class SettingsWindow
{
    /// <summary>
    /// Runs the check on a throwaway window (sample devices, no input engine, a temporary settings file) and closes it.
    /// Returns null when every drop-down on the tab opened and closed, otherwise what failed. Needs an STA thread.
    /// </summary>
    public static string? CheckDropDownsOnPage(string pageName)
    {
        SettingsWindow? window = null;
        try
        {
            window = new SettingsWindow(new PreviewHost(sampleDevices: true))
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
            };
            window.Show();
            return window.OpenEveryDropDown(pageName);
        }
        catch (Exception ex)
        {
            return Describe(ex);
        }
        finally
        {
            try
            {
                window?.Close();
            }
            catch (Exception)
            {
                // The check already has its answer.
            }
        }
    }

    private string? OpenEveryDropDown(string pageName)
    {
        int index = -1;
        for (int i = 0; i < Nav.Items.Count; i++)
        {
            if (Nav.Items[i] is ListBoxItem item && AutomationProperties.GetName(item) == pageName)
            {
                index = i;
            }
        }

        if (index < 0)
        {
            return $"there is no {pageName} tab";
        }

        Nav.SelectedIndex = index;
        UpdateLayout();
        Pump(); // Loaded comes from the dispatcher, and a drop-down opens only once it is loaded
        List<ComboBox> boxes = Descendants<ComboBox>(pages[index]).ToList();
        if (boxes.Count == 0)
        {
            return $"no drop-down found on the {pageName} tab";
        }

        foreach (ComboBox box in boxes)
        {
            string name = AutomationProperties.GetName(box) is { Length: > 0 } n ? n : "a drop-down";
            try
            {
                box.ApplyTemplate();
                ToggleButton? toggle = Descendants<ToggleButton>(box).FirstOrDefault();
                if (toggle is null)
                {
                    return $"{name} on the {pageName} tab has no toggle button";
                }

                if (!toggle.IsEnabled)
                {
                    continue;
                }

                // The same call a mouse click makes (ToggleButton.OnToggle), which crashed 0.3.0 and 0.3.1.
                // A window that is not active may lose the drop-down's mouse capture and close it again at once,
                // so "it opened" is the DropDownOpened event, not the state afterwards.
                bool opened = false;
                void OnOpened(object? sender, EventArgs e) => opened = true;
                box.DropDownOpened += OnOpened;
                IToggleProvider click = (IToggleProvider)new ToggleButtonAutomationPeer(toggle);
                click.Toggle();
                Pump();
                box.DropDownOpened -= OnOpened;
                if (!opened)
                {
                    return $"{name} on the {pageName} tab did not open";
                }

                if (box.IsDropDownOpen)
                {
                    click.Toggle();
                    Pump();
                }

                if (box.IsDropDownOpen)
                {
                    return $"{name} on the {pageName} tab did not close";
                }
            }
            catch (Exception ex)
            {
                return $"{name} on the {pageName} tab: {Describe(ex)}";
            }
        }

        return null;
    }

    // The whole chain, so a wrapper (a XAML parse error, a failed type initializer) still names the real cause.
    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            string type = e is TypeInitializationException t ? $"{e.GetType().Name} ({t.TypeName})" : e.GetType().Name;
            parts.Add(type + ": " + e.Message);
        }

        return string.Join(" <- ", parts);
    }

    // Let the dispatcher run everything queued so far (layout, Loaded, the drop-down's own work).
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in Descendants<T>(child))
            {
                yield return inner;
            }
        }
    }
}
