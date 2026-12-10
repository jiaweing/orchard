using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// The small "Restart to update" card that appears by the tray once an update is downloaded and checked. It never takes
/// the keyboard from the window you work in. "Restart to update" swaps the files and starts the new version in about a
/// second, with no installer window or administrator prompt; "Later" closes the card, and the update still installs
/// the next time the PC is left alone for a few minutes, at the next start, or from the tray menu.
/// </summary>
internal sealed class UpdatePrompt : TrayCard
{
    private readonly TextBlock title;

    public UpdatePrompt(Action restart)
        : base("Orchard update")
    {
        title = Styled(string.Empty, "Body");
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 14, 0, 0);

        TextBlock body = Styled("It is downloaded and checked. Orchard restarts in a second and your settings stay as they are.", "Hint");
        body.TextWrapping = TextWrapping.Wrap;
        body.Margin = new Thickness(0, 4, 0, 0);

        Button later = Btn("Later", "BtnGhost");
        later.Click += (_, _) => HideCard();
        Button now = Btn("Restart to update", "BtnPrimary");
        now.Margin = new Thickness(8, 0, 0, 0);
        now.Click += (_, _) =>
        {
            HideCard();
            restart();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(later);
        buttons.Children.Add(now);

        var stack = new StackPanel { Width = 312, Margin = new Thickness(12, 10, 12, 8) };
        stack.Children.Add(Brand("Orchard"));
        stack.Children.Add(title);
        stack.Children.Add(body);
        stack.Children.Add(buttons);
        CardContent = stack;

        AutomationProperties.SetName(this, "Orchard update ready");
        PreviewKeyDown += OnKey;
    }

    /// <summary>The version the card offers.</summary>
    public Version? Version { get; private set; }

    /// <summary>Show the card by the tray for <paramref name="version"/>, without taking the focus.</summary>
    public void ShowFor(Version version)
    {
        SetVersion(version);
        if (!IsVisible)
        {
            ShowAgainstTaskbar(TrayArea(), activate: false);
        }
    }

    /// <summary>UI preview only: the text for <paramref name="version"/>, without placing the card by the tray.</summary>
    public void SetVersion(Version version)
    {
        Version = version;
        title.Text = $"Version {version.ToString(3)} is ready";
    }

    /// <summary>Close the card if it is open (the update was installed or is no longer waiting).</summary>
    public void Dismiss()
    {
        if (IsVisible)
        {
            HideCard();
        }
    }

    /// <summary>
    /// Whether this is a bad moment for a pop-up: the PC is locked, a full-screen game, app or presentation is on, or
    /// Windows' quiet hour after setup. Windows asks apps not to pop up then. The card waits for the next minute instead.
    /// </summary>
    public static bool UserIsBusy()
    {
        try
        {
            // QUERY_USER_NOTIFICATION_STATE: 1 locked or screen saver, 2 busy (full screen), 3 Direct3D full screen,
            // 4 presentation mode, 6 quiet time after setup, 7 a full-screen Store app. 5 accepts notifications.
            return SHQueryUserNotificationState(out int state) == 0 && state is 1 or 2 or 3 or 4 or 6 or 7;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static Button Btn(string text, string style) =>
        new() { Content = text, Style = (Style)WpfApplication.Current.FindResource(style) };

    // The centre of the notification area, where the tray icon is (any taskbar edge). Else the bottom right corner of
    // the main screen's work area.
    private static System.Drawing.Point TrayArea()
    {
        IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
        IntPtr notify = taskbar == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify != IntPtr.Zero && GetWindowRect(notify, out NativeRect r) && r.Right > r.Left)
        {
            return new System.Drawing.Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        }

        Rectangle work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
        return new System.Drawing.Point(work.Right - 1, work.Bottom - 1);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideCard();
            e.Handled = true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? windowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
}
