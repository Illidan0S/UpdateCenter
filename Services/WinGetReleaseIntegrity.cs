using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

// Public release metadata can veto an offer. It is never a replacement hash,
// a download location for the runner, or authorization to install anything.
internal static class WinGetReleaseIntegrity
{
    internal static readonly HttpClient PublicMetadata = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = 512 * 1024
    };

    private static readonly Regex Asset = new(
        @"\Ahttps://github\.com/([a-zA-Z0-9][a-zA-Z0-9-]{0,38})/([a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99})/releases/download/([a-zA-Z0-9][a-zA-Z0-9._+-]{0,127})/([a-zA-Z0-9_][a-zA-Z0-9._+-]{0,254})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static async Task<bool> ConflictsAsync(HttpClient? client, string id, string version,
        string url, string hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) return false;
        // Exact historical refusal predating the per-installation store. This negative
        // evidence expires on a corrected manifest or an independently matching asset.
        var previouslyRejected = id == "Anjok07.UltimateVocalRemover" && version == "6.0.3" &&
            url == "https://github.com/Anjok07/ultimatevocalremovergui/releases/download/v6.0.3/UVR_v6.0.3_setup.exe" &&
            hash.Equals("2EC2434EF432E615EF575FB28B5F3EA530FDED41C5CAE5955443DD2CC1BDA51B", StringComparison.OrdinalIgnoreCase);
        if (client is null) return previouslyRejected;
        var match = Asset.Match(url);
        if (!match.Success) return previouslyRejected;
        var tag = match.Groups[3].Value;
        if (tag != version && tag != "v" + version) return previouslyRejected;
        var project = $"{match.Groups[1].Value}/{match.Groups[2].Value}";
        var api = new Uri($"https://api.github.com/repos/{project}/releases/tags/{tag}");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.UserAgent.ParseAdd("UpdateCenter");
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri != api)
                return previouslyRejected;
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var release = document.RootElement;
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
                release.GetProperty("tag_name").GetString() != tag ||
                release.GetProperty("html_url").GetString() != $"https://github.com/{project}/releases/tag/{tag}")
                return previouslyRejected;
            var assets = release.GetProperty("assets").EnumerateArray()
                .Where(x => x.GetProperty("name").GetString() == match.Groups[4].Value).Take(2).ToArray();
            if (assets is not [var file] || file.GetProperty("state").GetString() != "uploaded" ||
                file.GetProperty("browser_download_url").GetString() != url ||
                file.GetProperty("digest").GetString() is not { Length: 71 } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigit))
                return previouslyRejected;
            return !hash.Equals(digest[7..], StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return previouslyRejected; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or
            InvalidOperationException or IOException)
        {
            token.ThrowIfCancellationRequested();
            return previouslyRejected;
        }
    }
}
