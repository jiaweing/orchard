using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>Small modal dialogs in the same look as the settings window (instead of the system message box).</summary>
internal static class Dialog
{
    /// <summary>Ask before doing something. Returns true when the user chose <paramref name="confirm"/>.</summary>
    public static bool Confirm(Window owner, string title, string message, string confirm, string cancel, bool defaultToCancel = false) =>
        Show(owner, title, message, confirm, cancel, defaultToCancel);

    public static void Inform(Window owner, string title, string message) => Show(owner, title, message, "OK", null, false);

    private static bool Show(Window owner, string title, string message, string confirm, string? cancel, bool defaultToCancel)
    {
        Theme.EnsureLoaded();
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Icon = owner.Icon,
            Width = 470,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = owner.FontFamily,
            FontSize = 14,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        // Mica on Windows 11 when the setting is on (the window turns clear and the backdrop shows), the solid window colour otherwise.
        window.SetResourceReference(Window.BackgroundProperty, "WindowBg");
        window.SetResourceReference(Window.ForegroundProperty, "Fg");
        window.SourceInitialized += (_, _) => Theme.ApplyTitleBar(window);

        bool result = false;
        var ok = new Button { Content = confirm, Style = (Style)WpfApplication.Current.FindResource("BtnPrimary"), MinWidth = 88, IsDefault = !defaultToCancel };
        ok.Click += (_, _) =>
        {
            result = true;
            window.Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        if (cancel is not null)
        {
            var no = new Button { Content = cancel, Style = (Style)WpfApplication.Current.FindResource("Btn"), MinWidth = 88, IsCancel = true, IsDefault = defaultToCancel, Margin = new Thickness(0, 0, 8, 0) };
            no.Click += (_, _) => window.Close();
            buttons.Children.Add(no);
        }
        else
        {
            ok.IsCancel = true;
        }

        buttons.Children.Add(ok);

        var stack = new StackPanel { Margin = new Thickness(24, 14, 24, 22) };
        stack.Children.Add(new TextBlock { Text = message, Style = (Style)WpfApplication.Current.FindResource("Body") });
        stack.Children.Add(buttons);
        window.Content = stack;
        WindowCaption.Apply(window);
        window.ShowDialog();
        return result;
    }
}
