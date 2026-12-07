using Orchard.Core.Drivers;
using Orchard.Core.Settings;

namespace Orchard.Core.Tests;

/// <summary>
/// The C# side of the keyboard driver's FnMapping value. The same table is checked against the driver's
/// own parser in drivers/keyboard/tests/FnRemapTests.c (ParseMode_Names), so both read every value alike.
/// </summary>
public class KeyboardDriverTests
{
    [Theory]
    [InlineData(null, FnKeyMapping.LeftCtrl)]
    [InlineData("", FnKeyMapping.LeftCtrl)]
    [InlineData("LeftCtrl", FnKeyMapping.LeftCtrl)]
    [InlineData("leftctrl", FnKeyMapping.LeftCtrl)]
    [InlineData("F24", FnKeyMapping.F24)]
    [InlineData(" f24 ", FnKeyMapping.F24)]
    [InlineData("None", FnKeyMapping.None)]
    [InlineData("OFF", FnKeyMapping.None)]
    [InlineData("1", FnKeyMapping.F24)]
    [InlineData("2", FnKeyMapping.None)]
    [InlineData("0", FnKeyMapping.LeftCtrl)]
    [InlineData("F25", FnKeyMapping.LeftCtrl)]
    [InlineData("a-very-long-value-that-is-not-a-mapping-name", FnKeyMapping.LeftCtrl)]
    public void ParsesTextLikeTheDriver(string? text, FnKeyMapping expected) =>
        Assert.Equal(expected, KeyboardDriverSettings.Parse(text));

    [Theory]
    [InlineData(0, FnKeyMapping.LeftCtrl)]
    [InlineData(1, FnKeyMapping.F24)]
    [InlineData(2, FnKeyMapping.None)]
    [InlineData(99, FnKeyMapping.LeftCtrl)]
    [InlineData(-1, FnKeyMapping.LeftCtrl)]
    public void ParsesDwordLikeTheDriver(int value, FnKeyMapping expected) =>
        Assert.Equal(expected, KeyboardDriverSettings.Parse(value));

    [Fact]
    public void UnknownTypesMeanDefault() =>
        Assert.Equal(FnKeyMapping.LeftCtrl, KeyboardDriverSettings.Parse(new byte[] { 1 }));

    [Theory]
    [InlineData(FnKeyMapping.LeftCtrl)]
    [InlineData(FnKeyMapping.F24)]
    [InlineData(FnKeyMapping.None)]
    public void RegistryStringRoundTrips(FnKeyMapping mapping)
    {
        string s = KeyboardDriverSettings.ToRegistryString(mapping);
        Assert.Equal(mapping, KeyboardDriverSettings.Parse(s));
        Assert.Equal("-FnMapping " + s, KeyboardDriverSettings.InstallArguments(mapping));
    }

    [Fact]
    public void ConstantsMatchTheDriverAndScripts()
    {
        string root = FindRepoRoot();
        string settingsC = File.ReadAllText(Path.Combine(root, "drivers", "keyboard", "src", "Driver.h"));
        Assert.Contains(KeyboardDriverSettings.ParametersKey.Replace(@"\", @"\\"), settingsC);
        Assert.Contains($"L\"{KeyboardDriverSettings.MappingValueName}\"", settingsC);
        Assert.Contains($"L\"{KeyboardDriverSettings.LockValueName}\"", settingsC);
        Assert.Contains($"L\"{KeyboardDriverSettings.ModifierLayoutValueName}\"", settingsC);

        // The installer takes the same names as Orchard's setting, and the INF is the version that reads them.
        string install = File.ReadAllText(Path.Combine(root, "drivers", "keyboard", "Install-OrchardKeyboardDriver.ps1"));
        foreach (ModifierLayout layout in Enum.GetValues<ModifierLayout>())
        {
            Assert.Contains($"'{KeyboardDriverSettings.ToRegistryString(layout)}'", install);
        }

        Assert.Contains("-Name ModifierLayout", install);
        var driverVer = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(root, "drivers", "keyboard", "OrchardKeyboard.inf")), @"DriverVer\s*=\s*[0-9/]+,([0-9.]+)");
        Assert.True(KeyboardDriverSettings.AppliesModifierLayout(driverVer.Groups[1].Value), driverVer.Value);

        string inf = File.ReadAllText(Path.Combine(root, "drivers", "keyboard", "OrchardKeyboard.inf"));
        foreach (string id in KeyboardDriverSettings.HardwareIds.Concat(KeyboardDriverSettings.BluetoothHardwareIds))
        {
            Assert.Contains(id, inf);
        }

        foreach (string script in new[] { "Install-OrchardKeyboardDriver.ps1", "Uninstall-OrchardKeyboardDriver.ps1" })
        {
            string text = File.ReadAllText(Path.Combine(root, "drivers", "keyboard", script));
            foreach (string id in KeyboardDriverSettings.HardwareIds)
            {
                // Either listed as is, or built from the $Pids list: "USB\VID_05AC&PID_$_&MI_01" with '0320' in $Pids.
                var parts = System.Text.RegularExpressions.Regex.Match(id, @"^(USB\\VID_05AC&PID_)([0-9A-F]{4})(&MI_\d\d)$");
                Assert.True(parts.Success, id);
                bool literal = text.Contains($"'{id}'");
                bool built = text.Contains($"\"{parts.Groups[1].Value}$_{parts.Groups[3].Value}\"")
                    && System.Text.RegularExpressions.Regex.IsMatch(text, $@"\$Pids = @\([^)]*'{parts.Groups[2].Value}'");
                Assert.True(literal || built, $"{script} does not list {id}");
            }
        }
    }

    [Fact]
    public void EveryExitCodeHasItsOwnText()
    {
        int[] codes =
        [
            KeyboardDriverScriptResult.Ok, KeyboardDriverScriptResult.Failure, KeyboardDriverScriptResult.HashMismatch,
            KeyboardDriverScriptResult.SigningFailed, KeyboardDriverScriptResult.Conflict, KeyboardDriverScriptResult.Unsupported,
            KeyboardDriverScriptResult.NeedsAdmin, KeyboardDriverScriptResult.KeyboardNotOnUsb,
            KeyboardDriverScriptResult.DriverDidNotStart, KeyboardDriverScriptResult.NotConfirmed,
            KeyboardDriverScriptResult.KeyStuck, KeyboardDriverScriptResult.OneConnectionOnly,
        ];
        var texts = codes.Select(c => KeyboardDriverScriptResult.Describe(c)).ToList();
        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.DoesNotContain(texts, t => t.StartsWith("The script failed", StringComparison.Ordinal));
        Assert.Contains("42", KeyboardDriverScriptResult.Describe(42));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Orchard.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Orchard.slnx not found above the test folder.");
    }
}
