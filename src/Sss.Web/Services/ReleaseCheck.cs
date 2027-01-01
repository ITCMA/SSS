using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Sss.Web.Services;

public sealed partial class ReleaseCheck(HttpClient http, TimeProvider clock)
{
    private const string Endpoint = "https://api.github.com/repos/ITCMA/SSS/releases/latest";
    private readonly SemaphoreSlim gate = new(1, 1);
    private ReleaseInfo? cached;
    private DateTimeOffset cachedAt;

    public sealed record ReleaseInfo(string Installed, string Latest, bool UpdateAvailable, string Url);
    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string Tag,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease);

    [GeneratedRegex(@"\Av[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    internal static ReleaseInfo Compare(string installed, string tag)
    {
        var parts = installed.Split('-', 2);
        if (!TagPattern().IsMatch(tag) || !Version.TryParse(tag[1..], out var latest) ||
            !Version.TryParse(parts[0], out var current)) throw new InvalidDataException("Invalid release metadata.");
        return new(installed, tag[1..], latest > current || latest == current && parts.Length > 1,
            "https://github.com/ITCMA/SSS/releases/tag/" + tag);
    }

    public async Task<ReleaseInfo?> LatestAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() - cachedAt < TimeSpan.FromMinutes(cached is null ? 1 : 15)) return cached;
            cached = null;
            cachedAt = clock.GetUtcNow();
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.UserAgent.ParseAdd("SSS-release-check");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            var result = await response.Content.ReadFromJsonAsync<GitHubRelease>(cancellationToken: ct);
            if (result is not { Draft: false, Prerelease: false, Tag.Length: > 0 }) return null;
            return cached = Compare(AppInfo.Version, result.Tag);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
        finally { gate.Release(); }
    }
}
