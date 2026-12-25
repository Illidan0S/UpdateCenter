using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Only the application build can select a trust anchor. No user settings, command
// line options, plan fields or downloaded keys participate in provisioning.
internal sealed class DriverCatalogFeed(string publicKey, Func<DateTimeOffset> clock)
{
    private static readonly Uri Endpoint = new(
        "https://raw.githubusercontent.com/Illidan0S/UpdateCenter/driver-catalog/v1/catalog.signed.json");
    private readonly string cacheName = "driver-catalog-v1-" +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(publicKey)))[..24] + ".json";
    private string Cache => Path.Combine(AppPaths.DataDirectory, cacheName);
    private static readonly string? Pin = typeof(DriverCatalogFeed).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "DriverCatalogP256")?.Value;
    internal static DriverCatalogFeed? Production { get; } =
        string.IsNullOrEmpty(Pin) ? null : new(Pin, () => DateTimeOffset.UtcNow);

    internal static HttpClient NewClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }) { Timeout = TimeSpan.FromSeconds(15) };

    private SignedDriverCatalog Read(string path, bool historical)
    {
        // The atomic JSON container holds the original signed bytes as base64.
        // Never deserialize a catalog from the cache without checking its signature.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 1_500_000 ||
            (File.GetAttributes(file.SafeFileHandle) & FileAttributes.ReparsePoint) != 0) throw Invalid();
        var envelope = JsonSerializer.Deserialize<byte[]>(file) ?? throw Invalid();
        var signed = SignedDriverCatalog.Verify(envelope, publicKey, clock(), allowExpired: historical);
        if (!historical) CheckProfiles(signed);
        return signed;
    }

    private static void CheckProfiles(SignedDriverCatalog signed)
    {
        if (signed.Catalog.Entries.Any(e => !OfficialDriverCatalogService.ValidFeedEntry(e))) throw Invalid();
    }

    internal OfficialDriverCatalog ReadCurrent() =>
        JsonStorage.WithFileLock(Cache, () => Read(Cache, false).Catalog, createDirectory:false);

    internal async Task<OfficialDriverCatalog> RefreshAsync(HttpClient client, CancellationToken token)
    {
        var bytes = await FetchAsync(client, token).ConfigureAwait(false);
        var incoming = SignedDriverCatalog.Verify(bytes, publicKey, clock());
        CheckProfiles(incoming);
        return JsonStorage.WithFileLock(Cache, () =>
        {
            token.ThrowIfCancellationRequested();
            SignedDriverCatalog? previous;
            try { previous = Read(Cache, true); }
            catch (FileNotFoundException)
            {
                // A missing destination may be an interrupted M2 replacement.
                // Recover the prior signed sequence before accepting any new one.
                foreach (var sidecar in Directory.EnumerateFiles(AppPaths.DataDirectory, "." + cacheName + ".uc-*"))
                    if (new FileInfo(sidecar).Length > 1_500_000) throw Invalid();
                previous = JsonStorage.ReadPersistent<byte[]>(Cache) is null ? null : Read(Cache, true);
            }
            if (previous != null) incoming.EnsureNotOlderThan(previous);
            if (clock() >= incoming.ExpiresUtc) throw Invalid();
            if (previous?.PayloadSha256 != incoming.PayloadSha256)
                JsonStorage.WriteAtomic(Cache, bytes, "driver-catalog");
            return incoming.Catalog;
        });
    }

    // Elevated code never publishes to the cache. An unprivileged user could
    // restore or remove its files. Require fresh signed authority before dispatch.
    internal async Task<Action> ConfirmAsync(PlanItem item, HttpClient client, CancellationToken token)
    {
        var bytes = await FetchAsync(client, token).ConfigureAwait(false);
        var remote = SignedDriverCatalog.Verify(bytes, publicKey, clock());
        void Recheck() => JsonStorage.WithFileLock(Cache, () =>
        {
            var active = Read(Cache, false);
            token.ThrowIfCancellationRequested();
            if (active.PayloadSha256 != remote.PayloadSha256 || clock() >= remote.ExpiresUtc ||
                !OfficialDriverCatalogService.IsAuthorized(remote.Catalog, item,
                    Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture))
                throw Invalid();
            return true;
        }, createDirectory:false);
        Recheck();
        return Recheck;
    }

    private static async Task<byte[]> FetchAsync(HttpClient client, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        req.Headers.CacheControl = new() { NoCache = true };
        using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        var headers = response.Content.Headers;
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != Endpoint.AbsoluteUri ||
            headers.ContentEncoding.Count != 0 || headers.ContentRange != null ||
            headers.ContentLength is <= 0 or > SignedDriverCatalog.MaxBytes) throw Invalid();
        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var data = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
            if (read == 0) break;
            if (data.Length + read > SignedDriverCatalog.MaxBytes) throw Invalid();
            data.Write(buffer,0,read);
        }
        if (data.Length == 0 || headers.ContentLength is long length && data.Length != length) throw Invalid();
        return data.ToArray();
    }

    private static InvalidDataException Invalid() => new(LocalizationService.Text(
        "Catalogo driver non verificabile o cambiato. Ripeti la scansione.",
        "The driver catalog cannot be verified or has changed. Scan again."));
}
