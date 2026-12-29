using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace UpdateCenter.Services;

// One reviewed NuGet package, not a general ZIP installer. The Microsoft signature,
// MSI database and upgrade actions were reviewed on the exact inner bytes below.
internal static class GameInputArchive
{
    internal const string Url = "https://globalcdn.nuget.org/packages/microsoft.gameinput.4.1.327.nupkg";
    internal const string ArchiveHash = "356BCE505E679284497F78B72C675AE69B766562651FC6B35E05DCC454ECCC95";
    private const string MsiHash = "724C844F104F7B06B2966E7FC5CF053C21D022565B0BB8DEFF5F6FD35C673A19";
    private const string Entry = "redist/GameInputRedist.msi";
    private const int ArchiveSize = 6_247_789;
    private const int MsiSize = 3_694_592;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly SemaphoreSlim Gate = new(1);
    private static bool _verified;

    internal static async Task<bool> VerifyAsync(CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Only immutable byte evidence is shared. Each dispatch rechecks the WinGet
            // catalog, the installed registration and all three affected product families.
            if (_verified) return true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != System.Net.HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is long length && length != ArchiveSize) return false;
            await using var content = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var bytes = new byte[ArchiveSize];
            await content.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
            if (await content.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false) != 0 ||
                Convert.ToHexString(SHA256.HashData(bytes)) != ArchiveHash) return false;
            using var archive = new MemoryStream(bytes, writable: false);
            _verified = await HashInnerMsiAsync(archive, timeout.Token).ConfigureAwait(false) == MsiHash;
            return _verified;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
        finally { Gate.Release(); }
    }

    // Nothing is written to disk or launched. Check the directory before inflating even one byte.
    internal static async Task<string?> HashInnerMsiAsync(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is 0 or > 64) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 16 * 1024 * 1024;
        foreach (var e in zip.Entries)
        {
            var path = e.FullName;
            if (e.Length < 0 || e.Length > remaining || e.ExternalAttributes != 0 || path.Length is 0 or > 240 ||
                path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) ||
                path.Split('/').Any(s => s.Length == 0 || s.EndsWith('.') || s.Trim() != s) ||
                !names.Add(path) || path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) && path != Entry) return null;
            remaining -= e.Length;
        }
        if (zip.GetEntry(Entry) is not { Length: MsiSize } msi) return null;
        await using var source = msi.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if ((total += count) > MsiSize) return null;
            hash.AppendData(buffer, 0, count);
        }
        return total == MsiSize ? Convert.ToHexString(hash.GetHashAndReset()) : null;
    }
}
