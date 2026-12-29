using System.Formats.Asn1;
using System.Globalization;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace UpdateCenter.Services;

internal sealed record CompanionFacts(string Family, string FullName, string Publisher, string PackageVersion,
    string Architecture, string ManifestSha256, string BlockMapSha256, string SignatureSha256, string Service,
    string ContractSha256, string RelativeServicePath, int ServiceStart);

internal static partial class MsiPackageReader
{
    private const string CompanionPublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const int MaxCompanionBytes = 16 * 1024 * 1024;

    // The caller authenticates the container and holds its deny-write/delete lock.
    // Open a read-only database, never an installer session or an embedded executable.
    internal static CompanionFacts? ReadCompanion(string path, MsiPackageFacts facts, Version os)
    {
        if (facts is not { Architecture: "x64", AllUsers: "1" } || MsiOpenDatabaseW(path, IntPtr.Zero, out var db) != 0)
            return null;
        try
        {
            var props = ReadProperties(db);
            if (props.GetValueOrDefault("Manufacturer") != "Microsoft Corporation" ||
                props.GetValueOrDefault("ProductVersion") != facts.ProductVersion ||
                !MsiPackageFacts.SameCode(props.GetValueOrDefault("ProductCode", ""), facts.ProductCode) ||
                !MsiPackageFacts.SameCode(props.GetValueOrDefault("UpgradeCode", ""), facts.UpgradeCode) ||
                !CompanionSequenceSafe(db, props) ||
                Rows(db, "SELECT `Name`,`ServiceType`,`StartType`,`ErrorControl`,`LoadOrderGroup`,`Dependencies`,`StartName`,`Password`,`Arguments`,`Component_` FROM `ServiceInstall`", 10)
                    is not [[{ } service, "16", { } start, { } error, null, null, "LocalSystem", null, null, { } component]] ||
                start is not ("2" or "3") || error is not ("1" or "32769") ||
                !Regex.IsMatch(service, @"\A[A-Za-z][A-Za-z0-9_.-]{0,127}\z")) return null;

            // Stop on install and uninstall, remove on uninstall. Wait for the service.
            if (Rows(db, "SELECT `Name`,`Event`,`Arguments`,`Wait`,`Component_` FROM `ServiceControl`", 5)
                is not [[{ } controlled, "162", null, "1", { } owner]] || controlled != service || owner != component) return null;
            var files = Rows(db, "SELECT `File`,`Component_`,`FileName` FROM `File`", 3);
            if (files.Any(f => f[2] is null || f[2]!.Split('|').Any(IsDriverFile)) ||
                Rows(db, "SELECT `Component`,`Directory_`,`Condition`,`KeyPath` FROM `Component`", 4)
                    .Where(c => c[0] == component).ToArray() is not [[_, { } directory, null, { } key]] ||
                files.Where(f => f[0] == key && f[1] == component).ToArray() is not [[_, _, { } names]] ||
                Rows(db, "SELECT `Directory`,`Directory_Parent`,`DefaultDir` FROM `Directory`", 3)
                    .Where(d => d[0] == directory).ToArray() is not [[_, "ProgramFiles64Folder", { } folder]]) return null;
            var exe = names.Split('|')[^1];
            var parent = folder.Split('|')[^1];
            if (!Regex.IsMatch(exe, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,123}\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                !Regex.IsMatch(parent, @"\A[A-Za-z0-9][A-Za-z0-9_. -]{0,126}[A-Za-z0-9_-]\z")) return null;
            var serviceContract = string.Join('\0', service, "LocalSystem", start, error, parent, exe);
            var bytes = ReadCompanionBinary(db);
            return bytes is null ? null : ReadCompanionPackage(bytes, facts.ProductVersion, os, service, serviceContract,
                Path.Combine(parent, exe), int.Parse(start, CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or FormatException or
            InvalidOperationException or BadImageFormatException or XmlException or CryptographicException or
            AsnContentException or OverflowException or NotSupportedException)
        { return null; }
        finally { MsiCloseHandle(db); }
    }

    private static bool IsDriverFile(string name) =>
        Path.GetExtension(name.TrimEnd(' ', '.')).ToLowerInvariant() is ".inf" or ".sys";

    private static bool CompanionSequenceSafe(uint db, Dictionary<string, string> props)
    {
        // Defaults may differ. The install command fixes both properties. Reject
        // other writers and any scheduled reboot even if it is conditional.
        var guarded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MSIRMSHUTDOWN", "REBOOT" };
        var tables = Rows(db, "SELECT `Name` FROM `_Tables`", 1).Select(t => t[0]).ToHashSet();
        if (tables.Contains("MsiEmbeddedChainer") || tables.Contains("MsiDriverPackages") ||
            !props.GetValueOrDefault("SecureCustomProperties", "").Split(';').Contains("MSIRMSHUTDOWN") ||
            tables.Contains("AppSearch") && Rows(db, "SELECT `Property` FROM `AppSearch`", 1).Any(r => guarded.Contains(r[0]!)))
            return false;
        var steps = Rows(db, "SELECT `Action`,`Sequence` FROM `InstallExecuteSequence`", 2)
            .ToDictionary(r => r[0]!, r => int.Parse(r[1]!, CultureInfo.InvariantCulture), StringComparer.Ordinal);
        if (steps.ContainsKey("ScheduleReboot") || steps.ContainsKey("ForceReboot") ||
            !steps.TryGetValue("RemoveExistingProducts", out var remove) || remove <= 0 ||
            tables.Contains("InstallUISequence") && Rows(db, "SELECT `Action` FROM `InstallUISequence`", 1)
                .Any(r => r[0] is "ScheduleReboot" or "ForceReboot")) return false;
        if (tables.Contains("CustomAction"))
            foreach (var row in Rows(db, "SELECT `Action`,`Type`,`Source` FROM `CustomAction`", 3))
                if (steps.TryGetValue(row[0]!, out var at) &&
                    ChangesRemovalProof(int.Parse(row[1]!, CultureInfo.InvariantCulture), row[2], at <= remove, guarded))
                    return false;
        return true;
    }

    private static bool NativeCompanionImage(byte[] bytes, bool dll)
    {
        using var image = new PEReader(new MemoryStream(bytes, writable: false));
        var header = image.PEHeaders;
        return header.PEHeader?.Magic == PEMagic.PE32Plus && header.CoffHeader.Machine == Machine.Amd64 &&
            header.IsDll == dll && (header.CoffHeader.Characteristics & Characteristics.ExecutableImage) != 0;
    }

    private static byte[]? ReadCompanionBinary(uint db)
    {
        if (MsiDatabaseOpenViewW(db, "SELECT `Data` FROM `Binary`", out var view) != 0) return null;
        try
        {
            if (MsiViewExecute(view, 0) != 0) return null;
            byte[]? package = null;
            var dll = false;
            for (var i = 0; i <= 2; i++)
            {
                var result = MsiViewFetch(view, out var record);
                if (result == 259) return dll ? package : null;
                if (result != 0) return null;
                try
                {
                    var size = MsiRecordDataSize(record, 1);
                    if (i == 2 || size is <= 4 or >= MaxCompanionBytes) return null;
                    var data = new byte[size];
                    if (MsiRecordReadStream(record, 1, data, ref size) != 0 || size != data.Length) return null;
                    if (data.AsSpan().StartsWith("PK\x03\x04"u8) && package is null) package = data;
                    else if (!dll && data.AsSpan().StartsWith("MZ"u8) && NativeCompanionImage(data, dll: true)) dll = true;
                    else return null;
                }
                finally { MsiCloseHandle(record); }
            }
            return null;
        }
        finally { MsiCloseHandle(view); }
    }

    private static CompanionFacts? ReadCompanionPackage(byte[] bytes, string version, Version os, string service,
        string serviceContract, string relativeServicePath, int serviceStart)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (zip.Entries.Count is < 5 or > 256 || zip.Entries.Sum(e => e.Length) > 2L * MaxCompanionBytes) return null;
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            if (e.Length is <= 0 or > MaxCompanionBytes || e.FullName.Length > 240 || !seen.Add(e.FullName) ||
                e.FullName.IndexOfAny(['\\', ':', '\0']) >= 0 || e.FullName.Split('/').Any(s => s is "" or "." or ".." ||
                    s.EndsWith(' ') || s.EndsWith('.')) || IsDriverFile(e.FullName)) return null;
            entries.Add(e.FullName, e);
        }
        byte[] Read(string name, int maximum)
        {
            if (!entries.TryGetValue(name, out var e) || e.Length > maximum) throw new InvalidDataException();
            using var stream = e.Open();
            var data = new byte[(int)e.Length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1) throw new InvalidDataException();
            return data;
        }

        var manifest = Read("AppxManifest.xml", 256 * 1024);
        var blocks = Read("AppxBlockMap.xml", 1024 * 1024);
        var signature = Read("AppxSignature.p7x", 256 * 1024);
        if (!SignedCompanionMap(signature, blocks, Read("[Content_Types].xml", 128 * 1024),
                Read("AppxMetadata/CodeIntegrity.cat", 1024 * 1024)) ||
            !CompanionFilesMatch(blocks, entries)) return null;
        const string foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace appx = foundation, restricted = foundation + "/restrictedcapabilities";
        var root = CompanionXml(manifest);
        if (root.Name != appx + "Package" ||
            root.Elements(appx + "Identity").ToArray() is not [var id] ||
            (string?)id.Attribute("Name") is not { } name || !Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}\z") ||
            (string?)id.Attribute("Publisher") != CompanionPublisher || (string?)id.Attribute("ProcessorArchitecture") != "x64" ||
            id.Attribute("ResourceId") is not null || (string?)id.Attribute("Version") != version ||
            !PackageNumber(version, out _) ||
            root.Elements(appx + "Dependencies").ToArray() is not [var deps] ||
            deps.Elements().ToArray() is not [var target] || target.Name != appx + "TargetDeviceFamily" ||
            (string?)target.Attribute("Name") != "Windows.Desktop" ||
            !PackageNumber((string?)target.Attribute("MinVersion"), out var minimum) || minimum > os ||
            !PackageNumber((string?)target.Attribute("MaxVersionTested"), out var tested) || tested < minimum ||
            root.Elements(appx + "Applications").ToArray() is not [var apps] ||
            apps.Elements().ToArray() is not [var app] || app.Name != appx + "Application" ||
            string.IsNullOrEmpty((string?)app.Attribute("Id")) ||
            (string?)app.Attribute("EntryPoint") != "Windows.FullTrustApplication" ||
            (string?)app.Attribute("Executable") is not { } exe || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !NativeCompanionImage(Read(exe.Replace('\\', '/'), MaxCompanionBytes), dll: false) ||
            root.Descendants().Any(n => n.Name.LocalName is "Service" or "Services" ||
                n.Name.LocalName == "Extension" && (string?)n.Attribute("Category") is not ("windows.appExecutionAlias" or "windows.appExtension")) ||
            root.Elements(appx + "Capabilities").ToArray() is not [var capabilities]) return null;

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cap in capabilities.Elements())
        {
            if (cap.HasElements || (string?)cap.Attribute("Name") is not { } permission || !permissions.Add(permission) ||
                permission is not ("internetClient" or "runFullTrust" or "unvirtualizedResources" or "localSystemServices") ||
                cap.Name != (permission == "internetClient" ? appx : restricted) + "Capability") return null;
        }
        if (!permissions.Contains("internetClient")) return null;

        // The entire activation contract, including aliases and capability namespaces,
        // must agree between releases. Only the package version may change.
        id.Attribute("Version")!.Remove();
        var contract = Encoding.UTF8.GetBytes(serviceContract + '\0' + root.ToString(SaveOptions.DisableFormatting));
        static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
        return new(name + "_8wekyb3d8bbwe", $"{name}_{version}_x64__8wekyb3d8bbwe", CompanionPublisher, version, "x64",
            Hash(manifest), Hash(blocks), Hash(signature), service, Hash(contract), relativeServicePath, serviceStart);
    }

    private static bool PackageNumber(string? text, out Version? version) =>
        Version.TryParse(text, out version) && version.Revision >= 0 && version.Major <= ushort.MaxValue &&
        version.Minor <= ushort.MaxValue && version.Build <= ushort.MaxValue && version.Revision <= ushort.MaxValue &&
        version.ToString() == text;

    private static XElement CompanionXml(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 };
        using (var check = XmlReader.Create(input, settings))
            while (check.Read()) if (check.Depth > 32) throw new InvalidDataException();
        input.Position = 0;
        using var reader = XmlReader.Create(input, settings);
        return XDocument.Load(reader).Root ?? throw new InvalidDataException();
    }

    // Validate the embedded signature and signed file map. Trust of the container
    // and Windows registration is established separately by the caller.
    private static bool SignedCompanionMap(byte[] signature, byte[] map, byte[] contentTypes, byte[] catalog)
    {
        if (!signature.AsSpan().StartsWith("PKCX"u8)) return false;
        var cms = new SignedCms();
        cms.Decode(signature.AsSpan(4));
        if (cms.ContentInfo.ContentType.Value != "1.3.6.1.4.1.311.2.1.4" || cms.SignerInfos.Count != 1 ||
            cms.SignerInfos[0].Certificate?.Subject != CompanionPublisher) return false;
        cms.CheckSignature(verifySignatureOnly: true);
        var content = new AsnReader(cms.ContentInfo.Content, AsnEncodingRules.DER);
        var indirect = content.ReadSequence();
        content.ThrowIfNotEmpty();
        indirect.ReadSequence();
        var digest = indirect.ReadSequence();
        indirect.ThrowIfNotEmpty();
        var algorithm = digest.ReadSequence();
        if (algorithm.ReadObjectIdentifier() != "2.16.840.1.101.3.4.2.1") return false;
        algorithm.ReadNull();
        algorithm.ThrowIfNotEmpty();
        var hashes = digest.ReadOctetString().AsSpan();
        digest.ThrowIfNotEmpty();
        return hashes.Length == 184 && hashes.StartsWith("APPXAXPC"u8) && hashes[40..].StartsWith("AXCD"u8) &&
            hashes[76..].StartsWith("AXCT"u8) && hashes[80..112].SequenceEqual(SHA256.HashData(contentTypes)) &&
            hashes[112..].StartsWith("AXBM"u8) && hashes[116..148].SequenceEqual(SHA256.HashData(map)) &&
            hashes[148..].StartsWith("AXCI"u8) && hashes[152..].SequenceEqual(SHA256.HashData(catalog));
    }

    private static bool CompanionFilesMatch(byte[] map, Dictionary<string, ZipArchiveEntry> entries)
    {
        XNamespace ns = "http://schemas.microsoft.com/appx/2010/blockmap";
        XNamespace newer = "http://schemas.microsoft.com/appx/2021/blockmap";
        var root = CompanionXml(map);
        if (root.Name != ns + "BlockMap" || (string?)root.Attribute("HashMethod") != "http://www.w3.org/2001/04/xmlenc#sha256")
            return false;
        var pending = entries.Keys.ToHashSet(StringComparer.Ordinal);
        pending.ExceptWith(["AppxBlockMap.xml", "AppxSignature.p7x", "[Content_Types].xml", "AppxMetadata/CodeIntegrity.cat"]);
        var buffer = new byte[65536];
        foreach (var file in root.Elements())
        {
            if (file.Name != ns + "File" || (string?)file.Attribute("Name") is not { } raw) return false;
            var name = raw.Replace('\\', '/');
            if (!pending.Remove(name) || (string?)file.Attribute("Size") != entries[name].Length.ToString(CultureInfo.InvariantCulture))
                return false;
            using var stream = entries[name].Open();
            var remaining = entries[name].Length;
            foreach (var block in file.Elements())
            {
                if (block.Name == newer + "FileHash" && remaining == 0) continue;
                if (block.Name != ns + "Block" || remaining <= 0) return false;
                var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining));
                stream.ReadExactly(part);
                if ((string?)block.Attribute("Hash") != Convert.ToBase64String(SHA256.HashData(part))) return false;
                remaining -= part.Length;
            }
            if (remaining != 0 || stream.ReadByte() != -1) return false;
        }
        return pending.Count == 0;
    }

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiRecordDataSize(uint record, uint field);
    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiRecordReadStream(uint record, uint field, [Out] byte[] buffer, ref uint size);
}
