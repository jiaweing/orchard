using Orchard.Core.Drivers;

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
}
