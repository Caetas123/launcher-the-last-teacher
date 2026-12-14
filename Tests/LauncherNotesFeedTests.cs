using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LastTeacher;

internal static class LauncherNotesFeedTests
{
    public static async Task RunAsync()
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
