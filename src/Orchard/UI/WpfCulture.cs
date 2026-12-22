using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using Orchard.Platform;
using Binding = System.Windows.Data.Binding;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Orchard.UI;

/// <summary>
/// Makes sure WPF data bindings can get a culture, and checks that they work.
/// <para>
/// Every WPF binding converts its value with the culture of the target element's <c>Language</c>
/// (default "en-US"), through <see cref="XmlLanguage.GetSpecificCulture"/>. When .NET cannot create that
/// culture (Orchard 0.3.0 and 0.3.1 were published with <c>InvariantGlobalization</c>, where only the
/// invariant culture exists), that call throws "Cannot find non-neutral culture related to 'en-us'" on
/// the first binding that moves a value: opening a drop-down, or moving the mouse over a button. Uncaught,
/// that closed Orchard.
/// </para>
/// </summary>
internal static class WpfCulture
{
    private static readonly object Gate = new();
    private static string? applied;
    private static bool prepared;

    /// <summary>
    /// Keeps WPF's default language if its culture resolves, otherwise switches every element to the first
    /// language that does (the Windows display culture, then the invariant culture, which always works).
    /// Call once, on the UI thread, before any WPF element is created. Returns a line for the log.
    /// </summary>
    public static string Ensure()
    {
        lock (Gate)
        {
            if (applied is not null)
            {
                return applied;
            }

            XmlLanguage standard = (XmlLanguage)FrameworkElement.LanguageProperty.GetMetadata(typeof(FrameworkElement)).DefaultValue;
            if (Resolves(standard, out string? culture))
            {
                return applied = $"WPF language {standard.IetfLanguageTag} resolves to culture '{culture}'";
            }

            foreach (string tag in new[] { CultureInfo.CurrentUICulture.IetfLanguageTag, CultureInfo.CurrentCulture.IetfLanguageTag, string.Empty })
            {
                XmlLanguage candidate = XmlLanguage.GetLanguage(tag);
                if (Resolves(candidate, out culture))
                {
                    FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(candidate));
                    return applied = $"WPF language {standard.IetfLanguageTag} does not resolve on this system; using '{(tag.Length == 0 ? "invariant" : tag)}' (culture '{culture}')";
                }
            }

            return applied = $"WPF language {standard.IetfLanguageTag} does not resolve and no fallback did either";
        }
    }

    /// <summary>
    /// <see cref="Ensure"/> and <see cref="CheckBindings"/>, once, with the outcome in the log. Call on the UI thread before
    /// the first window: it loads WPF, so the tray icon and the key remapping do not wait for it at sign-in.
    /// </summary>
    public static void Prepare()
    {
        if (prepared)
        {
            return;
        }

        prepared = true;
        try
        {
            AppLog.Write(Ensure());
            if (CheckBindings() is { } problem)
            {
                AppLog.Write("WPF binding self-check FAILED: " + problem);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("WPF self-check", ex);
        }
    }

    /// <summary>
    /// Runs the two kinds of binding that crashed Orchard 0.3.1: a two-way binding written from the
    /// control (a drop-down's toggle button) and a one-way binding read into the control with a format.
    /// Returns null when both work, otherwise what failed. Needs an STA thread.
    /// </summary>
    public static string? CheckBindings()
    {
        try
        {
            var source = new CheckBox { IsChecked = false };
            var toggle = new ToggleButton();
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(CheckBox.IsChecked)) { Source = source, Mode = BindingMode.TwoWay });
            toggle.IsChecked = true;
            if (source.IsChecked != true)
            {
                return "a two-way binding did not pass its value back to the source";
            }

            var slider = new Slider { Minimum = 0, Maximum = 10_000, Value = 1234.5 };
            var text = new TextBlock();
            text.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "{0:N1}" });
            if (string.IsNullOrEmpty(text.Text))
            {
                return "a formatted binding produced no text";
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static bool Resolves(XmlLanguage language, out string? culture)
    {
        try
        {
            culture = language.GetSpecificCulture().Name;
            return true;
        }
        catch (InvalidOperationException)
        {
            culture = null;
            return false;
        }
    }
}
