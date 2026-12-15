using Orchard.Core.Drivers;
using Orchard.Core.Settings;
using Orchard.Core.Updates;

namespace Orchard.Core.Tests;

public class UpdateTests
{
    private const string ZipHash = "4452536ebc7ec397759c2ec2808ab352cdf6229c84190d17a9675d658f0d3e05";

    // The shape of GET /repos/jiaweing/orchard/releases, trimmed to what the updater reads.
    private static string Release(string tag, bool draft = false, bool prerelease = true, string? digest = "sha256:" + ZipHash, string? zipName = null, string? host = null, bool sums = true)
    {
        string version = tag.TrimStart('v');
        string baseUrl = (host ?? "https://github.com/jiaweing/orchard") + "/releases/download/" + tag + "/";
        string zip = zipName ?? $"Orchard-{version}-win-x64.zip";
        string digestJson = digest is null ? string.Empty : $"\"digest\": \"{digest}\",";
        string sumsJson = sums
            ? $$""", { "name": "SHA256SUMS.txt", "size": 512, "browser_download_url": "{{baseUrl}}SHA256SUMS.txt" }"""
            : string.Empty;
        return $$"""
            {
              "tag_name": "{{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
              "html_url": "https://github.com/jiaweing/orchard/releases/tag/{{tag}}",
              "assets": [
                { "name": "{{zip}}", "size": 64368812, {{digestJson}} "browser_download_url": "{{baseUrl}}{{zip}}" },
                { "name": "Orchard-{{version}}-win-arm64.zip", "size": 59319719, "browser_download_url": "{{baseUrl}}Orchard-{{version}}-win-arm64.zip" }
                {{sumsJson}}
              ]
            }
            """;
    }

    private static string Feed(params string[] releases) => "[" + string.Join(",", releases) + "]";

    [Fact]
    public void PicksTheNewestNewerReleaseIncludingPreReleases()
    {
        UpdateCandidate? c = ReleaseFeed.FindNewer(Feed(Release("v0.3.8"), Release("v0.4.1"), Release("v0.4.0")), new Version(0, 3, 8, 0), "win-x64");

        Assert.NotNull(c);
        Assert.Equal(new Version(0, 4, 1), c.Version);
        Assert.Equal("Orchard-0.4.1-win-x64.zip", c.ZipName);
        Assert.Equal("https://github.com/jiaweing/orchard/releases/download/v0.4.1/Orchard-0.4.1-win-x64.zip", c.ZipUrl.AbsoluteUri);
        Assert.Equal("https://github.com/jiaweing/orchard/releases/download/v0.4.1/SHA256SUMS.txt", c.SumsUrl.AbsoluteUri);
        Assert.Equal(ZipHash, c.ZipDigest);
        Assert.Equal(64368812, c.ZipSize);
    }

    [Fact]
    public void PicksTheZipForThisCpu()
    {
        UpdateCandidate? c = ReleaseFeed.FindNewer(Feed(Release("v0.3.9")), new Version(0, 3, 8), "win-arm64");
        Assert.Equal("Orchard-0.3.9-win-arm64.zip", c?.ZipName);
        Assert.Null(c?.ZipDigest); // the arm64 asset in the sample has no digest
    }

    [Fact]
    public void NothingWhenUpToDateOrNewer()
    {
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.3.8"), Release("v0.3.7")), new Version(0, 3, 8, 0), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.3.8")), new Version(0, 4, 0), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer("[]", new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer("{\"message\": \"Not Found\"}", new Version(0, 3, 8), "win-x64"));
    }

    [Fact]
    public void SkipsDraftsSuffixedTagsAndIncompleteReleases()
    {
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", draft: true)), new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0-beta")), new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", sums: false)), new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", zipName: "Orchard-win-x64.zip")), new Version(0, 3, 8), "win-x64"));

        // A newer but broken release does not hide an older good one.
        UpdateCandidate? c = ReleaseFeed.FindNewer(Feed(Release("v0.5.0", sums: false), Release("v0.4.0")), new Version(0, 3, 8), "win-x64");
        Assert.Equal(new Version(0, 4, 0), c?.Version);
    }

    [Fact]
    public void OnlyDownloadsFromThisRepositorysReleases()
    {
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", host: "https://github.com/someone/orchard")), new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", host: "http://github.com/jiaweing/orchard")), new Version(0, 3, 8), "win-x64"));
        Assert.Null(ReleaseFeed.FindNewer(Feed(Release("v0.4.0", host: "https://github.com.evil.example/jiaweing/orchard")), new Version(0, 3, 8), "win-x64"));

        Assert.True(ReleaseFeed.IsTrustedDownload(new Uri("https://github.com/jiaweing/orchard/releases/download/v0.4.0/SHA256SUMS.txt"), "v0.4.0"));
        Assert.False(ReleaseFeed.IsTrustedDownload(new Uri("https://github.com/jiaweing/orchard/releases/download/v0.3.0/SHA256SUMS.txt"), "v0.4.0"));
        Assert.False(ReleaseFeed.IsTrustedDownload(null, "v0.4.0"));
    }

    [Fact]
    public void IgnoresAMalformedDigest()
    {
        UpdateCandidate? c = ReleaseFeed.FindNewer(Feed(Release("v0.4.0", digest: "md5:abc")), new Version(0, 3, 8), "win-x64");
        Assert.NotNull(c);
        Assert.Null(c.ZipDigest);
    }

    [Theory]
    [InlineData("v0.3.9", true)]
    [InlineData("v10.20.300", true)]
    [InlineData("0.3.9", false)]
    [InlineData("v0.3", false)]
    [InlineData("v0.3.9-rc1", false)]
    [InlineData("v0.3.9 ", false)]
    [InlineData(null, false)]
    public void ParsesPlainVersionTags(string? tag, bool ok) => Assert.Equal(ok, ReleaseFeed.TryParseTag(tag, out _));

    [Fact]
    public void ReadsTheChecksumFileAsReleaseScriptWritesIt()
    {
        string sums = string.Join("\r\n",
            "343eee06b86fad56c0f9231d202684ac72eabf889f132ce6b8cefbb0e33397c2  install.ps1",
            ZipHash.ToUpperInvariant() + "  Orchard-0.3.8-win-x64.zip",
            "3c972735adf6a1ddfaecef6a9f5a89ab4c18fb3ea1e3c77a3c0880c8a52cc91d *Orchard-arm64.exe",
            string.Empty);

        Assert.Equal(ZipHash, Sha256Sums.Find(sums, "Orchard-0.3.8-win-x64.zip"));
        Assert.Equal("3c972735adf6a1ddfaecef6a9f5a89ab4c18fb3ea1e3c77a3c0880c8a52cc91d", Sha256Sums.Find(sums, "Orchard-arm64.exe"));
        Assert.Null(Sha256Sums.Find(sums, "Orchard-0.3.8-win-arm64.zip"));
        Assert.Null(Sha256Sums.Find(sums, "orchard-0.3.8-win-x64.zip"));
    }

    [Fact]
    public void ChecksumFileWithTwoDifferentLinesForAFileIsRejected()
    {
        string sums = ZipHash + "  a.zip\n" + new string('0', 64) + "  a.zip\n";
        Assert.Null(Sha256Sums.Find(sums, "a.zip"));
        Assert.Null(Sha256Sums.Find("nothash  a.zip", "a.zip"));
    }

    [Fact]
    public void ChecksAtMostEveryFewHours()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdatePolicy.CheckInterval >= TimeSpan.FromHours(3));
        Assert.True(UpdatePolicy.IsCheckDue(null, now));
        Assert.False(UpdatePolicy.IsCheckDue(now - TimeSpan.FromHours(1), now));
        Assert.False(UpdatePolicy.IsCheckDue(now - UpdatePolicy.CheckInterval + TimeSpan.FromMinutes(1), now));
        Assert.True(UpdatePolicy.IsCheckDue(now - UpdatePolicy.CheckInterval, now));

        // The clock went back a day: check rather than wait a day.
        Assert.True(UpdatePolicy.IsCheckDue(now + TimeSpan.FromDays(1), now));
    }

    [Fact]
    public void InstallsQuietlyOnlyWhenNobodyIsUsingThePc()
    {
        Assert.True(UpdatePolicy.CanRestartQuietly(UpdatePolicy.IdleBeforeRestart, settingsWindowOpen: false));
        Assert.False(UpdatePolicy.CanRestartQuietly(TimeSpan.FromSeconds(30), settingsWindowOpen: false));
        Assert.False(UpdatePolicy.CanRestartQuietly(TimeSpan.FromHours(1), settingsWindowOpen: true));
    }

    [Fact]
    public void OffersEachReadyVersionOnceAndNeverOverAFullScreenGame()
    {
        var next = new Version(0, 3, 10);
        Assert.True(UpdatePolicy.ShouldPrompt(next, alreadyOffered: null, userBusy: false));
        Assert.False(UpdatePolicy.ShouldPrompt(next, alreadyOffered: null, userBusy: true));
        Assert.False(UpdatePolicy.ShouldPrompt(next, alreadyOffered: new Version(0, 3, 10), userBusy: false));
        Assert.True(UpdatePolicy.ShouldPrompt(new Version(0, 3, 11), alreadyOffered: next, userBusy: false));
        Assert.False(UpdatePolicy.ShouldPrompt(ready: null, alreadyOffered: null, userBusy: false));
    }

    [Theory]
    [InlineData("Orchard.exe", true)]
    [InlineData("uninstall.ps1", true)]
    [InlineData("drivers/keyboard/Install-OrchardKeyboardDriver.ps1", true)]
    [InlineData(@"drivers\keyboard\prebuilt\x64\OrchardKeyboard.dll", true)]
    [InlineData("drivers/keyboard/", false)]
    [InlineData("drivers/magicmouse/OrchardMagicMouse.inf", false)]
    [InlineData("install.ps1", false)]
    [InlineData("README.md", false)]
    [InlineData("sub/Orchard.exe", false)]
    public void TakesOnlyWhatInstallPs1Installs(string entry, bool wanted) => Assert.Equal(wanted, UpdatePackage.IsWanted(entry));

    [Theory]
    [InlineData("Orchard.exe", true)]
    [InlineData("drivers/keyboard/a.ps1", true)]
    [InlineData("../Orchard.exe", false)]
    [InlineData("drivers/keyboard/../../../evil.exe", false)]
    [InlineData(@"C:\Windows\evil.exe", false)]
    [InlineData("/evil.exe", false)]
    [InlineData("Orchard.exe:stream", false)]
    [InlineData("", false)]
    public void NeverUnpacksOutsideTheTarget(string entry, bool ok)
    {
        string root = Path.Combine(Path.GetTempPath(), "orchard-update-test", "files");
        Assert.Equal(ok, UpdatePackage.TryGetTargetPath(root, entry, out string path));
        if (ok)
        {
            Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, path, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void OnlyTheInstalledCopyUpdatesItself()
    {
        const string local = @"C:\Users\Jo\AppData\Local";
        Assert.True(UpdatePackage.IsInstalledCopy(@"C:\Users\Jo\AppData\Local\Programs\Orchard\Orchard.exe", local));
        Assert.True(UpdatePackage.IsInstalledCopy(@"c:\users\jo\appdata\local\programs\orchard\ORCHARD.EXE", local));
        Assert.False(UpdatePackage.IsInstalledCopy(@"C:\Users\Jo\Downloads\Orchard-0.3.8-win-x64\Orchard.exe", local));
        Assert.False(UpdatePackage.IsInstalledCopy(@"D:\Code\orchard\src\Orchard\bin\Debug\net10.0-windows\Orchard.exe", local));
        Assert.False(UpdatePackage.IsInstalledCopy(null, local));
    }

    [Fact]
    public void CheckForUpdatesIsOnByDefaultAndForOlderSettingsFiles()
    {
        Assert.True(new OrchardSettings().CheckForUpdates);
        Assert.True(SettingsStore.Deserialize("{ \"version\": 1, \"startWithWindows\": true }").CheckForUpdates);
        Assert.False(SettingsStore.Deserialize("{ \"checkForUpdates\": false }").CheckForUpdates);
    }

    [Fact]
    public void MicaIsOffByDefaultAndForOlderSettingsFiles()
    {
        Assert.False(new OrchardSettings().Mica);
        Assert.False(SettingsStore.Deserialize("{ \"version\": 1, \"startWithWindows\": true }").Mica);
        Assert.True(SettingsStore.Deserialize("{ \"mica\": true }").Mica);
    }

    [Fact]
    public void ReadsTheBundledDriverVersion()
    {
        Assert.Equal(new Version(1, 7, 0, 0), KeyboardDriverControl.ParsePackageVersion("{ \"driverVer\": \"12/08/2026,1.7.0.0\" }"));
        Assert.Null(KeyboardDriverControl.ParsePackageVersion("{ }"));
        Assert.Null(KeyboardDriverControl.ParsePackageVersion("not json"));
        Assert.Null(KeyboardDriverControl.ParsePackageVersion(null));

        Assert.True(KeyboardDriverControl.NewerDriverAvailable(new Version(1, 6, 0, 0), new Version(1, 7, 0, 0)));
        Assert.False(KeyboardDriverControl.NewerDriverAvailable(new Version(1, 7, 0, 0), new Version(1, 7, 0, 0)));
        Assert.False(KeyboardDriverControl.NewerDriverAvailable(null, new Version(1, 7, 0, 0))); // not installed: nothing to update
    }

    [Fact]
    public void TheRepositorysDriverPackageHasAVersion()
    {
        string package = Path.Combine(RepoRoot(), "drivers", "keyboard", "prebuilt", "package.json");
        Assert.NotNull(KeyboardDriverControl.ParsePackageVersion(File.ReadAllText(package)));
    }

    /// <summary>The release script and the updater must agree on asset names, or installed copies stop updating.</summary>
    [Fact]
    public void ReleaseScriptPublishesWhatTheUpdaterLooksFor()
    {
        string script = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "release.ps1"));
        Assert.Contains("\"Orchard-$version-$rid.zip\"", script, StringComparison.Ordinal);
        Assert.Contains("'" + ReleaseFeed.SumsAsset + "'", script, StringComparison.Ordinal);
        Assert.Equal("Orchard-0.3.9-win-x64.zip", ReleaseFeed.ZipAsset(new Version(0, 3, 9, 0), "win-x64"));
    }

    /// <summary>
    /// Orchard.exe (Directory.Build.props), Orchard-Setup.exe and Settings, Apps (installer/Orchard.iss) and the entry an
    /// update rewrites (UpdatePackage.Publisher) name the same product, publisher and copyright.
    /// </summary>
    [Fact]
    public void ExeInstallerAndAppsEntryNameTheSamePublisher()
    {
        System.Xml.Linq.XElement props = System.Xml.Linq.XDocument.Load(Path.Combine(RepoRoot(), "Directory.Build.props")).Root!;
        string Prop(string name) => props.Descendants(name).Single().Value;
        string iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "Orchard.iss"));
        string Iss(string name) => System.Text.RegularExpressions.Regex.Match(iss, "(?m)^" + name + @"=(.*?)\r?$").Groups[1].Value;

        Assert.Equal("Orchard", Prop("Product"));
        Assert.Equal(UpdatePackage.Publisher, Prop("Company"));
        Assert.Equal(UpdatePackage.Publisher, Iss("AppPublisher"));
        Assert.Equal(UpdatePackage.Publisher, Iss("VersionInfoCompany"));
        Assert.Equal(Prop("Product"), Iss("AppName"));
        Assert.Equal(Prop("Product"), Iss("VersionInfoProductName"));
        Assert.Equal(Prop("Copyright"), Iss("AppCopyright"));
        Assert.Equal(Prop("Copyright"), Iss("VersionInfoCopyright"));
        Assert.Equal("false", Prop("IncludeSourceRevisionInInformationalVersion"));
    }

    /// <summary>The release has Orchard-Setup.exe and the zips, never a bare exe that looks like a stray portable build.</summary>
    [Fact]
    public void ReleaseScriptShipsNoLooseExe()
    {
        string script = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "release.ps1"));
        Assert.DoesNotContain("Copy-Item $exe", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Copy-Item install.ps1, uninstall.ps1 $out", script, StringComparison.Ordinal);
        Assert.Contains("Assert-ExeDetails $exe 'Orchard' -NeedsIcon", script, StringComparison.Ordinal);
        Assert.Contains("Assert-ExeDetails $setup 'Orchard Setup'", script, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        for (string? dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, "Orchard.slnx")))
            {
                return dir;
            }
        }

        throw new DirectoryNotFoundException("Orchard.slnx not found above the test folder.");
    }
}
