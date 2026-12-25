using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record OnlineContext(int Build, bool X64, Func<string,CancellationToken,Task<string>> Fetch);
internal enum OnlineState { Candidate, Checked, Failed, Manual, Metadata }
internal sealed record OnlineFinding(string DeviceId, string Source, OnlineState State, string Version,
    string Url, string Detail, string English, DateOnly? Released = null)
{
    internal AmdRelease? ChipsetRelease { get; init; }
}

// One cache per scan. No cookies, credentials, follow-up redirects, executable
// downloads, remote configuration or persistent device history.
internal sealed class MetadataSession(HttpClient client, TimeSpan timeout)
{
    private readonly Dictionary<string,Task<string>> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _slots = new(3);
    private const int MaxBytes = 3 * 1024 * 1024;
    internal static bool SafePage(string url, bool fetch = false)
    {
        if (url.Length > 512 || !Uri.TryCreate(url,UriKind.Absolute,out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            url.Contains('\\') || url.Any(char.IsControl) || (fetch && uri.Fragment.Length != 0)) return false;
        var path = uri.AbsolutePath;
        if (path.Contains('%') || path.Contains("..") || path.Contains("//")) return false;
        return uri.IdnHost switch
        {
            "www.amd.com" => uri.Query == "" && path.EndsWith(".html",StringComparison.Ordinal) &&
                (path.StartsWith("/en/support/",StringComparison.Ordinal) || path.StartsWith("/en/resources/support-articles/release-notes/",StringComparison.Ordinal)),
            "www.intel.com" => uri.Query == "" && path.StartsWith("/content/www/us/en/download/",StringComparison.Ordinal) &&
                path.EndsWith(".html",StringComparison.Ordinal),
            "www.realtek.com" => path == "/Download/List" && uri.Query == "?cate_id=584",
            "download.lenovo.com" => uri.Query == "" && path.EndsWith(".xml",StringComparison.OrdinalIgnoreCase) &&
                (path.StartsWith("/catalog/",StringComparison.Ordinal) || path.StartsWith("/pccbbs/mobiles/",StringComparison.Ordinal)),
            "www.msi.com" => !fetch && uri.Query == "" && !path.Contains('.') && path.Contains("support",StringComparison.OrdinalIgnoreCase),
            "pcsupport.lenovo.com" => !fetch && uri.Query == "" && !path.Contains('.'),
            _ => false
        };
    }

    internal Task<string> GetAsync(string url, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SafePage(url, true)) throw new InvalidDataException("Invalid metadata location.");
        lock (_cache)
        {
            if (_cache.TryGetValue(url,out var task)) return task;
            if (_cache.Count >= 12) throw new InvalidDataException("Metadata request limit reached.");
            return _cache[url] = ReadAsync(url,token);
        }
    }

    private async Task<string> ReadAsync(string url, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try
        {
            await _slots.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.UserAgent.ParseAdd("UpdateCenter/2.1.2");
                request.Headers.Accept.ParseAdd(url.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)
                    ? "application/xml, text/xml" : "text/html");
                using var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes ||
                    response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is not
                        ("text/html" or "text/xml" or "application/xml" or "application/xhtml+xml" or "text/plain"))
                    throw new InvalidDataException("Unexpected metadata response.");
                await response.Content.LoadIntoBufferAsync(MaxBytes,limit.Token).ConfigureAwait(false);
                return await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Metadata timeout."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Unreadable metadata response.",ex);
        }
    }
}

internal static class OnlineDiscovery
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(7), PooledConnectionLifetime = TimeSpan.FromMinutes(3)
    });

    internal static async Task<IReadOnlyList<OnlineFinding>> ScanAsync(HardwareScanResult scan,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var session = new MetadataSession(Client,TimeSpan.FromSeconds(12));
        var context = new OnlineContext(Environment.OSVersion.Version.Build,
            RuntimeInformation.OSArchitecture == Architecture.X64 && IntelWiredRelease.Workstation(), session.GetAsync);
        var results = await Task.WhenAll(ChipsetDiscovery.ScanAsync(scan,context,token),
            BoardDiscovery.ScanAsync(scan,context,token)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return results.SelectMany(s=>s).Distinct().ToArray();
    }
}
