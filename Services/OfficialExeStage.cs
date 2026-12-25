using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Security.Principal;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// DriverArchive owns the private directory, ACL checks and directory pins.
// A prepared EXE stays read-locked until the caller finishes waiting for it.
internal sealed class OfficialExeStage : IDisposable
{
    private const long MaximumBytes = 1024L * 1024 * 1024;
    private readonly DriverArchive directory;
    private FileStream? pin;
    private string? ownedPath;
    private bool ready, disposed, started;
    private string? preparedPlan;
    internal bool Matches(PlanItem item) => ready && !disposed && preparedPlan == System.Text.Json.JsonSerializer.Serialize(item);

    private OfficialExeStage(DriverArchive directory) => this.directory = directory;

    internal static OfficialExeStage CreatePrivate() => new(DriverArchive.CreatePrivate());

    internal static OfficialExeStage CreateIn(DirectoryInfo parent, SecurityIdentifier owner) =>
        new(DriverArchive.CreateIn(parent, owner));

    internal string FilePath => ready && !disposed ? pin!.Name : throw new InvalidOperationException();

    internal void Prepare(PlanItem item, HttpClient client, Action<int, string>? progress, CancellationToken token) =>
        Prepare(item, client, progress, token, OfficialExeTrust.VerifiedSubject);

    internal void Prepare(PlanItem item, HttpClient client, Action<int, string>? progress, CancellationToken token,
        Func<FileStream, string?> verifySubject)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (started) throw new InvalidOperationException();
        started = true;
        token.ThrowIfCancellationRequested();
        if (!OfficialExeProfile.IsExe(item.DriverPackageType) ||
            item.DriverPackageType == IntelConnectivity.Bluetooth && OfficialExeProfile.InfDigest(item) is null ||
            item.ExpectedSha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
            item.ExpectedSignerSubjects is not { Count: > 0 } subjects || !subjects.All(OfficialExeTrust.FullSubject) ||
            !OfficialDriverCatalogService.IsOfficialUri(item.Vendor, item.OfficialDownloadUrl)) throw Invalid();
        var url = new Uri(item.OfficialDownloadUrl, UriKind.Absolute);
        if (!url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        var expected = subjects.ToArray();
        preparedPlan = System.Text.Json.JsonSerializer.Serialize(item);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        var path = Path.Combine(directory.Root, "driver-installer.exe");
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            ownedPath = path;
            Download(url, client, output, progress, deadline.Token, item.DriverPackageType == IntelConnectivity.Bluetooth);
            output.Flush(true);
        }

        // All byte checks are on the final read handle, after the exclusive writer is closed.
        // Neither the URL file name nor response Content-Disposition determines the local path.
        // Open the leaf itself first. A normal open would follow a reparse point
        // before the handle attributes could be checked. Never share write/delete.
        using (var leaf = OpenLeaf(path, 0x80000000, FileShare.Read, 0, FileMode.Open, 0x00200000, 0))
        {
            if (leaf.IsInvalid || (File.GetAttributes(leaf) & FileAttributes.ReparsePoint) != 0) throw Invalid();
            pin = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        if (pin.Length is <= 0 or > MaximumBytes) throw Invalid();
        progress?.Invoke(58, LocalizationService.Text("Verifica SHA-256 del driver…", "Checking driver SHA-256…"));
        var actual = SHA256.HashDataAsync(pin, deadline.Token).AsTask().GetAwaiter().GetResult();
        if (!Convert.ToHexString(actual).Equals(digest, StringComparison.OrdinalIgnoreCase)) throw Invalid();
        pin.Position = 0;
        if (item.DriverPackageType == IntelConnectivity.Bluetooth)
        {
            if (Convert.ToHexString(SHA512.HashDataAsync(pin, deadline.Token).AsTask().GetAwaiter().GetResult()) != IntelBluetoothProfile.Sha512)
                throw Invalid();
            pin.Position = 0;
        }
        OfficialExeTrust.ValidateImage(pin);
        pin.Position = 0;
        progress?.Invoke(72, LocalizationService.Text("Verifica della firma del programma di installazione…",
            "Checking installer signature…"));
        deadline.Token.ThrowIfCancellationRequested();
        var subject = verifySubject(pin);
        deadline.Token.ThrowIfCancellationRequested();
        if (subject is null || !expected.Contains(subject, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException(LocalizationService.Text(
                "Firma del programma di installazione non valida o non autorizzata.",
                "Installer signature invalid or not authorized."));
        ready = true;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenLeaf(string path, uint access, FileShare share,
        nint security, FileMode creation, uint flags, nint template);

    private static void Download(Uri url, HttpClient client, Stream output, Action<int, string>? progress,
        CancellationToken token, bool bluetooth)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (bluetooth) request.Headers.Referrer = new Uri(IntelBluetoothProfile.Page);
        using var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false).GetAwaiter().GetResult();
        var headers = response.Content.Headers;
        var length = headers.ContentLength;
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != url.AbsoluteUri ||
            headers.ContentEncoding.Count != 0 || headers.ContentRange is not null || length is <= 0 or > MaximumBytes)
            throw Invalid();
        using var source = response.Content.ReadAsStream(token);
        var buffer = new byte[128 * 1024];
        long received = 0;
        int previous = -1;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = source.ReadAsync(buffer.AsMemory(), token).AsTask().GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (count == 0) break;
            received += count;
            if (received > MaximumBytes || received > length) throw Invalid();
            output.Write(buffer, 0, count);
            if (progress is null || !length.HasValue) continue;
            var percent = 15 + (int)(42 * received / length.Value);
            if (percent == previous) continue;
            previous = percent;
            progress(percent, LocalizationService.Text("Download del driver…", "Downloading driver…"));
        }
        if (received == 0 || length.HasValue && received != length.Value) throw Invalid();
    }

    private static InvalidDataException Invalid() => new(LocalizationService.Text(
        "Origine, contenuto o impronta del programma di installazione non validi.",
        "Invalid installer source, content or digest."));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            pin?.Dispose();
            if (ownedPath is not null) File.Delete(ownedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogService.Write("Pulizia del programma di installazione temporaneo non riuscita.", ex);
        }
        finally { directory.Dispose(); }
    }
}
