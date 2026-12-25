using System.IO.Compression;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.DriverInfPackage;

namespace UpdateCenter.Services;

// Windows 11 wired driver-only bundle. No setup, management agent or NVM tool.
// The app pins the outer Intel release, the signed entry pins the exact inner INF.
internal static class IntelEthernetProfile
{
    internal const string Source = "Intel · Ethernet 31.3 · INF";
    internal const string Prefix = "uc-eth-";
    internal const string Page = "https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html";
    internal const string Download = "https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip";
    internal const string Sha512 = "3621B7DCE617CB57B1E243BCCF1DEFA5CACC8C9F1B8857C9CA1E71591EABE8BD64259CDADFDFE6041B7ECA10C8324657A86592C4F758BB5D0AF8C114BEE24CD4";
    private const string Publisher = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private static bool Digest(string? value) => value is { Length:64 } && value.All(char.IsAsciiHexDigit);

    internal static bool Reserved(OfficialDriverCatalogEntry entry) =>
        OfficialDriverPolicy.Same(entry.ReleasePageUrl,Page) ||
        Uri.TryCreate(entry.DownloadUrl,UriKind.Absolute,out var uri) &&
            Uri.UnescapeDataString(uri.AbsolutePath).EndsWith("/Wired_driver_31.3_x64.zip",StringComparison.OrdinalIgnoreCase);

    private static bool Model(string id, string name) =>
        OfficialDriverPolicy.Supported(id) && id.Length == 37 && id[..21].ToUpperInvariant() switch
        {
            @"PCI\VEN_8086&DEV_15F3" => name == "Intel(R) Ethernet Controller I225-V",
            @"PCI\VEN_8086&DEV_125C" => name == "Intel(R) Ethernet Controller I226-V",
            _ => false
        };

    internal static bool Matches(OfficialDriverCatalogEntry entry) =>
        entry.PackageType == IntelConnectivity.Ethernet && entry.Vendor == "Intel" &&
        entry.MinimumWindowsBuild >= 22000 && entry.Architectures is ["x64"] &&
        entry.HardwareIds is [var id] && Model(id,entry.DeviceName) &&
        entry.DownloadUrl == Download && entry.ReleasePageUrl == Page &&
        entry.Version == IntelWiredRelease.Version &&
        OfficialDriverPolicy.Same(entry.Sha256,IntelWiredRelease.ArchiveHash) &&
        OfficialDriverPolicy.Same(entry.ActiveInfSha256,IntelWiredRelease.InfHash) &&
        entry.SignerSubjects is [var signer] && OfficialDriverPolicy.Same(signer,Publisher);

    internal static string? ActiveInfHash(PlanItem item) =>
        item.Id is {Length:136} && item.Id.StartsWith(Prefix,StringComparison.Ordinal) && item.Id[71]=='.' &&
        Digest(item.Id[7..71]) && Digest(item.Id[72..]) ? item.Id[7..71] : null;

    internal static bool Matches(PlanItem item) =>
        item.DriverPackageType == IntelConnectivity.Ethernet && item.Source == Source &&
        item.DriverInstallMode == DriverInstallModes.OfficialInfPackage && item.Kind == nameof(UpdateKind.Driver) &&
        item.PackageOperation == PackageOperations.Upgrade && item.Vendor == "Intel" &&
        item.CompatibleHardwareIds is [var id] && Model(id,item.Name) && OfficialDriverIdentity.MatchesInstance(id,item.DriverDeviceId) &&
        item.OfficialDownloadUrl == Download && item.OfficialReleasePageUrl == Page &&
        item.AvailableVersion == IntelWiredRelease.Version && IntelWiredRelease.Workstation() &&
        OfficialDriverPolicy.Same(item.ExpectedSha256,IntelWiredRelease.ArchiveHash) &&
        OfficialDriverPolicy.Same(ActiveInfHash(item),IntelWiredRelease.InfHash) &&
        OfficialDriverPolicy.VersionValid(item.InstalledVersion) && OfficialDriverPolicy.VersionValid(item.AvailableVersion) &&
        DriverVersionComparer.Compare(item.AvailableVersion,item.InstalledVersion)>0 &&
        item.ExpectedSignerSubjects is [var signer] && OfficialDriverPolicy.Same(signer,Publisher);

    internal static List<DriverInventoryItem> Targets(IReadOnlyList<DriverInventoryItem> devices, string id,
        IReadOnlySet<string>? affectedModels = null)
    {
        var selected=OfficialDriverIdentity.Targets(devices,id);
        if (selected is not [var target] || !IntelWiredRelease.Workstation()) return [];
        // The I225-V is present only as three explicit REV models. A compatible
        // ID alone, or the bare board ID without an observed REV, is insufficient.
        if (id.StartsWith(@"PCI\VEN_8086&DEV_15F3&",StringComparison.OrdinalIgnoreCase) &&
            !target.HardwareIds.Any(hw => IntelEthernetInf.Revisions.Any(rev =>
                OfficialDriverPolicy.Same(hw,id+"&REV_"+rev)))) return [];
        foreach (var other in devices)
        {
            if (ReferenceEquals(target,other)) continue;
            foreach (var hw in other.HardwareIds.Concat(other.CompatibleIds).Append(other.DeviceId))
            {
                if (string.IsNullOrEmpty(hw)) continue;
                // Reject additional Intel 2.5 GbE controllers, including unbound
                // functions. Recheck every model from the verified INF at dispatch.
                if (IntelEthernetInf.IsAffectedFamily(hw) ||
                    affectedModels?.Any(model => hw.Equals(model,StringComparison.OrdinalIgnoreCase) ||
                        hw.StartsWith(model+"&",StringComparison.OrdinalIgnoreCase) ||
                        hw.StartsWith(model+@"\",StringComparison.OrdinalIgnoreCase)) == true) return [];
            }
        }
        return selected;
    }

    internal static List<ZipArchiveEntry> Members(ZipArchive zip, PlanItem item, CancellationToken token) =>
        Matches(item) ? IntelWiredRelease.Members(zip,token) : throw Invalid();
}
