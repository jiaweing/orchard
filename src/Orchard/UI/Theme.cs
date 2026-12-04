using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// Orchard's colours (zinc black and white), light and dark following the Windows app theme. The brushes live in the
/// WPF application resources under the keys below; styles are in Theme.xaml.
/// </summary>
internal static class Theme
{
    // Key, light, dark (RRGGBB).
    private static readonly (string Key, int Light, int Dark)[] Palette =
    [
        ("Bg", 0xFFFFFF, 0x09090B),
        ("Fg", 0x09090B, 0xFAFAFA),
        ("Muted", 0x71717A, 0xA1A1AA),
        ("Card", 0xF4F4F5, 0x18181B),
        ("Control", 0xFFFFFF, 0x27272A),
        ("ControlHover", 0xE8E8EA, 0x3F3F46),
        ("Btn2", 0xE4E4E7, 0x27272A),
        ("Btn2Hover", 0xD4D4D8, 0x3F3F46),
        ("PrimaryHover", 0x27272A, 0xE4E4E7),
        ("NavActive", 0xF0F0F1, 0x27272A),
        ("NavHover", 0xF7F7F8, 0x18181B),
        ("SwitchOff", 0xD4D4D8, 0x3F3F46),
        ("ThumbOff", 0xFFFFFF, 0xFAFAFA),
        ("Popup", 0xFFFFFF, 0x27272A),
        ("PopupHover", 0xF4F4F5, 0x3F3F46),
        ("Flyout", 0xFFFFFF, 0x18181B),
        ("Tile", 0xF4F4F5, 0x27272A),
        ("ScrollThumb", 0xD4D4D8, 0x3F3F46),
        ("Ring", 0xA1A1AA, 0x71717A),
        ("Danger", 0xDC2626, 0xF87171),
    ];

    private static SynchronizationContext? ui;
    private static bool subscribed;

    /// <summary>Set by the UI preview to show one theme without changing Windows.</summary>
    public static bool? ForceDark { get; set; }

    public static bool IsDark => ForceDark ?? !PersonalizeIsLight("AppsUseLightTheme", whenMissing: true);

    /// <summary>The taskbar's colour, which Windows sets apart from the app theme. Decides which tray icon is drawn.</summary>
    public static bool TaskbarIsLight => PersonalizeIsLight("SystemUsesLightTheme", whenMissing: false);

    /// <summary>Raised on the UI thread after Windows switched between light and dark.</summary>
    public static event Action? Changed;

    public static int Rgb(string key)
    {
        (string _, int light, int dark) = Palette.First(p => p.Key == key);
        return IsDark ? dark : light;
    }

    /// <summary>Create the WPF application object (Orchard runs a WinForms message loop) and load styles and colours once.</summary>
    public static void EnsureLoaded()
    {
        if (WpfApplication.Current is null)
        {
            _ = new WpfApplication { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        }

        WpfApplication app = WpfApplication.Current!;
        if (!app.Resources.Contains("Bg"))
        {
            ApplyBrushes(app);
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("/Orchard;component/UI/Theme.xaml", UriKind.Relative) });
        }

        Watch();
    }

    /// <summary>Follow Windows theme changes (also used by the tray menu, which is not WPF).</summary>
    public static void Watch()
    {
        if (subscribed)
        {
            return;
        }

        subscribed = true;
        ui = SynchronizationContext.Current;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Match the title bar to the window: dark caption when dark, caption colour equal to the background, no frame line.</summary>
    public static void ApplyTitleBar(System.Windows.Window window) => ApplyFrame(new WindowInteropHelper(window).Handle, "Bg", caption: true);

    /// <summary>
    /// Leave the title bar empty apart from the window buttons. The window shows its own name and mark in the sidebar;
    /// the taskbar and Alt+Tab still get the title and icon.
    /// </summary>
    public static void HideCaptionText(System.Windows.Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var options = new WtaOptions { Flags = WtncaNoDrawCaption | WtncaNoDrawIcon, Mask = WtncaNoDrawCaption | WtncaNoDrawIcon };
        _ = SetWindowThemeAttribute(hwnd, WtaNonClient, ref options, Marshal.SizeOf<WtaOptions>());
    }

    public static void ApplyFrame(IntPtr hwnd, string backgroundKey, bool caption)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        if (caption)
        {
            int bg = ColorRef(Rgb(backgroundKey));
            int fg = ColorRef(Rgb("Fg"));
            _ = DwmSetWindowAttribute(hwnd, DwmCaptionColor, ref bg, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmTextColor, ref fg, sizeof(int));
        }
        else
        {
            int round = DwmCornerRound;
            _ = DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref round, sizeof(int));
        }

        int none = DwmColorNone;
        _ = DwmSetWindowAttribute(hwnd, DwmBorderColor, ref none, sizeof(int));
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General)
        {
            return;
        }

        void Refresh()
        {
            if (WpfApplication.Current is { } app && app.Resources.Contains("Bg"))
            {
                ApplyBrushes(app);
            }

            Changed?.Invoke();
        }

        if (ui is null)
        {
            Refresh();
        }
        else
        {
            ui.Post(_ => Refresh(), null);
        }
    }

    private static void ApplyBrushes(WpfApplication app)
    {
        bool dark = IsDark;
        foreach ((string key, int light, int darkRgb) in Palette)
        {
            int rgb = dark ? darkRgb : light;
            var brush = new SolidColorBrush(MediaColor.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            app.Resources[key] = brush;
        }
    }

    private static bool PersonalizeIsLight(string valueName, bool whenMissing)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue(valueName) is int light ? light != 0 : whenMissing;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return whenMissing;
        }
    }

    // COLORREF is 0x00BBGGRR.
    private static int ColorRef(int rgb) => ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const int DwmCornerRound = 2;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);

    private const int WtaNonClient = 1;
    private const uint WtncaNoDrawCaption = 1;
    private const uint WtncaNoDrawIcon = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WtaOptions
    {
        public uint Flags;
        public uint Mask;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref WtaOptions options, int size);
}
