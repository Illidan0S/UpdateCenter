using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private const string CrystalId = "CrystalDewWorld.CrystalDiskMark";
    private const string CrystalLocal = @"ARP\Machine\X64\CrystalDiskMark9_is1";
    private const string CrystalLegacyLocal = @"ARP\Machine\X64\CrystalDiskMark8_is1";
    private static readonly ReviewedInnoCopies CrystalReleases = new("9.0.1",
        new CopyRelease("9.0.4", "BCCFE137BE309F14A24947D425B258F006529886A6A4F8A8CA5A906EA9DFF8FB",
            "https://sourceforge.net/projects/crystaldiskmark/files/9.0.4/CrystalDiskMark9_0_4.exe/download",
            "D20B900F98C1EBC3F252A3587EB8635AAF73DB789069BBBDF10F0988E6878F93"));

    private static bool CrystalPair(CopyDetail[] pair) => pair.Length == 2 &&
        pair.Any(x => x.Identity is { LocalId: CrystalLocal, Scope: "machine", Architecture: "x64",
            InstallerType: "exe" } && CrystalReleases.KnownVersion(x.Identity.Version) &&
            x.Identity.Name == "CrystalDiskMark " + x.Identity.Version) &&
        pair.Any(x => x.Identity is { Name: "CrystalDiskMark 8.0.5", Version: "8.0.5", LocalId: CrystalLegacyLocal,
            Scope: "machine", Architecture: "x64", InstallerType: "exe" });

    private WinGetCopyEvidence? CrystalProduct() => MachineInnoCopy(CrystalLocal);
    private string? CrystalLegacyHash()
    {
        var copy = MachineInnoCopy(CrystalLegacyLocal);
        return MachineCopyMatches(copy, CrystalLegacyLocal, "8.0.5") ? copy!.ExecutableSha256 : null;
    }

    // The pinned 9.0.4 Inno header contains AppId CrystalDiskMark9 and
    // DefaultDirName {pf}\CrystalDiskMark9. The 8.x registration is never a target.
    private static bool CrystalBinding(WinGetScopeBinding b) =>
        b is { Scope: "machine", LocalId: CrystalLocal, InstallerType: "inno", Architecture: "x64",
            RegisteredInstallerCategory: "exe", InstalledType: "exe",
            IsAlternative: false, Safety: "Safe", ElevationRequirement: "",
            CopySelection: { CopyCount: 2, ExactName: null, UseLocalId: true, TargetMsiPackageCode: null } } &&
        CrystalReleases.KnownManifest(b) && MachineCopyMatches(b.CopyEvidence, CrystalLocal, "9.0.1");

    private bool CrystalRecipe(UpdateItem item, WinGetScopeBinding binding, CopyDetail detail, string manifest,
        WinGetInstallerVariant[] recipes) =>
        architecture == "x64" && !(isAdministrator ?? CurrentIsAdministrator)() && CrystalBinding(binding) &&
        item.Id == CrystalId && CrystalReleases.Matches(item, binding, detail, manifest, recipes);

    private static bool CrystalVerificationMatches(PlanItem item, WinGetScopeBinding binding, InstalledIdentity identity,
        WinGetCopyEvidence? copy, bool providerMatches, bool mappedMatches) =>
        binding.CopySelection is null || item.Id != CrystalId && binding.LocalId != CrystalLocal ||
        item.Id == CrystalId && CrystalReleases.Matches(item, binding, identity) &&
        CrystalBinding(binding) && providerMatches && mappedMatches && identity.Name == "CrystalDiskMark " + item.AvailableVersion &&
        MachineCopyMatches(copy, CrystalLocal, item.AvailableVersion) &&
        copy!.ExecutableSha256 != binding.CopyEvidence!.ExecutableSha256;
}
