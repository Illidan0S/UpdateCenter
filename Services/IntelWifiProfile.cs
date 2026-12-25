using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.DriverInfPackage;

namespace UpdateCenter.Services;

// An immutable verification profile, not an offer. Authorization still requires
// a separate exact entry and signer in the embedded catalog and local consent.
internal static class IntelWifiProfile
{
    internal const string Kind = IntelWifiRelease.Kind;
    internal const string Digest = "59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125";
    internal const string Digest512 = "692F884D56E77C7275D42085C93AF41B62D426F2044E20612F1DE762D969B7EB598CB20251306EC2018E0496B4FF59B4E0834302FA4158F8998D060F575B0DD0";
    internal const string ReleasePage = "https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html";
    internal const string Download = "https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip";
    internal const string SelectedInf = "Netwtw6e.INF";
    internal const long ArchiveBytes = 64545271;
    private const string Six = "netwtw6e.cat";
    private const string Eight = "netwtw08.cat";
    // A necessary restriction for this release. It does not populate the production
    // allowlist: the same full subject must also be authorized by the embedded entry.
    private const string HardwarePublisher = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const string DriverVersion = "24.90.0.3";

    private sealed record FileSpec(string Name, long Length, string Sha256, params string[] Catalogs);
    // Verified D3 inventory. Each CAT covers exactly its own INF and SourceDisksFiles.
    // Shared files must pass both membership checks. Never infer the required signer here.
    private static readonly FileSpec[] Files =
    [
        new("IntelIhvRouter08.dll", 1851560, "9634053827C0F7E8CFC9A6E027139F0028EF1F4B78108C873C9789EFADB45766", Eight),
        new("IntelIhvRouter10.dll", 1851560, "2C8DB2D7284420C493BAB1C61278CFED29743B7EC6718B1A1F6DB1F07431DDD4", Eight),
        new("IntelIhvRouter14.dll", 1851560, "0CC1AAAE2BBA9234088D526C766F5918B68174DFFAEB4F93AEBB658010D20E9E", Six, Eight),
        new("IntelIhvRouter16.dll", 1851560, "9A2253CA19B3BF53DE3AEDFE85D74347BD808B1D19AA4AD5BB68345F6B6EE250", Six, Eight),
        new("IntelIhvRouter18.dll", 1851560, "D2CE00CFCFA657001CDBB3E3D33B660FCCCF30489DF60C52C17F8D7463A8BE12", Six),
        new("IntelIhvRouter20.dll", 1851560, "B514E3D1D3FB6646177CC416931B2CBEE615177A03982654264454EBB77EC5A1", Six),
        new("NETwaw14.sys", 5723816, "22569026E5FE2C7F0F5A8C6ADF76663360326E9020F4C457D376BA6930FA58B2", Six),
        new("NETwaw18.sys", 6375592, "0B21C234BB9738CA45A30232FAF73D2D6B42F51BC10BC882DD249D1EBD4203E2", Six),
        new("NETwaw20.sys", 6515368, "00D3719E4CE78CB2F54E728F644B6F461A1E42533BB2919DA6D7606098528E25", Six),
        new("Netwfw08.dat", 3156424, "030ADC2446FB44C0603860275FB5B4695BAB6A852EF11C8DA63D14924E7A7BCA", Eight),
        new("Netwfw10.dat", 15553428, "D96C9860C80DAD4A3517A817466E11B8E2038CA1096C2E5EE8DCB13B8D38E3E4", Eight),
        new("Netwfw14.dat", 16797512, "EAE03CC3CCE839C344FDE88BBF1AC4336516ABA351BF4BFD624F089535A2325C", Six, Eight),
        new("Netwfw16.dat", 9232480, "B3557C6B7F5E64EC48BD1826F1324C3C8925233FBEC97F9DBEF5F874F4E5F652", Six, Eight),
        new("Netwfw18.dat", 4873136, "6AC45A982EB0741BAFE8E2A477D04BE5DA2C85487F21FB4D71347B17B9304650", Six),
        new("Netwfw20.dat", 48807288, "8779DC5816612BACED062C69B44A9C9C4E3A45FB11B8FC0C1C599D678C637630", Six),
        new("netwtw08.cat", 121390, "41CCD92B0BC220B94457AA8444BEABB007D7F246A0ECECEA7CE5857DFABB49F0"),
        new("Netwtw08.INF", 863510, "E6E62D8CB68D26D2605911044CA5F022B6B768698B1325B948A8F86F25EEFC99", Eight),
        new("NETwtw08.sys", 8950440, "DF5E119CE271EBFA2837FD99DEAC7F738AAC66FCD5BC085017576DA2F4BBE974", Eight),
        new("NETwtw10.sys", 5310632, "2ABE3D4D5E68B0A17D22BD5557927181091BE0E47B8DFFCC3B6B0FCEB163ADCB", Eight),
        new("NETwtw14.sys", 5678760, "7F904B3E11EFFA9244FFAD9BA012A39261B146C6A74550B22830C022B0BEFB41", Six, Eight),
        new("NETwtw16.sys", 6049448, "72A1478FB82DFC1B30258EEC0E0196FCDC42F37F43B9C5AA6D575E0CFFEE8691", Six, Eight),
        new("NETwtw18.sys", 6312616, "FF5D3A58D7DC252D91B8EFADB7938EDC36F1316B746EE868828B585665518A23", Six),
        new("NETwtw20.sys", 6437544, "7C4CDA304562211E6CFCB94C1BFEA941BCB8B01EF51DE7E71FD5E01C58BADE54", Six),
        new("netwtw6e.cat", 122683, "15F54366117FE8194DC9ABB1E8CE5D9D9F0046B16408DA6DF3AD0D8BA8F2C238"),
        new("Netwtw6e.INF", 976272, "E7AA49E4A6FD20AB9ED5A8AA484E824706335D97D7898D317F9886FFBAB5C10E", Six),
    ];

    internal static int FileCount => Files.Length;
    internal static string ActiveInfHash => Files.Single(x => x.Name == SelectedInf).Sha256;

    internal static bool Matches(OfficialDriverCatalogEntry entry) =>
        entry.PackageType == Kind && entry.HardwareIds is [var id] && IntelWifiInf.IsTarget(id) &&
        entry.Vendor == "Intel" && entry.Version == DriverVersion && entry.DownloadUrl == Download &&
        entry.ReleasePageUrl == ReleasePage && OfficialDriverPolicy.Same(entry.Sha256, Digest) &&
        entry.Architectures is ["x64"] && entry.SignerSubjects is [var subject] && OfficialDriverPolicy.Same(subject, HardwarePublisher) &&
        entry.DeviceName == IntelWifiInf.DeviceNameFor(id);

    internal static bool Matches(PlanItem item) =>
        item.DriverPackageType == Kind && item.DriverInstallMode == DriverInstallModes.OfficialInfPackage &&
        item.Kind == nameof(UpdateKind.Driver) && item.Vendor == "Intel" && item.AvailableVersion == DriverVersion &&
        item.CompatibleHardwareIds is [var id] && IntelWifiInf.IsTarget(id) &&
        OfficialDriverIdentity.MatchesInstance(id,item.DriverDeviceId) &&
        item.Name == IntelWifiInf.DeviceNameFor(id) && item.Source == IntelWifiRelease.SourceFor(item.Name) &&
        item.OfficialDownloadUrl == Download && item.OfficialReleasePageUrl == ReleasePage &&
        OfficialDriverPolicy.Same(item.ExpectedSha256, Digest) &&
        item.ExpectedSignerSubjects is [var subject] && OfficialDriverPolicy.Same(subject, HardwarePublisher);

    // /install can affect other devices. Before the INF is available, conservatively
    // veto every other instance from any of its 15 PCI families, including unbound ones.
    private static readonly Regex Family = new(
        @"\APCI\\VEN_8086&DEV_(?:2725|272B|4D40|51F0|51F1|54F0|6E70|7740|7A70|7AF0|7E40|7F70|A840|E340|E440)(?=&|\\|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static List<DriverInventoryItem> Targets(IReadOnlyList<DriverInventoryItem> inventory, string id,
        IReadOnlySet<string>? models = null)
    {
        if (!IntelWifiInf.IsTarget(id)) return [];
        var candidates = inventory.Where(device => device.HardwareIds.Concat(device.CompatibleIds).Append(device.DeviceId)
            .Any(hw => !string.IsNullOrEmpty(hw) && (Family.IsMatch(hw) || models?.Contains(hw) == true))).Take(2).ToList();
        if (candidates is not [var target] || OfficialDriverIdentity.Targets(candidates,id).Count != 1)
            return [];
        foreach (var hw in target.HardwareIds.Concat(target.CompatibleIds))
        {
            if (!string.IsNullOrWhiteSpace(hw) && hw.Contains("&SUBSYS_", StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(hw, @"\A" + Regex.Escape(id) + @"(?:&REV_[A-F0-9]{2})?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return [];
        }
        return candidates;
    }

    internal static List<ZipArchiveEntry> Members(ZipArchive zip)
    {
        if (zip.Entries.Count != 41) throw Invalid();
        var remaining = Files.ToDictionary(file => file.Name, StringComparer.Ordinal);
        var licenses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ZipArchiveEntry>();
        foreach (var member in zip.Entries)
        {
            if ((member.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((member.ExternalAttributes >> 16) & 0xf000) is not (0 or 0x8000)) throw Invalid();
            // The original archive uses backslashes in its license paths.
            // These bytes are authenticated by the ZIP digests and never extracted.
            if (Regex.IsMatch(member.FullName, @"\ANonIntelLicenses[\\/][a-zA-Z0-9_ .-]+\.txt\z") &&
                member.Length is > 0 and <= 65536 && licenses.Add(member.FullName)) continue;
            if (member.FullName != member.Name || !remaining.Remove(member.FullName, out var file) ||
                member.Length != file.Length) throw Invalid();
            result.Add(member);
        }
        if (remaining.Count != 0 || licenses.Count != 16) throw Invalid();
        return result;
    }

    internal static IReadOnlySet<string> Verify(IReadOnlyDictionary<string, FileStream> streams, PlanItem item, int build,
        Func<string, FileStream, string?> verifiedSubject, CancellationToken token)
    {
        if (!Matches(item) || streams.Count != Files.Length) throw Invalid();
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            if (!streams.TryGetValue(file.Name, out var member) || member.Length != file.Length ||
                Convert.ToHexString(SHA256.HashData(member)) != file.Sha256) throw Invalid();
            member.Position = 0;
        }

        var inf = streams[SelectedInf];
        var bytes = new byte[inf.Length];
        inf.ReadExactly(bytes);
        if (!bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) throw Invalid();
        var contents = new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
        var models = IntelWifiInf.Validate(contents, item.CompatibleHardwareIds.Single(), build);
        if (models.Count != 237 || !models.All(Family.IsMatch)) throw Invalid();

        foreach (var file in Files)
        foreach (var catalog in file.Catalogs)
        {
            token.ThrowIfCancellationRequested();
            var member = streams[file.Name];
            member.Position = 0;
            var subject = verifiedSubject(streams[catalog].Name, member);
            if (!OfficialDriverPolicy.Same(item.ExpectedSignerSubjects.Single(), subject))
                throw new InvalidOperationException(LocalizationService.Text(
                    "Il catalogo Intel non conferma tutti i componenti con il firmatario autorizzato.",
                    "The Intel catalog did not verify every component with the authorized signer."));
        }
        token.ThrowIfCancellationRequested();
        return models;
    }
}
