using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace UpdateCenter.Services;

// The file is inspection data only. It never becomes an executable argument.
// The ordinary Updates cleanup retires stale files. Every reader re-authenticates
// the complete contents before opening the database, including in the runner.
internal sealed record CompanionTarget(MsiPackageFacts Msi, CompanionFacts Package)
{
    internal const string Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const long Limit = 384L * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromMinutes(8) };

    internal static string InspectionPath(string hash)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException();
        AppPaths.EnsureCreated();
        if (!WinGetCopyEvidenceReader.NoReparsePoints(AppPaths.UpdatesDirectory)) throw new InvalidDataException();
        return Path.Combine(AppPaths.UpdatesDirectory, "inspection-" + hash.ToUpperInvariant() + ".msi");
    }

    internal static bool AllowedSource(Uri url) => url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true,
        UserInfo: "", Query: "", Fragment: "", Host: "github.com" } &&
        System.Text.RegularExpressions.Regex.IsMatch(url.AbsolutePath,
            @"\A/[A-Za-z0-9_-]+/[A-Za-z0-9_.-]+/releases/download/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\.msi\z");

    internal static async Task<CompanionTarget?> ReadAsync(WinGetInstallerVariant recipe, bool allowDownload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) || !AllowedSource(url)) return null;
        var path = InspectionPath(recipe.Hash);
        using var directories = MsiRegistrationReader.PinInspectionFolder(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) && allowDownload)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            try { await DownloadAsync(Client, url, path, recipe.Hash, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        }
        token.ThrowIfCancellationRequested();
        if (!File.Exists(path) || !WinGetCopyEvidenceReader.NoReparsePoints(path)) return null;
        await using var stream = MsiRegistrationReader.OpenInspectionFile(path);
        if (stream.Length is 0 or > Limit || !Convert.ToHexString(await SHA256.HashDataAsync(stream, token)
            .ConfigureAwait(false)).Equals(recipe.Hash, StringComparison.OrdinalIgnoreCase)) return null;
        var target = await Task.Run(() =>
        {
            stream.Position = 0;
            if (OfficialExeTrust.VerifiedSubject(stream) != Publisher ||
                MsiPackageReader.ReadDatabase(path) is not { } msi ||
                MsiPackageReader.ReadCompanion(path, msi, Environment.OSVersion.Version) is not { } app)
                return null;
            return new CompanionTarget(msi, app);
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return target;
    }

    internal static async Task DownloadAsync(HttpClient client, Uri url, string path, string expected, CancellationToken token)
    {
        if (!AllowedSource(url)) throw new InvalidDataException();
        using var release = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (release.StatusCode != HttpStatusCode.Redirect || release.Headers.Location is not
            { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com", UserInfo: "", IsDefaultPort: true,
                Fragment: "" } location) throw new InvalidDataException();
        using var response = await client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not long length ||
            length is <= 0 or > Limit || response.Content.Headers.ContentEncoding.Count != 0) throw new InvalidDataException();
        await WriteVerifiedAsync(response.Content, length, path, expected, token).ConfigureAwait(false);
    }

    internal static async Task WriteVerifiedAsync(HttpContent content, long length, string path, string expected, CancellationToken token)
    {
        if (length is <= 0 or > Limit) throw new InvalidDataException();
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    if (output.Length + count > length) throw new InvalidDataException();
                    digest.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
                if (output.Length != length || !Convert.ToHexString(digest.GetHashAndReset()).Equals(expected,
                    StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
