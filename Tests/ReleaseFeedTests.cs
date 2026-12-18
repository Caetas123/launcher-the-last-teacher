using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LastTeacher;

internal static class ReleaseFeedTests
{
    public static async Task RunAsync(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        using var feed = new ReleaseFeed(new Uri($"http://127.0.0.1:{port}/"));

        Task firstResponse = ServeReleaseAsync(server, "1.1.13", "1.1.13", timeout.Token);
        LauncherPatch first = (await feed.ReadLauncherNotesAsync(timeout.Token)).Single();
        await firstResponse;
        if (first.Version != "1.1.13")
            throw new InvalidOperationException("The transition release notes were not loaded.");

        // The same launcher now sees a new public tag. The fixture serves only the repository catalog.
        Task nextResponse = ServeReleaseAsync(server, "1.1.14", "1.1.14", timeout.Token);
        LauncherPatch next = (await feed.ReadLauncherNotesAsync(timeout.Token)).Single();
        await nextResponse;
        if (next.Version != "1.1.14" || next.Portuguese.Single() != "Notas em português."
            || next.English.Single() != "English patch notes.")
            throw new InvalidOperationException("The existing launcher did not load the new bilingual notes.");

        Task mismatchedResponse = ServeReleaseAsync(server, "1.1.15", "1.1.14", timeout.Token);
        await ExpectRejectedCatalogAsync(feed, timeout.Token);
        await mismatchedResponse;

        Task invalidRedirect = RespondAsync(server, "HEAD /launcher/releases/latest", "302 Found",
            "Location: https://example.invalid/launcher/releases/tag/launcher-v1.1.15\r\n", "", timeout.Token);
        await ExpectRejectedCatalogAsync(feed, timeout.Token);
        await invalidRedirect;

        Console.WriteLine("PASS launcher notes follow published tags before an update, with no release attachment.");
        await TestLauncherInstallerAsync(directory, server, feed, port, timeout.Token);

        string archiveTag = "game-stable-3-86f2d6ae520e";
        string game101Tag = "game-stable-49191078055-5092beea92f2";
        (long Number, string Commit, string? Version, string ExpectedTag)[] releases =
        [
            (3, "86f2d6ae520e777465814c873a7e3a87178c9b5f", null, archiveTag),
            (5, "d34b4145c658f43bcd16541c97f3157b3733b439", null, archiveTag),
            (30, "f28715aac6e39540570122a648e5bc0ce2e456d6", "1.0.0", archiveTag),
            (49187488151, "022756f7c056a3f3ec97bf63ad8958ad4b22661a", "1.0.1", game101Tag),
            (49191078055, "5092beea92f2569eee3cbf2f75e6f4bccf6e6fa2", "1.0.1", game101Tag),
            (50000000000, "1111111111111111111111111111111111111111", "1.0.2", "game-stable-50000000000-111111111111")
        ];
        const string payload = "block response";
        Block block = new(new string('0', 64), payload.Length, payload.Length);
        foreach (var (number, commit, version, expectedTag) in releases)
        {
            Patch notes = new(commit, "2026-12-14", ["Notas"], ["Notes"], version);
            Release release = new(1, "stable", number, Release.GameExecutable, notes, [], []);
            Task response = RespondAsync(server, $"GET /download/{expectedTag}/{block.Asset}",
                "200 OK", "", payload, timeout.Token);
            string path = Path.Combine(directory, $"game-block-{number}.br");
            await feed.DownloadAsync(release, block, path, _ => { }, timeout.Token);
            await response;
            if (await File.ReadAllTextAsync(path, timeout.Token) != payload)
                throw new InvalidOperationException($"Wrong repair block for {release.Tag}.");
        }
        Console.WriteLine("PASS repair downloads use the retained game releases, and unmapped releases use their own assets.");

        foreach (string missingStatus in new[] { "404 Not Found", "410 Gone" })
        {
            Release removed = new(1, "stable", 50000000001, Release.GameExecutable,
                new(new string('2', 40), "2026-12-14", ["Notas"], ["Notes"], "1.0.2"), [], []);
            async Task ServeRemovedReleaseAsync()
            {
                await RespondAsync(server, $"GET /download/{removed.Tag}/{block.Asset}", missingStatus, "", "", timeout.Token);
                await RespondAsync(server, $"GET /archive/blocks/00/{block.Sha256}-{block.CompressedSize}.br",
                    "200 OK", "", payload, timeout.Token);
            }
            Task response = ServeRemovedReleaseAsync();
            string path = Path.Combine(directory, $"archive-block-{missingStatus[..3]}.br");
            await feed.DownloadAsync(removed, block, path, _ => { }, timeout.Token);
            await response;
            if (await File.ReadAllTextAsync(path, timeout.Token) != payload)
                throw new InvalidOperationException("Wrong repair block from the separate archive.");
        }
        Console.WriteLine("PASS unavailable releases fall back to the archive using the signed block hash and size.");
    }

    private static async Task TestLauncherInstallerAsync(string directory, TcpListener server, ReleaseFeed feed,
        int port, CancellationToken token)
    {
        const string installerName = "TheLastTeacher-Setup-win-x64.exe";
        const string tag = "launcher-v1.1.22";
        const string payload = "installer fixture";
        const string downloadPath = $"/launcher/releases/download/{tag}/{installerName}";
        Version version = new(1, 1, 22);
        string url = $"http://127.0.0.1:{port}{downloadPath}";
        string digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

        Task Metadata(string sha, string assetUrl, bool draft = false, bool prerelease = false) =>
            RespondAsync(server, $"GET /launcher/api/tags/{tag}", "200 OK", "Content-Type: application/json\r\n",
                JsonSerializer.Serialize(new
                {
                    tag_name = tag, draft, prerelease,
                    assets = new[] { new { name = installerName, state = "uploaded", size = payload.Length,
                        digest = sha, browser_download_url = assetUrl } }
                }), token);

        async Task ServeDownload(string data, string sha = "", string? redirect = null)
        {
            await Metadata(sha.Length == 0 ? digest : sha, url);
            await RespondAsync(server, $"GET {downloadPath}", redirect is null ? "200 OK" : "302 Found",
                redirect is null ? "" : $"Location: {redirect}\r\n", data, token);
        }

        string installer = Path.Combine(directory, "launcher-setup.exe");
        long completed = 0;
        Task good = ServeDownload(payload);
        await feed.DownloadLauncherInstallerAsync(version, installer, (bytes, _) => completed = bytes, token);
        await good;
        if (await File.ReadAllTextAsync(installer, token) != payload || completed != payload.Length)
            throw new InvalidOperationException("The verified installer or the progress count is incorrect.");
        File.Delete(installer);

        await RejectAsync(ServeDownload(new string('x', payload.Length)));
        await RejectAsync(ServeDownload(payload[..^1]));
        await RejectAsync(ServeDownload("", redirect: "https://example.invalid/installer.exe"));
        await RejectAsync(Metadata(digest, "https://example.invalid/installer.exe"));
        await RejectAsync(Metadata(digest, url, draft: true));
        await RejectAsync(Metadata(digest, url, prerelease: true));
        await RejectAsync(Metadata("", url));
        Console.WriteLine("PASS launcher installer requires a public stable release and the correct size, digest and origin.");

        async Task RejectAsync(Task serverTask)
        {
            try
            {
                await feed.DownloadLauncherInstallerAsync(version, installer, (_, _) => { }, token);
            }
            catch (InvalidDataException)
            {
                await serverTask;
                if (!File.Exists(installer))
                    return;
                throw new InvalidOperationException("A rejected launcher installer was left on disk.");
            }
            throw new InvalidOperationException("An invalid launcher installer was accepted.");
        }
    }

    private static async Task ServeReleaseAsync(TcpListener server, string tagVersion, string catalogVersion,
        CancellationToken token)
    {
        string tag = $"launcher-v{tagVersion}";
        await RespondAsync(server, "HEAD /launcher/releases/latest", "302 Found",
            $"Location: /launcher/releases/tag/{tag}\r\n", "", token);
        LauncherPatch[] patches = [new(catalogVersion, "2026-12-14", ["Notas em português."], ["English patch notes."])];
        await RespondAsync(server, $"GET /launcher/catalog/{tag}/patch-notes/launcher.json", "200 OK",
            "Content-Type: application/json\r\n", JsonSerializer.Serialize(patches, SignedRelease.Json), token);
    }

    private static async Task RespondAsync(TcpListener server, string request, string status,
        string headers, string body, CancellationToken token)
    {
        using TcpClient client = await server.AcceptTcpClientAsync(token);
        await using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? firstLine = await reader.ReadLineAsync(token);
        if (firstLine is null || !firstLine.StartsWith(request + " HTTP/", StringComparison.Ordinal))
            throw new InvalidOperationException($"Unexpected request while waiting for {request}: {firstLine}");
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }

        byte[] payload = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {payload.Length}\r\n{headers}\r\n"), token);
        await stream.WriteAsync(payload, token);
    }

    private static async Task ExpectRejectedCatalogAsync(ReleaseFeed feed, CancellationToken token)
    {
        try
        {
            await feed.ReadLauncherNotesAsync(token);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("Invalid release notes were accepted.");
    }
}
