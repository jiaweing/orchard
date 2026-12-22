using System.IO;
using Orchard.Platform;

namespace Orchard.Tests;

/// <summary>
/// The file swap an update does in the install folder (UpdateInstaller.InstallFiles), on throwaway folders. A running exe is
/// open with delete sharing (Windows maps it that way), so it can be renamed but not deleted or overwritten.
/// </summary>
[Collection("AppLog.Folder")]
public sealed class UpdaterInstallTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "orchard-updater-test-" + Guid.NewGuid().ToString("N"));
    private readonly string install;
    private readonly string staged;

    public UpdaterInstallTests()
    {
        install = Path.Combine(root, "Programs", "Orchard");
        staged = Path.Combine(root, "updates", "0.4.0", "files");
        AppLog.Folder = Path.Combine(root, "logs");

        Write(install, "Orchard.exe", "old exe");
        Write(install, "uninstall.ps1", "old uninstall");
        Write(install, @"drivers\keyboard", "Install-OrchardKeyboardDriver.ps1", "old install script");
        Write(install, @"drivers\keyboard", "removed-in-new-version.txt", "stale");

        Write(staged, "Orchard.exe", "new exe");
        Write(staged, "uninstall.ps1", "new uninstall");
        Write(staged, @"drivers\keyboard", "Install-OrchardKeyboardDriver.ps1", "new install script");
        Write(staged, @"drivers\keyboard\prebuilt", "package.json", "{ \"driverVer\": \"12/09/2026,1.8.0.0\" }");
    }

    [Fact]
    public void ReplacesTheRunningExeAndTheDriverFiles()
    {
        bool ok;
        using (new FileStream(Path.Combine(install, "Orchard.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            ok = UpdateInstaller.InstallFiles(staged, install);
        }

        Assert.True(ok);
        Assert.Equal("new exe", Read(install, "Orchard.exe"));
        Assert.Equal("old exe", Read(install, "Orchard.exe.old"));
        Assert.False(File.Exists(Path.Combine(install, "Orchard.exe.new")));
        Assert.Equal("new uninstall", Read(install, "uninstall.ps1"));
        Assert.Equal("new install script", Read(install, @"drivers\keyboard\Install-OrchardKeyboardDriver.ps1"));
        Assert.True(File.Exists(Path.Combine(install, @"drivers\keyboard\prebuilt\package.json")));
        Assert.False(File.Exists(Path.Combine(install, @"drivers\keyboard\removed-in-new-version.txt")));
        Assert.False(Directory.Exists(Path.Combine(install, @"drivers\keyboard.old")));
        Assert.False(Directory.Exists(Path.Combine(install, @"drivers\keyboard.new")));
    }

    [Fact]
    public void LeavesEverythingAsItWasWhenTheExeCannotBeRenamed()
    {
        bool ok;
        using (new FileStream(Path.Combine(install, "Orchard.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ok = UpdateInstaller.InstallFiles(staged, install);
        }

        Assert.False(ok);
        Assert.Equal("old exe", Read(install, "Orchard.exe"));
        Assert.False(File.Exists(Path.Combine(install, "Orchard.exe.new")));
        Assert.False(File.Exists(Path.Combine(install, "Orchard.exe.old")));
        Assert.Equal("old uninstall", Read(install, "uninstall.ps1"));
        Assert.Equal("old install script", Read(install, @"drivers\keyboard\Install-OrchardKeyboardDriver.ps1"));
    }

    [Fact]
    public void AnOlderCopyStillRunningFromTheOldNameGetsANewAsideName()
    {
        // Like a running exe, the leftover can be renamed but not deleted (here: read-only).
        Write(install, "Orchard.exe.old", "older exe, still running");
        File.SetAttributes(Path.Combine(install, "Orchard.exe.old"), FileAttributes.ReadOnly);
        bool ok = UpdateInstaller.InstallFiles(staged, install);
        File.SetAttributes(Path.Combine(install, "Orchard.exe.old"), FileAttributes.Normal);

        Assert.True(ok);
        Assert.Equal("new exe", Read(install, "Orchard.exe"));
        Assert.Equal("old exe", Read(install, "Orchard.exe.2.old"));
    }

    [Fact]
    public void EverythingUsedAfterTheSwapIsLoadedBeforeIt()
    {
        // 12 December 2026, Orchard 0.5.2 at sign-in: Microsoft.Win32.Registry was first needed after the new exe had taken
        // the name Orchard.exe, could not be read from it any more, and the old copy closed before starting the new one.
        IReadOnlyList<string> loaded = UpdateInstaller.LoadWhatTheSwapNeeds();

        string[] needed =
        [
            "Microsoft.Win32.Registry",
            "System.Diagnostics.Process",
            typeof(System.ComponentModel.Win32Exception).Assembly.GetName().Name!,
            "System.Text.Json",
        ];
        foreach (string name in needed)
        {
            Assert.Contains(name, loaded);
        }

        var inProcess = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).ToHashSet();
        Assert.All(loaded, name => Assert.Contains(name, inProcess));
        Assert.DoesNotContain("PresentationFramework", loaded);
        Assert.DoesNotContain("System.Windows.Forms", loaded);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static void Write(string dir, string name, string text) => Write(dir, string.Empty, name, text);

    private static void Write(string dir, string sub, string name, string text)
    {
        string folder = Path.Combine(dir, sub);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string Read(string dir, string name) => File.ReadAllText(Path.Combine(dir, name));
}
