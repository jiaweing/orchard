using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orchard.Core.Updates;

/// <summary>A newer Orchard release for this PC, as found in the GitHub Releases API.</summary>
/// <param name="Version">The release's version (from its tag, vX.Y.Z).</param>
/// <param name="ZipName">The zip for this PC's CPU, Orchard-X.Y.Z-win-x64.zip or -win-arm64.zip.</param>
/// <param name="ZipDigest">The SHA-256 GitHub computed for the zip when it was uploaded (lower-case hex), if the API gave one.</param>
public sealed record UpdateCandidate(
    Version Version,
    string Tag,
    string ZipName,
    Uri ZipUrl,
    long ZipSize,
    string? ZipDigest,
    Uri SumsUrl,
    Uri PageUrl);

/// <summary>
/// Reads the GitHub Releases API for jiaweing/orchard (no token: a public, read-only call) and picks the release an
/// installed copy should update to. The release workflow (tools/release.ps1) publishes what this needs in every
/// release: <see cref="SumsAsset"/> and <see cref="ZipAsset"/> for each CPU.
/// </summary>
public static partial class ReleaseFeed
{
    public const string Owner = "jiaweing";
    public const string Repository = "orchard";

    /// <summary>The checksum file in every release: "&lt;sha256&gt;  &lt;file name&gt;" per line.</summary>
    public const string SumsAsset = "SHA256SUMS.txt";

    /// <summary>The newest releases (drafts are never listed without a token). Up to 0.3.8 every release was a pre-release, which /latest skips, so the list is read.</summary>
    public static Uri ReleasesApi { get; } = new($"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=10");

    /// <summary>Release assets are only ever downloaded from this repository's own release download URLs.</summary>
    public static string DownloadPrefix { get; } = $"https://github.com/{Owner}/{Repository}/releases/download/";

    /// <summary>The zip a release carries for one CPU, e.g. Orchard-0.3.9-win-x64.zip. Its layout is what install.ps1 expects.</summary>
    public static string ZipAsset(Version version, string runtimeId) =>
        string.Create(CultureInfo.InvariantCulture, $"Orchard-{version.ToString(3)}-{runtimeId}.zip");

    /// <summary>"v1.2.3" to 1.2.3. Tags with a suffix (v1.2.3-beta) are not offered as updates.</summary>
    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (tag is null || !TagPattern().IsMatch(tag))
        {
            return false;
        }

        return Version.TryParse(tag.AsSpan(1), out version!);
    }

    /// <summary>A release URL this updater may download from: https, this repository's release downloads, the given tag.</summary>
    public static bool IsTrustedDownload(Uri? url, string tag) =>
        url is { Scheme: "https" } &&
        url.AbsoluteUri.StartsWith(DownloadPrefix + Uri.EscapeDataString(tag) + "/", StringComparison.Ordinal);

    /// <summary>
    /// The newest published release newer than <paramref name="current"/> that has a zip for <paramref name="runtimeId"/>
    /// and a checksum file, or null. Drafts and tags that are not plain vX.Y.Z are skipped. Pre-releases count (0.3.8
    /// and earlier were published as pre-releases).
    /// </summary>
    public static UpdateCandidate? FindNewer(string releasesJson, Version current, string runtimeId)
    {
        current = Normalize(current);
        UpdateCandidate? best = null;
        using JsonDocument doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement release in doc.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || GetBool(release, "draft") ||
                GetString(release, "tag_name") is not { } tag || !TryParseTag(tag, out Version version) ||
                version <= current || (best is not null && version <= best.Version) ||
                !release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            string zipName = ZipAsset(version, runtimeId);
            JsonElement? zip = null, sums = null;
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string? name = GetString(asset, "name");
                if (name == zipName)
                {
                    zip = asset;
                }
                else if (name == SumsAsset)
                {
                    sums = asset;
                }
            }

            if (zip is not { } z || sums is not { } s ||
                !Uri.TryCreate(GetString(z, "browser_download_url"), UriKind.Absolute, out Uri? zipUrl) ||
                !Uri.TryCreate(GetString(s, "browser_download_url"), UriKind.Absolute, out Uri? sumsUrl) ||
                !IsTrustedDownload(zipUrl, tag) || !IsTrustedDownload(sumsUrl, tag))
            {
                continue;
            }

            long size = z.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.TryGetInt64(out long n) ? n : 0;
            string? digest = GetString(z, "digest") is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && Sha256Sums.IsHash(d[7..])
                ? d[7..].ToLowerInvariant()
                : null;
            Uri page = Uri.TryCreate(GetString(release, "html_url"), UriKind.Absolute, out Uri? html) && html.Scheme == "https"
                ? html
                : new Uri($"https://github.com/{Owner}/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}");
            best = new UpdateCandidate(version, tag, zipName, zipUrl, size, digest, sumsUrl, page);
        }

        return best;
    }

    /// <summary>1.2.3.0 and 1.2.3 compare equal (assembly versions have four parts, tags three).</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool GetBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^v\d{1,4}\.\d{1,4}\.\d{1,6}$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
