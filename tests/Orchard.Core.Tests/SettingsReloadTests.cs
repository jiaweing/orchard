using Orchard.Core.Drivers;
using Orchard.Core.Settings;

namespace Orchard.Core.Tests;

/// <summary>
/// #76: after a Windows reset Orchard started before the old settings file was copied back, ran on defaults and never
/// read the file again. Orchard now notices a settings file that appears or changes and loads it.
/// </summary>
public sealed class SettingsReloadTests : IDisposable
{
    private const string SavedSetup = """
        {
          "version": 1,
          "keyboard": {
            "modifierLayout": "SwapCommandOption",
            "useStandardFunctionKeys": true,
            "fnSubstitute": "RightOption",
            "shortcutAppSwitcher": false,
            "shortcutQuit": false,
            "shortcutSearch": false,
            "shortcutScreenshot": false,
            "shortcutLineNavigation": false,
            "shortcutWordNavigation": false
          }
        }
        """;

    private readonly string dir = Path.Combine(Path.GetTempPath(), "orchard-reload-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(dir, "Orchard", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AFileCopiedInAfterStartIsLoaded()
    {
        var store = new SettingsStore(FilePath);
        OrchardSettings running = store.Load();
        SettingsFileStamp known = SettingsFileStamp.Read(FilePath);
        Assert.False(store.LoadedFromFile);
        Assert.Contains("defaults", store.LoadNote, StringComparison.Ordinal);
        Assert.Equal(ModifierLayout.SwapCommandControl, running.Keyboard.ModifierLayout);
        Assert.False(SettingsFileStamp.ShouldReload(known, SettingsFileStamp.Read(FilePath)));

        // The old AppData comes back while Orchard runs.
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, SavedSetup);
        SettingsFileStamp now = SettingsFileStamp.Read(FilePath);
        Assert.True(SettingsFileStamp.ShouldReload(known, now));

        Assert.True(store.TryReload(out OrchardSettings? loaded, out string? problem));
        Assert.Null(problem);
        Assert.Equal(ModifierLayout.SwapCommandOption, loaded.Keyboard.ModifierLayout);
        Assert.True(loaded.Keyboard.UseStandardFunctionKeys);
        Assert.Equal(FnSubstitute.RightOption, loaded.Keyboard.FnSubstitute);
        Assert.False(loaded.Keyboard.ShortcutQuit);

        // Read once: the same file is not read again on the next check.
        Assert.False(SettingsFileStamp.ShouldReload(now, SettingsFileStamp.Read(FilePath)));
    }

    [Fact]
    public void OrchardsOwnSaveIsNotReadBack()
    {
        var store = new SettingsStore(FilePath);
        var settings = new OrchardSettings();
        store.Save(settings);
        SettingsFileStamp known = SettingsFileStamp.Read(FilePath);
        Assert.True(known.Exists);
        Assert.False(SettingsFileStamp.ShouldReload(known, SettingsFileStamp.Read(FilePath)));
    }

    [Fact]
    public void AChangedFileIsReadAgain()
    {
        var store = new SettingsStore(FilePath);
        store.Save(new OrchardSettings());
        SettingsFileStamp known = SettingsFileStamp.Read(FilePath);

        File.WriteAllText(FilePath, SavedSetup);
        File.SetLastWriteTimeUtc(FilePath, known.LastWriteUtc.AddSeconds(5));
        Assert.True(SettingsFileStamp.ShouldReload(known, SettingsFileStamp.Read(FilePath)));
    }

    [Fact]
    public void ADeletedFileKeepsTheSettingsInUse()
    {
        var store = new SettingsStore(FilePath);
        store.Save(new OrchardSettings());
        SettingsFileStamp known = SettingsFileStamp.Read(FilePath);
        File.Delete(FilePath);
        Assert.False(SettingsFileStamp.ShouldReload(known, SettingsFileStamp.Read(FilePath)));
    }

    [Fact]
    public void AHalfCopiedFileIsNotUsedAndNotRenamed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, SavedSetup[..40]);
        var store = new SettingsStore(FilePath);

        Assert.False(store.TryReload(out OrchardSettings? loaded, out string? problem));
        Assert.Null(loaded);
        Assert.StartsWith("not valid", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath + ".bad"));
    }

    [Fact]
    public void LoadSaysWhereSettingsCameFrom()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, SavedSetup);
        var store = new SettingsStore(FilePath);
        store.Load();
        Assert.True(store.LoadedFromFile);
        Assert.Equal("loaded from the settings file", store.LoadNote);

        File.WriteAllText(FilePath, "{ not json");
        store.Load();
        Assert.False(store.LoadedFromFile);
        Assert.Contains("settings.json.bad", store.LoadNote, StringComparison.Ordinal);
    }

    [Fact]
    public void SummaryNamesTheSettingsThatChangeKeys()
    {
        string defaults = SettingsSummary.Describe(new OrchardSettings());
        Assert.Contains("layout SwapCommandControl", defaults, StringComparison.Ordinal);
        Assert.Contains("standard F keys off", defaults, StringComparison.Ordinal);
        Assert.Contains("Mac shortcuts 6 of 6 on", defaults, StringComparison.Ordinal);

        string saved = SettingsSummary.Describe(SettingsStore.Deserialize(SavedSetup));
        Assert.Contains("layout SwapCommandOption", saved, StringComparison.Ordinal);
        Assert.Contains("standard F keys on", saved, StringComparison.Ordinal);
        Assert.Contains("Mac shortcuts 0 of 6 on", saved, StringComparison.Ordinal);
        Assert.Contains("Fn substitute RightOption", saved, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FnKeyMapping.LeftCtrl, LockKeyBehavior.Delete, ModifierLayout.SwapCommandOption)]
    [InlineData(FnKeyMapping.F24, LockKeyBehavior.Nothing, ModifierLayout.Native)]
    [InlineData(FnKeyMapping.None, LockKeyBehavior.Delete, ModifierLayout.SwapCommandControl)]
    public void DriverRestoreArgumentsRoundTrip(FnKeyMapping mapping, LockKeyBehavior lockKey, ModifierLayout layout)
    {
        string[] args = ["Orchard.exe", .. KeyboardDriverControl.RestoreSettingsArguments(mapping, lockKey, layout).Split(' ')];
        int index = Array.IndexOf(args, KeyboardDriverControl.RestoreSettingsSwitch);
        Assert.True(KeyboardDriverControl.TryParseRestoreArguments(args, index, out FnKeyMapping m, out LockKeyBehavior l, out ModifierLayout ml));
        Assert.Equal((mapping, lockKey, layout), (m, l, ml));
    }

    [Theory]
    [InlineData("--restore-globe-driver-settings")]
    [InlineData("--restore-globe-driver-settings LeftCtrl Delete")]
    [InlineData("--restore-globe-driver-settings LeftCtrl Delete Sideways")]
    [InlineData("--restore-globe-driver-settings leftctrl Delete Native")]
    public void DriverRestoreRejectsAnythingElse(string line)
    {
        string[] args = line.Split(' ');
        Assert.False(KeyboardDriverControl.TryParseRestoreArguments(args, 0, out _, out _, out _));
    }

    [Theory]
    [InlineData(KeyboardDriverStatus.Running, true, true)]
    [InlineData(KeyboardDriverStatus.Running, false, false)]
    [InlineData(KeyboardDriverStatus.NotRunning, true, false)]
    [InlineData(KeyboardDriverStatus.NotInstalled, true, false)]
    public void DriverRestoreIsOfferedOnlyWhenARunningDriverLostItsSettings(KeyboardDriverStatus status, bool missing, bool offer) =>
        Assert.Equal(offer, KeyboardDriverControl.ShouldOfferRestore(status, missing));
}
