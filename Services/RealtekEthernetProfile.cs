using System.Runtime.InteropServices;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// One reviewed Microsoft Catalog CAB, one exact MSI board revision and one
// observed starting package. No generic Realtek or Microsoft host exception.
internal static class RealtekEthernetProfile
{
    internal const string Kind = @"cab-realtek-8125-v1";
    internal const string Hardware = @"PCI\VEN_10EC&DEV_8125&SUBSYS_7E161462&REV_05";
    internal const string Download = @"https://catalog.s.download.windowsupdate.com/d/msdownload/update/driver/drvs/2026/01/2760c988-bb9c-4f02-9655-c6d0fc435be4_71251bebac0e675110f3da356e91574ca57b75d6.cab";
    internal const string Page = @"https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=f846eece-3244-4c22-8c2d-6a311cd98d20";
    internal const string Digest = @"5B4A1E0178293C1CAB285E7688EBF81B9F668A9C72D5E6696F0CA2D484F5A275";
    internal const string InfHash = @"E565F9AB6A45B1A88AE80782B8F317C010910C7A16E29AE711A1E9AE66D98969";
    internal const string Version = @"10.74.1128.2024";
    internal const string Signer = @"CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    internal const string OriginalVersion = @"10.54.1111.2021";
    internal const string OriginalInfHash = @"D36693609892E13CC8D0E4938BA109E52FEC83EA8A9B200CC7B3847E692E4657";
    internal const string Provider = @"Realtek";
    internal const string Source = @"Realtek · Microsoft Update Catalog · INF";
    internal const string Id = @"trial.realtek.8125";
    internal const string Name = @"Realtek Gaming 2.5GbE Family Controller";
    internal const string Catalog = @"realtek-trial-v1";
    internal const int MinimumBuild = 26200, Size = 564009;

    internal static OfficialDriverCatalogEntry Entry() => new()
    {
        Id = Id, Vendor = Provider, DeviceName = Name, Version = Version, HardwareIds = [Hardware],
        Architectures = ["x64"], MinimumWindowsBuild = MinimumBuild, SourceName = Source,
        ReleasePageUrl = Page, DownloadUrl = Download, Sha256 = Digest, SignerSubjects = [Signer],
        PackageType = Kind, ActiveInfSha256 = InfHash
    };

    internal static bool Platform() => RuntimeInformation.OSArchitecture == Architecture.X64 &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinimumBuild) && IntelWiredRelease.Workstation();

    internal static bool AllowsSize(long length, string digest) =>
        length is > 0 and <= 4 * 1024 * 1024 && (length <= 1024 * 1024 ||
            Same(digest, InfHash) || Same(digest, OriginalInfHash));

    internal static bool Trial(OfficialDriverCatalog catalog) => catalog is
        { SchemaVersion: 1, CatalogVersion: Catalog, Entries: [var entry] } && Matches(entry);

    internal static bool Matches(OfficialDriverCatalogEntry entry) =>
        entry is { Id: Id, PackageType: Kind, Vendor: Provider, DeviceName: Name, Version: Version,
            HardwareIds: [Hardware], CompatibleIds: [], Architectures: ["x64"], MinimumWindowsBuild: MinimumBuild,
            MaximumWindowsBuild: null, SourceName: Source, ReleasePageUrl: Page, DownloadUrl: Download,
            Sha256: Digest, ActiveInfSha256: InfHash, SignerSubjects: [Signer], Notes: "", RequiresRestart:false,
            OemPreferred:false, DriverDateUtc:null };

    internal static bool Matches(PlanItem item) =>
        item is { Id: Id, DriverPackageType: Kind, Name: Name, Vendor: Provider, Source: Source,
            DriverInstallMode: DriverInstallModes.OfficialInfPackage, Kind: nameof(UpdateKind.Driver),
            PackageOperation: PackageOperations.Upgrade, CompatibleHardwareIds: [Hardware],
            OfficialDownloadUrl: Download, OfficialReleasePageUrl: Page, AvailableVersion: Version,
            InstalledVersion: OriginalVersion, ExpectedSha256: Digest, ExpectedSignerSubjects: [Signer] } &&
        OfficialDriverIdentity.MatchesInstance(Hardware, item.DriverDeviceId) && Platform();

    internal static List<DriverInventoryItem> Targets(IReadOnlyList<DriverInventoryItem> inventory,
        IReadOnlySet<string>? affectedModels = null)
    {
        var devices = OfficialDriverIdentity.Targets(inventory, Hardware);
        if (devices is not [var target] || !Same(target.Provider,Provider) ||
            !Same(target.DeviceClass, "Net") || target.IsProcessorOrChipset || !target.IsSigned ||
            !IntelDriverReport.Published(target.InfName) || target.Quantity != 1) return [];
        foreach (var other in inventory)
        {
            if (ReferenceEquals(target, other)) continue;
            foreach (var id in other.HardwareIds.Concat(other.CompatibleIds).Append(other.DeviceId))
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                int split = id.LastIndexOf('\\');
                if ((id.StartsWith(@"PCI\VEN_10EC&", StringComparison.OrdinalIgnoreCase) &&
                    (Same(other.DeviceClass,"Net") || string.IsNullOrWhiteSpace(other.DeviceClass))) ||
                    affectedModels?.Contains(split > 3 ? id[..split] : id) == true)
                    return [];
            }
        }
        return devices;
    }

    internal static bool Original(DriverInventoryItem device, Func<string,string?>? readInf)
    {
        if (device.InstalledVersion != OriginalVersion || !Same(device.Provider, Provider) ||
            !IntelDriverReport.Published(device.InfName) || readInf == null) return false;
        try { return Same(readInf(device.InfName), OriginalInfHash); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
