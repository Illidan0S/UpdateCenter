using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    internal static string CompanionNotice(string service) => LocalizationService.Text(
        $"L’MSI sostituirà la versione precedente per tutti gli utenti e l’app MSIX collegata. Il servizio {service} verrà interrotto. Salva il lavoro e chiudi le applicazioni che lo usano. Windows può chiedere l’autorizzazione UAC o un riavvio.",
        $"The MSI will replace the previous machine installation and its linked MSIX app. Service {service} will be interrupted. Save your work and close applications using it. Windows may request UAC approval or a restart.");

    private static string Evidence(CompanionFacts app) => Digest(JsonSerializer.Serialize(app));
    private static MsixPackageRegistration? CompanionIdentity(string? fullName) =>
        RegistrationFromLocalId(@"MSIX\" + fullName);

    internal static bool CompanionPlanMatches(PlanItem item, WinGetScopeBinding binding) =>
        binding.CompanionMsi is { } pair && item.WinGetClientVersion == binding.ClientVersion &&
        CompanionIdentity(pair.RegisteredFullName)?.Version == item.InstalledVersion &&
        CompanionIdentity(pair.TargetFullName) is { } target &&
        SoftwareVersionEvidence.Compare(item.AvailableVersion, target.Version) == SoftwareVersionRelation.Equal;

    private static bool ValidCompanionBinding(WinGetScopeBinding b) =>
        b is { Scope: "machine", RegisteredInstallerCategory: "msi", InstallerType: "wix" or "msi", Architecture: "x64",
            ElevationRequirement: "", IsAlternative: false, UseNullsoftScopeSwitch: false, CopySelection: null, DependencySnapshot: "",
            VersionedNsis: null, InstalledType: "", CopyEvidence: { UnspecifiedScope: true, ExecutablePath: "",
                MsiRegistration: { PackageArchitecture: "x64" } reg },
            MsiMajorUpgrade: { TargetPackageCode.Length: > 0, OtherRemovalFamily: "", PinMachineContext: false },
            CompanionMsi: { } pair } &&
        CompanionIdentity(pair.RegisteredFullName) is { Architecture: "x64" } old &&
        CompanionIdentity(pair.TargetFullName) is { Architecture: "x64" } next &&
        old.FamilyName.EndsWith("_8wekyb3d8bbwe", StringComparison.Ordinal) && next.FamilyName == old.FamilyName &&
        reg.ProductVersion == old.Version && Increasing(old.Version, next.Version) &&
        Regex.IsMatch(pair.Service ?? "", @"\A[A-Za-z][A-Za-z0-9_.-]{0,127}\z") &&
        NsisDigest(pair.CurrentDigest) && NsisDigest(pair.TargetDigest) && pair.CurrentDigest != pair.TargetDigest;

    // This is a joint update of two existing registrations. The MSI must itself
    // declare MSIX matching in AppsAndFeaturesEntries. A common name is not proof.
    internal static WinGetInstallerVariant? CompanionRecipe(WinGetInstallerMetadata? metadata, string arch, Version os)
    {
        if (arch != "x64" || metadata is null || metadata.Installers.Any(x =>
            x.Type is not ("msi" or "wix" or "msix") || x.Architecture is not ("x64" or "arm64" or "x86")) ||
            metadata.Installers.Where(x => x.Architecture == arch && x.Type is "msi" or "wix").ToArray()
                is not [var msi] ||
            msi is not { Scope: "", MappingInstallerType: "msix", HasVersionMapping: true, MappingDisplayName: "",
                MappingUpgradeCode: "", MappingProductCode: "", DisplayVersion: "", InstallerLocale: "",
                Behavior: "" or "install", Elevation: "", NestedType: "", HasExecutionSwitches: false,
                InstallLocation: "", Custom: "", HasDependencies: false, RestrictedCapabilities.Count: 0 } ||
            !msi.PackageFamilyName.EndsWith("_8wekyb3d8bbwe", StringComparison.Ordinal) ||
            !MsiPackageFacts.IsCode(msi.ProductCode) || !NsisDigest(msi.Hash) ||
            msi.UnsupportedOSArchitectures.Contains(arch, StringComparer.OrdinalIgnoreCase) ||
            !TryWindowsVersion(msi.MinimumOSVersion, out var minimum) || minimum > os ||
            !Uri.TryCreate(msi.Url, UriKind.Absolute, out var url) || url.AbsoluteUri != msi.Url || !CompanionTarget.AllowedSource(url) ||
            metadata.Installers.Any(x => x.PackageFamilyName != msi.PackageFamilyName) ||
            metadata.DispatchRecipes("machine", msi.Type, arch) is not [_]) return null;
        return msi;
    }

    private async Task<MsixPackageRegistration?> LivePackageAsync(UpdateItem item, WinGetInstallerVariant recipe, CancellationToken token)
    {
        if (readMsixPackage is null || (isAdministrator ?? CurrentIsAdministrator)() ||
            !(hasSplitToken ?? LimitedAdminToken)() || !ValidSid(readSid()) ||
            !IsSupportedClientVersion(item.WinGetClientVersion) || !IsOfficialSource(item.Source) ||
            item.PackageOperation != PackageOperations.Upgrade || item.HasCopyChoices ||
            await ReadClientVersionAsync(IdentityArguments(item.Id, item.Source, "user"), token).ConfigureAwait(false) != item.WinGetClientVersion)
            return null;
        var identity = await ReadIdentity(item.Id, item.Source, "", token, allowMsix: true).ConfigureAwait(false);
        if (identity is not { InstallerType: "msix", Scope: "user", Architecture: "x64" } ||
            RegistrationFromLocalId(identity.LocalId) is not { } current || current.FamilyName != recipe.PackageFamilyName ||
            identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            SoftwareVersionEvidence.Compare(current.Version, item.AvailableVersion) != SoftwareVersionRelation.Less ||
            readMsixPackage(current.FamilyName) != current ||
            await ReadIdentity(item.Id, item.Source, "user", token, allowMsix: true).ConfigureAwait(false) != identity) return null;
        return current;
    }

    internal async Task<bool> OfferCompanionAsync(UpdateItem item, WinGetInstallerMetadata? metadata, CancellationToken token)
    {
        if (metadata?.Id != item.Id || metadata.Version != item.AvailableVersion ||
            CompanionRecipe(metadata, architecture, windowsVersion ?? Environment.OSVersion.Version) is not { } recipe)
            return false;
        return await LivePackageAsync(item, recipe, token).ConfigureAwait(false) is not null;
    }

    private static MsiMajorUpgradeBinding? LinkedTransition(CompanionTarget target, WinGetInstallerVariant recipe,
        string available, MsiRegistrationEvidence old)
    {
        var msi = target.Msi;
        if (msi is not { Architecture: "x64", AllUsers: "1", Rules: [var rule] } ||
            !MsiPackageFacts.SameCode(msi.UpgradeCode, rule.Family) || msi.Language != old.Language ||
            target.Package.Publisher != CompanionTarget.Publisher || target.Package.PackageVersion != msi.ProductVersion ||
            target.Package.Family != recipe.PackageFamilyName || target.Package.Architecture != "x64" ||
            CompanionIdentity(target.Package.FullName) is not { } app || app.FamilyName != target.Package.Family ||
            app.Version != msi.ProductVersion || app.Architecture != "x64") return null;
        // WiX also emits the inclusive lower bound as the literal zero.
        if (rule.Minimum == "0" && (rule.Attributes & 256) != 0)
            msi = msi with { Rules = [rule with { Minimum = "0.0" }] };
        return msi.Transition(recipe, available, old);
    }

    internal async Task<WinGetScopeBinding?> PrepareCompanionAsync(UpdateItem item, string manifest,
        bool download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var sid = readSid();
            if (readCompanion is null || readCompanionTarget is null ||
                WinGetInstallerMetadata.Parse(manifest) is not { } metadata || metadata.Id != item.Id ||
                metadata.Version != item.AvailableVersion ||
                CompanionRecipe(metadata, architecture, windowsVersion ?? Environment.OSVersion.Version) is not { } recipe ||
                await LivePackageAsync(item, recipe, token).ConfigureAwait(false) is not { } current) return null;
            var basis = new WinGetScopeBinding("machine", "", sid, item.WinGetClientVersion, Digest(manifest),
                recipe.Type, architecture, nameof(WinGetUpgradeSafety.RemovesPreviousVersion), "", RegisteredInstallerCategory: "msi");
            if (!await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, basis, metadata, token, linkedMsi: true)
                    .ConfigureAwait(false) ||
                await readCompanionTarget(recipe, download, token).ConfigureAwait(false) is not { } target ||
                readCompanion(target.Msi.UpgradeCode, current, false) is not { } local ||
                local.Copy.MsiRegistration is not { } old || local.Package.Publisher != target.Package.Publisher ||
                local.Package.FullName != current.FullName || local.Package.Service != target.Package.Service ||
                local.Package.ContractSha256 != target.Package.ContractSha256 ||
                LinkedTransition(target, recipe, item.AvailableVersion, old) is not { } transition) return null;
            var binding = basis with
            {
                LocalId = local.LocalId, CopyEvidence = local.Copy with { UnspecifiedScope = true },
                MsiMajorUpgrade = transition, CompanionMsi = new(current.FullName, target.Package.FullName,
                    Evidence(local.Package), Evidence(target.Package), local.Package.Service)
            };
            if (!ValidBinding(binding) || !MsiFamilyMatches(transition, "", binding, false) ||
                !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, local.LocalId, execute, token).ConfigureAwait(false) ||
                !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, @"MSIX\" + current.FullName, execute, token).ConfigureAwait(false) ||
                !AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, "machine", binding, windowsVersion).CanContinue ||
                await LivePackageAsync(item, recipe, token).ConfigureAwait(false) != current ||
                !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) || readSid() != sid ||
                readCompanion(transition.UpgradeCode, current, false) != local) return null;
            token.ThrowIfCancellationRequested();
            return binding;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or CryptographicException or System.Security.SecurityException)
        { LogService.Write("Verifica del pacchetto MSI collegato non riuscita.", ex); return null; }
    }

    private async Task<bool> CompanionStillCurrentAsync(PlanItem item, WinGetScopeBinding binding, string manifest, CancellationToken token) =>
        WinGetService.ValidateTarget(item) is null && Digest(manifest) == binding.ManifestSha256 &&
        await PrepareCompanionAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, false, token).ConfigureAwait(false) == binding;

    private async Task<UpdateVerificationResult> VerifyCompanionAsync(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        var proof = binding.CompanionMsi!;
        var transition = binding.MsiMajorUpgrade!;
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (WinGetService.ValidateTarget(item) is not null || manifest is null || Digest(manifest) != binding.ManifestSha256 ||
            readCompanion is null || readCompanionTarget is null || readMsixPackage is null ||
            (isAdministrator ?? CurrentIsAdministrator)() ||
            WinGetInstallerMetadata.Parse(manifest) is not { } metadata ||
            CompanionRecipe(metadata, architecture, windowsVersion ?? Environment.OSVersion.Version) is not { } recipe ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token, linkedMsi: true).ConfigureAwait(false) ||
            await readCompanionTarget(recipe, false, token).ConfigureAwait(false) is not { } target ||
            LinkedTransition(target, recipe, item.AvailableVersion, binding.CopyEvidence!.MsiRegistration!) != transition ||
            Evidence(target.Package) != proof.TargetDigest || target.Package.FullName != proof.TargetFullName ||
            target.Package.Service != proof.Service ||
            CompanionIdentity(proof.TargetFullName) is not { } app || readMsixPackage(app.FamilyName) != app ||
            !MsiFamilyMatches(transition, "", binding, true) ||
            readCompanion(transition.UpgradeCode, app, false) is not { } local || local.Package != target.Package ||
            local.LocalId != TargetLocal(binding, transition) || local.Copy.MsiRegistration is not { } reg ||
            !MsiRegistrationReader.Matches(reg, local.LocalId, target.Msi.ProductVersion, binding.AccountSid) ||
            !MsiPackageFacts.SameCode(reg.PackageCode, transition.TargetPackageCode) ||
            reg.Language != transition.TargetLanguage || reg.PackageArchitecture != "x64") return Unavailable();
        var identity = await ReadIdentity(item.Id, item.Source, "", token, allowMsix: true).ConfigureAwait(false);
        if (identity is not { InstallerType: "msix" } || RegistrationFromLocalId(identity.LocalId) != app ||
            await ReadIdentity(item.Id, item.Source, "user", token, allowMsix: true).ConfigureAwait(false) != identity ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) || readSid() != binding.AccountSid ||
            !MsiFamilyMatches(transition, "", binding, true) || readMsixPackage(app.FamilyName) != app ||
            readCompanion(transition.UpgradeCode, app, false) != local) return Unavailable();
        token.ThrowIfCancellationRequested();
        return WinGetService.EvaluateVersionEvidence(app.Version, item.AvailableVersion);
    }
}

public sealed partial class WinGetService
{
    internal async Task<UpdateItem?> InspectCompanionAsync(UpdateItem item, CancellationToken token, bool silent)
    {
        token.ThrowIfCancellationRequested();
        if (!silent || !item.CanInspectInstaller || item.PackageOperation != PackageOperations.Upgrade ||
            !WinGetScopeGuard.IsOfficialSource(item.Source) || !IsSafePackageId(item.Id) || !IsExactPackageVersion(item.AvailableVersion))
            return null;
        var digest = item.CompanionManifestDigest;
        var burn = item.InspectBurnChain;
        using var source = WinGetCommunitySource.Observe(_execute, token);
        if (!await WinGetCommunitySource.IsCurrentAsync(token).ConfigureAwait(false)) return null;
        var manifest = await _manifestSafety.ReadVersionManifestAsync(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null || WinGetScopeGuard.Digest(manifest) != digest) return null;
        var result = new UpdateItem { Id = item.Id, Name = item.Name, Kind = item.Kind, Source = item.Source,
            PackageOperation = item.PackageOperation, InstalledVersion = item.InstalledVersion, AvailableVersion = item.AvailableVersion,
            WinGetClientVersion = item.WinGetClientVersion, Size = item.Size, DownloadSizeBytes = item.DownloadSizeBytes,
            CanInstall = true, IsSelected = false };
        var guard = _manifestSafety.GuardFor(_execute);
        var binding = burn
            ? await guard.PrepareBurnChainAsync(result, manifest, true, token).ConfigureAwait(false)
            : await guard.PrepareCompanionAsync(result, manifest, true, token).ConfigureAwait(false);
        if (binding is null || item.CompanionManifestDigest != digest || !item.CanInspectInstaller || item.InspectBurnChain != burn) return null;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        _manifestSafety.ApplyBoundRequirements(result, metadata, binding);
        if (!result.CanInstall || !result.RequiresRiskConfirmation ||
            WinGetApplicabilityStore.IsSuppressed(WinGetApplicabilityStore.ReadForScan(), result) ||
            await _manifestSafety.RejectConflictAsync(result, metadata, token).ConfigureAwait(false)) return null;
        await CheckSelectionCapabilitiesAsync(result, silent, _execute, token).ConfigureAwait(false);
        var plan = ElevatedUpdateRunner.ToPlanItem(result);
        if (!result.CanInstall || !await HasSingleInventoryRowAsync(plan, _execute, token).ConfigureAwait(false) ||
            await guard.ValidateAsync(plan, token, BuildOperationArguments(plan, silent)).ConfigureAwait(false) is not null)
            return null;
        token.ThrowIfCancellationRequested();
        return result;
    }
}
