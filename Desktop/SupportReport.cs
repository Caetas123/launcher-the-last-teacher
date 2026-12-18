using System.Net.Http;
using System.Net.Http.Json;

namespace LastTeacher.Desktop;

internal sealed record SupportReport(Guid EventId, string Component, string Locale, string Code,
    string? NativeCode, string? GameVersion, string LauncherVersion)
{
    internal const string Website = "https://the-last-teacher.vercel.app";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public async Task<bool> SendAsync(CancellationToken cancellationToken)
    {
        try
        {
            var data = new Dictionary<string, string>
            {
                ["eventId"] = EventId.ToString(),
                ["component"] = Component,
                ["locale"] = Locale,
                ["code"] = Code,
                ["launcherVersion"] = Version.TryParse(LauncherVersion, out _) ? LauncherVersion : "",
            };
            if (GameVersion is not null && Version.TryParse(GameVersion, out _))
                data["gameVersion"] = GameVersion;
            if (NativeCode is not null)
                data["nativeCode"] = NativeCode;
            using var response = await Http.PostAsJsonAsync(Website + "/api/support/diagnostics", data, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }
}
