using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.DriverBackupFiles;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

internal sealed record DriverBackupInfo(Guid Id, DateTime CreatedUtc, string DeviceId, string HardwareId, string DeviceName,
    string Version, string InfName, string InfSha256, string TargetVersion)
{
    // Derived from the exact profile, never deserialized from the backup.
    internal bool Realtek => Same(HardwareId, RealtekEthernetProfile.Hardware);
    internal string Provider => Realtek ? RealtekEthernetProfile.Provider : "Intel";
    internal bool MatchesRealtek => Realtek && Version == RealtekEthernetProfile.OriginalVersion &&
        Same(InfSha256, RealtekEthernetProfile.OriginalInfHash) && TargetVersion == RealtekEthernetProfile.Version;
}

internal sealed class DriverBackupLease(DriverBackupInfo info, string infPath, IDisposable pins) : IDisposable
{
    internal DriverBackupInfo Info { get; } = info;
    internal string InfPath { get; } = infPath;
    public void Dispose() => pins.Dispose();
}

internal sealed class DriverBackupStore(string root, SecurityIdentifier owner, Func<string, string?> active,
    Action<string, string, CancellationToken> export, Func<string, FileStream, string?> verify)
{
    internal static DriverBackupStore Production => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "UpdateCenter-DriverBackups"),
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        OfficialDriverPackageService.ReadActiveInfSha256, Export, DriverInfTrust.VerifiedSubject);

    private static void Export(string inf, string destination, CancellationToken token)
    {
        if (!PublishedInf(inf) || !Path.IsPathFullyQualified(Environment.SystemDirectory)) throw Invalid();
        var result = ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            ["/export-driver", inf, destination], token, TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
        if (!result.Success) throw new InvalidOperationException(LocalizationService.Text(
            "Esportazione del driver non riuscita.", "Driver export failed.") + $" (PnPUtil {result.ExitCode})");
    }

    private static bool PublishedInf(string? name) => name is not null &&
        Regex.IsMatch(name, @"\Aoem[0-9]{1,10}\.inf\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal DriverBackupLease Capture(PlanItem plan, DriverInventoryItem device, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool realtek = plan.DriverPackageType == RealtekEthernetProfile.Kind;
        string provider = realtek ? RealtekEthernetProfile.Provider : "Intel";
        if (plan.DriverInstallMode != DriverInstallModes.OfficialInfPackage || plan.Kind != nameof(UpdateKind.Driver) ||
            plan.Vendor != provider || !Same(device.Provider, provider) || plan.CompatibleHardwareIds is not [var id] ||
            !PublishedInf(device.InfName) || realtek && RealtekEthernetProfile.Targets([device]).Count != 1 ||
            !Same(plan.DriverDeviceId, device.DeviceId) || !Same(plan.InstalledVersion, device.InstalledVersion) ||
            !Eligible(device, id, plan.AvailableVersion) || !Profile(id, plan.DriverPackageType, plan.AvailableVersion))
            throw Invalid();
        var info = new DriverBackupInfo(Guid.NewGuid(), DateTime.UtcNow, device.DeviceId, id, device.DeviceName,
            device.InstalledVersion, device.InfName, active(device.InfName) ?? throw Invalid(), plan.AvailableVersion);
        Validate(info, info.Id);
        using var machine = new DriverBackupFiles(owner);
        machine.PinRoot(root, create: true);
        var folder = Path.Combine(root, info.Id.ToString("N"));
        bool created = false;
        var files = new DriverBackupFiles(owner);
        try
        {
            files.PinDirectory(folder, create: true);
            created = true;
            string payload = Path.Combine(folder, "payload");
            files.PinDirectory(payload, create: true);
            export(info.InfName, payload, token);
            var (handles, members) = files.ReadPayload(payload, capture: true, token);
            string path = VerifyPackage(info, handles, members, token);
            if (!Same(info.InfSha256, active(info.InfName))) throw Invalid();
            files.Publish(folder, new(info, members), token);
            return new(info, path, files);
        }
        catch
        {
            files.Dispose();
            if (created) Discard(folder);
            throw;
        }
    }

    internal DriverBackupLease Open(Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (id == Guid.Empty) throw Invalid();
        var files = new DriverBackupFiles(owner);
        try
        {
            files.PinRoot(root, create: false);
            var folder = Path.Combine(root, id.ToString("N"));
            files.PinDirectory(folder, create: false);
            var manifest = files.ReadManifest(folder);
            Validate(manifest.Info, id);
            string payload = Path.Combine(folder, "payload");
            files.PinDirectory(payload, create: false);
            var (handles, members) = files.ReadPayload(payload, capture: false, token);
            if (!members.SequenceEqual(manifest.Members)) throw Invalid();
            var path = VerifyPackage(manifest.Info, handles, members, token);
            return new(manifest.Info, path, files);
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    // Display metadata only. Recovery must always call Open and recheck the device.
    internal IReadOnlyList<DriverBackupInfo> List()
    {
        if (!Directory.Exists(root)) return [];
        using var machine = new DriverBackupFiles(owner);
        machine.PinRoot(root, create: false);
        var results = new List<DriverBackupInfo>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                using var files = new DriverBackupFiles(owner);
                files.PinDirectory(folder, create: false);
                var info = files.ReadManifest(folder).Info;
                Validate(info, id);
                results.Add(info);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // Incomplete or unreadable entries never hide other backups.
            }
        }
        return results.OrderByDescending(x => x.CreatedUtc).ToArray();
    }

    private static bool Profile(string id, string kind, string target) => kind switch
    {
        RealtekEthernetProfile.Kind => Same(id, RealtekEthernetProfile.Hardware) && target == RealtekEthernetProfile.Version,
        IntelWifiProfile.Kind => IntelWifiInf.IsTarget(id) && target == "24.90.0.3",
        IntelConnectivity.Ethernet => target == IntelWiredRelease.Version &&
            Regex.IsMatch(id, @"\APCI\\VEN_8086&DEV_(?:15F3|125C)&SUBSYS_[0-9A-F]{8}\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        _ => false
    };

    private static void Validate(DriverBackupInfo info, Guid id)
    {
        if (id == Guid.Empty || info.Id != id || info.CreatedUtc == default || info.CreatedUtc.Kind != DateTimeKind.Utc ||
            info.DeviceName is not { Length: > 0 and <= 512 } || info.DeviceName.Any(char.IsControl) ||
            string.IsNullOrEmpty(info.HardwareId) || !OfficialDriverIdentity.MatchesInstance(info.HardwareId, info.DeviceId) ||
            !(info.MatchesRealtek || Profile(info.HardwareId, IntelWifiProfile.Kind, info.TargetVersion) ||
                Profile(info.HardwareId, IntelConnectivity.Ethernet, info.TargetVersion)) ||
            !PublishedInf(info.InfName) || info.InfSha256 is not {Length: 64} || !info.InfSha256.All(char.IsAsciiHexDigit) ||
            !VersionValid(info.Version) || DriverVersionComparer.Compare(info.TargetVersion, info.Version) <= 0) throw Invalid();
    }

    private string VerifyPackage(DriverBackupInfo info, FileStream[] handles, Member[] members, CancellationToken token)
    {
        FileStream[] OfType(string ext) => handles.Where(h => Same(Path.GetExtension(h.Name), ext)).ToArray();
        if (OfType(".inf") is not [var inf] || OfType(".cat") is not [var cat] || OfType(".sys").Length == 0 ||
            (info.MatchesRealtek ? !RealtekEthernetProfile.AllowsSize(inf.Length, info.InfSha256) : inf.Length > 1024 * 1024) ||
            !Same(members[Array.IndexOf(handles, inf)].Sha256, info.InfSha256)) throw Invalid();
        CheckInf(inf, info.Version, Path.GetFileName(cat.Name), handles.Where(h => h != inf && h != cat), info.MatchesRealtek);
        string? signer = null;
        foreach (var file in handles.Where(file => file != cat))
        {
            token.ThrowIfCancellationRequested();
            file.Position = 0;
            var subject = verify(cat.Name, file);
            signer ??= subject;
            if (!Same(signer, subject) || info.Realtek && !Same(subject, RealtekEthernetProfile.Signer)) throw Invalid();
        }
        token.ThrowIfCancellationRequested();
        return inf.Name;
    }

    // This is a completeness check on the byte-identical active INF, not a way
    // of authorizing a new driver. Restrict recovery to a single flat Net package.
    internal static void CheckInf(FileStream inf, string expectedVersion, string cat, IEnumerable<FileStream> payload, bool realtek)
    {
        var bytes = new byte[inf.Length];
        inf.ReadExactly(bytes);
        var contents = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)
            ? new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2)
            : new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        if (contents.Contains('\0')) throw Invalid();
        var version = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        using var reader = new StringReader(contents);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Split(';', 2)[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                if (!line.EndsWith(']')) throw Invalid();
                section = line[1..^1].Trim().ToUpperInvariant();
                if (section.StartsWith("SOURCEDISKSFILES", StringComparison.Ordinal) &&
                    section is not ("SOURCEDISKSFILES" or "SOURCEDISKSFILES.AMD64")) throw Invalid();
                if (section is "VERSION" or "SOURCEDISKSFILES" or "SOURCEDISKSFILES.AMD64" && !sections.Add(section))
                    throw Invalid();
                continue;
            }
            if (section is not ("VERSION" or "SOURCEDISKSFILES" or "SOURCEDISKSFILES.AMD64")) continue;
            if (line.Split('=', 2, StringSplitOptions.TrimEntries) is not [var key, var value] || value.Length == 0 ||
                line.EndsWith('\\')) throw Invalid();
            if (section == "VERSION")
            {
                if (!version.TryAdd(key, value)) throw Invalid();
            }
            else if (!sources.Add(key) || !Regex.IsMatch(value, @"\A[0-9]+\s*(?:,\s*(?:,\s*[0-9]*)?)?\z")) throw Invalid();
        }

        if (!Same(version.GetValueOrDefault("Class"), "Net") ||
            !Same(version.GetValueOrDefault("ClassGUID"), "{4d36e972-e325-11ce-bfc1-08002be10318}") ||
            !Same(version.GetValueOrDefault("Signature"), "\"$Windows NT$\"") ||
            version.GetValueOrDefault("DriverVer")?.Split(',', StringSplitOptions.TrimEntries) is not [_, var v] ||
            // Realtek pads some DriverVer components (10.054 vs Windows 10.54).
            v != expectedVersion && (!realtek || !VersionValid(v) || !VersionValid(expectedVersion) ||
                Version.Parse(v) != Version.Parse(expectedVersion)) ||
            version.Keys.Where(k => k.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase)).ToArray() is not [var keyCat] ||
            !(Same(keyCat, "CatalogFile") || Same(keyCat, "CatalogFile.NTamd64")) || !Same(version[keyCat], cat) ||
            !sources.SetEquals(payload.Select(x => Path.GetFileName(x.Name)))) throw Invalid();
    }
}
