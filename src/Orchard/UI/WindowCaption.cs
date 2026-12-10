using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// The title bar on Windows 10, which cannot colour its own (DWMWA_CAPTION_COLOR needs Windows 11): the window takes over
/// the frame with WindowChrome and draws a 32 px strip in its own background colour, with the minimise, maximise and close
/// buttons in the Windows 10 shapes. Dragging, double-click to maximise, snapping, Alt+Space and resizing still go through Windows.
/// </summary>
internal static class WindowCaption
{
    private const double CaptionHeight = 32;
    private const string GlyphMinimise = "";
    private const string GlyphMaximise = "";
    private const string GlyphRestore = "";
    private const string GlyphClose = "";

    /// <summary>Call once the window has its content and before it shows. Does nothing where Windows paints the caption.</summary>
    public static void Apply(Window window)
    {
        if (!Theme.DrawsOwnCaption || window.Content is not UIElement content)
        {
            return;
        }

        bool resizable = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = CaptionHeight,
            // One pixel of DWM frame keeps the Windows 10 drop shadow; the window's background paints over it.
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            ResizeBorderThickness = resizable ? SystemParameters.WindowResizeBorderThickness : new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        Button? maximise = null;
        if (window.ResizeMode != ResizeMode.NoResize)
        {
            buttons.Children.Add(CaptionButton(GlyphMinimise, "Minimise", "CaptionBtn", () => SystemCommands.MinimizeWindow(window)));
        }

        if (resizable)
        {
            maximise = CaptionButton(GlyphMaximise, "Maximise", "CaptionBtn", () =>
            {
                if (window.WindowState == WindowState.Maximized)
                {
                    SystemCommands.RestoreWindow(window);
                }
                else
                {
                    SystemCommands.MaximizeWindow(window);
                }
            });
            buttons.Children.Add(maximise);
        }

        buttons.Children.Add(CaptionButton(GlyphClose, "Close", "CaptionClose", () => SystemCommands.CloseWindow(window)));

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CaptionHeight) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        window.Content = null;
        Grid.SetRow(content, 1);
        layout.Children.Add(content);
        layout.Children.Add(buttons);

        // A hairline edge like the Windows 10 frame, dropped when maximised. Maximised windows reach past the screen by
        // the frame width, so the content moves in by that much.
        var frame = new Border { BorderThickness = new Thickness(1), Child = layout };
        frame.SetResourceReference(Border.BorderBrushProperty, "Frame");
        window.Content = frame;

        void OnState()
        {
            bool maximised = window.WindowState == WindowState.Maximized;
            frame.BorderThickness = maximised ? new Thickness(0) : new Thickness(1);
            frame.Padding = maximised ? MaximisedInset(window) : new Thickness(0);
            if (maximise is not null)
            {
                maximise.Content = maximised ? GlyphRestore : GlyphMaximise;
                AutomationProperties.SetName(maximise, maximised ? "Restore" : "Maximise");
            }
        }

        window.StateChanged += (_, _) => OnState();
        window.SourceInitialized += (_, _) => OnState();

        // Dim the glyphs while another window is active, as Windows does.
        window.Activated += (_, _) => buttons.Opacity = 1;
        window.Deactivated += (_, _) => buttons.Opacity = 0.45;
    }

    private static Button CaptionButton(string glyph, string name, string style, Action click)
    {
        var button = new Button { Content = glyph, Style = (Style)WpfApplication.Current.FindResource(style) };
        AutomationProperties.SetName(button, name);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += (_, _) => click();
        return button;
    }

    private static Thickness MaximisedInset(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        uint dpi = hwnd == IntPtr.Zero ? 96 : GetDpiForWindow(hwnd);
        if (dpi == 0)
        {
            dpi = 96;
        }

        int padded = GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
        double x = (GetSystemMetricsForDpi(SmCxFrame, dpi) + padded) * 96.0 / dpi;
        double y = (GetSystemMetricsForDpi(SmCyFrame, dpi) + padded) * 96.0 / dpi;
        return new Thickness(x, y, x, y);
    }

    private const int SmCxFrame = 32;
    private const int SmCyFrame = 33;
    private const int SmCxPaddedBorder = 92;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
