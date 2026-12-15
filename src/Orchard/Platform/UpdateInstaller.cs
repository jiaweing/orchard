using System.Diagnostics;
using System.Globalization;
using Orchard.Core.Updates;

namespace Orchard.Platform;

/// <summary>
/// The install half of an update: puts a downloaded, checked release in place of the running copy with no installer
/// window, console or administrator prompt (the install folder is the user's own), starts the new version, and tidies
/// up at its first start. Drivers are never installed here: only the driver's files next to Orchard.exe are replaced,
/// and the Keyboard tab offers the reinstall behind its usual prompt.
/// </summary>
internal static class UpdateInstaller
{
    /// <summary><c>Orchard.exe --after-update PID</c>: wait for the copy that installed the update to exit, then start as usual.</summary>
    public const string AfterUpdateSwitch = "--after-update";

    /// <summary>
    /// Put a downloaded, checked update in place of the running Orchard.exe (renamed aside: Windows lets a running exe be
    /// renamed, not deleted), refresh uninstall.ps1 and the driver files. The caller then exits and starts the new exe.
    /// False if there is nothing newer to install or it could not be put in place (the old files stay).
    /// </summary>
    public static bool TryInstallStaged(out Version? installed)
    {
        installed = null;
        if (!Updater.IsInstalledCopy || UpdateFiles.ReadReady() is not { } ready || ready.Version <= Updater.CurrentVersion)
        {
            return false;
        }

        if (!UpdateFiles.StagedExeMatches(ready))
        {
            AppLog.Write($"Update: the downloaded Orchard {ready.Version.ToString(3)} no longer matches its checksum; discarded.");
            UpdateFiles.Discard(ready.Version);
            return false;
        }

        LoadWhatTheSwapNeeds();
        if (!InstallFiles(UpdateFiles.StagedFolder(ready.Version), Path.GetDirectoryName(Environment.ProcessPath!)!))
        {
            return false;
        }

        // The new exe is in place, so the caller must start it whatever happens here.
        installed = ready.Version;
        try
        {
            try
            {
                UpdateFiles.WriteInstalledMarker(ready.Version);
                UpdateFiles.ClearReady();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("update marker", ex);
            }

            SetUninstallEntryVersion(ready.Version);
            AppLog.Write($"Update: installed Orchard {ready.Version.ToString(3)} over {Updater.CurrentVersion.ToString(3)}; restarting.");
        }
        catch (Exception ex)
        {
            AppLog.Error("update after the swap", ex);
        }

        return true;
    }

    /// <summary>
    /// Orchard is one self-contained file, and .NET reads each assembly inside it from Orchard.exe the first time it is
    /// used. Once the new exe has that name, an assembly not loaded yet cannot be found any more: at sign-in on
    /// 12 December 2026, Orchard 0.5.2 put 0.5.3 in place, then failed to load Microsoft.Win32.Registry for the Apps
    /// entry and closed before it started 0.5.3, so Orchard was off until the next sign-in. So before the swap, this
    /// compiles every method that runs after it and loads the .NET assemblies they use, with what those reference.
    /// Returns the names of the assemblies it made sure of.
    /// </summary>
    internal static IReadOnlyList<string> LoadWhatTheSwapNeeds()
    {
        foreach (Type type in new[] { typeof(UpdateInstaller), typeof(UpdateFiles), typeof(AppLog) })
        {
            PrepareMethods(type);
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<System.Reflection.Assembly>(
        [
            typeof(Microsoft.Win32.Registry).Assembly,
            typeof(Process).Assembly,
            typeof(System.ComponentModel.Win32Exception).Assembly,
            typeof(System.Text.Json.JsonSerializer).Assembly,
            typeof(System.Security.Cryptography.SHA256).Assembly,
        ]);
        while (queue.TryDequeue(out System.Reflection.Assembly? assembly))
        {
            string name = assembly.GetName().Name ?? string.Empty;
            if (!seen.Add(name))
            {
                continue;
            }

            names.Add(name);
            foreach (System.Reflection.AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                // .NET's own assemblies only (netstandard and mscorlib are facades over all of .NET: not needed).
                string refName = reference.Name ?? string.Empty;
                if (seen.Contains(refName) || refName is "netstandard" or "mscorlib" ||
                    !(refName.StartsWith("System", StringComparison.Ordinal) || refName.StartsWith("Microsoft.Win32", StringComparison.Ordinal)))
                {
                    continue;
                }

                try
                {
                    queue.Enqueue(System.Reflection.Assembly.Load(reference));
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException)
                {
                    AppLog.Error("update preload " + refName, ex);
                }
            }
        }

        return names;
    }

    private static void PrepareMethods(Type type)
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (System.Reflection.MethodBase method in type.GetMethods(all).Cast<System.Reflection.MethodBase>().Concat(type.GetConstructors(all)))
        {
            if (method.IsAbstract || method.ContainsGenericParameters)
            {
                continue;
            }

            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or TypeLoadException or IOException or BadImageFormatException)
            {
                AppLog.Error("update prepare " + type.Name + "." + method.Name, ex);
            }
        }

        foreach (Type nested in type.GetNestedTypes(all))
        {
            PrepareMethods(nested);
        }
    }

    /// <summary>
    /// Copy an unpacked update (<paramref name="staged"/>) into the install folder: the exe first (the running one is
    /// renamed to Orchard.exe.old and put back if the new one cannot take its place), then uninstall.ps1 and the driver
    /// files. False if the exe could not be replaced; the install folder is then as it was.
    /// </summary>
    internal static bool InstallFiles(string staged, string dir)
    {
        string exe = Path.Combine(dir, UpdatePackage.ExeName);
        string incoming = exe + ".new";
        string aside = AsideName(dir);
        try
        {
            File.Copy(Path.Combine(staged, UpdatePackage.ExeName), incoming, overwrite: true);
            File.Move(exe, aside);
            try
            {
                File.Move(incoming, exe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MoveBack(aside, exe);
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update install", ex);
            UpdateFiles.TryDelete(incoming);
            return false;
        }

        // The exe is in place. The rest is best effort: an old uninstall script or driver folder still works.
        TryCopy(Path.Combine(staged, UpdatePackage.UninstallScript), Path.Combine(dir, UpdatePackage.UninstallScript));
        ReplaceDriverFiles(Path.Combine(staged, UpdatePackage.KeyboardDriverFolder), Path.Combine(dir, UpdatePackage.KeyboardDriverFolder));
        return true;
    }

    /// <summary>
    /// Start the new exe once this process is gone. It waits for this process (<see cref="AfterUpdateSwitch"/>), so it
    /// takes over the single-instance lock; started from an elevated copy it is elevated too, like the copy it replaces.
    /// </summary>
    public static void StartNewVersion(bool openSettings = false)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{(openSettings ? string.Empty : "--background ")}{AfterUpdateSwitch} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!,
            })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Error("update restart", ex);
        }
    }

    /// <summary>
    /// Started with <see cref="AfterUpdateSwitch"/>: wait (up to two minutes, a busy PC can be slow to close an app) for
    /// the copy that installed the update to exit. True if this is such a start.
    /// </summary>
    public static bool WaitForPreviousCopy(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(AfterUpdateSwitch, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
        {
            return false;
        }

        try
        {
            using Process previous = Process.GetProcessById(pid);
            if (!previous.WaitForExit(120_000))
            {
                AppLog.Write("Update: the copy that installed this one is still running after two minutes.");
            }
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (InvalidOperationException)
        {
        }

        return true;
    }

    /// <summary>
    /// After an update, once at start: the version just installed (for the "Orchard updated" notice), or null. Also clears
    /// what the update left behind: the old exe, the old driver folder and downloads that are not newer than this version.
    /// </summary>
    public static Version? TakeInstalledNotice()
    {
        Version? notice = UpdateFiles.TakeInstalledMarker() == Updater.CurrentVersion ? Updater.CurrentVersion : null;
        CleanUp();
        RefreshUninstallEntryPublisher();
        return notice;
    }

    /// <summary>
    /// At every start: the update that brought this version was put in place by the older copy, whose code may not write
    /// today's publisher (0.5.5 and earlier left "Jia Wei Ng"). Fix the Setup entry if it names another publisher.
    /// A copy installed with install.ps1 has no entry and none is made.
    /// </summary>
    private static void RefreshUninstallEntryPublisher()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UpdatePackage.UninstallKey, writable: true);
            if (key is null || key.GetValue("Publisher") as string == UpdatePackage.Publisher)
            {
                return;
            }

            key.SetValue("Publisher", UpdatePackage.Publisher, Microsoft.Win32.RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Error("update uninstall entry publisher", ex);
        }
    }

    /// <summary>
    /// Installed with Orchard-Setup: show the new version and the current publisher in Settings, Apps (the installer's uninstall entry). A copy
    /// installed with install.ps1 has no entry and none is made.
    /// </summary>
    private static void SetUninstallEntryVersion(Version version)
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UpdatePackage.UninstallKey, writable: true);
            if (key is null)
            {
                return;
            }

            key.SetValue("DisplayVersion", version.ToString(3), Microsoft.Win32.RegistryValueKind.String);
            key.SetValue("MajorVersion", version.Major, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("MinorVersion", version.Minor, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("Publisher", UpdatePackage.Publisher, Microsoft.Win32.RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Error("update uninstall entry", ex);
        }
    }

    // The driver's files (scripts, INF, unsigned DLL) next to Orchard.exe. Swapped as a folder; if the folder is in use,
    // its files are overwritten instead.
    private static void ReplaceDriverFiles(string source, string target)
    {
        if (!File.Exists(Path.Combine(source, Core.Drivers.KeyboardDriverControl.InstallScript)))
        {
            return;
        }

        string fresh = target + ".new";
        string retired = target + ".old";
        try
        {
            UpdateFiles.DeleteFolder(fresh);
            UpdateFiles.DeleteFolder(retired);
            CopyFolder(source, fresh);
            if (Directory.Exists(target))
            {
                Directory.Move(target, retired);
            }

            Directory.Move(fresh, target);
            UpdateFiles.DeleteFolder(retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update driver files", ex);
            try
            {
                if (!Directory.Exists(target) && Directory.Exists(retired))
                {
                    Directory.Move(retired, target);
                }

                CopyFolder(source, target);
                UpdateFiles.DeleteFolder(fresh);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("update driver files (copy)", again);
            }
        }
    }

    private static void CleanUp()
    {
        if (!Updater.IsInstalledCopy)
        {
            return;
        }

        string dir = Path.GetDirectoryName(Environment.ProcessPath!)!;
        foreach (string old in SafeFiles(dir, UpdatePackage.ExeName + "*.old").Append(Path.Combine(dir, UpdatePackage.ExeName + ".new")))
        {
            UpdateFiles.TryDelete(old);
        }

        string driver = Path.Combine(dir, UpdatePackage.KeyboardDriverFolder);
        UpdateFiles.TryDeleteFolder(driver + ".old");
        UpdateFiles.TryDeleteFolder(driver + ".new");

        // Downloads for this version or older are done with. Keep a newer one that is ready.
        foreach (string folder in UpdateFiles.SafeFolders(UpdateFiles.Root))
        {
            if (Version.TryParse(Path.GetFileName(folder), out Version? v) && ReleaseFeed.Normalize(v) <= Updater.CurrentVersion)
            {
                UpdateFiles.TryDeleteFolder(folder);
            }
        }

        if (UpdateFiles.ReadReady() is { } ready && ready.Version <= Updater.CurrentVersion)
        {
            UpdateFiles.ClearReady();
        }
    }

    // Orchard.exe.old, or Orchard.exe.2.old if an older copy is still running from Orchard.exe.old.
    private static string AsideName(string dir)
    {
        for (int i = 1; ; i++)
        {
            string name = Path.Combine(dir, i == 1 ? UpdatePackage.ExeName + ".old" : $"{UpdatePackage.ExeName}.{i}.old");
            if (!File.Exists(name) || UpdateFiles.TryDelete(name))
            {
                return name;
            }
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string sub in Directory.GetDirectories(source))
        {
            CopyFolder(sub, Path.Combine(target, Path.GetFileName(sub)));
        }
    }

    // The new exe could not be put in place: give the old one its name back.
    private static void MoveBack(string aside, string exe)
    {
        try
        {
            File.Move(aside, exe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update rollback", ex);
        }
    }

    private static void TryCopy(string from, string to)
    {
        try
        {
            if (File.Exists(from))
            {
                File.Copy(from, to, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("update copy", ex);
        }
    }
}
