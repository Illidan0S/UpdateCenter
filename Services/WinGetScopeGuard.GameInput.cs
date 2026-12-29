using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private const string GameInputId = "Microsoft.GameInput";
    private const string GameInputFamily = "{37042BD3-CED5-451B-818A-3E9454BDF060}";
    private const string GameInputFirstLegacy = "{C1CEE75D-DB06-65B1-DFE3-EF588A5C3468}";
    private const string GameInputSecondLegacy = "{EB53D3A0-F53C-50FF-BB3B-13C5B310D4DA}";
    private const string GameInputTarget = "{75831374-AAC5-4E2A-8399-53F033E7B448}";
    private const string GameInputPackage = "{7F4006D5-D2D3-4758-9A59-57EA7FB85FF2}";
    private const string GameInputManifest = "3B4D8B108F9EA495938DE2D8A13D8247E51C68D0C5CAA720A674383329492420";

    // The projected manifest pins the sole relative path in the archive. The signed
    // x64 MSI removes older 1033 members and can also remove two legacy families.
    // Its custom actions can exit early with success, so require a new registration.
    private static MsiReceipt GameInputReceipt => new(GameInputId, "4.1.327", GameInputManifest, GameInputPackage,
        new(GameInputArchive.ArchiveHash, GameInputTarget, GameInputFamily, GameInputPackage, "1033", GameInputFirstLegacy),
        GameInputFirstLegacy, SourceProductCode: "{DE540882-68F6-4A5E-888D-7E7902BB4CE7}",
        SourcePackageCode: "{BD5A44F9-7DB8-4114-8A42-36F7B0AD29C6}", SourceVersion: "4.0.306.0");

    private static WinGetInstallerVariant? GameInputRecipe(WinGetInstallerMetadata metadata) =>
        metadata is { Id: GameInputId, Version: "4.1.327", Installers: [var recipe] } &&
        recipe is { Type: "zip", NestedType: "wix", Architecture: "x64", Scope: "machine", Elevation: "elevatesSelf",
            Hash: GameInputArchive.ArchiveHash, Url: GameInputArchive.Url, ProductCode: GameInputTarget,
            MappingProductCode: GameInputTarget, MappingUpgradeCode: GameInputFamily, HasDependencies: false,
            RestrictedCapabilities.Count: 0, UnsupportedOSArchitectures.Count: 0, MinimumOSVersion: "", Behavior: "",
            Custom: "", HasExecutionSwitches: false, InstallLocation: "", InstallerLocale: "" } ? recipe : null;

    private static bool IsGameInputArchive(WinGetInstallerMetadata metadata, WinGetScopeBinding binding) =>
        binding is { ManifestSha256: GameInputManifest, Scope: "machine", InstallerType: "wix", Architecture: "x64",
            RegisteredInstallerCategory: "msi", ElevationRequirement: "elevatesSelf", CopySelection: null, IsAlternative: false,
            CopyEvidence: { UnspecifiedScope: false, MsiRegistration: { PackageArchitecture: "x64", Language: "1033" } old } } &&
        GameInputRecipe(metadata) is not null && old.ProductVersion == GameInputReceipt.SourceVersion &&
        MsiPackageFacts.SameCode(old.ProductCode, GameInputReceipt.SourceProductCode) &&
        MsiPackageFacts.SameCode(old.PackageCode, GameInputReceipt.SourcePackageCode);

    private static bool GameInputRequirementsMatch(WinGetInstallerMetadata metadata, WinGetScopeBinding binding,
        string architecture, Version? windowsVersion) =>
        // The build number comes from the LaunchCondition table of GameInputRedist.msi.
        architecture == "x64" && (windowsVersion ?? Environment.OSVersion.Version) >= new Version(10, 0, 18362) &&
        binding.ManifestSha256 == GameInputManifest && binding.MsiMajorUpgrade == GameInputReceipt.Transition &&
        ValidBinding(binding) && IsGameInputArchive(metadata, binding);

    private async Task<bool> GameInputDispatchMatchesAsync(PlanItem item, CancellationToken token)
    {
        if (item.WinGetBinding is not { } binding || binding.MsiMajorUpgrade != GameInputReceipt.Transition ||
            item.PackageOperation != PackageOperations.Upgrade || !IsOfficialSource(item.Source)) return false;
        using var source = WinGetCommunitySource.Observe(execute, token);
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (manifest is null || await ValidateMsiMajorAsync(item, manifest, token).ConfigureAwait(false) is not null) return false;
        token.ThrowIfCancellationRequested();
        // The last catalog query can outlive the MSI inventory. Recheck the approved
        // unpatched package, the unique family member and both legacy families now.
        return DispatchCopyMatches(binding) && readSid() == binding.AccountSid;
    }
}
