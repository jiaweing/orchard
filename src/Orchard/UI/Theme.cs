using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>
/// Orchard's colours (Luma: neutral greys), light and dark following the Windows app theme. The brushes live in the
/// WPF application resources under the keys below; styles are in Theme.xaml and Theme.Inputs.xaml. With "Mica background" on,
/// on Windows 11 the settings window sits on Mica (light or dark), and the few surfaces drawn straight on the window turn
/// partly transparent so the backdrop shows through. Off (the default), the window is solid.
/// </summary>
internal static class Theme
{
    // Key, light, dark (AARRGGBB; 0xFF alpha for solid colours).
    private static readonly (string Key, uint Light, uint Dark)[] Palette =
    [
        ("Bg", 0xFFF5F5F5, 0xFF0A0A0A),
        ("Fg", 0xFF0A0A0A, 0xFFFAFAFA),
        ("Muted", 0xFF737373, 0xFFA1A1A1),
        ("Card", 0xFFFFFFFF, 0xFF171717),
        ("Primary", 0xFF171717, 0xFFE5E5E5),
        ("SwitchOn", 0xFF171717, 0xFFFAFAFA),
        ("PrimaryFg", 0xFFFAFAFA, 0xFF171717),
        ("PrimaryHover", 0xFF333333, 0xFFD4D4D4),
        ("Btn2", 0xFFEBEBEB, 0xFF333333),
        ("Btn2Hover", 0xFFE0E0E0, 0xFF3D3D3D),
        ("GhostHover", 0xFFEBEBEB, 0xFF262626),
        ("Tile", 0xFFF5F5F5, 0xFF262626),
        ("SwitchOff", 0xFFE5E5E5, 0x26FFFFFF),
        ("SliderOff", 0xFFE5E5E5, 0x22FFFFFF),
        ("ThumbOff", 0xFFFFFFFF, 0xFFFAFAFA),
        ("ThumbOn", 0xFFFFFFFF, 0xFF171717),
        ("SliderThumb", 0xFFFFFFFF, 0xFFFFFFFF),
        ("Popup", 0xFFFFFFFF, 0xFF262626),
        ("PopupHover", 0xFFF5F5F5, 0xFF333333),
        ("NavActive", 0xFFFFFFFF, 0xFF262626),
        ("NavHover", 0x99FFFFFF, 0xFF171717),
        ("Flyout", 0xFFFFFFFF, 0xFF171717),
        ("ScrollThumb", 0xFFD4D4D4, 0xFF404040),
        ("Ring", 0xFFA1A1A1, 0xFF737373),
        ("Danger", 0xFFDC2626, 0xFFF87171),
        ("Frame", 0xFFD4D4D4, 0xFF333333),
    ];

    // Over Mica: cards and the nav pills let the backdrop tint through. In dark they are a faint white layer on the
    // dark Mica, as Windows 11's own cards are.
    private static readonly (string Key, uint Light, uint Dark)[] OverMica =
    [
        ("Card", 0xE6FFFFFF, 0x0FFFFFFF),
        ("NavActive", 0xFFFFFFFF, 0x1AFFFFFF),
        ("NavHover", 0x99FFFFFF, 0x0DFFFFFF),
    ];

    private static SynchronizationContext? ui;
    private static bool subscribed;

    /// <summary>Set by the UI preview to show one theme without changing Windows.</summary>
    public static bool? ForceDark { get; set; }

    /// <summary>Set by the UI preview to draw the solid Windows 10 look on Windows 11.</summary>
    public static bool ForceSolid { get; set; }

    public static bool IsDark => ForceDark ?? !PersonalizeIsLight("AppsUseLightTheme", whenMissing: true);

    /// <summary>Mica through DWMWA_SYSTEMBACKDROP_TYPE needs Windows 11 22H2 (build 22621) or later.</summary>
    public static bool MicaSupported => !ForceSolid && Environment.OSVersion.Version.Build >= 22621;

    /// <summary>
    /// The "Mica background" setting (<see cref="Core.Settings.OrchardSettings.Mica"/>). Changing it recolours the open
    /// windows at once: <see cref="Changed"/> fires, and the settings window redraws its backdrop.
    /// </summary>
    public static bool MicaEnabled
    {
        get => micaEnabled;
        set
        {
            if (micaEnabled == value)
            {
                return;
            }

            micaEnabled = value;
            Refresh();
        }
    }

    private static bool micaEnabled;

    /// <summary>Mica when turned on, in light and dark. Off, the window is solid: light grey, or near-black in dark.</summary>
    public static bool UseMica => MicaEnabled && MicaSupported;

    /// <summary>
    /// Windows 10 cannot colour the title bar (DWMWA_CAPTION_COLOR needs Windows 11, build 22000), so Orchard draws its own
    /// there (see <see cref="WindowCaption"/>). The UI preview's solid look draws it too.
    /// </summary>
    public static bool DrawsOwnCaption => ForceSolid || Environment.OSVersion.Version.Build < 22000;

    /// <summary>The taskbar's colour, which Windows sets apart from the app theme. Decides which tray icon is drawn.</summary>
    public static bool TaskbarIsLight => PersonalizeIsLight("SystemUsesLightTheme", whenMissing: false);

    /// <summary>Raised on the UI thread after Windows switched between light and dark.</summary>
    public static event Action? Changed;

    /// <summary>The solid colour (RRGGBB) of a key, for WinForms and DWM, which cannot take the WPF brushes.</summary>
    public static int Rgb(string key)
    {
        (string _, uint light, uint dark) = Palette.First(p => p.Key == key);
        return (int)((IsDark ? dark : light) & 0xFFFFFF);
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
            // The inputs come second: their focus ring is in Theme.xaml.
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("/Orchard;component/UI/Theme.xaml", UriKind.Relative) });
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("/Orchard;component/UI/Theme.Inputs.xaml", UriKind.Relative) });
            if (!CulturesAvailable())
            {
                app.Resources["TextFont"] = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
                app.Resources["DisplayFont"] = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
            }
        }

        Watch();
    }

    /// <summary>
    /// Allo Round, which ships inside Orchard, needs .NET's cultures: WPF lays out a font it loads from the app through
    /// MS.Internal.FontCache.MajorLanguages, whose type initializer creates cultures such as "en". Without them
    /// (globalization-invariant mode, for example DOTNET_SYSTEM_GLOBALIZATION_INVARIANT set on the PC) it fails for the
    /// rest of the process and no text could draw, so Orchard falls back to the Windows font, which has no such need.
    /// </summary>
    internal static bool CulturesAvailable()
    {
        try
        {
            _ = new System.Globalization.CultureInfo("en");
            return true;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return false;
        }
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

    /// <summary>
    /// Match the title bar to the window. With Mica on Windows 11 the whole window, title bar included, gets the Mica
    /// backdrop; otherwise Windows 11 paints the caption the solid background colour, and on Windows 10 the window draws its
    /// own caption (<see cref="WindowCaption"/>). Dark caption buttons and dark Mica when dark, no frame line.
    /// </summary>
    public static void ApplyTitleBar(System.Windows.Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (UseMica)
        {
            ApplyFrame(hwnd, backgroundKey: null, caption: true);
            SetBackdrop(hwnd, mica: true);
        }
        else
        {
            // Turn Mica off again when the switch was turned off while the window was open.
            if (MicaSupported)
            {
                SetBackdrop(hwnd, mica: false);
            }

            ApplyFrame(hwnd, "Bg", caption: true);
        }
    }

    private static void SetBackdrop(IntPtr hwnd, bool mica)
    {
        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target })
        {
            int bg = Rgb("Bg");
            target.BackgroundColor = mica ? System.Windows.Media.Colors.Transparent : MediaColor.FromRgb((byte)(bg >> 16), (byte)(bg >> 8), (byte)bg);
        }

        int edge = mica ? -1 : 0;
        var margins = new Margins { Left = edge, Right = edge, Top = edge, Bottom = edge };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
        int backdrop = mica ? DwmBackdropMica : DwmBackdropNone;
        _ = DwmSetWindowAttribute(hwnd, DwmSystemBackdropType, ref backdrop, sizeof(int));
    }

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

    /// <summary>Dark mode for the frame, caption colours (none: leave the caption to the backdrop), rounded corners for popups, no frame line.</summary>
    public static void ApplyFrame(IntPtr hwnd, string? backgroundKey, bool caption)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        if (caption)
        {
            int bg = backgroundKey is null ? DwmColorDefault : ColorRef(Rgb(backgroundKey));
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

        if (ui is null)
        {
            Refresh();
        }
        else
        {
            ui.Post(_ => Refresh(), null);
        }
    }

    private static void Refresh()
    {
        if (WpfApplication.Current is { } app && app.Resources.Contains("Bg"))
        {
            ApplyBrushes(app);
        }

        Changed?.Invoke();
    }

    private static void ApplyBrushes(WpfApplication app)
    {
        bool dark = IsDark;
        bool mica = UseMica;
        foreach ((string key, uint light, uint darkArgb) in Palette)
        {
            uint argb = dark ? darkArgb : light;
            if (mica && Array.FindIndex(OverMica, m => m.Key == key) is int i and >= 0)
            {
                argb = dark ? OverMica[i].Dark : OverMica[i].Light;
            }

            app.Resources[key] = Frozen(argb);
        }

        // The settings window's own background: clear over Mica, the solid colour without it.
        app.Resources["WindowBg"] = mica ? Frozen(0x00000000) : app.Resources["Bg"];

        // Cards and the active nav pill: a faint 0 1px 2px shadow in light, none in dark.
        app.Resources["CardShadow"] = dark ? null : CardShadow.Value;
    }

    private static readonly Lazy<System.Windows.Media.Effects.DropShadowEffect> CardShadow = new(() =>
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Direction = 270, Opacity = 0.06, Color = System.Windows.Media.Colors.Black };
        effect.Freeze();
        return effect;
    });

    private static SolidColorBrush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(MediaColor.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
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
    private const int DwmSystemBackdropType = 38;
    private const int DwmBackdropNone = 1;
    private const int DwmBackdropMica = 2;
    private const int DwmCornerRound = 2;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmColorDefault = unchecked((int)0xFFFFFFFF);

    private const int WtaNonClient = 1;
    private const uint WtncaNoDrawCaption = 1;
    private const uint WtncaNoDrawIcon = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WtaOptions
    {
        public uint Flags;
        public uint Mask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref WtaOptions options, int size);
}
