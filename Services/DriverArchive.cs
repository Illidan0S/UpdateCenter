using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// One non-shareable download handle, then read locks on every extracted file
// through signature verification, device revalidation and the installation.
internal sealed class DriverArchive : IDisposable
{
    private const long MaximumDownloadBytes = 1024L * 1024 * 1024;
    private readonly StorageDirectoryPins pins = new();
    private readonly List<FileStream> locks = [];
    private readonly List<string> files = [];
    private bool disposed;
    internal string Root { get; }

    private DriverArchive(string root) => Root = root;

    internal static DriverArchive CreatePrivate()
    {
        // The elevated runner must not stage executable driver content in the
        // unelevated caller's TEMP directory or inherit its ACL.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(windows)) throw new DirectoryNotFoundException();
        return CreateIn(new DirectoryInfo(Path.Combine(windows, "Temp")),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
    }

    internal static DriverArchive CreateIn(DirectoryInfo parent, SecurityIdentifier owner)
    {
        var security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { owner, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) }.Distinct())
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var dir = new DirectoryInfo(Path.Combine(parent.FullName, "UpdateCenter-driver-" + Guid.NewGuid().ToString("N")));
        var stage = new DriverArchive(dir.FullName);
        try
        {
            stage.pins.Pin(parent.FullName, create: false);
            if (dir.Exists) throw new IOException();
            dir.Create(security);
            stage.pins.Pin(dir.FullName, create: false);
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
            if (dir.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) !=
                security.GetSecurityDescriptorSddlForm(sections) || dir.EnumerateFileSystemInfos().Any())
                throw new UnauthorizedAccessException(LocalizationService.Text(
                    "Cartella privata del driver non verificabile.", "Cannot verify the private driver directory."));
            return stage;
        }
        catch
        {
            stage.pins.Dispose();
            throw;
        }
    }

    internal void Prepare(PlanItem item, HttpClient client, Action<int, string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        var intel = item.DriverPackageType == IntelWifiProfile.Kind;
        var ethernet = item.DriverPackageType == IntelConnectivity.Ethernet;
        var realtek = item.DriverPackageType == RealtekEthernetProfile.Kind;
        if ((realtek ? !RealtekEthernetProfile.Matches(item) :
                 intel ? !IntelWifiProfile.Matches(item) : ethernet ? !IntelEthernetProfile.Matches(item) :
                 !string.Equals(item.DriverPackageType, "zip-inf", StringComparison.OrdinalIgnoreCase) ||
                 OfficialDriverPolicy.Same(item.ExpectedSha256, IntelWifiProfile.Digest) ||
                 OfficialDriverPolicy.Same(item.ExpectedSha256, RealtekEthernetProfile.Digest)) ||
            item.ExpectedSha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidDataException(LocalizationService.Text(
                "Sono ammessi solo pacchetti driver INF autorizzati con SHA-256.", "Only approved INF driver packages with SHA-256 are supported."));

        using Stream package = realtek ? new MemoryStream(RealtekEthernetProfile.Size) :
            new FileStream(Path.Combine(Root, "driver.zip"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 128 * 1024, FileOptions.DeleteOnClose);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        Download(item, client, package, progress, deadline.Token);
        if (package is FileStream disk) disk.Flush(true);
        progress?.Invoke(58, LocalizationService.Text("Verifica SHA-256 del driver…", "Checking driver SHA-256…"));
        token.ThrowIfCancellationRequested();
        package.Position = 0;
        var hash = SHA256.HashDataAsync(package, token).AsTask().GetAwaiter().GetResult();
        if (!Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(LocalizationService.Text(
                "Hash SHA-256 del driver non corrispondente.", "Driver SHA-256 mismatch."));

        if (intel || ethernet)
        {
            package.Position = 0;
            var expected = ethernet ? IntelEthernetProfile.Sha512 : IntelWifiProfile.Digest512;
            if (intel && package.Length != IntelWifiProfile.ArchiveBytes ||
                Convert.ToHexString(SHA512.HashDataAsync(package, token).AsTask().GetAwaiter().GetResult()) != expected)
                throw InvalidPackage();
        }

        progress?.Invoke(62, LocalizationService.Text("Estrazione del driver verificato…", "Extracting verified driver…"));
        token.ThrowIfCancellationRequested();
        package.Position = 0;
        if (realtek) RealtekCabinet.Extract(package, Root, files, locks, token);
        else Extract(package, item, token);
    }

    private static void Download(PlanItem item, HttpClient client, Stream destination, Action<int, string>? progress, CancellationToken token)
    {
        var current = new Uri(item.OfficialDownloadUrl, UriKind.Absolute);
        for (var hop = 0; hop <= 5; hop++)
        {
            token.ThrowIfCancellationRequested();
            var realtek = item.DriverPackageType == RealtekEthernetProfile.Kind;
            if ((realtek ? current.AbsoluteUri != RealtekEthernetProfile.Download || !RealtekEthernetProfile.Matches(item)
                         : !OfficialDriverCatalogService.IsOfficialUri(item.Vendor, current.AbsoluteUri)) ||
                !current.IsDefaultPort || current.UserInfo.Length != 0 || current.Fragment.Length != 0)
                throw new InvalidDataException(LocalizationService.Text(
                    "Origine del driver non autorizzata.", "Driver source not authorized."));
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            if (item.DriverPackageType == IntelWifiProfile.Kind)
            {
                if (current.AbsoluteUri != IntelWifiProfile.Download) throw InvalidPackage();
                request.Headers.Referrer = new Uri(IntelWifiProfile.ReleasePage);
            }
            else if (item.DriverPackageType == IntelConnectivity.Ethernet)
            {
                if (current.AbsoluteUri != IntelEthernetProfile.Download) throw InvalidPackage();
                request.Headers.Referrer = new Uri(IntelEthernetProfile.Page);
            }
            using var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false).GetAwaiter().GetResult();
            if (response.RequestMessage?.RequestUri != current)
                throw InvalidPackage();
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (realtek || item.DriverPackageType is IntelWifiProfile.Kind or IntelConnectivity.Ethernet) throw InvalidPackage();
                var location = response.Headers.Location ?? throw InvalidPackage();
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (response.StatusCode != HttpStatusCode.OK || length is 0 or > MaximumDownloadBytes ||
                response.Content.Headers.ContentEncoding.Count != 0) throw InvalidPackage();
            using var source = response.Content.ReadAsStream(token);
            var limit = realtek ? RealtekEthernetProfile.Size :
                item.DriverPackageType == IntelWifiProfile.Kind ? IntelWifiProfile.ArchiveBytes : MaximumDownloadBytes;
            if (length > limit) throw InvalidPackage();
            Copy(source, destination, length, limit, token, progress);
            return;
        }
        throw InvalidPackage();
    }

    private static void Copy(Stream source, Stream destination, long? expected, long limit, CancellationToken token,
        Action<int, string>? progress = null)
    {
        var buffer = new byte[128 * 1024];
        var reportedPercent = -1;
        long total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = source.ReadAsync(buffer.AsMemory(), token).AsTask().GetAwaiter().GetResult();
            if (read == 0) break;
            total += read;
            if (total > limit || total > expected) throw InvalidPackage();
            destination.Write(buffer, 0, read);
            if (progress is not null && expected > 0)
            {
                var percent = 15 + (int)(42 * total / expected.Value);
                if (reportedPercent == percent) continue;
                reportedPercent = percent;
                progress(percent, LocalizationService.Text("Download del driver…", "Downloading driver…"));
            }
        }
        if (total == 0 || expected.HasValue && total != expected.Value) throw InvalidPackage();
    }

    private void Extract(Stream package, PlanItem item, CancellationToken token)
    {
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var members = item.DriverPackageType switch
        {
            IntelWifiProfile.Kind => IntelWifiProfile.Members(archive),
            IntelConnectivity.Ethernet => IntelEthernetProfile.Members(archive,item,token),
            _ => SingleDriverMembers(archive,token)
        };
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(Root, member.Name);
            using (var source = member.Open())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                files.Add(path);
                Copy(source, output, member.Length, member.Length, token);
                output.Flush(true);
            }
            locks.Add(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        }
    }

    private static List<ZipArchiveEntry> SingleDriverMembers(ZipArchive archive, CancellationToken token)
    {
        if (archive.Entries.Count is < 3 or > 32) throw InvalidPackage();
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var members = new List<ZipArchiveEntry>();
        string? prefix = null;
        long remaining = 2 * MaximumDownloadBytes;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var directory = entry.FullName.EndsWith('/');
            var relative = directory ? entry.FullName[..^1] : entry.FullName;
            if (relative.Length is 0 or > 240 || relative.Split('/').Any(InvalidSegment) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) throw InvalidPackage();
            var kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if (kind != 0 && kind != (directory ? 0x4000 : 0x8000)) throw InvalidPackage();
            if (directory)
            {
                if (entry.Length != 0) throw InvalidPackage();
                continue;
            }

            // Only a single, self-contained INF/CAT/SYS set is eligible. Flatten
            // its common directory without ever constructing a path from it.
            var folder = relative[..(relative.LastIndexOf('/') + 1)];
            prefix ??= folder;
            var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
            var fileLimit = extension switch
            {
                ".inf" => 1024 * 1024,
                ".cat" => 16 * 1024 * 1024,
                ".sys" => MaximumDownloadBytes,
                _ => 0
            };
            if (folder != prefix || !extensions.Add(extension) || entry.Length <= 0 ||
                entry.Length > fileLimit || entry.Length > remaining) throw InvalidPackage();
            remaining -= entry.Length;
            members.Add(entry);
        }
        if (members.Count != 3) throw InvalidPackage();
        return members;
    }

    private static bool InvalidSegment(string part) =>
        !Regex.IsMatch(part, @"\A[A-Za-z0-9_-][A-Za-z0-9._-]{0,119}\z") || part.EndsWith('.') ||
        Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)|firmware|bios|uefi",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static InvalidDataException InvalidPackage() => new(LocalizationService.Text(
        "Pacchetto driver incompleto, non supportato o non valido.", "Driver package incomplete, unsupported or invalid."));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var handle in locks) handle.Dispose();
        foreach (var path in files)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { LogService.Write("Pulizia file temporaneo driver non riuscita.", ex); }
        }
        pins.Dispose();
        try { Directory.Delete(Root, recursive: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { LogService.Write("Pulizia cartella temporanea driver non riuscita.", ex); }
    }
}
