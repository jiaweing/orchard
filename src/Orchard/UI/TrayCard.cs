using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Orchard.Core.Layout;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// A small card that floats against the taskbar, near the tray: rounded, borderless, with a soft shadow, the same look
/// as the settings window. The battery panel (<see cref="BatteryFlyout"/>) and the "Restart to update" prompt
/// (<see cref="UpdatePrompt"/>) are both one of these; this class is the window, where it goes and how it appears.
/// </summary>
internal abstract class TrayCard : Window
{
    // Room around the card for its shadow (28 blur, 8 down), and the distance from the card to the screen edge (both in WPF units).
    private const double ShadowRoom = 36;
    private const double EdgeGap = 12;

    private readonly Border content;
    private readonly TranslateTransform slide = new();

    protected TrayCard(string title)
    {
        Theme.EnsureLoaded();

        Title = title;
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

        // The fill and its shadow are one layer and the content another, so the shadow never blurs the text.
        var fill = new Border
        {
            CornerRadius = new CornerRadius(22),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Direction = 270, Opacity = 0.18, Color = Colors.Black },
        };
        fill.SetResourceReference(Border.BackgroundProperty, "Flyout");
        content = new Border { Padding = new Thickness(8) };
        var card = new Grid { Margin = new Thickness(ShadowRoom), RenderTransform = slide };
        card.Children.Add(fill);
        card.Children.Add(content);
        Content = card;

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        SourceInitialized += (_, _) =>
        {
            // Keep the card out of Alt+Tab.
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() | WsExToolWindow));
        };
    }

    /// <summary>What the card shows, inside its padding.</summary>
    protected UIElement? CardContent
    {
        get => content.Child;
        set => content.Child = value;
    }

    /// <summary>Open the card with its centre on a point (screen pixels). Used by the UI preview.</summary>
    public void ShowCentredOn(System.Drawing.Point centre)
    {
        Refresh();
        Opacity = 1;
        Show();
        UpdateLayout();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (GetWindowRect(hwnd, out Rect r))
        {
            _ = SetWindowPos(hwnd, IntPtr.Zero, centre.X - ((r.Right - r.Left) / 2), centre.Y - ((r.Bottom - r.Top) / 2), 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
    }

    /// <summary>UI preview only: save the card, shadow included, as a PNG with a transparent background.</summary>
    public void SaveImage(string path, double scale)
    {
        Refresh();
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

    /// <summary>Bring what the card shows up to date. Called before it is laid out and shown.</summary>
    protected virtual void Refresh()
    {
    }

    /// <summary>
    /// Open the card against the taskbar, as close to <paramref name="near"/> (screen pixels) as fits on that screen,
    /// with a short fade. <paramref name="activate"/> gives it the keyboard; without it the window the user works in
    /// keeps the focus.
    /// </summary>
    protected void ShowAgainstTaskbar(System.Drawing.Point near, bool activate)
    {
        Refresh();
        Screen screen = Screen.FromPoint(near);
        Rectangle work = screen.WorkingArea;
        Rectangle bounds = screen.Bounds;

        // Lay out invisibly on the right screen first: the size in pixels depends on that screen's scale.
        Opacity = 0;
        ShowActivated = activate;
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
            (near.X, near.Y),
            (work.Left, work.Top, work.Right, work.Bottom),
            (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            (r.Right - r.Left - (2 * shadow), r.Bottom - r.Top - (2 * shadow)),
            gap);
        _ = SetWindowPos(hwnd, IntPtr.Zero, x - shadow, y - shadow, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

        if (activate)
        {
            Activate();
            _ = SetForegroundWindow(hwnd);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    /// <summary>Hide the card at once (no fade: it is gone by the time the next window takes the click).</summary>
    protected void HideCard()
    {
        BeginAnimation(OpacityProperty, null);
        Hide();
    }

    /// <summary>The Orchard mark and a line of text next to it: the top of every card.</summary>
    protected static StackPanel Brand(string text)
    {
        var mark = new ShapePath { Width = 18, Height = 18, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        mark.SetResourceReference(ShapePath.DataProperty, "OrchardMark");
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Fg");
        var name = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        brand.Children.Add(mark);
        brand.Children.Add(name);
        return brand;
    }

    protected static TextBlock Styled(string text, string style) =>
        new() { Text = text, Style = (Style)WpfApplication.Current.FindResource(style) };

    /// <summary>An icon drawn in a 24 box (a path in the Lucide style), stroked or filled with a theme brush.</summary>
    protected static FrameworkElement Glyph(string data, double size, bool fill, string brush)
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
