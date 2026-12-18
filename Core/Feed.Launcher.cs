using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LastTeacher;

public sealed partial class ReleaseFeed
{
    private const string LauncherTagPrefix = "launcher-v";
    private const string LauncherInstallerName = "TheLastTeacher-Setup-win-x64.exe";
    private const long MaxLauncherInstallerSize = 512L * 1024 * 1024;
    private static readonly Uri LauncherReleases = new("https://github.com/Caetas123/launcher-the-last-teacher/releases/");
    private static readonly Uri LauncherTagFiles = new("https://raw.githubusercontent.com/Caetas123/launcher-the-last-teacher/refs/tags/");
    private static readonly Uri LauncherApi = new("https://api.github.com/repos/Caetas123/launcher-the-last-teacher/releases/");
    private Uri LauncherReleaseRoot => testOrigin is null ? LauncherReleases : new Uri(testOrigin, "launcher/releases/");

    private sealed record LauncherReleaseAsset(string Name, string State, long Size, string? Digest,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl);
    private sealed record LauncherReleaseMetadata(bool Draft, bool Prerelease, LauncherReleaseAsset[]? Assets,
        [property: JsonPropertyName("tag_name")] string? Tag);

    public async Task<Version> ReadLatestLauncherVersionAsync(CancellationToken token)
    {
        Uri releaseRoot = LauncherReleaseRoot;
        Uri latestUri = new(releaseRoot, "latest");
        using var request = new HttpRequestMessage(HttpMethod.Head, latestUri);
        using HttpResponseMessage latest = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Uri tagRoot = new(releaseRoot, "tag/");
        Uri? location = latest.Headers.Location;
        if ((int)latest.StatusCode is not (301 or 302 or 303 or 307 or 308) || location is null
            || !Uri.TryCreate(latestUri, location, out Uri? published) || !tagRoot.IsBaseOf(published))
            throw new InvalidDataException("Could not identify the published launcher release.");

        string tag = published.AbsolutePath[tagRoot.AbsolutePath.Length..];
        if (!tag.StartsWith(LauncherTagPrefix, StringComparison.Ordinal)
            || !Release.IsVersion(tag[LauncherTagPrefix.Length..])
            || !Version.TryParse(tag[LauncherTagPrefix.Length..], out Version? version)
            || tag != LauncherTagPrefix + version.ToString(3))
            throw new InvalidDataException("The published launcher tag does not contain a valid version.");
        return version;
    }

    public async Task<LauncherPatch[]> ReadLauncherNotesAsync(CancellationToken token) =>
        await ReadLauncherNotesAsync(await ReadLatestLauncherVersionAsync(token), token);

    public async Task<LauncherPatch[]> ReadLauncherNotesAsync(Version version, CancellationToken token)
    {
        string number = version.ToString(3);
        Uri tagFiles = testOrigin is null ? LauncherTagFiles : new Uri(testOrigin, "launcher/catalog/");
        using HttpResponseMessage response = await http.GetAsync(new Uri(tagFiles, $"{LauncherTagPrefix}{number}/patch-notes/launcher.json"),
            HttpCompletionOption.ResponseHeadersRead, token);
        byte[] bytes = await ReadBytesAsync(response, Release.MaxLauncherNotesBytes, token);
        LauncherPatch[] notes = Release.ReadLauncherNotes(bytes);
        if (notes.Length == 0 || notes[0].Version != number)
            throw new InvalidDataException("The launcher notes do not match the published release.");
        return notes;
    }

    public async Task DownloadLauncherInstallerAsync(Version version, string path, Action<long, long> progress,
        CancellationToken token)
    {
        string tag = LauncherTagPrefix + version.ToString(3);
        Uri api = testOrigin is null ? LauncherApi : new Uri(testOrigin, "launcher/api/");
        Uri download = new(LauncherReleaseRoot, $"download/{tag}/{LauncherInstallerName}");
        LauncherReleaseAsset asset = await ReadLauncherInstallerAsync(api, tag, download, token);

        using HttpResponseMessage response = await OpenAsync(download, 0, token, uri =>
            uri == download || (testOrigin is null ? uri.Scheme == "https" && uri.IsDefaultPort
                && uri.UserInfo.Length == 0 && (uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com")
                : Allowed(uri)));
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long size && size != asset.Size)
            throw new InvalidDataException("The launcher installer size does not match the release.");

        InstallPaths.NoLinks(path);
        bool created = false;
        bool verified = false;
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, useAsync: true))
            {
                created = true;
                await using Stream input = await response.Content.ReadAsStreamAsync(token);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536];
                long received = 0;
                int count;
                int previousPercent = -1;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    received += count;
                    if (received > asset.Size)
                        throw new InvalidDataException("The launcher installer exceeds its published size.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    int percent = (int)(received * 100 / asset.Size);
                    if (percent != previousPercent)
                    {
                        progress(received, asset.Size);
                        previousPercent = percent;
                    }
                }
                if (received != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Digest![7..],
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The launcher installer did not pass verification.");
                await output.FlushAsync(token);
            }
            verified = true;
        }
        finally
        {
            if (created && !verified)
                File.Delete(path);
        }
    }

    private async Task<LauncherReleaseAsset> ReadLauncherInstallerAsync(Uri api, string tag, Uri download,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(api, $"tags/{tag}"));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        byte[] bytes = await ReadBytesAsync(response, 128 * 1024, token);
        var release = JsonSerializer.Deserialize<LauncherReleaseMetadata>(bytes, SignedRelease.Json);
        if (release is null || release.Draft || release.Prerelease || release.Tag != tag || release.Assets is null)
            throw new InvalidDataException("The selected launcher release is not public and stable.");

        LauncherReleaseAsset[] candidates = release.Assets
            .Where(asset => asset is not null && asset.Name == LauncherInstallerName).ToArray();
        if (candidates is not [var installer] || installer.State != "uploaded"
            || installer.DownloadUrl != download.AbsoluteUri || installer.Size is <= 0 or > MaxLauncherInstallerSize
            || installer.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal)
            || !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException("The release does not include a verifiable Windows installer.");
        return installer;
    }
}
