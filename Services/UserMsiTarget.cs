using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace UpdateCenter.Services;

// Inspection only. The runner receives an immutable catalog constraint, never
// a path to the downloaded file. WinGet retrieves and verifies the installer.
internal sealed record UserMsiTarget(string Signer, UserMsiDatabase Database)
{
    internal const int Limit = 8 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(45) };

    internal static bool Source(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u) &&
        u is { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
            IsLoopback: false, UserInfo: "", Query: "", Fragment: "" } &&
        u.AbsoluteUri == value && u.Host.Contains('.') &&
        u.AbsolutePath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);

    internal static async Task<UserMsiTarget?> ReadAsync(WinGetInstallerVariant recipe, CancellationToken token)
    {
        if (!Source(recipe.Url)) return null;
        token.ThrowIfCancellationRequested();
        var path = CompanionTarget.InspectionPath(recipe.Hash);
        using var directories = MsiRegistrationReader.PinInspectionFolder(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await Client.GetAsync(recipe.Url, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not long length ||
                length is <= 0 or > Limit || response.Content.Headers.ContentEncoding.Count != 0) return null;
            await CompanionTarget.WriteVerifiedAsync(response.Content, length, path, recipe.Hash, timeout.Token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (!WinGetCopyEvidenceReader.NoReparsePoints(path)) return null;
        await using var file = MsiRegistrationReader.OpenInspectionFile(path);
        if (file.Length is <= 0 or > Limit || !Convert.ToHexString(await SHA256.HashDataAsync(file, token)
            .ConfigureAwait(false)).Equals(recipe.Hash, StringComparison.OrdinalIgnoreCase)) return null;
        file.Position = 0;
        var result = await Task.Run(() =>
            OfficialExeTrust.VerifiedSubject(file) is { Length: > 0 } signer &&
            MsiPackageReader.ReadUserDatabase(path) is { } database ? new UserMsiTarget(signer, database) : null,
            token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return result;
    }
}
