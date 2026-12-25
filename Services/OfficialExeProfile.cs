using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// EXE profiles are for a reviewed, self-contained, interactive network or Bluetooth
// driver installer. No shell, switches or secondary programs specified by a feed.
// Future device classes need their own applicability and verification rules.
internal static class OfficialExeProfile
{
    internal const string Kind = "exe-net-v1";
    internal static bool IsExe(string? kind) => kind is Kind or IntelConnectivity.Bluetooth;
    internal const string Prefix = "uc-exe-";

    internal static string Source(string vendor) => vendor + " · EXE";

    internal static string Notice => LocalizationService.Text(
        "Programma EXE del produttore con privilegi di amministratore. Potrebbe chiedere conferma o richiedere un riavvio.",
        "Manufacturer EXE running as administrator. It may ask for confirmation or require a restart.");

    private static bool Hash(string? value) => value is { Length:64 } && value.All(char.IsAsciiHexDigit);
    private static bool Allowed(string kind, string vendor, string name, string hardware, string url,
        string publisher, string version, string page, string sha256, string? inf)
    {
        if (!OfficialDriverCatalogService.IsOfficialUri(vendor,url) ||
            !new Uri(url).AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !OfficialExeTrust.FullSubject(publisher) || !OfficialDriverPolicy.Supported(hardware) ||
            Regex.IsMatch(name + " " + Uri.UnescapeDataString(url), @"bios|uefi|firmware|flashupdate",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        // The O field must name the vendor, in addition to the complete DN
        // comparison against the native Authenticode signer at download time.
        var organization = new X500DistinguishedName(publisher).EnumerateRelativeDistinguishedNames()
            .Single(x => !x.HasMultipleElements && x.GetSingleElementType().Value == "2.5.4.10").GetSingleElementValue();
        bool Match(string manufacturer,string prefix) => OfficialDriverPolicy.Same(organization,manufacturer) &&
            hardware.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
        if (kind == IntelConnectivity.Bluetooth)
            return vendor == "Intel" && Match("Intel Corporation", @"USB\VID_8087&") &&
                IntelBluetoothProfile.Matches(name, hardware, url, version, page, publisher, sha256, inf);
        if (kind != Kind || OfficialDriverPolicy.Same(sha256, IntelBluetoothProfile.Digest) || IntelBluetoothProfile.Reserved(url, page)) return false;
        return vendor switch
        {
            "Intel" => Match("Intel Corporation", @"PCI\VEN_8086&"),
            "Realtek" => Match("Realtek Semiconductor Corp.", @"PCI\VEN_10EC&") ||
                         Match("Realtek Semiconductor Corp.", @"USB\VID_0BDA&"),
            "NVIDIA" => Match("NVIDIA Corporation", @"PCI\VEN_10DE&"),
            "AMD" => Match("Advanced Micro Devices, Inc.", @"PCI\VEN_1022&") ||
                     Match("Advanced Micro Devices, Inc.", @"PCI\VEN_1002&"),
            _ => false
        };
    }

    internal static bool Matches(OfficialDriverCatalogEntry entry) =>
        IsExe(entry.PackageType) && (entry.PackageType != IntelConnectivity.Bluetooth || entry.MinimumWindowsBuild >= 19045) &&
        entry.HardwareIds is [var hw] && entry.Architectures is ["x64"] &&
        entry.SignerSubjects is [var signer] && Hash(entry.ActiveInfSha256) && Hash(entry.Sha256) &&
        !OfficialDriverPolicy.Same(entry.ActiveInfSha256,entry.Sha256) &&
        !OfficialDriverPolicy.Same(entry.Sha256,IntelWifiProfile.Digest) &&
        Allowed(entry.PackageType,entry.Vendor,entry.DeviceName,hw,entry.DownloadUrl,signer,entry.Version,entry.ReleasePageUrl,entry.Sha256,entry.ActiveInfSha256);

    // Keep the historical plan self-contained for read-only post-restart
    // verification. Authorization to run always requires the full live entry.
    internal static string? InfDigest(PlanItem item)
    {
        if (!IsExe(item.DriverPackageType) || item.DriverInstallMode != DriverInstallModes.OfficialInfPackage ||
            item.Kind != nameof(UpdateKind.Driver) || item.PackageOperation != PackageOperations.Upgrade ||
            item.Id is not {Length:136} || !item.Id.StartsWith(Prefix,StringComparison.Ordinal) || item.Id[71]!='.' ||
            !Hash(item.Id[7..71]) || !Hash(item.Id[72..]) || item.Source != Source(item.Vendor) ||
            item.CompatibleHardwareIds is not [var hw] || item.ExpectedSignerSubjects is not [var signer] ||
            string.IsNullOrWhiteSpace(item.Name) || !(item.DriverPackageType == IntelConnectivity.Bluetooth
                ? IntelBluetoothProfile.MatchesInstance(hw,item.DriverDeviceId)
                : OfficialDriverIdentity.MatchesInstance(hw,item.DriverDeviceId)) ||
            !Hash(item.ExpectedSha256) || OfficialDriverPolicy.Same(item.ExpectedSha256,item.Id[7..71]) ||
            !OfficialDriverPolicy.VersionValid(item.InstalledVersion) || !OfficialDriverPolicy.VersionValid(item.AvailableVersion) ||
            DriverVersionComparer.Compare(item.AvailableVersion,item.InstalledVersion) <= 0 ||
            !OfficialDriverCatalogService.IsOfficialUri(item.Vendor,item.OfficialReleasePageUrl) ||
            !Allowed(item.DriverPackageType,item.Vendor,item.Name,hw,item.OfficialDownloadUrl,signer,
                item.AvailableVersion,item.OfficialReleasePageUrl,item.ExpectedSha256,item.Id[7..71])) return null;
        return item.Id[7..71];
    }
}
