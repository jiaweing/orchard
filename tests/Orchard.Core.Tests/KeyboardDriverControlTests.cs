using Orchard.Core.Drivers;
using Orchard.Core.Settings;

namespace Orchard.Core.Tests;

/// <summary>The Keyboard tab's globe key section: status, finding the driver scripts, and the elevated commands.</summary>
public class KeyboardDriverControlTests
{
    [Theory]
    [InlineData(false, false, KeyboardDriverStatus.NotInstalled)]
    [InlineData(true, false, KeyboardDriverStatus.NotRunning)]
    [InlineData(true, true, KeyboardDriverStatus.Running)]
    [InlineData(false, true, KeyboardDriverStatus.Running)] // a device on the driver is proof enough
    public void Status(bool installed, bool running, KeyboardDriverStatus expected) =>
        Assert.Equal(expected, KeyboardDriverControl.Evaluate(installed, running));

    [Fact]
    public void NotRunningSaysWhatToDo()
    {
        Assert.Contains("USB-C cable", KeyboardDriverControl.Describe(KeyboardDriverStatus.NotRunning, keyboardOnUsb: false), StringComparison.Ordinal);
        Assert.Contains("install again", KeyboardDriverControl.Describe(KeyboardDriverStatus.NotRunning, keyboardOnUsb: true), StringComparison.Ordinal);
        Assert.Equal("Not installed.", KeyboardDriverControl.Describe(KeyboardDriverStatus.NotInstalled, false));
        Assert.Equal("Installed and running.", KeyboardDriverControl.Describe(KeyboardDriverStatus.Running, true));
    }

    [Fact]
    public void LooksNextToTheExeFirstThenUpTheTree()
    {
        string[] folders = KeyboardDriverControl.CandidateFolders(@"D:\Code\orchard\src\Orchard\bin\Debug\net10.0-windows\").ToArray();

        Assert.Equal(@"D:\Code\orchard\src\Orchard\bin\Debug\net10.0-windows\drivers\keyboard", folders[0]);
        Assert.Contains(@"D:\Code\orchard\drivers\keyboard", folders);
        Assert.Equal(7, folders.Length);
    }

    [Fact]
    public void FindsTheInstalledCopyBeforeTheRepository()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Apps\Orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1",
            @"C:\Apps\Orchard\drivers\keyboard\Uninstall-OrchardKeyboardDriver.ps1",
            @"C:\Apps\drivers\keyboard\Install-OrchardKeyboardDriver.ps1",
            @"C:\Apps\drivers\keyboard\Uninstall-OrchardKeyboardDriver.ps1",
        };

        Assert.Equal(@"C:\Apps\Orchard\drivers\keyboard", KeyboardDriverControl.FindScripts(@"C:\Apps\Orchard", files.Contains));
    }

    [Fact]
    public void FindsTheRepositoryFromADevelopmentBuild()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1",
            @"D:\Code\orchard\drivers\keyboard\Uninstall-OrchardKeyboardDriver.ps1",
        };

        Assert.Equal(@"D:\Code\orchard\drivers\keyboard", KeyboardDriverControl.FindScripts(@"D:\Code\orchard\src\Orchard\bin\Debug\net10.0-windows", files.Contains));
    }

    [Fact]
    public void NeedsBothScripts()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Apps\Orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1" };

        Assert.Null(KeyboardDriverControl.FindScripts(@"C:\Apps\Orchard", files.Contains));
    }

    [Fact]
    public void ElevatedCommandRunsTheScriptAndReturnsItsExitCode()
    {
        string command = KeyboardDriverControl.ElevatedCommand(@"C:\Users\O'Neil\Orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1", "-FnMapping F24");

        Assert.Contains(@"-File 'C:\Users\O''Neil\Orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1' -FnMapping F24", command, StringComparison.Ordinal);
        Assert.Contains(@"WindowsPowerShell\v1.0\powershell.exe", command, StringComparison.Ordinal);
        Assert.Contains("$code = $LASTEXITCODE", command, StringComparison.Ordinal);
        Assert.EndsWith("exit $code" + Environment.NewLine, command, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FnKeyMapping.LeftCtrl, "-FnMapping LeftCtrl", "--set-globe-key LeftCtrl")]
    [InlineData(FnKeyMapping.F24, "-FnMapping F24", "--set-globe-key F24")]
    [InlineData(FnKeyMapping.None, "-FnMapping None", "--set-globe-key None")]
    public void MappingArguments(FnKeyMapping mapping, string install, string helper)
    {
        Assert.Equal(install, KeyboardDriverControl.InstallArguments(mapping));
        Assert.Equal(helper, KeyboardDriverControl.SetMappingArguments(mapping));
        Assert.True(KeyboardDriverControl.TryParseMappingArgument(helper.Split(' ')[1], out FnKeyMapping parsed));
        Assert.Equal(mapping, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("f24")]
    [InlineData("1")]
    [InlineData("Off")]
    [InlineData("F24; rm")]
    public void HelperWritesOnlyTheThreeNames(string? argument) =>
        Assert.False(KeyboardDriverControl.TryParseMappingArgument(argument, out _));

    [Fact]
    public void ChoicesMatchTheDriverValues()
    {
        Assert.Equal([FnKeyMapping.LeftCtrl, FnKeyMapping.F24, FnKeyMapping.None], KeyboardDriverControl.MappingChoices.Select(c => c.Value));
        Assert.Equal(["Ctrl", "Fn layer (F24)", "Nothing"], KeyboardDriverControl.MappingChoices.Select(c => c.Text));
        foreach ((FnKeyMapping value, string _) in KeyboardDriverControl.MappingChoices)
        {
            Assert.Equal(value, KeyboardDriverSettings.Parse(KeyboardDriverSettings.ToRegistryString(value)));
        }
    }

    // Driver 1.6.0.0: the lock key's LockMapping value.
    [Theory]
    [InlineData(LockKeyBehavior.Delete, "-FnMapping LeftCtrl -LockMapping Delete", "--set-lock-key Delete")]
    [InlineData(LockKeyBehavior.Nothing, "-FnMapping LeftCtrl -LockMapping None", "--set-lock-key None")]
    public void LockArguments(LockKeyBehavior lockKey, string install, string helper)
    {
        Assert.Equal(install, KeyboardDriverControl.InstallArguments(FnKeyMapping.LeftCtrl, lockKey));
        Assert.Equal(helper, KeyboardDriverControl.SetLockArguments(lockKey));
        Assert.True(KeyboardDriverControl.TryParseLockArgument(helper.Split(' ')[1], out LockKeyBehavior parsed));
        Assert.Equal(lockKey, parsed);
        Assert.Equal(lockKey, KeyboardDriverSettings.ParseLock(KeyboardDriverSettings.ToRegistryString(lockKey)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("delete")]
    [InlineData("Nothing")]
    [InlineData("Backspace")]
    [InlineData("None; rm")]
    public void LockHelperWritesOnlyDeleteOrNone(string? argument) =>
        Assert.False(KeyboardDriverControl.TryParseLockArgument(argument, out _));

    /// <summary>Mirrors FnRemapParseLockMode / FnRemapLockModeFromNumber in drivers/keyboard/src/FnRemap.c.</summary>
    [Theory]
    [InlineData(null, LockKeyBehavior.Delete)]
    [InlineData("", LockKeyBehavior.Delete)]
    [InlineData("Delete", LockKeyBehavior.Delete)]
    [InlineData("0", LockKeyBehavior.Delete)]
    [InlineData("Backspace", LockKeyBehavior.Delete)]
    [InlineData("None", LockKeyBehavior.Nothing)]
    [InlineData(" none ", LockKeyBehavior.Nothing)]
    [InlineData("OFF", LockKeyBehavior.Nothing)]
    [InlineData("Nothing", LockKeyBehavior.Nothing)]
    [InlineData("1", LockKeyBehavior.Nothing)]
    [InlineData("a-very-long-value-that-is-not-a-mapping-name", LockKeyBehavior.Delete)]
    public void LockValueIsReadLikeTheDriver(string? value, LockKeyBehavior expected) =>
        Assert.Equal(expected, KeyboardDriverSettings.ParseLock(value));

    [Fact]
    public void LockDwordIsReadLikeTheDriver()
    {
        Assert.Equal(LockKeyBehavior.Delete, KeyboardDriverSettings.ParseLock(0));
        Assert.Equal(LockKeyBehavior.Nothing, KeyboardDriverSettings.ParseLock(1));
        Assert.Equal(LockKeyBehavior.Delete, KeyboardDriverSettings.ParseLock(7));
        Assert.Equal("LockMapping", KeyboardDriverSettings.LockValueName);
    }

    // Driver 1.7.0.0: the modifier layout the driver applies.

    /// <summary>Mirrors FnRemapParseModifierLayout / FnRemapModifierLayoutFromNumber in drivers/keyboard/src/FnRemap.c.</summary>
    [Theory]
    [InlineData(null, ModifierLayout.Native)]
    [InlineData("", ModifierLayout.Native)]
    [InlineData("Native", ModifierLayout.Native)]
    [InlineData("None", ModifierLayout.Native)]
    [InlineData("0", ModifierLayout.Native)]
    [InlineData("SwapCommandOption", ModifierLayout.SwapCommandOption)]
    [InlineData(" swapcommandoption ", ModifierLayout.SwapCommandOption)]
    [InlineData("2", ModifierLayout.SwapCommandOption)]
    [InlineData("SwapCommandControl", ModifierLayout.SwapCommandControl)]
    [InlineData("1", ModifierLayout.SwapCommandControl)]
    [InlineData("SwapOptionCommand", ModifierLayout.Native)]
    [InlineData("a-very-long-value-that-is-not-a-layout-name", ModifierLayout.Native)]
    public void ModifierLayoutIsReadLikeTheDriver(string? value, ModifierLayout expected) =>
        Assert.Equal(expected, KeyboardDriverSettings.ParseModifierLayout(value));

    [Fact]
    public void ModifierLayoutDwordIsReadLikeTheDriver()
    {
        Assert.Equal(ModifierLayout.Native, KeyboardDriverSettings.ParseModifierLayout(0));
        Assert.Equal(ModifierLayout.SwapCommandControl, KeyboardDriverSettings.ParseModifierLayout(1));
        Assert.Equal(ModifierLayout.SwapCommandOption, KeyboardDriverSettings.ParseModifierLayout(2));
        Assert.Equal(ModifierLayout.Native, KeyboardDriverSettings.ParseModifierLayout(3));
        Assert.Equal("ModifierLayout", KeyboardDriverSettings.ModifierLayoutValueName);
    }

    [Theory]
    [InlineData(ModifierLayout.Native)]
    [InlineData(ModifierLayout.SwapCommandOption)]
    [InlineData(ModifierLayout.SwapCommandControl)]
    public void ModifierLayoutRoundTrips_AndTheHelperTakesOnlyThoseNames(ModifierLayout layout)
    {
        string text = KeyboardDriverSettings.ToRegistryString(layout);
        Assert.Equal(layout, KeyboardDriverSettings.ParseModifierLayout(text));
        Assert.Equal("--set-modifier-layout " + text, KeyboardDriverControl.SetModifierLayoutArguments(layout));
        Assert.True(KeyboardDriverControl.TryParseModifierLayoutArgument(text, out ModifierLayout parsed));
        Assert.Equal(layout, parsed);
        Assert.EndsWith(" -ModifierLayout " + text, KeyboardDriverControl.InstallArguments(FnKeyMapping.LeftCtrl, LockKeyBehavior.Delete, layout), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("swapcommandoption")]
    [InlineData("2")]
    [InlineData("Native; rm")]
    public void ModifierLayoutHelperRejectsAnythingElse(string? argument) =>
        Assert.False(KeyboardDriverControl.TryParseModifierLayoutArgument(argument, out _));

    [Fact]
    public void InstallArgumentsCarryAllThreeSettings() =>
        Assert.Equal("-FnMapping F24 -LockMapping None -ModifierLayout SwapCommandOption",
            KeyboardDriverControl.InstallArguments(FnKeyMapping.F24, LockKeyBehavior.Nothing, ModifierLayout.SwapCommandOption));

    [Theory]
    [InlineData("1.7.0.0", true)]
    [InlineData("1.7.1.0", true)]
    [InlineData("2.0.0.0", true)]
    [InlineData("1.6.0.0", false)]
    [InlineData("1.5.0.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("garbage", false)]
    public void OnlyDriver17AndLaterSwapsTheModifiers(string? version, bool expected) =>
        Assert.Equal(expected, KeyboardDriverSettings.AppliesModifierLayout(version));

    // Orchard 0.3.8: one install covers the cable and Bluetooth.

    [Theory]
    [InlineData("""{"confirmed":true,"transports":["Usb","Bluetooth"]}""", "Usb,Bluetooth")]
    [InlineData("""{"confirmed":true,"transports":["Bluetooth"]}""", "Bluetooth")]
    [InlineData("""{"confirmed":true,"transports":"Usb"}""", "Usb")]
    [InlineData("""{"confirmed":true,"transports":["usb","USB","Serial"]}""", "Usb")]
    [InlineData("""{"confirmed":false,"transports":["Usb"]}""", null)]
    [InlineData("""{"confirmed":true}""", null)]
    [InlineData("""{"confirmed":true,"transports":[]}""", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TransportsComeFromTheConfirmedStateFile(string? json, string? expected)
    {
        IReadOnlyList<string>? transports = KeyboardDriverControl.ParseTransports(json);
        Assert.Equal(expected, transports is null ? null : string.Join(",", transports));
    }

    [Fact]
    public void StatusSaysWhichConnectionsAreCovered()
    {
        Assert.Equal("Installed and running, on the cable and over Bluetooth.",
            KeyboardDriverControl.Describe(KeyboardDriverStatus.Running, true, ["Usb", "Bluetooth"]));
        Assert.Contains("USB-C cable only", KeyboardDriverControl.Describe(KeyboardDriverStatus.Running, true, ["Usb"]), StringComparison.Ordinal);
        Assert.Contains("Bluetooth only", KeyboardDriverControl.Describe(KeyboardDriverStatus.Running, false, ["Bluetooth"]), StringComparison.Ordinal);
        Assert.Contains("Bluetooth only", KeyboardDriverControl.Describe(KeyboardDriverStatus.NotRunning, false, ["Bluetooth"]), StringComparison.Ordinal);
        Assert.Equal("Installed and running.", KeyboardDriverControl.Describe(KeyboardDriverStatus.Running, true, null));
        Assert.Equal("Not installed.", KeyboardDriverControl.Describe(KeyboardDriverStatus.NotInstalled, false, ["Usb"]));
    }

    [Fact]
    public void ExitCodesForBothConnections()
    {
        Assert.Equal(12, KeyboardDriverScriptResult.OneConnectionOnly);
        Assert.Contains("one connection only", KeyboardDriverScriptResult.Describe(KeyboardDriverScriptResult.OneConnectionOnly), StringComparison.Ordinal);
        string notFound = KeyboardDriverScriptResult.Describe(KeyboardDriverScriptResult.KeyboardNotOnUsb);
        Assert.Contains("Bluetooth", notFound, StringComparison.Ordinal);
        Assert.DoesNotContain("-Transport", notFound, StringComparison.Ordinal);
    }
}
