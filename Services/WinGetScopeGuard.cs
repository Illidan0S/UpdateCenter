using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard(WinGetCommand execute,
    Func<string, string, CancellationToken, Task<string?>> readManifest,
    Func<string> readSid, Func<string, string, string> readScope, string architecture,
    TimeSpan? validationTimeout = null, Func<bool>? isAdministrator = null, Version? windowsVersion = null,
    Func<string, string?>? readDisplayVersion = null, Func<string, PythonBurnInventory?>? readPythonInventory = null,
    Func<TimeSpan, CancellationToken, Task>? waitBeforeRetry = null,
    Func<string, WinGetCopyEvidence?>? readCopyEvidence = null,
    Func<string, bool?>? registrationExists = null, Func<string, string, bool>? hasUniqueBurnRegistration = null,
    Func<string, MsixPackageRegistration?>? readMsixPackage = null,
    Func<string, string, string, string, bool>? matchesMsiFamily = null,
    Func<string, string, CancellationToken, Task<MsiPackageFacts?>>? readMsiPackage = null,
    Func<string, string, string, string?>? readCopyArchitecture = null,
    Func<string, string, string, string, string, bool, WinGetPortableFile?>? readPortableFile = null,
    Func<string, WinGetPortableBinding, bool>? portableDestinationAvailable = null,
    Func<string, (string Location, string DisplayVersion)?>? readMachineExeLocation = null,
    Func<WinGetScopeGuard.InstalledIdentity, string?>? readInstalledLocale = null,
    Func<MsiRegistrationEvidence, bool, MsiRegistrationEvidence>? readPackageArchitecture = null,
    Func<string, bool>? arduinoRegistrationMatches = null,
    Func<CancellationToken, Task<bool>>? verifyGameInputArchive = null,
    Func<string, WinGetCopyEvidence?>? readMachineInnoCopy = null, Func<bool>? hasSplitToken = null,
    Func<string, string, string, string, SignedNsisCopy?>? readVersionedNsis = null,
    Func<string, MsixPackageRegistration, bool, CompanionInstallation?>? readCompanion = null,
    Func<WinGetInstallerVariant, bool, CancellationToken, Task<CompanionTarget?>>? readCompanionTarget = null,
    Func<string, WinGetInstallerVariant, string, string, UserMsiInstallation?>? readUserMsi = null,
    Func<WinGetInstallerVariant, CancellationToken, Task<UserMsiTarget?>>? readUserMsiTarget = null,
    Func<WinGetInstallerVariant, string, bool, bool, CancellationToken, Task<BurnChain?>>? readBurnPackage = null,
    Func<BurnChain, string, BurnChainInstallation?>? readBurnInstallation = null)
{
    internal const string ReviewedClient = "v1.29.290";
    internal const string ReviewedClient130 = "v1.30.300";
    internal const string ReviewedClient130310 = "v1.30.310";
    internal static bool IsReviewedClient(string? version) =>
        version is ReviewedClient or ReviewedClient130 or ReviewedClient130310;
    internal static bool IsSupportedClientVersion(string? version) =>
        IsReviewedClient(version) || WinGetClientContract.IsServicingCandidate(version);
    internal static WinGetScopeGuard Native(WinGetCommand execute) =>
        Native(execute, WinGetManifestSafetyService.ReadManifestAsync);

    internal static WinGetScopeGuard Native(WinGetCommand execute,
        Func<string, string, CancellationToken, Task<string?>> readManifest) => new(WinGetClientContract.CacheHelp(execute),
        readManifest, CurrentSid, WinGetInstalledScopeService.Detect,
        RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
        readDisplayVersion: WinGetInstalledScopeService.ReadDisplayVersion,
        readPythonInventory: PythonBurnTransitionService.ReadInventory,
        waitBeforeRetry: Task.Delay, readCopyEvidence: WinGetCopyEvidenceReader.Read,
        registrationExists: WinGetInstalledScopeService.RegistrationExists,
        hasUniqueBurnRegistration: BurnRegistrationReader.HasUniqueRegistration,
        readMsixPackage: MsixPackageRegistration.ReadCurrentUser, matchesMsiFamily: MsiRegistrationReader.MatchesFamily,
        readMsiPackage: MsiPackageReader.ReadAsync, readCopyArchitecture: WinGetCopyEvidenceReader.ReadArchitecture,
        readPortableFile: WinGetPortableRegistration.Read,
        portableDestinationAvailable: WinGetPortableRegistration.DestinationAvailable,
        readMachineExeLocation: WinGetCopyEvidenceReader.ReadMachineExeLocation,
        readInstalledLocale: WinGetInstalledLocale.Read,
        verifyGameInputArchive: GameInputArchive.VerifyAsync,
        readCompanion: MsiRegistrationReader.ReadCompanionInstallation, readCompanionTarget: CompanionTarget.ReadAsync,
        readUserMsi: MsiRegistrationReader.ReadUserInstallation, readUserMsiTarget: UserMsiTarget.ReadAsync,
        readBurnPackage: BurnChainPackage.ReadAsync, readBurnInstallation: BurnChainInstallation.Read);

    private static string CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? "";
    }

    internal static bool CurrentIsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal async Task<WinGetScopeBinding?> PrepareAsync(UpdateItem item, string manifest, CancellationToken token,
        Action<InstalledIdentity>? observeIdentity = null, Action? onIdentityConflict = null,
        Action<string>? onLocaleMismatch = null)
    {
        if (!item.CanInstall || item.PackageOperation != PackageOperations.Upgrade || !IsOfficialSource(item.Source)) return null;
        if (PythonBurnTransitionService.IsCandidate(item.Id))
            return await PreparePythonAsync(item, manifest, token).ConfigureAwait(false);
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (metadata is not null && CanBindMsix(metadata))
            return await PrepareMsixAsync(item, manifest, token).ConfigureAwait(false);
        var scope = readScope(item.Name, item.InstalledVersion);
        if (scope == "ambiguous") return null;
        var sid = readSid();
        if (!ValidSid(sid)) return null;
        var clientVersion = await ReadClientVersionAsync(IdentityArguments(item.Id, item.Source, scope), token).ConfigureAwait(false);
        if (clientVersion is null || !string.IsNullOrEmpty(item.WinGetClientVersion) && item.WinGetClientVersion != clientVersion) return null;
        InstalledIdentity? first = null;
        async Task<InstalledIdentity?> ReadCandidate(string filter)
        {
            var value = await ReadIdentity(item.Id, item.Source, filter, token, onConflict: onIdentityConflict).ConfigureAwait(false);
            if (value is not null && (value.Name != item.Name || value.Version != item.InstalledVersion ||
                filter.Length > 0 && value.Scope != filter || first is not null && first != value || readSid() != sid))
            {
                onIdentityConflict?.Invoke();
                return null;
            }
            first ??= value;
            return value;
        }
        var identity = await ReadCandidate(scope).ConfigureAwait(false);
        if (scope.Length == 0)
        {
            // A catalog range/mapping is not an ARP DisplayVersion. Resolve the
            // exact native identity instead of guessing scope from name/version.
            if (identity is null || !SoftwareVersionEvidence.IsValidVersion(readDisplayVersion?.Invoke(identity.LocalId))) return null;
            scope = identity.Scope;
            if (await ReadCandidate(scope).ConfigureAwait(false) != identity) return null;
        }
        if (identity is null || identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            identity.Scope != scope || readSid() != sid) return null;
        observeIdentity?.Invoke(identity);
        if (metadata?.Id == item.Id && metadata.Version == item.AvailableVersion &&
            LocaleRejection(metadata, identity) is { } localeReason)
        {
            onLocaleMismatch?.Invoke(localeReason);
            return null;
        }
        if (identity.InstallerType == "portable")
            return await PreparePortableAsync(item, manifest, metadata, identity, sid, clientVersion, token).ConfigureAwait(false);
        if (item.Id == GitId && identity.LocalId == GitLocal)
            return metadata is null ? null :
                await PrepareGitAsync(item, manifest, metadata, identity, sid, clientVersion, token).ConfigureAwait(false);
        var copy = readCopyEvidence?.Invoke(identity.LocalId);
        if (copy is null && identity is { Scope: "machine", InstallerType: "msi" or "wix" } &&
            metadata?.Id == item.Id && metadata.Version == item.AvailableVersion && UserMsiRecipe(metadata) is not null)
            return await PrepareUserMsiAsync(item, manifest, metadata, identity, sid, clientVersion, token).ConfigureAwait(false);
        if (readCopyEvidence is not null && (copy is null || !WinGetCopyEvidenceReader.Valid(copy))) return null;
        if (IsArduinoUser(item.Id, identity))
            return metadata is null || copy is null ? null :
                await PrepareArduinoAsync(item, manifest, metadata, identity, copy, sid, clientVersion, token).ConfigureAwait(false);
        var unspecified = copy is not null && metadata?.Installers.All(x => x.Scope.Length == 0) == true;
        if (copy is not null) copy = copy with { UnspecifiedScope = unspecified };
        var selection = SelectParsed(metadata, item.Id, item.AvailableVersion, scope, identity.Architecture, identity.LocalId, unspecified);
        var installedType = "";
        string? exeLocation = null;
        if (selection is null && ExactCopyRecipe(metadata, item.Id, item.InstalledVersion, item.AvailableVersion, identity, copy, allowLocatedExe: true) is { } recipe)
        {
            if (recipe.Type == "exe")
            {
                if (readMachineExeLocation?.Invoke(identity.LocalId) is not { } observed ||
                    observed.DisplayVersion != copy?.DisplayVersion || !WinGetCopyEvidenceReader.ValidMachineExeLocation(observed.Location)) return null;
                exeLocation = observed.Location;
            }
            selection = (recipe.Type, WinGetUpgradeSafety.Safe);
            installedType = identity.InstallerType;
        }
        if (selection is null && metadata is not null && identity is { Scope: "machine", Architecture: "x64", InstallerType: "exe" or "nullsoft" } &&
            metadata.DispatchRecipes("machine", "nullsoft", "x64") is [{ Type: "nullsoft", Behavior: "uninstallPrevious" }])
            return await PrepareVersionedNsisAsync(item, manifest, metadata, identity, copy, sid, clientVersion, token).ConfigureAwait(false);
        if (selection is null && metadata is not null && copy?.MsiRegistration is not null)
            return await TryPrepareMsiMajorAsync(item, manifest, metadata, identity, copy, sid, clientVersion, token).ConfigureAwait(false);
        if (selection is null || !InstalledTechnologyMatches(identity.InstallerType, selection.Value.Type)) return null;
        var binding = new WinGetScopeBinding(scope, identity.LocalId, sid, clientVersion, Digest(manifest), selection.Value.Type,
            identity.Architecture, selection.Value.Safety.ToString(),
            BoundElevation(metadata!, unspecified ? "" : scope, selection.Value.Type, identity.Architecture), CopyEvidence: copy,
            InstalledType: installedType, RegisteredInstallerCategory: identity.InstallerType.Length == 0 ? null : identity.InstallerType,
            ExeInstallLocation: exeLocation);
        if (!ValidBinding(binding)) return null;
        if (exeLocation is not null && !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata!, token).ConfigureAwait(false))
            return null;
        if (copy is not null && (CertainlyLowerTarget(item.AvailableVersion, binding, metadata!, copy) ||
            await ReadCandidate("").ConfigureAwait(false) != identity ||
            await ReadCandidate(scope).ConfigureAwait(false) != identity ||
            readCopyEvidence?.Invoke(identity.LocalId) != copy with { UnspecifiedScope = false } || readSid() != sid)) return null;
        if (binding.Scope == "machine" &&
            metadata!.DispatchRecipes(binding.Scope, binding.InstallerType, binding.Architecture).Any(x => x.HasDependencies))
        {
            var dependencies = await CaptureDependencies(metadata, manifest, binding, identity, token).ConfigureAwait(false);
            if (dependencies is null || readSid() != sid ||
                readCopyEvidence?.Invoke(binding.LocalId) != copy! with { UnspecifiedScope = false } ||
                await ReadCandidate("").ConfigureAwait(false) != identity) return null;
            binding = binding with { DependencySnapshot = dependencies };
        }
        return await ClientMatches(clientVersion, token).ConfigureAwait(false) ? binding : null;
    }

    internal Task<ProcessResult?> ValidateAsync(PlanItem item, CancellationToken token = default,
        IReadOnlyList<string>? arguments = null) =>
        RunnerReadOnlyWait.RunAsync(ct => ValidateCoreAsync(item, ct, arguments), token,
            validationTimeout ?? TimeSpan.FromSeconds(90), "winget-preflight");

    private async Task<ProcessResult?> ValidateCoreAsync(PlanItem item, CancellationToken token,
        IReadOnlyList<string>? arguments)
    {
        using var source = WinGetCommunitySource.Observe(execute, token);
        if (WinGetService.ValidateTarget(item) is { } invalid) return invalid;
        var approvedClient = item.WinGetBinding?.ClientVersion ?? item.WinGetClientVersion;
        if (item.WinGetBinding is not null && !string.IsNullOrEmpty(item.WinGetClientVersion) &&
            item.WinGetClientVersion != approvedClient) return Failure();
        // Even legacy plans must carry the exact client observation approved by
        // the user. Being another supported client does not preserve that plan.
        if (await CheckClientAsync(approvedClient, token).ConfigureAwait(false) is { } clientRejection) return clientRejection;
        arguments ??= WinGetService.BuildOperationArguments(item, silent: false);
        if (await WinGetClientContract.PlanRejectionAsync(item, arguments, execute, token).ConfigureAwait(false) is { } issue)
            return new(1, "", issue);
        if (!IsOfficialSource(item.Source) &&
            !await WinGetService.CustomSourceMatchesAsync(item, execute, token).ConfigureAwait(false))
            return new(1, "", WinGetService.SourceChanged());
        if (item.PackageOperation != PackageOperations.Upgrade)
            return await InstallManifestMatchesAsync(item, token).ConfigureAwait(false) ? null : Failure();
        if (!IsOfficialSource(item.Source))
            return item.UnboundIdentitySha256 is { } frozen &&
                await CustomUpgradeDigestAsync(item, token).ConfigureAwait(false) == frozen ? null : Failure();
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (manifest is null || item.UnboundManifestSha256 is { } approvedDigest && Digest(manifest) != approvedDigest) return Failure();
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (metadata is null || metadata.Id != item.Id || metadata.Version != item.AvailableVersion) return Failure();
        // A second queued plan may predate a refusal for this exact file and copy.
        if (WinGetApplicabilityStore.HasRecordedHashRefusal(item))
            return new(1, "", LocalizationService.Translate(LocalizationService.InstallerHashMismatchMessage));
        if (RequiresReviewedArguments(item) &&
            !arguments.SequenceEqual(WinGetService.BuildOperationArguments(item, silent: true))) return Failure();
        if (item.WinGetBinding is { BurnChain: not null } chain)
            return await BurnStillCurrentAsync(item, chain, manifest, token).ConfigureAwait(false) ? null : Failure();
        if (item.WinGetBinding is { UserMsi: not null } personal)
            return await RecheckUserMsiAsync(item, personal, manifest, token).ConfigureAwait(false) ? null : Failure();
        if (item.WinGetBinding is { CompanionMsi: not null } paired)
            return await CompanionStillCurrentAsync(item, paired, manifest, token).ConfigureAwait(false) ? null : Failure();
        if (item.WinGetBinding is { VersionedNsis: not null } versioned)
            return await RecheckVersionedNsisAsync(item, manifest, versioned, token).ConfigureAwait(false) ? null : Failure();
        if (item.WinGetBinding is { LocalId: GitLocal, IsAlternative: false, CopySelection: null } git)
            return item.Id == GitId && ValidBinding(git) &&
                await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) == git
                ? null : Failure();
        if (item.WinGetBinding is { InstallerType: "portable" } portable)
        {
            if (!ValidBinding(portable) ||
                await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) != portable)
                return Failure();
            return null;
        }
        if (item.WinGetBinding is { IsAlternative: true } alternative)
        {
            if (!ValidBinding(alternative) ||
                await PrepareAlternativeAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) != alternative ||
                !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, alternative.LocalId,
                    execute, token).ConfigureAwait(false)) return Failure();
            var requirements = AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, alternative.Scope,
                alternative, windowsVersion, (isAdministrator ?? CurrentIsAdministrator)());
            return requirements.CanContinue ? null : new(1, "", requirements.Message);
        }
        if (item.WinGetBinding?.CopySelection is not null)
        {
            var selected = await ResolveSelectedCopyAsync(new RunnerPlanItem(item).ToUpdateItem(), item.WinGetBinding.LocalId,
                manifest, null, token, approved: item.WinGetBinding, preflight: true).ConfigureAwait(false);
            return selected is not null && selected.Name == item.Name && selected.InstalledVersion == item.InstalledVersion &&
                selected.WinGetBinding == item.WinGetBinding ? null : Failure();
        }
        if (PythonBurnTransitionService.IsCandidate(item.Id) || item.WinGetBinding?.PythonBurnTransition is not null)
        {
            if (item.WinGetBinding is not { PythonBurnTransition: not null } python || !ValidBinding(python)) return Failure();
            var current = await PreparePythonAsync(new UpdateItem
            {
                Id = item.Id, Name = item.Name, Kind = UpdateKind.Software, Source = item.Source, InstalledVersion = item.InstalledVersion,
                AvailableVersion = item.AvailableVersion, PackageOperation = item.PackageOperation, CanInstall = true,
                WinGetClientVersion = approvedClient
            }, manifest, token).ConfigureAwait(false);
            if (current is null || !MatchesRegisteredCategory(python, current.RegisteredInstallerCategory ?? "")) return Failure();
            return current with { RegisteredInstallerCategory = python.RegisteredInstallerCategory } == python ? null : Failure();
        }
        if (item.WinGetBinding?.MsiMajorUpgrade is not null)
            return await ValidateMsiMajorAsync(item, manifest, token).ConfigureAwait(false);
        if (item.WinGetBinding?.InstallerType == "msix")
            return await ValidateMsixAsync(item, manifest, token).ConfigureAwait(false);
        if (item.WinGetBinding is { } nsis && (nsis.UseNullsoftScopeSwitch || item.Id == ArduinoId && nsis.LocalId == ArduinoLocal))
            return item.Id == ArduinoId && IsArduinoBinding(nsis) &&
                await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) == nsis
                ? null : Failure();
        if (item.WinGetBinding is not { } binding)
        {
            if (item.WinGetVerification is { } expected &&
                await PrepareVerificationAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) != expected)
                return Failure();
            // A stripped binding cannot downgrade a multi-scope upgrade to legacy execution.
            var local = readScope(item.Name, item.InstalledVersion);
            var offered = WinGetManifestSafetyService.ParseInstallerScope(manifest);
            var safety = WinGetManifestSafetyService.ParseUpgradeSafety(manifest, architecture);
            if (safety == WinGetUpgradeSafety.RemovesPreviousVersion
                    ? item.RemovalManifestSha256 != Digest(manifest)
                    : !string.IsNullOrEmpty(item.RemovalManifestSha256))
                return new(1, "", LocalizationService.Text(
                    "Il consenso alla rimozione deve corrispondere al manifest corrente. Ripeti la scansione e la conferma.",
                    "Removal consent must match the current manifest. Scan and confirm again."));
            if (local == "ambiguous" || offered == "ambiguous" ||
                (local.Length > 0 && offered.Length > 0 && local != offered) ||
                safety == WinGetUpgradeSafety.UpgradeUnsupported)
                return Failure();
            var requirements = AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, local,
                windowsVersion: windowsVersion, isAdministrator: (isAdministrator ?? CurrentIsAdministrator)());
            if (!requirements.CanContinue) return new(1, "", requirements.Message);
            // Legacy plans still need a unique, unchanged native identity just
            // before dispatch. A catalog ID alone cannot authorize another copy.
            var installed = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
            if (installed is null || IsArduinoUser(item.Id, installed) || item.Id == GitId && installed.LocalId == GitLocal ||
                installed.Name != item.Name || installed.Version != item.InstalledVersion ||
                item.UnboundIdentitySha256 is { } approved && approved != UnboundIdentityDigest(installed) ||
                local.Length > 0 && installed.Scope != local ||
                await ReadIdentity(item.Id, item.Source, installed.Scope, token).ConfigureAwait(false) != installed) return Failure();
            var currentCopy = readCopyEvidence?.Invoke(installed.LocalId);
            if (readCopyEvidence is not null && (currentCopy is null || !WinGetCopyEvidenceReader.Valid(currentCopy))) return Failure();
            if (installed.InstallerType is "msi" or "wix" || currentCopy?.MsiRegistration is not null)
                return new(1, "", LocalizationService.Text(
                    "La copia Windows Installer richiede una ricetta MSI vincolata alla sua registrazione.",
                    "The Windows Installer copy requires an MSI recipe bound to its registration."));
            if (UnboundTechnologyRejection(installed, metadata) is { } technologyReason)
                return new(1, "", technologyReason);
            if (LocaleRejection(metadata, installed) is { } localeReason)
                return new(1, "", localeReason);
            if (currentCopy is not null)
            {
                var mapped = metadata.Installers.Where(x => x.Scope.Length == 0 || x.Scope == installed.Scope)
                    .Where(x => (x.MappingProductCode.Length > 0 ? x.MappingProductCode : x.ProductCode)
                        .Equals(installed.LocalId.Split('\\', 4).Last(), StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.DisplayVersion).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                if (mapped.Length == 1 && SoftwareVersionEvidence.Compare(currentCopy.DisplayVersion, mapped[0]) == SoftwareVersionRelation.Greater)
                    return Failure();
                if (currentCopy != readCopyEvidence?.Invoke(installed.LocalId)) return Failure();
            }
            if (await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != installed) return Failure();
            return await CheckClientAsync(approvedClient, token).ConfigureAwait(false);
        }
        var observedScope = readScope(item.Name, item.InstalledVersion);
        if (!ValidBinding(binding) || readSid() != binding.AccountSid) return Failure();
        if (Digest(manifest) != binding.ManifestSha256 ||
            (binding.CopyEvidence is null ? observedScope != binding.Scope : observedScope.Length > 0 && observedScope != binding.Scope))
            return Failure();
        var identity = await ReadIdentity(item.Id, item.Source, binding.Scope, token).ConfigureAwait(false);
        if (identity is null || identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            identity.LocalId != binding.LocalId || identity.Scope != binding.Scope || identity.Architecture != binding.Architecture ||
            !MatchesRegisteredCategory(binding, identity.InstallerType) ||
            (binding.InstalledType.Length > 0 && identity.InstallerType != binding.InstalledType) ||
            readSid() != binding.AccountSid) return Failure();
        if (binding.CopyEvidence is { } expectedCopy &&
            (readCopyEvidence?.Invoke(binding.LocalId) != expectedCopy with { UnspecifiedScope = false } ||
             await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
             CertainlyLowerTarget(item.AvailableVersion, binding, metadata, expectedCopy))) return Failure();
        var unspecified = binding.CopyEvidence?.UnspecifiedScope == true;
        var selection = binding.InstalledType.Length == 0
            ? Select(manifest, item.Id, item.AvailableVersion, binding.Scope, binding.Architecture, binding.LocalId, unspecified)
            : ExactCopyRecipe(metadata, item.Id, item.InstalledVersion, item.AvailableVersion, identity, binding.CopyEvidence,
                allowLocatedExe: binding.ExeInstallLocation is not null) is { } recipe
                ? (recipe.Type, WinGetUpgradeSafety.Safe) : ((string Type, WinGetUpgradeSafety Safety)?)null;
        if (selection is null || selection.Value.Type != binding.InstallerType || selection.Value.Safety.ToString() != binding.Safety ||
            BoundElevation(metadata, unspecified ? "" : binding.Scope, binding.InstallerType, binding.Architecture) != binding.ElevationRequirement)
            return Failure();
        if (binding.ExeInstallLocation is not null && (!ExeLocationMatches(binding, binding.CopyEvidence?.DisplayVersion) ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false))) return Failure();
        var boundRequirements = AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, binding.Scope, binding,
            windowsVersion, (isAdministrator ?? CurrentIsAdministrator)());
        if (binding.DependencySnapshot.Length > 0 && (!WinGetDependencyPolicy.Matches(metadata, binding) ||
            await CaptureDependencies(metadata, manifest, binding, identity, token).ConfigureAwait(false) != binding.DependencySnapshot ||
            readSid() != binding.AccountSid || readCopyEvidence?.Invoke(binding.LocalId) != binding.CopyEvidence! with { UnspecifiedScope = false } ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity)) return Failure();
        if (!boundRequirements.CanContinue) return new(1, "", boundRequirements.Message);
        if (LocaleRejection(metadata, identity) is { } language) return new(1, "", language);
        return await CheckClientAsync(approvedClient, token).ConfigureAwait(false);
    }

    private async Task<string?> CaptureDependencies(WinGetInstallerMetadata metadata, string manifest,
        WinGetScopeBinding binding, InstalledIdentity identity, CancellationToken token)
    {
        if (binding.ElevationRequirement == "elevationRequired")
            return await WinGetDependencyPolicy.CaptureAsync(metadata, binding,
                (id, scope, ct) => ReadIdentity(id, "winget", scope, ct), readDisplayVersion, token).ConfigureAwait(false);
        // The bounded metadata reader normally retains only Custom. This recipe
        // relies on the original installer's defaults, including its upgrade switches.
        if (Regex.IsMatch(manifest, @"(?im)^[ \t]*(?:-[ \t]+)?InstallerSwitches[ \t]*:") ||
            identity.InstallerType != "exe" || identity.Architecture != binding.Architecture ||
            !WinGetDependencyPolicy.SameNumericVersion(identity.Version, binding.CopyEvidence?.DisplayVersion))
            return null;
        var snapshot = await WinGetDependencyPolicy.CaptureAsync(metadata, binding,
            (id, scope, ct) => ReadIdentity(id, "winget", scope, ct, requireDependencyRegistration: true),
            readDisplayVersion, token).ConfigureAwait(false);
        return snapshot is not null &&
            await ReadVerificationIdentity(metadata.Id, "winget", "", token).ConfigureAwait(false) == identity &&
            await ReadVerificationIdentity(metadata.Id, "winget", binding.Scope, token).ConfigureAwait(false) == identity
            ? snapshot : null;
    }

    // The same bounded metadata is assessed at scan time and immediately before
    // dispatch. This is not WinGet selection: without a B2 binding every plausible
    // candidate remains relevant. Scope labels and preferred architecture alone
    // cannot authorize switching an installed MSIX to an EXE recipe.
    internal static WinGetRequirementAssessment AssessRequirements(WinGetInstallerMetadata? metadata,
        string id, string version, string architecture, string installedScope, WinGetScopeBinding? binding = null,
        Version? windowsVersion = null, bool isAdministrator = false)
    {
        if (metadata is null || metadata.Id != id || metadata.Version != version)
            return new(WinGetRequirementState.Unknown, false, LocalizationService.Translate(LocalizationService.WinGetRequirementsUnavailableMessage));

        var candidates = PlatformCandidates(metadata, architecture, windowsVersion).ToArray();
        if (binding?.BurnChain is { } chain)
            return !isAdministrator && architecture == "x64" && ValidBinding(binding) &&
                DualBurnRecipe(metadata) is { } bundle && candidates.Contains(bundle) &&
                candidates.Any(x => x.Architecture == "x64" && x.Scope == "machine" && x.Hash == bundle.Hash) &&
                bundle.Hash == chain.TargetHash && bundle.ProductCode == chain.TargetProduct
                ? new(WinGetRequirementState.InstallerSelfElevation, true, LocalizationService.Translate(LocalizationService.WinGetSelfElevationMessage))
                : new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetPlatformUnsupportedMessage));
        if (binding?.UserMsi is { } personal)
            return !isAdministrator && architecture == "x64" && ValidBinding(binding) &&
                UserMsiRecipe(metadata) is { } recipe && candidates.Contains(recipe) &&
                recipe.Type == binding.InstallerType && recipe.Hash == personal.PayloadSha256 &&
                MsiPackageFacts.SameCode(recipe.ProductCode, personal.TargetProductCode)
                ? new(WinGetRequirementState.Supported, true, LocalizationService.Translate(LocalizationService.WinGetRequirementsSupportedMessage))
                : new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetPlatformUnsupportedMessage));
        if (binding?.CompanionMsi is not null)
        {
            if (isAdministrator || !ValidBinding(binding) ||
                CompanionRecipe(metadata, architecture, windowsVersion ?? Environment.OSVersion.Version) is not { } target ||
                !candidates.Contains(target) || target.Type != binding.InstallerType ||
                !MsiPackageFacts.SameCode(target.ProductCode, binding.MsiMajorUpgrade!.TargetProductCode) ||
                !target.Hash.Equals(binding.MsiMajorUpgrade.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetPlatformUnsupportedMessage));
            return new(WinGetRequirementState.InstallerSelfElevation, true, LocalizationService.Translate(LocalizationService.WinGetSelfElevationMessage));
        }
        if (binding?.InstallerType == "portable" || binding is null && candidates.Length > 0 &&
            candidates.All(x => x.Type == "portable" || x is { Type: "zip", NestedType: "portable" }))
        {
            bool supported = binding is not null && ValidBinding(binding) &&
                PortableCandidate(metadata, binding.Scope, binding.Architecture, architecture, windowsVersion, isAdministrator) is not null;
            return supported
                ? new(WinGetRequirementState.Supported, true, LocalizationService.Translate(LocalizationService.WinGetRequirementsSupportedMessage))
                : new(WinGetRequirementState.ManualRequired, false, LocalizationService.Text(
                    "WinGet non ha confermato la stessa registrazione Portable, il percorso e il comando esposto per questa destinazione.",
                    "WinGet could not confirm the same portable registration, location and command for this target."));
        }
        if (binding is not null && GameInputRequirementsMatch(metadata, binding, architecture, windowsVersion))
            return new(WinGetRequirementState.InstallerSelfElevation, true, LocalizationService.Translate(LocalizationService.WinGetSelfElevationMessage));
        if (binding?.InstallerType == "msix")
        {
            var supported = binding.Architecture == architecture && ValidBinding(binding) &&
                MsixRequirementsMatch(metadata, binding, windowsVersion ?? Environment.OSVersion.Version);
            return supported
                ? new(WinGetRequirementState.Supported, true, LocalizationService.Translate(LocalizationService.WinGetRequirementsSupportedMessage))
                : new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetPlatformUnsupportedMessage));
        }
        if (binding is not null)
            candidates = candidates.Where(x => x.Scope == (binding.CopyEvidence?.UnspecifiedScope == true ? "" : binding.Scope) && x.Type == binding.InstallerType &&
                (binding.Architecture.Length == 0 || x.Architecture == binding.Architecture)).ToArray();
        if (candidates.Length == 0)
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetPlatformUnsupportedMessage));

        var dispatchCandidates = binding is null ? candidates :
            metadata.DispatchRecipes(binding.Scope, binding.InstallerType, binding.Architecture);
        if (dispatchCandidates.Any(x => x.Type == "zip" && (x.NestedType is "msi" or "wix" ||
            x.NestedType.Length == 0 && binding?.InstallerType is "msi" or "wix")))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Text(
                "Un archivio può partecipare alla selezione MSI. Il runner non può vincolare il prodotto Windows Installer interno alla registrazione esistente.",
                "An archive can participate in MSI selection. The runner cannot bind the nested Windows Installer product to the existing registration."));
        if (candidates.Any(x => x.Type is "msi" or "wix") &&
            (binding?.CopyEvidence?.MsiRegistration is null || !ValidBinding(binding)))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Text(
                "Identità MSI non dimostrata: occorre una registrazione Windows Installer coerente con copia, account, versione e ambito. Se il codice prodotto cambia, UpdateCenter deve anche verificare nel pacchetto la regola che sostituisce questa copia.",
                "MSI identity is not proven: a Windows Installer registration must agree with the installation, account, version and scope. When the product code changes, UpdateCenter must also verify the rule in the MSI that replaces this installation."));

        // Only an exact, singular traditional machine recipe uses WinGet's reviewed
        // ShellExecute runas path. The user runner and its original account stay unchanged.
        if (binding is not null && SupportsNativeElevation(metadata, binding, candidates))
            return new(WinGetRequirementState.NativeInstallerElevation, true,
                LocalizationService.Translate(LocalizationService.WinGetNativeElevationMessage));

        // Without an exact binding, every viable candidate can contribute effects.
        // An exact binding excludes only recipes WinGet's filters cannot select.
        if (dispatchCandidates.Any(x => x.HasDependencies) &&
            (binding is not { ElevationRequirement: "" } || !WinGetDependencyPolicy.Matches(metadata, binding)))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Text(
                "Le dipendenze della ricetta WinGet non sono verificabili come già presenti.",
                "The WinGet recipe's dependencies could not be verified as already installed."));

        // Mixed unbound recipes do not prove which elevation requirement applies.
        if (binding is null && candidates.Any(RequiresUnsupportedElevation) && candidates.Any(x => !RequiresUnsupportedElevation(x)))
            return new(WinGetRequirementState.Unknown, false,
                LocalizationService.Translate(LocalizationService.WinGetSelectionUnknownMessage));

        // Explicit service capabilities remain adverse evidence even if another
        // field is missing or contradictory. A blank/type override cannot erase it.
        if (candidates.Any(x => x.Elevation.Equals("elevationRequired", StringComparison.OrdinalIgnoreCase) ||
            x.RestrictedCapabilities.Any(c => c is "packagedServices" or "localSystemServices")))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetElevationUnsupportedMessage));

        if (isAdministrator && candidates.Any(x => x.Elevation.Equals("elevationProhibited", StringComparison.OrdinalIgnoreCase)))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Translate(LocalizationService.WinGetElevationProhibitedMessage));

        if (binding is null && candidates.Any(x => x.Type is "msix" or "appx"))
            return new(WinGetRequirementState.ManualRequired, false, LocalizationService.Text(
                "Il pacchetto offre una variante MSIX/AppX. Impossibile confermare un aggiornamento compatibile della stessa famiglia per l'utente.",
                "The package offers an MSIX/AppX variant. A compatible upgrade of the same package family for this user could not be confirmed."));

        // Absence of a declaration is not evidence that no privilege, package
        // service, dependency or installer-specific condition will be required.
        var incomplete = candidates.Any(x => !KnownArchitecture(x.Architecture) ||
            x.Type is not ("exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix") ||
            x.Scope is not ("user" or "machine") || x.Scope != installedScope ||
            x.Elevation is not ("elevationProhibited" or "elevatesSelf") ||
            (x.MinimumOSVersion.Length > 0 && !TryWindowsVersion(x.MinimumOSVersion, out _))) ||
            candidates.Select(x => x.Type).Distinct(StringComparer.Ordinal).Count() != 1;
        if (incomplete)
            return new(WinGetRequirementState.Unknown, true, LocalizationService.Translate(LocalizationService.WinGetRequirementsUnknownMessage));

        if (candidates.Any(x => x.Elevation == "elevatesSelf"))
            return new(WinGetRequirementState.InstallerSelfElevation, true, LocalizationService.Translate(LocalizationService.WinGetSelfElevationMessage));
        return new(WinGetRequirementState.Supported, true, LocalizationService.Translate(LocalizationService.WinGetRequirementsSupportedMessage));
    }

    private static bool RequiresUnsupportedElevation(WinGetInstallerVariant variant) =>
        variant.Elevation == "elevationRequired" || variant.RestrictedCapabilities.Any(c => c is "packagedServices" or "localSystemServices");

    private static string BoundElevation(WinGetInstallerMetadata metadata, string scope, string type, string architecture)
    {
        var recipes = metadata.Installers.Where(x => x.Scope == scope && x.Type == type &&
            (architecture.Length == 0 || x.Architecture == architecture)).ToArray();
        return recipes.Length == 1 ? recipes[0].Elevation : "";
    }

    private static bool SupportsNativeElevation(WinGetInstallerMetadata metadata, WinGetScopeBinding binding,
        IReadOnlyList<WinGetInstallerVariant> candidates)
    {
        if (!ValidBinding(binding) || binding.Scope != "machine" || binding.Architecture.Length == 0 ||
            binding.ElevationRequirement != "elevationRequired" ||
            binding.InstallerType is not ("exe" or "inno" or "nullsoft" or "burn")) return false;
        // Count before OS filtering too: omitted selection criteria cannot choose another recipe.
        var recipes = metadata.DispatchRecipes(binding.Scope, binding.InstallerType, binding.Architecture);
        if (recipes.Length != 1 || candidates.Count != 1 || recipes[0] != candidates[0]) return false;
        var recipe = recipes[0];
        return (!recipe.HasDependencies || WinGetDependencyPolicy.Matches(metadata, binding)) &&
            recipe.Elevation == "elevationRequired" && recipe.RestrictedCapabilities.Count == 0 &&
            recipe.NestedType.Length == 0 && recipe.ProductCode.Length > 0 &&
            (binding.VersionedNsis is { } nsis
                ? recipe.ProductCode == nsis.Product + " " + nsis.TargetVersion && recipe.DisplayVersion == nsis.TargetDisplayVersion &&
                  metadata.Version == nsis.TargetVersion && recipe.Behavior == "uninstallPrevious"
                : recipe.ProductCode.Equals(binding.LocalId.Split('\\', 4).Last(), StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(recipe.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            Regex.IsMatch(recipe.Hash, "^[A-Fa-f0-9]{64}$");
    }

    private static bool KnownArchitecture(string value) => value is "x64" or "x86" or "arm64" or "arm" or "neutral";
    private static IEnumerable<WinGetInstallerVariant> PlatformCandidates(WinGetInstallerMetadata metadata,
        string architecture, Version? windowsVersion)
    {
        var os = windowsVersion ?? Environment.OSVersion.Version;
        return metadata.Installers.Where(x =>
            (!KnownArchitecture(x.Architecture) || WinGetInstallerMetadata.Compatible(x.Architecture, architecture)) &&
            !x.UnsupportedOSArchitectures.Contains(architecture, StringComparer.OrdinalIgnoreCase) &&
            (!TryWindowsVersion(x.MinimumOSVersion, out var minimum) || os >= minimum));
    }

    internal string? UnboundTechnologyRejection(InstalledIdentity installed, WinGetInstallerMetadata metadata)
    {
        var mismatch = installed.InstallerType.Length > 0 && PlatformCandidates(metadata, architecture, windowsVersion)
            .Where(x => x.Scope.Length == 0 || x.Scope == installed.Scope)
            .Any(x => !InstalledTechnologyMatches(installed.InstallerType, x.Type));
        return mismatch ? LocalizationService.Text(
            $"La copia è registrata come {installed.InstallerType}. Per questa destinazione WinGet può scegliere un installer che UpdateCenter non sa verificare sulla stessa copia.",
            $"The installation is registered as {installed.InstallerType}. WinGet could select an installer that UpdateCenter cannot verify against the same installation.") : null;
    }

    private static bool InstalledTechnologyMatches(string installed, string candidate) => installed switch
    {
        "" => true,
        "msi" or "wix" => candidate is "msi" or "wix",
        "exe" => candidate is "exe" or "inno" or "nullsoft" or "burn",
        "inno" or "nullsoft" or "burn" => installed == candidate,
        _ => false
    };

    private static bool MatchesRegisteredCategory(WinGetScopeBinding binding, string observed) =>
        InstalledTechnologyMatches(observed, binding.InstallerType) &&
        (binding.RegisteredInstallerCategory == observed ||
         binding.RegisteredInstallerCategory is null && (observed.Length == 0 || binding.ClientVersion is ReviewedClient or ReviewedClient130));
    private static bool TryWindowsVersion(string value, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4 || parts.Any(x => !ushort.TryParse(x, out _))) return false;
        var numbers = parts.Select(int.Parse).Concat(Enumerable.Repeat(0, 4 - parts.Length)).ToArray();
        version = new(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    internal Task<UpdateVerificationResult> VerifyAsync(PlanItem item, CancellationToken token = default) =>
        RunnerReadOnlyWait.RunAsync(ct => VerifyWithRetriesAsync(item, ct), token,
            TimeSpan.FromSeconds(75), "winget-verification");

    private async Task<UpdateVerificationResult> VerifyWithRetriesAsync(PlanItem item, CancellationToken token)
    {
        UpdateVerificationResult latest = Unavailable();
        var diagnostics = new List<string>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            latest = await VerifyCoreAsync(item, token).ConfigureAwait(false);
            diagnostics.Add($"Scoped attempt {attempt}/3: {latest.Status}; {latest.Message}; {latest.Diagnostics}");
            if (latest.Verified) break;
            if (attempt < 3 && waitBeforeRetry is not null)
                await waitBeforeRetry(TimeSpan.FromSeconds(attempt * 3), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        latest.Diagnostics = string.Join(Environment.NewLine, diagnostics);
        return latest;
    }

    private async Task<UpdateVerificationResult> VerifyCoreAsync(PlanItem item, CancellationToken token)
    {
        if (item.WinGetBinding is null && item.WinGetVerification is not null)
        {
            try { return await VerifyUnboundAsync(item, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return new() { Status = UpdateVerificationStatuses.Unavailable,
                    Message = LocalizationService.Text("Verifica automatica temporaneamente non disponibile.", "Automatic verification temporarily unavailable."),
                    Diagnostics = ex.ToString() };
            }
        }
        var binding = item.WinGetBinding;
        if (binding is null || !IsOfficialSource(item.Source) || !ValidBinding(binding) || readSid() != binding.AccountSid ||
            !string.IsNullOrEmpty(item.WinGetClientVersion) && item.WinGetClientVersion != binding.ClientVersion ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false))
            return Unavailable();
        if (binding.BurnChain is not null)
            return await VerifyBurnChainAsync(item, binding, token).ConfigureAwait(false);
        if (binding.UserMsi is not null)
            return await VerifyUserMsiAsync(item, binding, token).ConfigureAwait(false);
        if (binding.CompanionMsi is not null)
            return await VerifyCompanionAsync(item, binding, token).ConfigureAwait(false);
        if (binding.VersionedNsis is not null)
            return await VerifyVersionedNsisAsync(item, binding, token).ConfigureAwait(false);
        if (binding.PythonBurnTransition is not null)
            return await VerifyPythonAsync(item, token).ConfigureAwait(false);
        if (binding.MsiMajorUpgrade is not null)
            return await VerifyMsiMajorAsync(item, token).ConfigureAwait(false);
        if (binding.InstallerType == "portable")
            return await VerifyPortableAsync(item, binding, token).ConfigureAwait(false);
        if (binding.InstallerType == "msix")
            return await VerifyMsixAsync(item, token).ConfigureAwait(false);
        if (binding.CopySelection is not null && !await SiblingsUnchanged(item, binding, token).ConfigureAwait(false)) return Unavailable();
        Task<InstalledIdentity?> ReadBound() => binding.CopySelection is { } chosen
            ? ReadSelectedIdentity(item.Id, item.Source, binding.Scope, chosen.ExactName, token,
                chosen.UseLocalId ? binding.LocalId : null)
            : ReadIdentity(item.Id, item.Source, binding.Scope, token);
        var identity = await ReadBound().ConfigureAwait(false);
        if (identity is null || identity.LocalId != binding.LocalId || identity.Scope != binding.Scope ||
            !MatchesRegisteredCategory(binding, identity.InstallerType) ||
            (binding.InstalledType.Length > 0 && identity.InstallerType != binding.InstalledType) ||
            (binding.Architecture.Length > 0 && !IsArduinoBinding(binding) &&
                !(item.Id == GitId && binding.LocalId == GitLocal) && !ArchitectureMatches(binding, identity)) ||
            readSid() != binding.AccountSid) return Unavailable();
        // Some applications include the version in their DisplayName; LocalId is the
        // continuity evidence. A changed ARP key cannot be reported as this copy.
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null || Digest(manifest) != binding.ManifestSha256) return Unavailable();
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (metadata is null || metadata.Id != item.Id || metadata.Version != item.AvailableVersion) return Unavailable();
        var recipes = metadata.Installers.Where(x => x.Scope == (binding.CopyEvidence?.UnspecifiedScope == true ? "" : binding.Scope) && x.Type == binding.InstallerType &&
            (binding.Architecture.Length == 0 || x.Architecture == binding.Architecture)).ToArray();
        if (recipes.Length == 0) return Unavailable();
        var localKey = binding.LocalId.Split('\\', 4).Last();
        if (recipes.Any(x => x.MappingProductCode.Length > 0
            ? !x.MappingProductCode.Equals(localKey, StringComparison.OrdinalIgnoreCase)
            : x.HasVersionMapping && !x.ProductCode.Equals(localKey, StringComparison.OrdinalIgnoreCase))) return Unavailable();
        var displayVersions = recipes.Select(x => x.HasVersionMapping && x.DisplayVersion.Length > 0
            ? x.DisplayVersion : item.AvailableVersion).Distinct(StringComparer.Ordinal).ToArray();
        if (displayVersions.Length != 1 || readSid() != binding.AccountSid) return Unavailable();
        // WinGet can normalize its Version to PackageVersion. Never interpret
        // that field as raw DisplayVersion (Python is a concrete counterexample).
        // ARP mappings require a separate read of the exact bound registry key.
        var evidence = WinGetService.EvaluateVersionEvidence(identity.Version, item.AvailableVersion);
        var rawDisplayVersion = readDisplayVersion?.Invoke(binding.LocalId);
        var providerMatches = evidence.VersionRelation == SoftwareVersionRelation.Equal;
        var rawRelation = SoftwareVersionEvidence.Compare(rawDisplayVersion, displayVersions[0]);
        var mappedMatches = rawRelation == SoftwareVersionRelation.Equal;
        WinGetCopyEvidence? ReadCurrentCopy() => item.Id == GitId && binding.LocalId == GitLocal
            ? MachineInnoCopy(GitLocal) : ReadSelectedCopyEvidence(binding);
        var copy = binding.CopyEvidence is null ? null : ReadCurrentCopy();
        if (item.Id == GitId && binding.LocalId == GitLocal &&
            (binding.ManifestSha256 != GitManifest || !providerMatches || !mappedMatches ||
             identity.Version != "2.56.1.2" || !GitCopyMatches(identity, copy) ||
             copy?.ExecutableSha256 == binding.CopyEvidence?.ExecutableSha256)) return Unavailable();
        if (IsArduinoBinding(binding) && (item.Id != ArduinoId || !providerMatches || !mappedMatches ||
            !ArduinoCopyMatches(identity, copy))) return Unavailable();
        if (!CursorVerificationMatches(item, binding, identity, copy, providerMatches, mappedMatches)) return Unavailable();
        if (!CrystalVerificationMatches(item, binding, identity, copy, providerMatches, mappedMatches)) return Unavailable();
        if (binding.InstalledType.Length > 0 && (copy is null || !WinGetCopyEvidenceReader.Valid(copy) ||
            copy.MsiRegistration is not null || copy.DisplayVersion != rawDisplayVersion)) return Unavailable();
        if (binding.CopyEvidence?.MsiRegistration is { } approvedMsi &&
            (copy?.MsiRegistration is not { } currentMsi || !WinGetCopyEvidenceReader.Valid(copy) ||
             binding.CopySelection?.TargetMsiPackageCode is { } targetCode && !MsiPackageFacts.SameCode(targetCode, currentMsi.PackageCode) ||
             !MsiRegistrationReader.Matches(currentMsi, binding.LocalId, rawDisplayVersion ?? "", binding.AccountSid) ||
             currentMsi.Context != approvedMsi.Context || currentMsi.UserSid != approvedMsi.UserSid ||
             currentMsi.Language != approvedMsi.Language)) return Unavailable();
        var sameExecutable = binding.CopyEvidence is { } before && copy is not null && WinGetCopyEvidenceReader.Valid(copy) &&
            WinGetCopyEvidenceReader.SameExecutable(before, copy) && copy.DisplayVersion == rawDisplayVersion;
        // A matching ARP version cannot replace the executable identity approved
        // for this copy. Bytes and ProductVersion may legitimately change.
        if (binding.CopyEvidence is { MsiRegistration: null, ExecutablePath.Length: > 0 } &&
            (!sameExecutable || copy?.MsiRegistration is not null))
        {
            var unavailable = Unavailable();
            unavailable.Diagnostics = "Approved executable identity not confirmed on the bound ARP registration.";
            return unavailable;
        }
        var executableMatches = sameExecutable && copy is not null &&
            recipes.All(x => x.DisplayVersion.Length == 0 && x.ProductCode.Equals(localKey, StringComparison.OrdinalIgnoreCase)) &&
            SoftwareVersionEvidence.Compare(copy.ProductVersion, item.AvailableVersion) == SoftwareVersionRelation.Equal;
        evidence.VersionRelation = rawRelation;
        evidence.Verified = mappedMatches || executableMatches;
        if (executableMatches) evidence.VersionRelation = SoftwareVersionRelation.Equal;
        evidence.IsDefinitive = evidence.Verified;
        evidence.Status = evidence.Verified ? UpdateVerificationStatuses.Verified : UpdateVerificationStatuses.Unavailable;
        evidence.Message = evidence.Verified
            ? LocalizationService.Text("Target verificato sulla stessa copia WinGet.", "Target verified on the same WinGet installation.")
            : LocalizationService.Text(
                "Verifica inconcludente: le versioni della stessa copia non confermano il target nel rispettivo dominio.",
                "Verification is inconclusive: the same installation's versions do not confirm the target in their respective domains.");
        evidence.Diagnostics += $"; rawDisplayVersion={rawDisplayVersion ?? "unavailable"}; mappedTarget={displayVersions[0]}; " +
            $"providerMatches={providerMatches}; mappedMatches={mappedMatches}; executableMatches={executableMatches}; " +
            $"PE={copy?.ExecutablePath}; PEProductVersion={copy?.ProductVersion}; LocalId={identity.LocalId}";
        if (binding.CopyEvidence is not null && (copy != ReadCurrentCopy() ||
            (binding.CopySelection is not null ? !await SiblingsUnchanged(item, binding, token).ConfigureAwait(false) :
                await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity))) return Unavailable();
        if (!ExeLocationMatches(binding, rawDisplayVersion) || await ReadBound().ConfigureAwait(false) != identity ||
            readSid() != binding.AccountSid || !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false)) return Unavailable();
        if (RequiresReviewedArguments(item))
        {
            if (binding.CopySelection is { } selection &&
                (await ReadUnchangedInventoryAsync(item, binding, token).ConfigureAwait(false) is not { } inventory ||
                 !SiblingsMatch(inventory, identity, selection))) return Unavailable();
            if (copy != ReadCurrentCopy() || readSid() != binding.AccountSid) return Unavailable();
        }

        return evidence;
    }

    internal (string Type, WinGetUpgradeSafety Safety)? Select(string manifest, string id, string version,
        string scope, string installedArchitecture, string localId, bool unspecifiedScope = false) =>
        SelectParsed(WinGetInstallerMetadata.Parse(manifest), id, version, scope, installedArchitecture, localId, unspecifiedScope);

    private (string Type, WinGetUpgradeSafety Safety)? SelectParsed(WinGetInstallerMetadata? parsed, string id, string version,
        string scope, string installedArchitecture, string localId, bool unspecifiedScope)
    {
        if (parsed is null || parsed.Id != id || parsed.Version != version ||
            (unspecifiedScope ? parsed.Installers.Any(x => x.Scope.Length != 0) : parsed.Installers.Any(x => x.Scope is not ("user" or "machine")))) return null;
        var applicable = parsed.Installers.Where(x => x.Scope == (unspecifiedScope ? "" : scope) &&
            (installedArchitecture.Length > 0 ? x.Architecture == installedArchitecture :
                WinGetInstallerMetadata.Compatible(x.Architecture, architecture))).ToArray();
        if (applicable.Length == 0 || applicable.Select(x => x.Type).Distinct(StringComparer.Ordinal).Count() != 1 ||
            applicable.Any(x => x.Type is not ("exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix") ||
                !Uri.TryCreate(x.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !Regex.IsMatch(x.Hash, "^[A-Fa-f0-9]{64}$"))) return null;
        var key = localId.Split('\\', 4).Last();
        foreach (var candidate in applicable)
        {
            if (candidate.ProductCode.Length > 0 && !candidate.ProductCode.Equals(key, StringComparison.OrdinalIgnoreCase)) return null;
            if (unspecifiedScope && !candidate.ProductCode.Equals(key, StringComparison.OrdinalIgnoreCase)) return null;
            // Merely relabelling an identical recipe does not demonstrate a scope distinction.
            if (parsed.Installers.Any(other => other.Scope != candidate.Scope && other.Url == candidate.Url &&
                other.Hash == candidate.Hash && other.Custom == candidate.Custom)) return null;
        }
        var safety = WinGetManifestSafetyService.ClassifyUpgradeBehavior(applicable.Select(x => x.Behavior).ToArray());
        return safety == WinGetUpgradeSafety.UpgradeUnsupported ? null : (applicable[0].Type, safety);
    }

    private async Task<string?> ReadClientVersionAsync(IReadOnlyList<string> arguments, CancellationToken token)
    {
        var result = await execute(["--version"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var observed = result.StandardOutput.Trim();
        return result.Success && await WinGetClientContract.RejectionAsync(observed, arguments, execute, token).ConfigureAwait(false) is null
            ? observed : null;
    }

    internal async Task<ProcessResult?> CheckClientAsync(string? approved, CancellationToken token = default)
    {
        if (!IsSupportedClientVersion(approved)) return new(1, "", LocalizationService.Text(
            "Il piano non contiene una versione WinGet validata e congelata. Ripeti la scansione e il consenso.",
            "The plan does not contain a validated, frozen WinGet version. Scan again and renew consent."));
        var result = await execute(["--version"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.Success) return Failure();
        var observed = result.StandardOutput.Trim();
        if (observed != approved) return new(1, "", LocalizationService.Text(
            $"WinGet è cambiato da {approved} a {observed} dopo la preparazione del piano. Ripeti la scansione e il consenso.",
            $"WinGet changed from {approved} to {observed} after the plan was prepared. Scan again and renew consent."));
        return null;
    }

    private async Task<bool> ClientMatches(string approved, CancellationToken token) =>
        await CheckClientAsync(approved, token).ConfigureAwait(false) is null;

    internal async Task<bool> InstallManifestMatchesAsync(PlanItem item, CancellationToken token)
    {
        if (item.PackageOperation != PackageOperations.Install || !IsOfficialSource(item.Source) ||
            item.UnboundManifestSha256 is not { Length: 64 } approved ||
            item.WinGetBinding is not null || item.WinGetVerification is not null || item.UnboundIdentitySha256 is not null)
            return false;
        using var source = WinGetCommunitySource.Observe(execute, token);
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return manifest is not null && Digest(manifest) == approved &&
            WinGetInstallerMetadata.Parse(manifest) is { } metadata && metadata.Id == item.Id && metadata.Version == item.AvailableVersion;
    }

    // Keep an observed registration tied to consent even when no installer recipe
    // can be pinned. This is a precondition, never proof of a successful upgrade.
    internal string UnboundIdentityDigest(InstalledIdentity installed) =>
        Digest(System.Text.Json.JsonSerializer.Serialize(new { sid = readSid(), installed }));

    // The global list cannot distinguish a replacement at the same name and version.
    // Selected copies, alternatives and portable packages have dedicated launch checks.
    internal async Task<bool> SingleDispatchStillCurrentAsync(PlanItem item, CancellationToken token)
    {
        if (!IsOfficialSource(item.Source))
            return item.UnboundIdentitySha256 is { } frozen &&
                await CustomUpgradeDigestAsync(item, token).ConfigureAwait(false) == frozen;
        if (item.UnboundManifestSha256 is not null && item.UnboundIdentitySha256 is null) return false;
        if (item.WinGetVerification is { } proof)
        {
            var old = await ReadVerificationIdentity(item.Id, item.Source, proof.Scope, token).ConfigureAwait(false);
            return old is not null && old.Name == item.Name && old.Version == item.InstalledVersion &&
                old.LocalId == proof.OldLocalId && old.Scope == proof.Scope && old.Architecture == proof.Architecture &&
                old.InstallerType == "exe" && readSid() == proof.AccountSid &&
                readDisplayVersion?.Invoke(proof.OldLocalId) == proof.OldDisplayVersion &&
                (SameLocalId(proof.OldLocalId, proof.TargetLocalId) || registrationExists?.Invoke(proof.TargetLocalId) == false) &&
                BurnStateMatches(proof, completed: false);
        }
        if (item.UnboundIdentitySha256 is { } approved)
        {
            var installed = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
            return installed is not null && approved == UnboundIdentityDigest(installed);
        }
        if (item.WinGetBinding is not { } binding) return false;
        if (binding.BurnChain is not null)
        {
            using var observation = WinGetCommunitySource.Observe(execute, token);
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && await BurnStillCurrentAsync(item, binding, manifest, token).ConfigureAwait(false);
        }
        if (binding.UserMsi is not null)
        {
            using var observation = WinGetCommunitySource.Observe(execute, token);
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && await RecheckUserMsiAsync(item, binding, manifest, token).ConfigureAwait(false);
        }
        if (binding.CompanionMsi is not null)
        {
            using var observation = WinGetCommunitySource.Observe(execute, token);
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && await CompanionStillCurrentAsync(item, binding, manifest, token).ConfigureAwait(false);
        }
        if (binding.VersionedNsis is not null)
        {
            using var observation = WinGetCommunitySource.Observe(execute, token);
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && await RecheckVersionedNsisAsync(item, manifest, binding, token).ConfigureAwait(false);
        }
        if (item.Id == GitId && binding.LocalId == GitLocal)
        {
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && ValidBinding(binding) &&
                await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) == binding;
        }
        if (item.Id == GameInputId && binding.MsiMajorUpgrade is not null)
            return await GameInputDispatchMatchesAsync(item, token).ConfigureAwait(false);
        if (binding.Portable is not null || binding.IsAlternative) return true;
        if (binding.PythonBurnTransition is not null)
        {
            token.ThrowIfCancellationRequested();
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            return manifest is not null && await PreparePythonAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token)
                .ConfigureAwait(false) == binding;
        }
        var msix = binding.InstallerType == "msix";
        var identity = await ReadIdentity(item.Id, item.Source, binding.Scope, token, allowMsix: msix).ConfigureAwait(false);
        if (identity is null || identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            identity.LocalId != binding.LocalId || identity.Scope != binding.Scope || readSid() != binding.AccountSid) return false;
        if (msix) return identity.InstallerType == "msix" && identity.Architecture == binding.Architecture &&
            RegistrationFromLocalId(identity.LocalId) is { } registration && readMsixPackage?.Invoke(registration.FamilyName) == registration;
        if (IsArduinoBinding(binding))
            return item.Id == ArduinoId && ArduinoCopyMatches(identity, binding.CopyEvidence) && DispatchCopyMatches(binding);
        return MatchesRegisteredCategory(binding, identity.InstallerType) &&
            (identity.Architecture == binding.Architecture || identity.Architecture.Length == 0 &&
                binding.MsiMajorUpgrade is not null && binding.CopyEvidence?.MsiRegistration?.PackageArchitecture == binding.Architecture) &&
            DispatchCopyMatches(binding);
    }

    private async Task<InstalledIdentity?> ReadIdentity(string id, string source, string scope, CancellationToken token,
        bool requireDependencyRegistration = false, bool allowMsix = false, Action? onConflict = null)
    {
        var arguments = IdentityArguments(id, source, scope);
        var result = await execute(arguments, token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        return result.Success ? ParseIdentity(result.StandardOutput, id, requireDependencyRegistration ? source : null,
            allowMsix, onConflict, source) : null;
    }

    internal static List<string> IdentityArguments(string id, string source, string scope)
    {
        var arguments = new List<string> { "list", "--id", id, "--exact", "--source", source };
        if (scope.Length > 0) arguments.AddRange(["--scope", scope]);
        arguments.AddRange(["--details", "--disable-interactivity", "--nowarn"]);
        return arguments;
    }

    internal static InstalledIdentity? ParseIdentity(string output, string expectedId, string? dependencySource = null,
        bool allowMsix = false, Action? onConflict = null, string expectedSource = "winget")
    {
        output = Regex.Replace(output, "\\x1B(?:[@-Z\\\\-_]|\\[[0-?]*[ -/]*[@-~])", "").Replace("\r", "", StringComparison.Ordinal);
        var headers = Regex.Matches(output, @"(?m)^(\S[^\n]*) \[([^\]\n]+)\]$");
        if (headers.Count != 1 || headers[0].Groups[2].Value != expectedId)
        {
            if (headers.Count > 0) onConflict?.Invoke();
            return null;
        }
        string? Field(string names, bool optional = false)
        {
            var found = Regex.Matches(output, "(?im)^(?:" + names + @"):[ \t]*([^\n]*)$");
            return found.Count == 1 ? found[0].Groups[1].Value.Trim() : found.Count == 0 && optional ? "" : null;
        }
        // Some WinGet versions omit this field. If present it must be unique
        // and consistent even for ordinary EXE, MSI and MSIX registrations.
        var origins = Regex.Matches(output, @"(?im)^[ \t]*(?:Origin Source|Source|Origine)[ \t]*:[ \t]*([^\n]*)$");
        var origin = origins.Count == 1 ? origins[0].Groups[1].Value.Trim() : "";
        if ((origins.Count > 0 || !IsOfficialSource(expectedSource)) &&
            !string.Equals(origin, expectedSource, StringComparison.OrdinalIgnoreCase))
        {
            onConflict?.Invoke();
            return null;
        }
        var version = Field("Version|Versione");
        var local = Field("Local Identifier|Identificatore locale");
        var scope = Field("Installed Scope|Ambito installazione")?.ToLowerInvariant();
        var arch = Field("Installed Architecture|Architettura installata", true)?.ToLowerInvariant();
        if (allowMsix && dependencySource is null && local?.StartsWith(@"MSIX\", StringComparison.Ordinal) == true)
            return ParseMsixIdentity(headers[0].Groups[1].Value, version, local, Field("Installed Scope|Ambito installazione", true),
                arch, Field("Installer Type|Installer Category|Categoria programma di installazione"),
                Field("Package Family Name|Nome della famiglia di pacchetti"));
        if (string.IsNullOrWhiteSpace(version) || local is null || scope is not ("user" or "machine") ||
            arch is null || arch is not ("" or "x64" or "x86" or "arm64" or "arm" or "neutral") || !ValidLocalId(local, scope)) return null;
        var type = Field("Installer Type|Installer Category|Categoria programma di installazione", true)?.ToLowerInvariant();
        if (type is null) return null;
        string? publisher = null;
        if (dependencySource is not null)
        {
            publisher = Field("Publisher|Editore");
            if (string.IsNullOrWhiteSpace(publisher) || publisher.Length > 256 || publisher.Any(char.IsControl) ||
                !string.Equals(Field("Origin Source|Source|Origine"), dependencySource, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Field("Product Code|Codice prodotto"), local.Split('\\').Last(), StringComparison.OrdinalIgnoreCase))
                return null;
        }
        return new(headers[0].Groups[1].Value, version, local, scope, arch, type, publisher,
            type == "portable" ? origin : null);
    }

    internal bool ExeLocationMatches(WinGetScopeBinding binding, string? expectedVersion) => binding.ExeInstallLocation is null ||
        readMachineExeLocation?.Invoke(binding.LocalId) is { } observed && observed.DisplayVersion == expectedVersion &&
        WinGetPortableRegistration.Equal(binding.ExeInstallLocation, observed.Location);

    internal static bool ValidBinding(WinGetScopeBinding b) =>
        b.BurnChain is not null ? ValidBurnBinding(b) :
        b.UserMsi is not null ? ValidUserMsiBinding(b) :
        (b.CompanionMsi is null || ValidCompanionBinding(b)) &&
        (b.VersionedNsis is null || ValidVersionedNsis(b)) && ValidCommonBinding(b);

    private static bool ValidCommonBinding(WinGetScopeBinding b) => b.InstallerType == "portable" ? b.ExeInstallLocation is null && ValidPortableBinding(b) :
        b.Portable is null && ValidExeLocationBinding(b) && (!b.IsAlternative || ValidAlternativeBinding(b)) &&
        (!b.UseNullsoftScopeSwitch || IsArduinoBinding(b) || b.IsAlternative && b.InstallerType == "nullsoft" && b.Scope is "user" or "machine") &&
        ValidCopySelection(b) && (b.InstallerType == "msix"
        ? b.MsiMajorUpgrade is null && ValidMsixBinding(b)
        : b.Scope is "user" or "machine" &&
        ValidLocalId(b.LocalId, b.Scope) && ValidSid(b.AccountSid) && IsSupportedClientVersion(b.ClientVersion) &&
        Regex.IsMatch(b.ManifestSha256 ?? "", "^[A-F0-9]{64}$") &&
        b.InstallerType is "exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix" &&
        (b.RegisteredInstallerCategory is null || b.RegisteredInstallerCategory.Length > 0 &&
            InstalledTechnologyMatches(b.RegisteredInstallerCategory, b.InstallerType) &&
            (b.InstalledType == "" || b.InstalledType == b.RegisteredInstallerCategory)) &&
        (b.Architecture is "" or "x64" or "x86" or "arm64" or "arm" || b.Architecture == "neutral" && b.CopyEvidence is not null) &&
        b.Safety is "Safe" or "Unknown" or "RemovesPreviousVersion" &&
        b.ElevationRequirement is "" or "elevationRequired" or "elevatesSelf" or "elevationProhibited" &&
        (b.CopyEvidence is null || WinGetCopyEvidenceReader.Valid(b.CopyEvidence)) &&
        (b.CopyEvidence?.MsiRegistration is not { } msi || MsiRegistrationReader.Matches(msi, b.LocalId, b.CopyEvidence.DisplayVersion, b.AccountSid)) &&
        ((b.InstallerType is "msi" or "wix") == (b.CopyEvidence?.MsiRegistration is not null)) &&
        (b.InstalledType == "" || b.InstalledType == "exe" && b.InstallerType is "nullsoft" or "inno" or "exe" &&
            b.Architecture is "x64" or "x86" or "arm64" && b.Safety == "Safe" && b.PythonBurnTransition is null &&
            b.CopyEvidence is { UnspecifiedScope: false, MsiRegistration: null } && b.DependencySnapshot == "") &&
        b.DependencySnapshot is not null && (b.DependencySnapshot.Length == 0 ||
            b.Scope == "machine" && b.CopyEvidence is not null && b.PythonBurnTransition is null &&
            WinGetDependencyPolicy.ValidSnapshot(b)) &&
        (b.PythonBurnTransition is null || b.CopyEvidence is null && PythonBurnTransitionService.ValidBinding(b)) &&
        (b.MsiMajorUpgrade is null || ValidMsiMajorBinding(b)));

    private static bool ValidExeLocationBinding(WinGetScopeBinding b) =>
        b is { InstallerType: "exe", InstalledType: "exe" }
            ? b is { Scope: "machine", RegisteredInstallerCategory: "exe", IsAlternative: false, CopySelection: null } &&
                WinGetCopyEvidenceReader.ValidMachineExeLocation(b.ExeInstallLocation)
            : b.ExeInstallLocation is null;

    private static bool CertainlyLowerTarget(string target, WinGetScopeBinding binding, WinGetInstallerMetadata metadata, WinGetCopyEvidence copy)
    {
        var recipes = metadata.Installers.Where(x => x.Scope == (copy.UnspecifiedScope ? "" : binding.Scope) &&
            x.Type == binding.InstallerType && (binding.Architecture.Length == 0 || x.Architecture == binding.Architecture)).ToArray();
        var key = binding.LocalId.Split('\\', 4).Last();
        var mapped = recipes.Where(x => x.DisplayVersion.Length > 0 &&
            (x.MappingProductCode.Length > 0 ? x.MappingProductCode : x.ProductCode).Equals(key, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.DisplayVersion).Distinct(StringComparer.Ordinal).ToArray();
        if (mapped.Length == 1 && SoftwareVersionEvidence.Compare(copy.DisplayVersion, mapped[0]) == SoftwareVersionRelation.Greater) return true;
        // ProductVersion can belong to another publisher version domain. Its
        // ordering against PackageVersion must never reject an upgrade.
        return false;
    }

    internal static bool PreparedCopyIsCurrent(WinGetScopeBinding binding, string manifest, string target)
    {
        if (binding.CopyEvidence is not { } copy || !WinGetCopyEvidenceReader.Valid(copy) || Digest(manifest) != binding.ManifestSha256)
            return false;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        var recipes = metadata?.Installers.Where(x => x.Scope == (copy.UnspecifiedScope ? "" : binding.Scope) &&
            x.Type == binding.InstallerType && (binding.Architecture.Length == 0 || x.Architecture == binding.Architecture)).ToArray();
        if (recipes is null || recipes.Length == 0) return false;
        var key = binding.LocalId.Split('\\', 4).Last();
        if (recipes.Any(x => !(x.MappingProductCode.Length > 0 ? x.MappingProductCode : x.ProductCode).Equals(key, StringComparison.OrdinalIgnoreCase))) return false;
        var targets = recipes.Select(x => x.DisplayVersion.Length > 0 ? x.DisplayVersion : target).Distinct(StringComparer.Ordinal).ToArray();
        return targets.Length == 1 && SoftwareVersionEvidence.Compare(copy.DisplayVersion, targets[0]) == SoftwareVersionRelation.Equal ||
            copy.ExecutablePath.Length > 0 && recipes.All(x => x.DisplayVersion.Length == 0) &&
            SoftwareVersionEvidence.Compare(copy.ProductVersion, target) == SoftwareVersionRelation.Equal;
    }

    private async Task<WinGetScopeBinding?> PreparePythonAsync(UpdateItem item, string manifest, CancellationToken token)
    {
        var sid = readSid();
        if (!ValidSid(sid) || readPythonInventory is null) return null;
        var clientVersion = await ReadClientVersionAsync(IdentityArguments(item.Id, item.Source, "user"), token).ConfigureAwait(false);
        if (clientVersion is null || !string.IsNullOrEmpty(item.WinGetClientVersion) && item.WinGetClientVersion != clientVersion) return null;
        var state = readPythonInventory(item.Id);
        var identity = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        if (identity is null || !InstalledTechnologyMatches(identity.InstallerType, "burn") ||
            await ReadIdentity(item.Id, item.Source, "user", token).ConfigureAwait(false) != identity) return null;
        var oldManifest = await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token).ConfigureAwait(false);
        if (oldManifest is null) return null;
        var binding = PythonBurnTransitionService.Prepare(item, oldManifest, manifest, state, identity, sid,
            architecture, windowsVersion ?? Environment.OSVersion.Version, (isAdministrator ?? CurrentIsAdministrator)(), clientVersion);
        if (binding is null || readSid() != sid) return null;
        // Two independent reads must agree before a plan can bind the copy. This
        // catches registry/file/account drift while WinGet queries are in flight.
        var second = PythonBurnTransitionService.Prepare(item, oldManifest, manifest, readPythonInventory(item.Id), identity, sid,
            architecture, windowsVersion ?? Environment.OSVersion.Version, (isAdministrator ?? CurrentIsAdministrator)(), clientVersion);
        if (binding != second || readSid() != sid || !await ClientMatches(clientVersion, token).ConfigureAwait(false)) return null;
        return binding with { RegisteredInstallerCategory = identity.InstallerType.Length == 0 ? null : identity.InstallerType };
    }

    private async Task<UpdateVerificationResult> VerifyPythonAsync(PlanItem item, CancellationToken token)
    {
        if (readPythonInventory is null || item.WinGetBinding is not { } binding) return Unavailable();
        var oldManifest = await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token).ConfigureAwait(false);
        var targetManifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (oldManifest is null || targetManifest is null) return Unavailable();
        var firstEvidence = readPythonInventory(item.Id);
        var identity = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        if (identity is null || !MatchesRegisteredCategory(binding, identity.InstallerType) ||
            await ReadIdentity(item.Id, item.Source, "user", token).ConfigureAwait(false) != identity ||
            readSid() != binding.AccountSid || !PythonBurnTransitionService.Verify(item, oldManifest, targetManifest,
                firstEvidence, identity, binding.AccountSid)) return Unavailable();
        if (await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            readSid() != binding.AccountSid || !PythonBurnTransitionService.SameEvidence(firstEvidence, readPythonInventory(item.Id)) ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false))
            return Unavailable();
        return new() { Verified = true, IsDefinitive = true, Status = UpdateVerificationStatuses.Verified,
            VersionRelation = SoftwareVersionRelation.Equal,
            Message = LocalizationService.Text("Upgrade del bundle Python verificato sulla copia e sul percorso approvati.",
                "Python bundle upgrade verified on the approved installation and path."),
            Diagnostics = $"Python Burn old={binding.LocalId}; target={identity.LocalId}; " +
                $"path={binding.PythonBurnTransition!.InstallPath}; raw/PE versions and features match; old bundle absent." };
    }

    private static bool ValidSid(string? sid) => sid is not null && Regex.IsMatch(sid, @"^S-1-\d+(?:-\d+)+$");
    internal static bool ValidLocalId(string? local, string scope) => scope is "user" or "machine" && local is not null && local.Length <= 1024 &&
        !local.Any(char.IsControl) && Regex.IsMatch(local, @"^ARP\\" + (scope == "user" ? "User" : "Machine") + @"\\(?:X64|X86|Arm64|Arm)\\[^\\]+$");
    internal static string Digest(string manifest) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest)));
    internal static bool IsOfficialSource(string? source) => string.Equals(source, "winget", StringComparison.OrdinalIgnoreCase);
    private static ProcessResult Failure() => new(1, "", LocalizationService.Text(
        "Il target WinGet, l'ambito o i metadati sono cambiati/non verificabili. È necessaria una nuova scansione e un nuovo consenso.",
        "The WinGet target, scope or metadata changed or could not be verified. A new scan and consent are required."));
    private static UpdateVerificationResult Unavailable() => new() { Status = UpdateVerificationStatuses.Unavailable,
        Message = LocalizationService.Text("La stessa copia WinGet non è verificabile.", "The same WinGet installation cannot be verified.") };
    internal sealed record InstalledIdentity(string Name, string Version, string LocalId, string Scope, string Architecture,
        string InstallerType = "", string? Publisher = null, string? PortableSource = null);

    // A mixed catalog is not itself ambiguous when one exact existing EXE copy
    // maps to one traditional recipe. Never infer scope, architecture, a major MSI
    // transition or an installer switch. WinGet receives its existing type/scope
    // filters; all recipes that those filters could select must be the same one.
    private static WinGetInstallerVariant? ExactCopyRecipe(WinGetInstallerMetadata? metadata, string id,
        string installed, string target, InstalledIdentity identity, WinGetCopyEvidence? copy, bool allowLocatedExe = false)
    {
        if (metadata is null || metadata.Id != id || metadata.Version != target ||
            identity.InstallerType != "exe" || identity.Architecture is not ("x64" or "x86" or "arm64") ||
            copy is null || !WinGetCopyEvidenceReader.Valid(copy) || copy.MsiRegistration is not null || copy.UnspecifiedScope ||
            SoftwareVersionEvidence.Compare(copy.DisplayVersion, installed) != SoftwareVersionRelation.Equal ||
            SoftwareVersionEvidence.Compare(target, copy.DisplayVersion) != SoftwareVersionRelation.Greater ||
            metadata.Installers.Any(x => x.Scope is not ("user" or "machine") &&
                !(x.Scope == "" && x.Type == "zip" && x.NestedType == "portable"))) return null;
        var key = identity.LocalId.Split('\\', 4).Last();
        var exact = metadata.Installers.Where(x => x.Scope == identity.Scope && x.Architecture == identity.Architecture &&
            (x.Type is "nullsoft" or "inno" || allowLocatedExe && identity.Scope == "machine" && x.Type == "exe" &&
                x.SupportsExeLocation && !x.HasVersionMapping && x.Custom.Length == 0) && x.ProductCode.Equals(key, StringComparison.OrdinalIgnoreCase) &&
            (x.MappingProductCode.Length == 0 || x.MappingProductCode.Equals(key, StringComparison.OrdinalIgnoreCase)) &&
            (x.DisplayVersion.Length == 0 || SoftwareVersionEvidence.Compare(x.DisplayVersion, target) == SoftwareVersionRelation.Equal)).ToArray();
        if (exact.Length != 1) return null;
        var recipe = exact[0];
        if (recipe.HasDependencies || recipe.Behavior != "install" ||
            recipe.Elevation is not ("" or "elevatesSelf" or "elevationProhibited") ||
            !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !Regex.IsMatch(recipe.Hash, "^[A-Fa-f0-9]{64}$") ||
            metadata.DispatchRecipes(identity.Scope, recipe.Type, identity.Architecture) is not [var only] || only != recipe ||
            metadata.Installers.Any(x => x.Scope != recipe.Scope && x.Url == recipe.Url && x.Hash == recipe.Hash && x.Custom == recipe.Custom)) return null;
        return recipe;
    }
}

internal enum WinGetRequirementState { Supported, InstallerSelfElevation, NativeInstallerElevation, ManualRequired, Unknown }
internal sealed record WinGetRequirementAssessment(WinGetRequirementState State, bool CanContinue, string Message);
