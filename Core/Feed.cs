using System.Net;
using System.Net.Http.Headers;

namespace LastTeacher;

public interface IBlockSource
{
    Task DownloadAsync(Release release, Block block, string path, Action<int> transferred, CancellationToken token);
}

public sealed class ReleaseFeed : IBlockSource, IDisposable
{
    public const string Repository = "https://github.com/Caetas123/game-the-last-teacher/releases/";
    private const string LegacyRepository = "https://github.com/Caetas123/TCC/releases/";
    private const string OriginalGameTag = "game-stable-3-86f2d6ae520e";
    private const string FirstGame101Tag = "game-stable-49187488151-022756f7c056";
    private const string Game101RepairTag = "game-stable-49191078055-5092beea92f2";
    private static readonly HashSet<string> ConsolidatedGameTags = new(StringComparer.Ordinal)
    {
        "game-stable-5-d34b4145c658",
        "game-stable-8-9e2f24b6be7f",
        "game-stable-10-6bd99a65c243",
        "game-stable-12-6211bd9c3d5b",
        "game-stable-14-7581e2d7da0d",
        "game-stable-16-3e3b8acfbcdf",
        "game-stable-22-3c71d07e5c58",
        "game-stable-26-c679204121f9",
        "game-stable-30-f28715aac6e3"
    };
    private static readonly Uri LauncherReleases = new("https://github.com/Caetas123/launcher-the-last-teacher/releases/");
    private static readonly Uri LauncherTagFiles = new("https://raw.githubusercontent.com/Caetas123/launcher-the-last-teacher/refs/tags/");
    private static readonly Uri GameBlockArchive = new("https://raw.githubusercontent.com/Caetas123/game-blocks-the-last-teacher/refs/heads/main/");
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private Uri gameRepository;
    private readonly Uri? testOrigin;

    public ReleaseFeed(Uri? localTestServer = null)
    {
        if (localTestServer is not null && (!localTestServer.IsLoopback || localTestServer.Scheme != "http"))
            throw new ArgumentException("Only HTTP loopback may be used for local tests.");
        testOrigin = localTestServer;
        gameRepository = localTestServer ?? new Uri(Repository);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TheLastTeacherLauncher/1.0");
    }

    public async Task<byte[]> ReadAsync(CancellationToken token)
    {
        using HttpResponseMessage response = await OpenGameAsync($"latest/download/{Release.ManifestAsset}", 0, token);
        return await ReadBytesAsync(response, SignedRelease.MaxBytes, token);
    }

    public async Task<LauncherPatch[]> ReadLauncherNotesAsync(CancellationToken token)
    {
        Uri releaseRoot = testOrigin is null ? LauncherReleases : new Uri(testOrigin, "launcher/releases/");
        Uri tagFiles = testOrigin is null ? LauncherTagFiles : new Uri(testOrigin, "launcher/catalog/");
        Uri latestUri = new(releaseRoot, "latest");

        // Resolve the published tag without visiting the release page or using the REST API quota.
        using var request = new HttpRequestMessage(HttpMethod.Head, latestUri);
        using HttpResponseMessage latest = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Uri tagRoot = new(releaseRoot, "tag/");
        Uri? location = latest.Headers.Location;
        if ((int)latest.StatusCode is not (301 or 302 or 303 or 307 or 308) || location is null
            || !Uri.TryCreate(latestUri, location, out Uri? published) || !tagRoot.IsBaseOf(published))
            throw new InvalidDataException("Could not identify the published launcher release.");

        const string tagPrefix = "launcher-v";
        string tag = published.AbsolutePath[tagRoot.AbsolutePath.Length..];
        if (!tag.StartsWith(tagPrefix, StringComparison.Ordinal) || !Release.IsVersion(tag[tagPrefix.Length..]))
            throw new InvalidDataException("The published launcher tag does not contain a valid version.");

        using HttpResponseMessage response = await http.GetAsync(new Uri(tagFiles, $"{tag}/patch-notes/launcher.json"),
            HttpCompletionOption.ResponseHeadersRead, token);
        byte[] bytes = await ReadBytesAsync(response, Release.MaxLauncherNotesBytes, token);
        LauncherPatch[] notes = Release.ReadLauncherNotes(bytes);
        if (notes.Length == 0 || notes[0].Version != tag[tagPrefix.Length..])
            throw new InvalidDataException("The launcher notes do not match the published release.");
        return notes;
    }

    private static async Task<byte[]> ReadBytesAsync(HttpResponseMessage response, int maximum, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        byte[] buffer = new byte[32768];
        int count;
        while ((count = await source.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + count > maximum)
                throw new InvalidDataException("Release metadata exceeds its size limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public async Task DownloadAsync(Release release, Block block, string path, Action<int> transferred,
        CancellationToken token)
    {
        // Old installations retain the signed manifest and use the matching blocks on a retained release.
        string tag = release.Tag switch
        {
            FirstGame101Tag => Game101RepairTag,
            string legacyTag when ConsolidatedGameTags.Contains(legacyTag) => OriginalGameTag,
            string publishedTag => publishedTag
        };
        string relative = $"download/{tag}/{block.Asset}";
        for (int attempt = 0;; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                await DownloadOnceAsync(relative, block, path, transferred, timeout.Token);
                return;
            }
            catch (Exception error) when (attempt < 2 && !token.IsCancellationRequested
                                          && error is HttpRequestException or IOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), token);
            }
        }
    }

    private async Task DownloadOnceAsync(string relative, Block block, string path, Action<int> transferred,
        CancellationToken token)
    {
        int limit = block.CompressedSize;
        InstallPaths.NoLinks(path);
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (offset == limit)
            return;
        if (offset > limit)
            offset = 0;
        using HttpResponseMessage response = await OpenBlockAsync(relative, block, offset, token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.From != offset || range.To != limit - 1 || range.Length != limit)
                throw new InvalidDataException("Invalid download range.");
        }
        else
        {
            offset = 0;
        }

        await using Stream source = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(path, offset == 0 ? FileMode.Create : FileMode.Append,
            FileAccess.Write, FileShare.None, 65536, useAsync: true);
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await source.ReadAsync(buffer, token)) > 0)
        {
            offset += count;
            if (offset > limit)
                throw new InvalidDataException("The download exceeds the signed size.");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            transferred(count);
        }
        if (offset != limit)
            throw new IOException("The download was interrupted.");
    }

    private async Task<HttpResponseMessage> OpenBlockAsync(string relative, Block block, long offset, CancellationToken token)
    {
        HttpResponseMessage response = await OpenGameAsync(relative, offset, token);
        if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
            return response;

        response.Dispose();
        Uri archive = testOrigin is null ? GameBlockArchive : new Uri(testOrigin, "archive/");
        string path = FormattableString.Invariant($"blocks/{block.Sha256[..2]}/{block.Sha256}-{block.CompressedSize}.br");
        return await OpenAsync(new Uri(archive, path), offset, token);
    }

    private async Task<HttpResponseMessage> OpenGameAsync(string relative, long offset, CancellationToken token)
    {
        HttpResponseMessage response = await OpenAsync(new Uri(gameRepository, relative), offset, token);
        if (response.StatusCode != HttpStatusCode.NotFound || testOrigin is not null || gameRepository.AbsoluteUri != Repository)
            return response;
        response.Dispose();
        var legacy = new Uri(LegacyRepository);
        response = await OpenAsync(new Uri(legacy, relative), offset, token);
        if (response.IsSuccessStatusCode)
            gameRepository = legacy;
        return response;
    }

    private async Task<HttpResponseMessage> OpenAsync(Uri uri, long offset, CancellationToken token)
    {
        for (int redirects = 0; redirects < 6; redirects++)
        {
            if (!Allowed(uri))
                throw new InvalidDataException("The download origin is not trusted.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (offset > 0)
                request.Headers.Range = new RangeHeaderValue(offset, null);
            HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;
            Uri? location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new InvalidDataException("The download redirect has no destination.");
            uri = new Uri(uri, location);
        }
        throw new InvalidDataException("Too many download redirects.");
    }

    private bool Allowed(Uri uri) => testOrigin is not null
        ? uri.GetLeftPart(UriPartial.Authority) == testOrigin.GetLeftPart(UriPartial.Authority)
        : uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && (uri.Host == "github.com"
                && (uri.AbsolutePath.StartsWith("/Caetas123/game-the-last-teacher/releases/", StringComparison.Ordinal)
                    || uri.AbsolutePath.StartsWith("/Caetas123/TCC/releases/", StringComparison.Ordinal))
                || uri.Host == GameBlockArchive.Host
                    && uri.AbsolutePath.StartsWith(GameBlockArchive.AbsolutePath + "blocks/", StringComparison.Ordinal)
                || uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com");

    public void Dispose() => http.Dispose();
}
