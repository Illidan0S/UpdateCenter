using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Single-model packages and reviewed multi-model releases have separate profiles.
// All verified files stay pinned until after dispatch and final verification.
internal sealed class DriverInfPackage : IDisposable
{
    private readonly List<FileStream> _files = [];
    internal string InfPath { get; private set; } = "";
    internal string InfSha256 { get; private set; } = "";

    internal IReadOnlySet<string>? AffectedModels { get; private set; }

    private DriverInfPackage() { }

    internal static bool IsSupportedId(string? id) =>
        id is { Length: > 0 and <= 80 } && Regex.IsMatch(id,
            @"\A(?:PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}(?:&REV_[0-9A-F]{2})?|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&REV_[0-9A-F]{4})?(?:&MI_[0-9A-F]{2})?)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static DriverInfPackage OpenVerified(string root, PlanItem item, Version windows, Architecture architecture,
        Func<string, FileStream, string?> verifiedSubject, Func<string, FileAttributes>? readAttributes = null,
        CancellationToken token = default)
    {
        if (architecture != Architecture.X64 || windows.Major != 10 || windows.Minor != 0 || windows.Build < 17763 ||
            item.CompatibleHardwareIds is not [var id] || !IsSupportedId(id)) throw Invalid();

        readAttributes ??= File.GetAttributes;
        // The archive stage is pinned and flat. Check each ancestor before
        // inspecting its children and never descend into an unexpected directory.
        if (!Path.IsPathFullyQualified(root) || root.Length < 3 || !char.IsAsciiLetter(root[0]) ||
            root[1] != ':' || root[2] != '\\' || !Path.GetFullPath(root).Equals(root, StringComparison.OrdinalIgnoreCase))
            throw Invalid();
        var chain = new Stack<string>();
        for (DirectoryInfo? dir = new(root); dir is not null; dir = dir.Parent)
            chain.Push(dir.FullName);
        foreach (var directory in chain)
            if ((readAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw Invalid();

        var intel = item.DriverPackageType == IntelWifiProfile.Kind;
        var wired = item.DriverPackageType == IntelConnectivity.Ethernet;
        var realtek = item.DriverPackageType == RealtekEthernetProfile.Kind;
        var count = intel ? IntelWifiProfile.FileCount : wired ? IntelWiredRelease.FileCount : 3;
        var paths = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly).Take(count + 1).ToArray();
        if (paths.Length != count || paths.Any(path => (readAttributes(path) &
            (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)) throw Invalid();

        var package = new DriverInfPackage();
        try
        {
            if (intel || wired || realtek)
            {
                var files = new Dictionary<string, FileStream>(StringComparer.Ordinal);
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    files.Add(Path.GetFileName(path), package.PinFile(path, readAttributes));
                }
                if (realtek)
                {
                    package.AffectedModels = RealtekCabinet.Verify(files, item, windows.Build, verifiedSubject, token);
                    package.InfPath = files[RealtekCabinet.Inf].Name;
                    package.InfSha256 = RealtekEthernetProfile.InfHash;
                    return package;
                }
                package.AffectedModels = wired
                    ? IntelWiredRelease.Verify(files, item, windows.Build, verifiedSubject, token)
                    : IntelWifiProfile.Verify(files, item, windows.Build, verifiedSubject, token);
                package.InfPath = files[wired ? IntelWiredRelease.SelectedInf : IntelWifiProfile.SelectedInf].Name;
                package.InfSha256 = wired ? IntelWiredRelease.InfHash : IntelWifiProfile.ActiveInfHash;
                return package;
            }
            var inf = package.Pin(paths, ".inf", readAttributes);
            var cat = package.Pin(paths, ".cat", readAttributes);
            var sys = package.Pin(paths, ".sys", readAttributes);
            if (inf.Length > 1024 * 1024) throw Invalid();
            var bytes = new byte[(int)inf.Length];
            inf.ReadExactly(bytes);
            // Accept simple ASCII or strict Unicode little-endian INFs. No fallback
            // conversion that could let Windows interpret different directives.
            var contents = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)
                ? new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2)
                : bytes.All(b => b < 128) ? Encoding.ASCII.GetString(bytes) : throw Invalid();
            DriverInfProfile.Validate(contents, id, item.AvailableVersion, windows.Build,
                Path.GetFileName(cat.Name), Path.GetFileName(sys.Name));
            inf.Position = 0;
            foreach (var member in new[] { inf, sys })
            {
                var subject = verifiedSubject(cat.Name, member);
                if (string.IsNullOrWhiteSpace(subject) ||
                    !item.ExpectedSignerSubjects.Contains(subject, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(LocalizationService.Text(
                        "Il catalogo firmato del driver non conferma tutti i file con il firmatario atteso.",
                        "The signed driver catalog did not verify every file with the expected signer."));
            }
            package.InfPath = inf.Name;
            package.InfSha256 = Convert.ToHexString(SHA256.HashData(bytes));
            return package;
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    private FileStream Pin(string[] paths, string extension, Func<string, FileAttributes> readAttributes)
    {
        var path = paths.FirstOrDefault(x => Path.GetExtension(x).Equals(extension, StringComparison.OrdinalIgnoreCase));
        return PinFile(path ?? throw Invalid(), readAttributes);
    }

    private FileStream PinFile(string path, Func<string, FileAttributes> readAttributes)
    {
        if ((readAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            !Regex.IsMatch(Path.GetFileNameWithoutExtension(path), @"\A[a-zA-Z0-9_-]{1,120}\z")) throw Invalid();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _files.Add(stream);
        if (stream.Length == 0) throw Invalid();
        return stream;
    }

    public void Dispose()
    {
        foreach (var file in _files) file.Dispose();
    }

    internal static InvalidOperationException Invalid() => new(LocalizationService.Text(
        "Pacchetto driver escluso. Il modello, la versione o i file non corrispondono al profilo di rete autorizzato per questo dispositivo.",
        "Driver package excluded. Its model, version or files do not match the authorized network profile for this device."));
}
