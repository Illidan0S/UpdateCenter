using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal enum WinGetUpgradeSafety
{
    Safe,
    RemovesPreviousVersion,
    UpgradeUnsupported,
    Unknown
}

internal sealed partial class WinGetManifestSafetyService
{
    private readonly Func<string, string, CancellationToken, Task<ManifestInspection>> _inspect;
    private readonly Func<string, string, CancellationToken, Task<string?>> _alternativeManifest;
    private readonly Func<WinGetCommand, WinGetScopeGuard> _createGuard;
    private readonly Func<string, string, string> _readScope;
    private readonly string _architecture;
    private readonly Func<bool> _isAdministrator;
    private readonly ManifestSource? _sizeSource;
    internal bool DeferSizeLookup { get; init; }
    private readonly HttpClient? _releaseClient;

    internal WinGetManifestSafetyService(
        Func<string, string, CancellationToken, Task<ManifestInspection>>? inspect = null,
        Func<WinGetCommand, WinGetScopeGuard>? createGuard = null,
        Func<string, string, string>? readScope = null,
        string? architecture = null, Func<bool>? isAdministrator = null, ManifestSource? manifestSource = null,
        HttpClient? releaseClient = null)
    {
        var source = manifestSource ?? OfficialManifests;
        _inspect = inspect ?? source.InspectAsync;
        _alternativeManifest = inspect is null ? source.ReadForScanAsync :
            async (id, version, token) => (await inspect(id, version, token).ConfigureAwait(false)).Manifest;
        _createGuard = createGuard ?? (read => WinGetScopeGuard.Native(read, _alternativeManifest));
        _sizeSource = inspect is null ? source : null;
        _releaseClient = releaseClient ?? (inspect is null && manifestSource is null ? WinGetReleaseIntegrity.PublicMetadata : null);
        _readScope = readScope ?? WinGetInstalledScopeService.Detect;
        _architecture = architecture ?? GetSystemArchitecture();
        _isAdministrator = isAdministrator ?? WinGetScopeGuard.CurrentIsAdministrator;
    }
    private static readonly ManifestSource OfficialManifests = new(CreateClient(allowRedirects: false),
        () => DateTimeOffset.UtcNow, CreateClient(allowRedirects: true),
        new WinGetNativeManifestLookup(WinGetNativeManifestCache.Read, WinGetService.ExecuteAsync).ReadAsync,
        WinGetCommunitySource.IsCurrentAsync);
    private static readonly Regex UpgradeBehaviorLine = new(
        "^\\s*UpgradeBehavior\\s*:\\s*([^\\s#]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    public async Task ApplyAsync(IReadOnlyList<UpdateItem> items, CancellationToken cancellationToken, WinGetCommand execute,
        IReadOnlyList<WinGetPackageRow>? installedRows = null, Action<UpdateItem>? incompatibleTarget = null)
    {
        using var concurrency = new SemaphoreSlim(6);
        var checks = items
            .Where(x => x.Source.Equals("winget", StringComparison.OrdinalIgnoreCase))
            .Select(async item =>
            {
                await concurrency.WaitAsync(cancellationToken);
                try
                {
                    item.RemovalManifestSha256 = "";
                    item.CompanionManifestDigest = "";
                    item.InspectBurnChain = false;
                    item.WinGetBinding = null;
                    item.WinGetVerification = null;
                    item.UnboundManifestSha256 = null;
                    item.UnboundIdentitySha256 = null;
                    if (item.CanInstall && item.PackageOperation == PackageOperations.Upgrade &&
                        WinGetService.ValidateTarget(ElevatedUpdateRunner.ToPlanItem(item)) is { } invalid)
                    {
                        item.CanInstall = false;
                        item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                        item.ResultDetails = invalid.StandardError;
                        return;
                    }
                    var inspection = await _inspect(item.Id, item.AvailableVersion, cancellationToken);
                    var metadata = inspection.Manifest is null ? null : WinGetInstallerMetadata.Parse(inspection.Manifest);
                    if (inspection.DownloadSizeBytes > 0)
                    {
                        item.DownloadSizeBytes = inspection.DownloadSizeBytes;
                        item.Size = FormatBytes(inspection.DownloadSizeBytes);
                    }

                    if (item.HasCopyChoices)
                    {
                        item.CanInstall = false;
                        item.IsSelected = false;
                        item.SelectedCopy = null;
                        if (installedRows is not null)
                            await WinGetService.PrepareCopyChoicesAsync(item, installedRows, GuardFor(execute),
                                inspection.Manifest, cancellationToken).ConfigureAwait(false);
                        if (item.CopyChoices.Any(choice => choice.Eligible))
                        {
                            var choices = item.CopyChoices.ToArray();
                            for (var i = 0; i < choices.Length; i++)
                            {
                                var choice = choices[i];
                                if (choice.Eligible && choice.ObservedBinding is { } copy &&
                                    await ConflictsAsync(item.Id, choice.AvailableVersion, metadata, copy, cancellationToken).ConfigureAwait(false))
                                    choices[i] = choice with { BlockReason = IntegrityMessage, ObservedBinding = null };
                            }
                            item.CopyChoices = choices;
                            if (!choices.Any(choice => choice.Eligible)) item.ResultDetails = IntegrityMessage;
                        }
                        if (!item.CopyChoices.Any(choice => choice.Eligible) && inspection.TemporaryMessage() is { } retry)
                        {
                            item.HasUnverifiedInstallerMetadata = true;
                            item.ResultDetails = (item.ResultDetails + " " + retry).Trim();
                        }
                        return;
                    }

                    string? unboundTechnologyReason = null;
                    string? unverifiedMsiReason = null;
                    bool observedMsi = false;
                    string? observedIdentity = null;
                    if (item.CanInstall && inspection.Manifest is { } manifest)
                    {
                        var guard = GuardFor(execute);
                        try
                        {
                            WinGetScopeGuard.InstalledIdentity? observed = null;
                            if (await guard.OfferBurnChainAsync(item, metadata, cancellationToken).ConfigureAwait(false))
                            {
                                item.CanInstall = item.IsSelected = false;
                                item.InspectBurnChain = true;
                                item.CompanionManifestDigest = WinGetScopeGuard.Digest(manifest);
                                item.Status = LocalizationService.Text("Da verificare", "Check required");
                                item.ResultDetails = LocalizationService.Text(
                                    "Verifica se il pacchetto del tuo account gestisce gli stessi componenti per tutti gli utenti. Richiede il download di due pacchetti.",
                                    "Check whether your account’s bundle manages the same components for all users. Two package downloads are required.");
                                return;
                            }
                            if (await guard.OfferCompanionAsync(item, metadata, cancellationToken).ConfigureAwait(false))
                            {
                                item.CanInstall = item.IsSelected = false;
                                item.CompanionManifestDigest = WinGetScopeGuard.Digest(manifest);
                                item.Status = LocalizationService.Text("Da verificare", "Check required");
                                item.ResultDetails = LocalizationService.Text(
                                    "Verifica se l’MSI per il computer contiene l’aggiornamento dell’app MSIX installata. Richiede il download del pacchetto.",
                                    "Check whether the machine MSI contains the update for the installed MSIX app. This requires a package download.");
                                return;
                            }
                            var conflict = false;
                            string? localeMismatch = null;
                            using var msi = metadata?.Installers is [{ Type: "msi" or "wix" }]
                                ? new MsiInspectionObservation() : null;
                            var binding = await guard.PrepareAsync(item, manifest, cancellationToken,
                                identity => observed = identity, () => conflict = true, reason => localeMismatch = reason);
                            // Contradictory details are not merely missing scope data.
                            // Do not turn them into an unbound or alternative offer.
                            if (conflict)
                            {
                                item.CanInstall = false;
                                item.IsSelected = false;
                                item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                                item.ResultDetails = LocalizationService.Text(
                                    "I dettagli WinGet non confermano un solo pacchetto della sorgente richiesta. Ripeti la scansione.",
                                    "WinGet details do not confirm a unique package from the requested source. Scan again.");
                                return;
                            }
                            if (localeMismatch is not null)
                            {
                                item.CanInstall = false;
                                item.IsSelected = false;
                                item.Status = LocalizationService.Text("Lingua non disponibile", "Language unavailable");
                                item.ResultDetails = localeMismatch;
                                incompatibleTarget?.Invoke(item);
                                return;
                            }
                            if (binding is null && item.Id == "Git.Git" && observed?.LocalId == @"ARP\Machine\X64\Git_is1")
                            {
                                item.CanInstall = item.IsSelected = false;
                                item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                                item.ResultDetails = LocalizationService.Text(
                                    "Non è stato possibile confermare la copia di Git per il computer, la versione dell’installer o i privilegi per la richiesta UAC.",
                                    "The machine installation of Git, the installer version or the privileges required for the UAC prompt could not be confirmed.");
                                return;
                            }
                            if (binding is null && WinGetScopeGuard.IsArduinoUser(item.Id, observed))
                            {
                                item.CanInstall = false;
                                item.IsSelected = false;
                                item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                                item.ResultDetails = LocalizationService.Text(
                                    "Impossibile confermare il programma di installazione x64 di Arduino IDE per la copia dell’utente corrente.",
                                    "The Arduino IDE x64 installer could not be confirmed for the current user's installation.");
                                return;
                            }
                            if (binding is null && observed is not null && metadata is not null)
                            {
                                observedIdentity = guard.UnboundIdentityDigest(observed);
                                unboundTechnologyReason = guard.UnboundTechnologyRejection(observed, metadata);
                                observedMsi = observed.InstallerType is "msi" or "wix";
                                if (metadata.Id == item.Id && metadata.Version == item.AvailableVersion)
                                    unverifiedMsiReason = msi?.Explain(observed, metadata.Installers[0]);
                            }
                            if (binding is null)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                // Only an EXE/Burn target with an ARP GUID can produce this proof.
                                // Never filter the candidate set used for scope/architecture uniqueness.
                                if (metadata?.Installers.Any(x => x.Type is "exe" or "burn" &&
                                    Guid.TryParse(x.MappingProductCode.Length > 0 ? x.MappingProductCode : x.ProductCode, out _)) == true)
                                    item.WinGetVerification = await guard.PrepareVerificationAsync(item, manifest, cancellationToken);
                            }
                            if (binding is not null)
                            {
                                ApplyBoundRequirements(item, metadata, binding);
                                if (WinGetScopeGuard.PreparedCopyIsCurrent(binding, manifest, item.AvailableVersion))
                                {
                                    item.CanInstall = false;
                                    item.IsSelected = false;
                                    item.Status = LocalizationService.Text("Già aggiornato", "Already up to date");
                                    item.ResultDetails = LocalizationService.Text(
                                        "Il target è già verificato sulla stessa copia locale. Nessun installer necessario.",
                                        "The target is already verified on the same local installation. No installer is needed.");
                                }
                                else if (!item.CanInstall || await RejectConflictAsync(item, metadata, cancellationToken).ConfigureAwait(false))
                                    incompatibleTarget?.Invoke(item);
                                await ApplySizeAsync(item, metadata, cancellationToken).ConfigureAwait(false);
                                return;
                            }
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
                        { LogService.Write("Identità WinGet non verificabile; recupero scope escluso.", ex); }
                    }
                    ApplySafetyClassification(item, inspection.Safety);
                    var installedScope = _readScope(item.Name, item.InstalledVersion);
                    ApplyScopeCompatibility(item, installedScope, inspection.Scope);
                    if (item.CanInstall && inspection.TemporaryMessage() is { } retryMessage)
                    {
                        item.CanInstall = false;
                        item.IsSelected = false;
                        item.HasUnverifiedInstallerMetadata = true;
                        item.Status = LocalizationService.Text("Verifica da ripetere", "Check again");
                        item.ResultDetails = retryMessage;
                        return;
                    }
                    var requirements = WinGetScopeGuard.AssessRequirements(
                        metadata, item.Id, item.AvailableVersion, _architecture, installedScope,
                        isAdministrator: _isAdministrator());
                    ApplyInstallationRequirements(item, unverifiedMsiReason is not null &&
                        requirements is { State: WinGetRequirementState.ManualRequired, CanContinue: false }
                        ? requirements with { Message = unverifiedMsiReason } : requirements);
                    if (item.CanInstall && item.PackageOperation == PackageOperations.Upgrade &&
                        inspection.Safety == WinGetUpgradeSafety.RemovesPreviousVersion)
                    {
                        if (item.WinGetVerification is { RemovalUpgradeCode: not null } proof &&
                            inspection.Manifest is { } removalManifest && metadata?.Id == item.Id &&
                            metadata.Version == item.AvailableVersion && proof.ManifestSha256 == WinGetScopeGuard.Digest(removalManifest))
                            item.RemovalManifestSha256 = proof.ManifestSha256;
                        else
                        {
                            item.CanInstall = false;
                            item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                            item.ResultDetails = metadata?.Id == item.Id && metadata.Version == item.AvailableVersion &&
                                metadata.Installers is [{ Type: "zip", NestedType: "exe", Behavior: "uninstallPrevious" }]
                                ? observedMsi ? LocalizationService.Text(
                                    "Il pacchetto richiede la rimozione dell’MSI prima di avviare un EXE dall’archivio ZIP. Non è possibile verificare che sostituirà la stessa copia.",
                                    "The package requires removing the MSI before running an EXE from the ZIP archive. The EXE cannot be verified to replace this same installation.")
                                    : LocalizationService.Text(
                                        "Il pacchetto richiede di rimuovere la copia installata prima di avviare un EXE dall’archivio ZIP. Non è possibile verificare la sostituzione.",
                                        "The installed copy must be removed before running an EXE from the ZIP archive. The replacement could not be verified.")
                                : metadata?.Installers.All(x => x.Type == "burn") == true ? LocalizationService.Text(
                                "L'aggiornamento richiede la rimozione della versione installata. La famiglia Burn comune alla copia locale e al pacchetto di destinazione non è stata verificata.",
                                "The update requires removing the installed version. A common Burn family for the local installation and target package could not be verified.")
                                : LocalizationService.Text("Il pacchetto richiede la rimozione preventiva. Non è possibile verificare che l’installer sostituirà la stessa copia.",
                                    "The package requires prior removal. The installer cannot be verified to replace this same installation.");
                        }
                    }
                    if (item.CanInstall && unboundTechnologyReason is not null)
                    {
                        item.CanInstall = false;
                        item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                        item.ResultDetails = unboundTechnologyReason;
                    }
                    if (item.CanInstall && item.WinGetBinding is null &&
                        item.WinGetVerification is null && inspection.Manifest is { } unboundManifest)
                    {
                        item.UnboundManifestSha256 = WinGetScopeGuard.Digest(unboundManifest);
                        item.UnboundIdentitySha256 = observedIdentity;
                    }
                    if (item.CanInstall) await RejectConflictAsync(item, metadata, cancellationToken).ConfigureAwait(false);
                    if (!item.CanInstall && metadata?.Id == item.Id && metadata.Version == item.AvailableVersion)
                        incompatibleTarget?.Invoke(item);
                    await ApplySizeAsync(item, metadata, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    concurrency.Release();
                }
            });
        await Task.WhenAll(checks);
    }

    internal Task<string?> ReadInstalledManifestAsync(UpdateItem item, CancellationToken token) =>
        WinGetCommunitySource.ReadHistoricalAsync(_alternativeManifest, item.Id, item.InstalledVersion, token);

    internal Task<string?> ReadVersionManifestAsync(string id, string version, CancellationToken token) =>
        _alternativeManifest(id, version, token);

    internal WinGetScopeGuard GuardFor(WinGetCommand read) => _createGuard(read);

    internal async Task<bool> PrepareAlternativeAsync(UpdateItem item, string installedManifest, WinGetCommand execute, CancellationToken token)
    {
        var manifest = await ReadVersionManifestAsync(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null) return false;
        var guard = GuardFor(execute);
        var binding = await guard.PrepareAlternativeAsync(item, manifest, token, installedManifest).ConfigureAwait(false);
        if (binding is null) return false;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        ApplyBoundRequirements(item, metadata, binding);
        return item.CanInstall && !WinGetScopeGuard.PreparedCopyIsCurrent(binding, manifest, item.AvailableVersion) &&
            !await RejectConflictAsync(item, metadata, token).ConfigureAwait(false);
    }

    internal void ApplyBoundRequirements(UpdateItem item, WinGetInstallerMetadata? metadata, WinGetScopeBinding binding)
    {
        item.WinGetBinding = binding;
        if (binding.MsiMajorUpgrade is not null || binding.VersionedNsis is not null || binding.UserMsi is not null || binding.BurnChain is not null)
            item.RemovalManifestSha256 = binding.ManifestSha256;
        ApplySafetyClassification(item, Enum.Parse<WinGetUpgradeSafety>(binding.Safety));
        ApplyInstallationRequirements(item, WinGetScopeGuard.AssessRequirements(metadata, item.Id,
            item.AvailableVersion, _architecture, binding.Scope, binding, isAdministrator: _isAdministrator()));
    }

    internal static void ApplySafetyClassification(UpdateItem item, WinGetUpgradeSafety safety)
    {
        if (!item.CanInstall) return;
        switch (safety)
        {
            case WinGetUpgradeSafety.Safe:
                return;
            case WinGetUpgradeSafety.RemovesPreviousVersion:
                item.RequiresRiskConfirmation = true;
                item.IsSelected = false;
                item.Status = LocalizationService.Text("Conferma richiesta", "Confirmation required");
                item.ResultDetails = item.WinGetBinding?.BurnChain is not null ? WinGetScopeGuard.BurnNotice :
                    item.WinGetBinding?.UserMsi is not null ? WinGetScopeGuard.UserMsiNotice :
                    item.WinGetBinding?.CompanionMsi is { } pair ? WinGetScopeGuard.CompanionNotice(pair.Service) :
                    item.WinGetBinding?.VersionedNsis is not null
                    ? VersionedNsisRegistration.RemovalNotice : LocalizationService.Translate(LocalizationService.InstallerRemovalRiskMessage);
                return;
            case WinGetUpgradeSafety.UpgradeUnsupported:
                item.IsSelected = false;
                item.CanInstall = false;
                item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                item.ResultDetails = LocalizationService.Text(
                    "Il manifest ufficiale non consente l'aggiornamento diretto di questo pacchetto. Usa la fonte ufficiale del programma.",
                    "The official manifest does not allow a direct upgrade of this package. Use the program's official source.");
                return;
            default:
                item.HasUnverifiedInstallerMetadata = true;
                item.IsSelected = false;
                item.ResultDetails = LocalizationService.Translate(LocalizationService.InstallerBehaviorUnknownMessage);
                return;
        }
    }

    internal static void ApplyInstallationRequirements(UpdateItem item, WinGetRequirementAssessment requirements)
    {
        // A requirements summary must never overwrite a stronger B2/risk rejection.
        if (!item.CanInstall) return;
        item.Diagnostics = string.Join(Environment.NewLine, new[] { item.Diagnostics,
            $"WinGet requirements: state={requirements.State}; canContinue={requirements.CanContinue}; " +
            $"id={item.Id}; version={item.AvailableVersion}; source={item.Source}; " +
            $"installerConstraint={item.WinGetBinding?.InstallerType ?? "unbound"}; " +
            $"scopeConstraint={item.WinGetBinding?.Scope ?? "unbound"}." }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var requirementsMessage = item.RequiresRiskConfirmation && requirements is { State: WinGetRequirementState.Unknown, CanContinue: true }
            ? LocalizationService.Translate(LocalizationService.WinGetUnconfirmedRiskRequirementsMessage)
            : requirements.Message;
        item.ResultDetails = string.Join(" ", new[] { item.ResultDetails, requirementsMessage }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        if (requirements.State == WinGetRequirementState.Unknown)
        {
            item.HasUnverifiedInstallerMetadata = true;
            item.IsSelected = false;
        }
        if (!requirements.CanContinue)
        {
            item.CanInstall = false;
            item.IsSelected = false;
            item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
        }
    }

    internal static Task<string?> ReadManifestAsync(string id, string version, CancellationToken token) =>
        OfficialManifests.ReadCurrentAsync(id, version, token);

    // Only post-install verification of an existing raw receipt may request this representation.
    internal static Task<string?> ReadCurrentRawAsync(string id, string version, CancellationToken token) =>
        OfficialManifests.ReadCurrentRawAsync(id, version, token);

    internal static string ParseInstallerScope(string manifest) => InstallerScope(WinGetInstallerMetadata.Parse(manifest));

    private static string InstallerScope(WinGetInstallerMetadata? parsed)
    {
        // Resolve common values with installer overrides before summarizing.
        // This still does not select an installer or authorize another scope.
        if (parsed is null) return "ambiguous";
        var scopes = parsed.Installers.Select(x => x.Scope).Distinct(StringComparer.Ordinal).ToArray();
        return scopes.Length == 1 && scopes[0] is "" or "user" or "machine" ? scopes[0] : "ambiguous";
    }

    internal static void ApplyScopeCompatibility(UpdateItem item, string installedScope, string availableScope)
    {
        // Keep the substantive rejection (for example UpgradeBehavior: deny).
        // An additional scope summary must never replace it with a promise of recovery.
        if (!item.CanInstall) return;
        if (installedScope == "ambiguous")
        {
            item.CanInstall = false;
            item.IsSelected = false;
            item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
            item.ResultDetails = LocalizationService.Text(
                "Installazione non univoca: sono presenti più copie con lo stesso nome nel registro. " +
                "Nome e versione non identificano quale copia verrà aggiornata. È necessaria una verifica manuale.",
                "Installation is ambiguous: multiple copies with the same name are present in the registry. " +
                "Name and version do not identify which copy will be upgraded. Manual verification is required.");
            return;
        }
        if (availableScope == "ambiguous")
        {
            item.CanInstall = false;
            item.IsSelected = false;
            item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
            item.ResultDetails = LocalizationService.Text(
                "Ambito non confermato: il manifest dichiara ambiti diversi o non riconosciuti. " +
                "La presenza di una variante compatibile non garantisce che venga utilizzata. " +
                "L'aggiornamento automatico resta bloccato finché non è possibile vincolare e verificare lo stesso ambito nell'esecuzione.",
                "Scope not confirmed: the manifest declares different or unrecognized scopes. " +
                "The presence of a compatible variant does not guarantee it will be used. " +
                "Automatic updating remains blocked until the same scope can be bound and verified during execution.");
            return;
        }
        if (string.IsNullOrWhiteSpace(installedScope) || string.IsNullOrWhiteSpace(availableScope) ||
            installedScope.Equals(availableScope, StringComparison.OrdinalIgnoreCase)) return;

        item.CanInstall = false;
        item.IsSelected = false;
        item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
        item.ResultDetails = LocalizationService.Text(
            $"Ambito non confermato: la copia rilevata è {ScopeLabel(installedScope)}, " +
            $"mentre una voce dei metadati riporta {ScopeLabel(availableScope)}. Il manifest può contenere più installer. " +
            "L'aggiornamento automatico resta bloccato: occorre verificare un installer della versione esatta per lo stesso ambito.",
            $"Scope not confirmed: the detected installation is {installedScope}, while one metadata entry declares " +
            $"{availableScope}. The manifest may contain multiple installers. Automatic updating remains blocked: " +
            "an installer for the exact version and the same scope must be verified.");
    }

    private static string ScopeLabel(string scope) => scope.Equals("machine", StringComparison.OrdinalIgnoreCase)
        ? "per l'intero computer"
        : scope.Equals("user", StringComparison.OrdinalIgnoreCase) ? "per il singolo utente" : scope;

    private static string IntegrityMessage => LocalizationService.Text(
        "Il valore SHA-256 del file pubblicato non coincide con il catalogo WinGet. Aggiornamento bloccato. Ripeti la scansione dopo la correzione.",
        "The published file’s SHA-256 does not match the WinGet catalog. Update blocked. Scan again after the correction.");

    internal async Task<bool> RejectConflictAsync(UpdateItem item, WinGetInstallerMetadata? metadata, CancellationToken token)
    {
        if (item.PackageOperation != PackageOperations.Upgrade || !WinGetScopeGuard.IsOfficialSource(item.Source) ||
            !await ConflictsAsync(item.Id, item.AvailableVersion, metadata, item.WinGetBinding, token).ConfigureAwait(false))
            return false;
        item.CanInstall = false;
        item.IsSelected = false;
        item.Status = LocalizationService.Text("Integrità da verificare", "Integrity check required");
        item.ResultDetails = IntegrityMessage;
        return true;
    }

    private Task<bool> ConflictsAsync(string id, string version, WinGetInstallerMetadata? metadata, WinGetScopeBinding? binding,
        CancellationToken token) =>
        SinglePayload(id, version, metadata, binding) is { } payload
            ? WinGetReleaseIntegrity.ConflictsAsync(_releaseClient, id, version, payload.Url, payload.Hash, token)
            : Task.FromResult(false);

    private (string Url, string Hash)? SinglePayload(string id, string version, WinGetInstallerMetadata? metadata,
        WinGetScopeBinding? binding)
    {
        if (metadata?.Id != id || metadata.Version != version) return null;
        var variants = binding is not null
            ? metadata.DispatchRecipes(binding.UserMsi is null ? binding.Scope : "machine", binding.InstallerType, binding.Architecture)
            : metadata.Installers.Where(x => WinGetInstallerMetadata.Compatible(x.Architecture, _architecture));
        var payloads = variants.Select(x => (x.Url, x.Hash)).Distinct().Take(2).ToArray();
        return payloads is [var payload] && payload.Hash.Length == 64 && payload.Hash.All(char.IsAsciiHexDigit) ? payload : null;
    }

    private async Task ApplySizeAsync(UpdateItem item, WinGetInstallerMetadata? metadata, CancellationToken token)
    {
        if (_sizeSource is null || !item.CanInstall || item.DownloadSizeBytes > 0 ||
            SinglePayload(item.Id, item.AvailableVersion, metadata, item.WinGetBinding) is not { } payload ||
            !Uri.TryCreate(payload.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        if (DeferSizeLookup)
        {
            DeferredDownloadSize.Register(item, ct => _sizeSource.ReadSizeAsync(uri, payload.Hash, ct));
            return;
        }
        if (await _sizeSource.ReadSizeAsync(uri, payload.Hash, token).ConfigureAwait(false) is > 0 and var bytes)
        {
            item.DownloadSizeBytes = bytes;
            item.Size = FormatBytes(bytes);
        }
    }

    internal static async Task<long> ReadDownloadSizeAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, uri);
            using var headResponse = await client.SendAsync(
                head, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Optional scan metadata must never request an installer payload.
            // A failed HEAD may describe an error page, not the installer.
            return headResponse.IsSuccessStatusCode
                ? Math.Max(headResponse.Content.Headers.ContentLength ?? 0, 0)
                : 0;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return 0; }
        catch (HttpRequestException) { return 0; }
    }

    internal static WinGetUpgradeSafety ParseUpgradeSafety(string manifest, string? systemArchitecture = null) =>
        UpgradeSafety(manifest, WinGetInstallerMetadata.Parse(manifest), systemArchitecture);

    private static WinGetUpgradeSafety UpgradeSafety(string manifest, WinGetInstallerMetadata? parsed, string? systemArchitecture)
    {
        if (parsed is not null)
        {
            var arch = NormalizeArchitecture(systemArchitecture ?? GetSystemArchitecture());
            return ClassifyUpgradeBehavior(parsed.Installers.Where(x => WinGetInstallerMetadata.Compatible(x.Architecture, arch))
                .Select(x => x.Behavior).ToArray());
        }
        // Unsupported YAML cannot certify safety. Explicit adverse declarations
        // still remain conservative evidence; never turn them into a safe fallback.
        var adverse = ClassifyUpgradeBehavior(ReadUpgradeBehaviorValues(manifest));
        return adverse is WinGetUpgradeSafety.UpgradeUnsupported or WinGetUpgradeSafety.RemovesPreviousVersion
            ? adverse : WinGetUpgradeSafety.Unknown;
    }

    private static List<string> ReadUpgradeBehaviorValues(string manifestSection) =>
        UpgradeBehaviorLine.Matches(manifestSection)
            .Select(x => x.Groups[1].Value.Trim())
            .ToList();

    internal static WinGetUpgradeSafety ClassifyUpgradeBehavior(IReadOnlyCollection<string> values)
    {
        if (values.Any(x => x.Equals("deny", StringComparison.OrdinalIgnoreCase)))
            return WinGetUpgradeSafety.UpgradeUnsupported;
        if (values.Any(x => x.Equals("uninstallPrevious", StringComparison.OrdinalIgnoreCase)))
            return WinGetUpgradeSafety.RemovesPreviousVersion;
        if (values.Count > 0 && values.All(x => x.Equals("install", StringComparison.OrdinalIgnoreCase)))
            return WinGetUpgradeSafety.Safe;
        return WinGetUpgradeSafety.Unknown;
    }

    private static string GetSystemArchitecture() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        Architecture.X86 => "x86",
        _ => "x64"
    };

    private static string NormalizeArchitecture(string value) => value.Trim().ToLowerInvariant();

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    internal static IReadOnlyList<Uri> BuildManifestUris(string packageId, string version)
    {
        var idSegments = packageId.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);
        var packagePath = string.Join('/', idSegments);
        var first = char.ToLowerInvariant(packageId[0]);
        var escapedVersion = Uri.EscapeDataString(version);
        var root = $"https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/{first}/{packagePath}/{escapedVersion}";
        var escapedId = Uri.EscapeDataString(packageId);
        return
        [
            new Uri($"{root}/{escapedId}.installer.yaml"),
            new Uri($"{root}/{escapedId}.yaml")
        ];
    }

    private static HttpClient CreateClient(bool allowRedirects)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = allowRedirects })
            { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UpdateCenter/2.0.0");
        return client;
    }

    internal sealed record ManifestInspection(WinGetUpgradeSafety Safety, long DownloadSizeBytes, string Scope, string? Manifest,
        DateTimeOffset? RetryAt = null, bool TemporaryFailure = false, bool SourceUnverified = false)
    {
        internal string? TemporaryMessage()
        {
            if (RetryAt?.ToLocalTime() is { } local)
                return LocalizationService.Text(
                    $"GitHub ha limitato il download del manifest (HTTP 429). Ripeti la scansione dopo le {local:T} del {local:d}.",
                    $"GitHub limited the manifest download (HTTP 429). Scan again after {local:T} on {local:d}.");
            if (SourceUnverified)
                return LocalizationService.Text("La provenienza Microsoft della sorgente WinGet non è stata verificata. Ripeti la scansione.",
                    "The WinGet source could not be verified as Microsoft's. Scan again.");
            return TemporaryFailure ? LocalizationService.Text("Manifest temporaneamente non disponibile. Ripeti la scansione.",
                "The manifest is temporarily unavailable. Scan again.") : null;
        }
    }

}
