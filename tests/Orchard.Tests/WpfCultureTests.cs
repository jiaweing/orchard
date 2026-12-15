using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Orchard.UI;

namespace Orchard.Tests;

/// <summary>
/// The crash of Orchard 0.3.0 and 0.3.1 (Application log, 4 and 5 December 2026): "Cannot find non-neutral
/// culture related to 'en-us'" from XmlLanguage.GetSpecificCulture in a WPF binding, because the release was
/// published with InvariantGlobalization. This test process runs with InvariantGlobalization too.
/// </summary>
public class WpfCultureTests
{
    // One test on purpose: WpfCulture.Ensure changes WPF's default language for the whole process, so the
    // "before" and "after" checks must run in this order.
    [Fact]
    public void Bindings_crash_without_cultures_and_work_after_Ensure()
    {
        RunSta(() =>
        {
            Assert.Throws<CultureNotFoundException>(() => new CultureInfo("en-US")); // really no cultures here

            AssertCultureCrash(WpfCulture.CheckBindings());

            // The crash as Jia Wei met it on 6 December 2026 (Orchard 0.3.1): Keyboard tab, open the drop-down.
            AssertCultureCrash(SettingsWindow.CheckDropDownsOnPage("Keyboard"));

            // Allo Round cannot draw without cultures (WPF's MajorLanguages fails for good), so the window took the Windows font.
            Assert.False(Theme.CulturesAvailable());
            var font = (System.Windows.Media.FontFamily)System.Windows.Application.Current.Resources["TextFont"];
            Assert.Equal("Segoe UI Variable Text, Segoe UI", font.Source);

            string note = WpfCulture.Ensure();
            Assert.Contains("does not resolve", note, StringComparison.Ordinal);
            Assert.Null(WpfCulture.CheckBindings());
            Assert.Equal(note, WpfCulture.Ensure()); // a second call changes nothing

            // After the fix every drop-down on the Keyboard and Trackpad tabs opens and closes.
            Assert.Null(SettingsWindow.CheckDropDownsOnPage("Keyboard"));
            Assert.Null(SettingsWindow.CheckDropDownsOnPage("Trackpad"));

            // Issue #47: the same drop-downs open and close from the keyboard (focus, F4, Escape) without a crash.
            Assert.Null(SettingsWindow.CheckDropDownsOnPage("Keyboard", keyboard: true));
            Assert.Null(SettingsWindow.CheckDropDownsOnPage("Trackpad", keyboard: true));
        });
    }

    // Prints the whole failure when it is a different one (Assert.Contains cuts the text at 40 characters).
    private static void AssertCultureCrash(string? failure)
    {
        Assert.NotNull(failure);
        Assert.True(failure.Contains("Cannot find non-neutral culture related to 'en-us'", StringComparison.Ordinal), "Expected the culture crash, got: " + failure);
    }

    [Fact]
    public void Release_build_keeps_cultures()
    {
        XDocument project = XDocument.Load(Path.Combine(RepoRoot(), "src", "Orchard", "Orchard.csproj"));
        foreach (XElement e in project.Descendants("InvariantGlobalization"))
        {
            Assert.NotEqual("true", e.Value.Trim(), StringComparer.OrdinalIgnoreCase);
        }
    }

    // From the test's output folder up to the folder with Orchard.slnx (CI builds map source paths to /_/,
    // so the caller's file path cannot be used).
    private static string RepoRoot()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "Orchard.slnx")))
            {
                return d.FullName;
            }
        }

        throw new DirectoryNotFoundException("Orchard.slnx not found above " + AppContext.BaseDirectory);
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
