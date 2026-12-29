using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // Each receipt identifies a reviewed official manifest AND a specific MSI whose Property,
    // SummaryInformation, Upgrade and InstallExecuteSequence tables were inspected read-only.
    // All receipts describe a machine/x64/1033 target with unconditional RemoveExistingProducts.
    // GitHub CLI also removes an older x86 family. 7-Zip needs a fixed ALLUSERS=1 at dispatch.
    private sealed record MsiReceipt(string Id, string Version, string ManifestDigest, string PackageCode,
        MsiMajorUpgradeBinding Transition, string OtherRemovalFamily = "", Version? MinimumSource = null,
        bool PinMachineContext = false, string? MergedManifestDigest = null,
        string SourceProductCode = "", string SourcePackageCode = "", string SourceVersion = "");

    private static readonly MsiReceipt[] MsiReceipts =
    [
        GameInputReceipt,
        new("ArduinoSA.CLI", "1.6.0", "C86C74CFFE839AE5FA819E823EEC1806CEB392E901129E0F3F569D585183470D",
            "{1ECE5E3E-BC49-4DC7-99A5-55A2D5E7E049}", new("FE89BCFBBFE30A9F179CB6FD0FB4A9EBD2FB6D1F57348D8F7C37E8C16C6118B6",
                "{7D561C01-58C7-4C5B-ADE0-A1004F13FBB1}", "{96AEA20C-2FB2-431D-87A4-D7A6E57F70B7}"),
            MergedManifestDigest: "39A8EE188DED0FDBD5C528901B0EE2C702B5B19DE79DDDC457ADAA5CCD1B86A6"),
        new("GitHub.cli", "2.105.0", "4E9AD6422F1E7627108A5396BB8590927D70B2F07D1BA9688762534EBADB590C",
            "{84228C33-1B56-4FB5-96E6-A12DEA71815D}", new("D18367836C7DCF689AD2052730ACF3EC6B9E8B1259A8BAE3D512584F680D7525",
                "{D3E795CB-6946-49BE-ACDD-AEAE5C03C198}", "{8CFB9531-B959-4E1B-AA2E-4AF0FFCC4AF4}"),
            "{7C0A5736-5B8E-4176-B350-613FA2D8A1B3}",
            MergedManifestDigest: "3394B2D466C74D22C5406534326A6157B9F1E534CD1644DD1C5235F9BEE5536F"),
        new("7zip.7zip", "26.06", "9826689B28F1A7018A957227FA01444B5CEADFE225B2FBDEF7F5379951B089BC",
            "{23170F69-40C1-2702-2606-000002000000}", new("6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F",
                "{23170F69-40C1-2702-2606-000001000000}", "{23170F69-40C1-2702-0000-000004000000}"),
            MinimumSource: new Version(4, 38, 0), PinMachineContext: true,
            MergedManifestDigest: "943B4C4F09550D73AB9912712E622DA91A6C2F976BBED0638AE817E465CD6289"),
        // The catalog repeats a stale ProductCode. Both immutable databases were inspected:
        // the old package has no recursive cleanup and the new WiX cleanup is uninstall-only.
        new("OneWare.OneWareStudio", "1.0.48", "84B8BEDCFCB477F536E0CB29CEC0EC06CC03ED0A5D16DF67D6E433DE131B4435",
            "{1247816A-56BA-4191-918B-5479495694D6}", new("0CA099EFF8DA969C4BCD582F55333A9A9FFA0CDDB383A9EDB71A39D2C2A4CC66",
                "{A2B2C912-2F5A-4A42-A0E6-D380E6D21724}", "{5A012316-D68C-4FB9-94F3-BB504A21B77C}",
                "{1247816A-56BA-4191-918B-5479495694D6}", "1033"),
            MergedManifestDigest: "4EABE1753D13C0CA4DEB8293A17C9BBF148A075E0F0FCE799DAAD7E4A5E6B8DC",
            SourceProductCode: "{E517439E-1B6C-46FD-9AF1-6C4DE5B04D8C}", SourcePackageCode: "{7813374E-B7C8-4DDD-9194-57D852401A46}",
            SourceVersion: "1.0.23.0")
    ];

    private static MsiReceipt? ReviewedMsi(string id, string version, string manifest)
    {
        var receipt = MsiReceipts.FirstOrDefault(x => x.Id == id && x.Version == version);
        if (receipt is null) return null;
        // Both representations were checked field-for-field, including every installer.
        // Consent continues to bind the digest actually observed at scan time.
        var digest = Digest(manifest.Replace("\r\n", "\n", StringComparison.Ordinal));
        return digest == receipt.ManifestDigest || digest == receipt.MergedManifestDigest ? receipt : null;
    }

    private static bool ValidMsiMajorBinding(WinGetScopeBinding b)
    {
        if (b.MsiMajorUpgrade is not { } transition || b.Scope != "machine" ||
            b.Architecture is not ("x64" or "x86" or "arm64") || !LocalArchitectureMatches(b.LocalId, b.Architecture) ||
            b.Safety != nameof(WinGetUpgradeSafety.RemovesPreviousVersion) || b.InstallerType is not ("msi" or "wix") ||
            b.RegisteredInstallerCategory is not ("msi" or "wix") || b.PythonBurnTransition is not null ||
            b.DependencySnapshot != "" || b.InstalledType != "" ||
            b.CopyEvidence is not { MsiRegistration: { Context: 4, UserSid: "" } old } ||
            MsiPackageFacts.SameCode(old.ProductCode, transition.TargetProductCode)) return false;
        if (transition.TargetPackageCode == "")
            return !b.CopyEvidence.UnspecifiedScope && b.Architecture == "x64" && b.InstallerType == "wix" && old.Language == "1033" &&
                MsiReceipts.Any(r => r.Transition == transition && b.ElevationRequirement == (r.PinMachineContext ? "elevatesSelf" : ""));
        return old.PackageArchitecture == b.Architecture && System.Text.RegularExpressions.Regex.IsMatch(transition.PayloadSha256 ?? "", @"\A[A-F0-9]{64}\z") &&
            MsiPackageFacts.IsCode(transition.TargetProductCode) && MsiPackageFacts.IsCode(transition.TargetPackageCode) &&
            MsiPackageFacts.IsCode(transition.UpgradeCode) && (transition.OtherRemovalFamily == "" ||
                MsiPackageFacts.IsCode(transition.OtherRemovalFamily) && !MsiPackageFacts.SameCode(transition.OtherRemovalFamily, transition.UpgradeCode)) &&
            ushort.TryParse(transition.TargetLanguage, out var language) && language > 0;
    }

    // The ARP view is part of the approved registration. Never infer an x64 MSI from the OS alone.
    private static bool LocalArchitectureMatches(string local, string arch) =>
        local.StartsWith(@"ARP\Machine\" + arch.ToUpperInvariant() + @"\", StringComparison.OrdinalIgnoreCase);

    internal static bool RequiresMachineMsiProperty(WinGetScopeBinding b) => b.MsiMajorUpgrade is { } transition &&
        ValidMsiMajorBinding(b) && (transition.PinMachineContext || MsiReceipts.Any(r => r.PinMachineContext && r.Transition == transition));

    private static bool OlderMsi(string installed, MsiReceipt receipt) =>
        MsiUpgradeRule.VersionKey(installed) is { } previous && MsiUpgradeRule.VersionKey(receipt.Version) is { } next &&
        previous < next && (receipt.MinimumSource is null || previous >= receipt.MinimumSource);

    private static WinGetInstallerVariant? DirectRecipe(WinGetInstallerMetadata metadata, string arch)
    {
        var candidates = metadata.Installers.Where(x => x.Scope is "machine" or "" && x.Architecture == arch && x.Type is "wix" or "msi").ToArray();
        return candidates is [var only] && metadata.DispatchRecipes("machine", only.Type, arch) is [_] &&
            !only.HasDependencies && only.Behavior is "" or "install" && only.NestedType == "" ? only : null;
    }

    private static WinGetInstallerVariant? MajorRecipe(WinGetInstallerMetadata metadata, string arch) =>
        DirectRecipe(metadata, arch) ?? (arch == "x64" ? GameInputRecipe(metadata) : null);

    private async Task<MsiReceipt?> ReadReceiptAsync(string id, string version, string manifest, WinGetInstallerVariant recipe,
        MsiRegistrationEvidence old, CancellationToken token)
    {
        var reviewed = ReviewedMsi(id, version, manifest);
        if (recipe.Type == "zip" && (reviewed?.Id != GameInputId || verifyGameInputArchive is null ||
            !await verifyGameInputArchive(token).ConfigureAwait(false))) return null;
        if (reviewed is not null)
            return recipe.Architecture == "x64" && old.Language == "1033" && OlderMsi(old.ProductVersion, reviewed) &&
                recipe.Hash == reviewed.Transition.PayloadSha256 && (reviewed.SourcePackageCode == ""
                    ? recipe.ProductCode == reviewed.Transition.TargetProductCode && recipe.MappingUpgradeCode == reviewed.Transition.UpgradeCode :
                    MsiPackageFacts.SameCode(old.ProductCode, reviewed.SourceProductCode) &&
                    MsiPackageFacts.SameCode(old.PackageCode, reviewed.SourcePackageCode) && old.ProductVersion == reviewed.SourceVersion)
                ? reviewed : null;
        if (readMsiPackage is null || recipe.Custom.Length > 0 || recipe.HasExecutionSwitches ||
            !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return null;
        var facts = await readMsiPackage(recipe.Url, recipe.Hash, token).ConfigureAwait(false);
        var transition = facts?.Transition(recipe, version, old);
        return transition is null ? null : new(id, facts!.ProductVersion, Digest(manifest), transition.TargetPackageCode, transition,
            transition.OtherRemovalFamily, PinMachineContext: transition.PinMachineContext);
    }

    private MsiRegistrationEvidence InspectRegistration(MsiRegistrationEvidence registration, bool requireUnpatched) =>
        (readPackageArchitecture ?? MsiRegistrationReader.WithPackageArchitecture)(registration, requireUnpatched);

    // A normal ARP read never opens the cached installer. Repeat the same
    // enrichment as preparation instead of trusting the architecture in the plan.
    private bool DispatchCopyMatches(WinGetScopeBinding binding)
    {
        if (binding.CopyEvidence is not { } expected) return true;
        var observed = readCopyEvidence?.Invoke(binding.LocalId);
        if (binding.MsiMajorUpgrade is { } transition)
        {
            if (observed?.MsiRegistration is not { } registration || expected.MsiRegistration is not { } approved ||
                registration with { PackageArchitecture = "" } != approved with { PackageArchitecture = "" })
                return false;
            var reviewed = MsiReceipts.FirstOrDefault(r => r.Transition == transition);
            if (transition.TargetPackageCode.Length > 0)
                observed = observed with { MsiRegistration = InspectRegistration(registration, reviewed is { SourcePackageCode.Length: > 0 }) };
            if (!MsiFamilyMatches(transition, reviewed?.OtherRemovalFamily ?? transition.OtherRemovalFamily, binding, false))
                return false;
        }
        return observed == expected with { UnspecifiedScope = false };
    }

    private async Task<WinGetScopeBinding?> TryPrepareMsiMajorAsync(UpdateItem item, string manifest, WinGetInstallerMetadata metadata,
        InstalledIdentity identity, WinGetCopyEvidence copy, string sid, string clientVersion, CancellationToken token)
    {
        if (identity.Scope != "machine" || identity.InstallerType is not ("msi" or "wix") ||
            copy.MsiRegistration is not { } old || !MsiRegistrationReader.Matches(old, identity.LocalId, copy.DisplayVersion, sid) ||
            metadata.Id != item.Id || metadata.Version != item.AvailableVersion) return null;
        var reviewed = ReviewedMsi(item.Id, item.AvailableVersion, manifest);
        if (reviewed is null || reviewed.SourcePackageCode != "")
        {
            if (reviewed is null && readMsiPackage is null) return null;
            old = InspectRegistration(old, requireUnpatched: reviewed is not null);
            if (old.PackageArchitecture == "" || identity.Architecture.Length > 0 && identity.Architecture != old.PackageArchitecture) return null;
        }
        var arch = identity.Architecture.Length > 0 ? identity.Architecture : old.PackageArchitecture;
        if (!LocalArchitectureMatches(identity.LocalId, arch) || MajorRecipe(metadata, arch) is not { } recipe ||
            (recipe.Scope == "") != copy.UnspecifiedScope) return null;
        if (SoftwareVersionEvidence.Compare(item.InstalledVersion, old.ProductVersion) != SoftwareVersionRelation.Equal)
        {
            if (reviewed is not null) return null;
            var previousManifest = await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token).ConfigureAwait(false);
            if (previousManifest is null || WinGetInstallerMetadata.Parse(previousManifest) is not { } previous ||
                previous.Id != item.Id || previous.Version != item.InstalledVersion || DirectRecipe(previous, arch) is not { } sourceRecipe ||
                sourceRecipe.DisplayVersion.Length == 0 ||
                !MsiPackageFacts.MatchesAdvertisedVersion(sourceRecipe, item.InstalledVersion, old.ProductCode, old.ProductVersion)) return null;
        }
        var binding = new WinGetScopeBinding("machine", identity.LocalId, sid, clientVersion, Digest(manifest),
            recipe.Type == "zip" ? recipe.NestedType : recipe.Type, arch,
            nameof(WinGetUpgradeSafety.RemovesPreviousVersion), recipe.Elevation, CopyEvidence: copy with { MsiRegistration = old },
            RegisteredInstallerCategory: identity.InstallerType);
        // Match both catalogs before retrieving the installer or trusting a previous receipt.
        if (!await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false)) return null;
        var receipt = await ReadReceiptAsync(item.Id, item.AvailableVersion, manifest, recipe, old, token).ConfigureAwait(false);
        if (receipt is null) return null;
        binding = binding with { MsiMajorUpgrade = receipt.Transition };
        if (!ValidBinding(binding) || !MsiFamilyMatches(receipt, binding, completed: false) ||
            !AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, binding.Scope, binding,
                windowsVersion, (isAdministrator ?? CurrentIsAdministrator)()).CanContinue ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            await ReadIdentity(item.Id, item.Source, binding.Scope, token).ConfigureAwait(false) != identity ||
            readCopyEvidence?.Invoke(identity.LocalId) != copy with { UnspecifiedScope = false } || readSid() != sid ||
            !await ClientMatches(clientVersion, token).ConfigureAwait(false) || !MsiFamilyMatches(receipt, binding, false) ||
            receipt.Transition.TargetPackageCode.Length > 0 &&
                !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false)) return null;
        return binding;
    }

    private static string TargetLocal(WinGetScopeBinding binding, MsiMajorUpgradeBinding transition) =>
        binding.LocalId[..(binding.LocalId.LastIndexOf('\\') + 1)] + transition.TargetProductCode;

    private bool MsiFamilyMatches(MsiReceipt receipt, WinGetScopeBinding binding, bool completed) =>
        MsiFamilyMatches(receipt.Transition, receipt.OtherRemovalFamily, binding, completed);

    private bool MsiFamilyMatches(MsiMajorUpgradeBinding transition, string otherFamily, WinGetScopeBinding binding, bool completed)
    {
        var old = binding.CopyEvidence!.MsiRegistration!.ProductCode;
        var target = transition.TargetProductCode;
        var targetLocal = TargetLocal(binding, transition);
        return registrationExists?.Invoke(binding.LocalId) == !completed && registrationExists?.Invoke(targetLocal) == completed &&
            matchesMsiFamily?.Invoke(transition.UpgradeCode, completed ? target : old, completed ? old : target, otherFamily) == true &&
            (transition != GameInputReceipt.Transition || matchesMsiFamily(transition.UpgradeCode,
                completed ? target : old, completed ? old : target, GameInputSecondLegacy));
    }

    private async Task<ProcessResult?> ValidateMsiMajorAsync(PlanItem item, string manifest, CancellationToken token)
    {
        var binding = item.WinGetBinding!;
        if (!ValidBinding(binding) || binding.ManifestSha256 != item.RemovalManifestSha256 || readSid() != binding.AccountSid)
            return Failure();
        var observed = await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false);
        return observed == binding ? null : Failure();
    }

    private async Task<UpdateVerificationResult> VerifyMsiMajorAsync(PlanItem item, CancellationToken token)
    {
        var binding = item.WinGetBinding!;
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (!ValidBinding(binding) || manifest is null || Digest(manifest) != binding.ManifestSha256 ||
            WinGetInstallerMetadata.Parse(manifest) is not { } metadata || metadata.Id != item.Id || metadata.Version != item.AvailableVersion ||
            MajorRecipe(metadata, binding.Architecture) is not { } recipe ||
            await ReadReceiptAsync(item.Id, item.AvailableVersion, manifest, recipe, binding.CopyEvidence!.MsiRegistration!, token).ConfigureAwait(false) is not { } receipt ||
            receipt.Transition != binding.MsiMajorUpgrade || !MsiFamilyMatches(receipt, binding, true)) return Unavailable();
        var local = TargetLocal(binding, receipt.Transition);
        async Task<(InstalledIdentity? Identity, bool Missing)> ReadTarget(string scope)
        {
            var result = await execute(IdentityArguments(item.Id, item.Source, scope), token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            const int noApplicationsFound = unchecked((int)0x8A150014);
            return (result.Success ? ParseIdentity(result.StandardOutput, item.Id) : null, result.ExitCode == noApplicationsFound);
        }
        var scoped = await ReadTarget("machine").ConfigureAwait(false);
        var identity = scoped.Identity;
        var copy = readCopyEvidence?.Invoke(local);
        var targetLanguage = receipt.Transition.TargetLanguage == "" ? "1033" : receipt.Transition.TargetLanguage;
        // A reviewed source/target pair can be verified directly by Windows Installer when
        // WinGet loses the association. Any positive, conflicting WinGet identity still fails.
        if (identity is null ? !scoped.Missing || receipt.SourcePackageCode == "" || receipt.Id == GameInputId :
            identity.Scope != "machine" || identity.InstallerType is not ("msi" or "wix") ||
            identity.Architecture.Length > 0 && identity.Architecture != binding.Architecture ||
            !identity.LocalId.Equals(local, StringComparison.OrdinalIgnoreCase) ||
            SoftwareVersionEvidence.Compare(identity.Version, item.AvailableVersion) != SoftwareVersionRelation.Equal)
            return Unavailable();
        if (copy?.MsiRegistration is not { Context: 4, UserSid: "" } registration || registration.Language != targetLanguage ||
            !MsiRegistrationReader.Matches(registration, local, copy.DisplayVersion, binding.AccountSid) ||
            !string.Equals(registration.PackageCode, receipt.PackageCode, StringComparison.OrdinalIgnoreCase) ||
            SoftwareVersionEvidence.Compare(registration.ProductVersion, receipt.Version) != SoftwareVersionRelation.Equal ||
            await ReadTarget("").ConfigureAwait(false) != scoped ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) || readCopyEvidence?.Invoke(local) != copy ||
            (receipt.Transition.TargetPackageCode.Length > 0 || identity?.Architecture == "") &&
                InspectRegistration(registration, requireUnpatched: receipt.Id == GameInputId).PackageArchitecture != binding.Architecture ||
            !MsiFamilyMatches(receipt, binding, true) || readSid() != binding.AccountSid)
            return Unavailable();
        return WinGetService.EvaluateVersionEvidence(identity?.Version ?? registration.ProductVersion, item.AvailableVersion);
    }
}
