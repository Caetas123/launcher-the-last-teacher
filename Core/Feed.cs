using System.Net;
using System.Net.Http.Headers;

namespace LastTeacher;

public interface IBlockSource
{
    Task DownloadAsync(Release release, Block block, string path, Action<int> transferred, CancellationToken token);
}

public sealed class ReleaseFeed : IBlockSource, IDisposable
{
    public const string Repository = "https://github.com/Caetas123/TCC/releases/";
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private readonly Uri feed;
    private readonly Uri downloads;
    private readonly Uri? testOrigin;

    public ReleaseFeed(Uri? localTestServer = null)
    {
        if (localTestServer is not null && (!localTestServer.IsLoopback || localTestServer.Scheme != "http"))
            throw new ArgumentException("Only HTTP loopback may be used for local tests.");
        testOrigin = localTestServer;
        feed = new Uri(localTestServer ?? new Uri(Repository), $"latest/download/{Release.ManifestAsset}");
        downloads = new Uri(localTestServer ?? new Uri(Repository), "download/");
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TheLastTeacherLauncher/1.0");
    }

    public async Task<byte[]> ReadAsync(CancellationToken token)
    {
        using HttpResponseMessage response = await OpenAsync(feed, 0, token);
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        byte[] buffer = new byte[32768];
        int count;
        while ((count = await source.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + count > SignedRelease.MaxBytes)
                throw new InvalidDataException("Manifest download exceeds its size limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public async Task DownloadAsync(Release release, Block block, string path, Action<int> transferred,
        CancellationToken token)
    {
        Uri uri = new(downloads, $"{release.Tag}/{block.Asset}");
        for (int attempt = 0;; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                await DownloadOnceAsync(uri, block.CompressedSize, path, transferred, timeout.Token);
                return;
            }
            catch (Exception error) when (attempt < 2 && !token.IsCancellationRequested
                                          && error is HttpRequestException or IOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), token);
            }
        }
    }

    private async Task DownloadOnceAsync(Uri uri, int limit, string path, Action<int> transferred,
        CancellationToken token)
    {
        InstallPaths.NoLinks(path);
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (offset == limit)
            return;
        if (offset > limit)
            offset = 0;
        using HttpResponseMessage response = await OpenAsync(uri, offset, token);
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
            && (uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/Caetas123/TCC/releases/", StringComparison.Ordinal)
                || uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com");

    public void Dispose() => http.Dispose();
}
