using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Orchard.Core.Updates;

namespace Orchard.Platform;

/// <summary>An update step failed for a reason worth telling the user (the message completes "Could not update: ").</summary>
internal sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// The network half of an update: reads the list of releases, downloads the zip for this CPU and the release's
/// SHA256SUMS.txt, requires the zip's SHA-256 to match the checksum file and the digest GitHub reports for the upload,
/// unpacks only the files the installer installs (<see cref="UpdatePackage"/>) and checks the new exe's version.
/// Everything is anonymous and read-only, and only this repository's release downloads are ever fetched
/// (<see cref="ReleaseFeed.IsTrustedDownload"/>).
/// </summary>
internal sealed class UpdateDownloader : IDisposable
{
    private const long MaxApiBytes = 4L * 1024 * 1024;
    private const long MaxSumsBytes = 64 * 1024;

    private readonly HttpClient http;

    public UpdateDownloader()
    {
        http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true, // release downloads redirect to GitHub's storage host; HTTPS to HTTP is never followed
            MaxAutomaticRedirections = 5,
        })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Orchard-Updater", Updater.CurrentVersion.ToString(3)));
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/jiaweing/orchard)"));
    }

    /// <summary>The GitHub Releases API answer for jiaweing/orchard, for <see cref="ReleaseFeed.FindNewer"/>.</summary>
    public Task<string> GetReleasesAsync() => GetTextAsync(ReleaseFeed.ReleasesApi, MaxApiBytes, api: true);

    /// <summary>
    /// Download, check and unpack <paramref name="c"/> into <see cref="UpdateFiles.StagedFolder"/>, then record it as
    /// ready. Throws (an <see cref="UpdateException"/> for anything that does not match) and leaves nothing ready.
    /// </summary>
    public async Task StageAsync(UpdateCandidate c)
    {
        string sums = await GetTextAsync(c.SumsUrl, MaxSumsBytes, api: false).ConfigureAwait(false);
        string expected = Sha256Sums.Find(sums, c.ZipName)
            ?? throw new UpdateException($"the release's {ReleaseFeed.SumsAsset} does not list {c.ZipName}.");
        if (c.ZipDigest is { } digest && digest != expected)
        {
            throw new UpdateException($"the checksum in {ReleaseFeed.SumsAsset} and GitHub's checksum for {c.ZipName} differ.");
        }

        string folder = UpdateFiles.VersionFolder(c.Version);
        Directory.CreateDirectory(folder);
        string zipPath = Path.Combine(folder, c.ZipName);
        string actual = await DownloadAsync(c.ZipUrl, zipPath).ConfigureAwait(false);
        if (actual != expected)
        {
            UpdateFiles.TryDelete(zipPath);
            throw new UpdateException($"the downloaded {c.ZipName} does not match its published SHA-256, so it was deleted.");
        }

        string files = UpdateFiles.StagedFolder(c.Version);
        UpdateFiles.DeleteFolder(files);
        Directory.CreateDirectory(files);
        try
        {
            Unpack(zipPath, files);
        }
        finally
        {
            UpdateFiles.TryDelete(zipPath);
        }

        string exe = Path.Combine(files, UpdatePackage.ExeName);
        if (!File.Exists(exe))
        {
            throw new UpdateException($"{c.ZipName} has no {UpdatePackage.ExeName}.");
        }

        if (!Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out Version? exeVersion) || ReleaseFeed.Normalize(exeVersion) != c.Version)
        {
            throw new UpdateException($"the {UpdatePackage.ExeName} in {c.ZipName} is not version {c.Version.ToString(3)}.");
        }

        UpdateFiles.WriteReady(c.Version);
    }

    public void Dispose() => http.Dispose();

    private static void Unpack(string zipPath, string target)
    {
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!UpdatePackage.IsWanted(entry.FullName))
            {
                continue;
            }

            if (entry.Length > UpdatePolicy.MaxEntryBytes || !UpdatePackage.TryGetTargetPath(target, entry.FullName, out string path))
            {
                throw new UpdateException($"the zip has an unexpected entry ({entry.FullName}).");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    private async Task<string> GetTextAsync(Uri url, long maxBytes, bool api)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (api)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException(response.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "GitHub is limiting requests from this network for now."
                : $"GitHub answered {(int)response.StatusCode}.");
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new UpdateException("GitHub sent an unexpectedly large answer.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // Saves the download and returns its SHA-256 (lower-case hex), hashed while it arrives.
    private async Task<string> DownloadAsync(Uri url, string path)
    {
        string part = path + ".part";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException($"the download answered {(int)response.StatusCode}.");
        }

        if (response.Content.Headers.ContentLength > UpdatePolicy.MaxZipBytes)
        {
            throw new UpdateException("the download is larger than an Orchard release can be.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (Stream body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] chunk = new byte[81920];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > UpdatePolicy.MaxZipBytes)
                    {
                        throw new UpdateException("the download is larger than an Orchard release can be.");
                    }

                    hash.AppendData(chunk, 0, read);
                    await file.WriteAsync(chunk.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }

            File.Move(part, path, overwrite: true);
        }
        catch
        {
            UpdateFiles.TryDelete(part);
            throw;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
