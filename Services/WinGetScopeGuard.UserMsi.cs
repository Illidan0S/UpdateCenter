using System.Net.Http;
using System.Security.Cryptography;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // --scope filters the WinGet inventory. The signed databases and MSI registration
    // determine the real context, independently of the hive of the ARP entry.
    internal const string UserMsiArguments = "ALLUSERS=\"\" MSIRMSHUTDOWN=2 REBOOT=ReallySuppress";
    internal static string UserMsiNotice => LocalizationService.Text(
        "WinGet indica il computer, ma Windows Installer conferma una sola copia per il tuo account. " +
        "L’MSI la rimuoverà prima di installare la nuova e potrà aggiornare il PATH utente e le associazioni dei file. " +
        "Salva il lavoro e chiudi le app collegate. Windows potrebbe chiuderle o chiedere un riavvio. " +
        "Se l’aggiornamento fallisce, potrebbe servire reinstallare il programma.",
        "WinGet reports a machine entry, but Windows Installer confirms a single copy for your account. " +
        "The MSI will remove it first and may update your user PATH and file associations. " +
        "Save your work and close related apps. Windows may close them or request a restart. " +
        "If the update fails, you may need to reinstall the app.");

    private static WinGetInstallerVariant? UserMsiRecipe(WinGetInstallerMetadata metadata, bool historical = false)
    {
        if (metadata.Installers is not [var m] || m is not { Type: "wix" or "msi", Architecture: "x86",
            Behavior: "install", Elevation: "", Custom: "", HasExecutionSwitches: false, NestedType: "",
            HasVersionMapping: true, MappingDisplayName.Length: > 0, PackageFamilyName: "", RestrictedCapabilities.Count: 0,
            UnsupportedOSArchitectures.Count: 0, InstallerLocale: "", HasDependencies: false, InstallLocation: "",
            MappingInstallerType: "" or "msi" or "wix" } ||
            !(m.Scope == "machine" || historical && m.Scope == "") ||
            !MsiPackageFacts.IsCode(m.ProductCode) || !MsiPackageFacts.IsCode(m.MappingUpgradeCode) ||
            !MsiPackageFacts.SameCode(m.MappingProductCode, m.ProductCode) ||
            MsiUpgradeRule.VersionKey(m.DisplayVersion) is null || !NsisDigest(m.Hash) || !UserMsiTarget.Source(m.Url))
            return null;
        return m;
    }

    private static bool ValidUserMsiBinding(WinGetScopeBinding b) =>
        b is { Scope: "user", Architecture: "x86", InstallerType: "msi" or "wix",
            RegisteredInstallerCategory: "msi" or "wix", Safety: "RemovesPreviousVersion", ElevationRequirement: "",
            IsAlternative: false, UseNullsoftScopeSwitch: false, CopySelection: null, DependencySnapshot: "",
            MsiMajorUpgrade: null, PythonBurnTransition: null, Portable: null, ExeInstallLocation: null,
            VersionedNsis: null, CompanionMsi: null, InstalledType: "", UserMsi: { } p,
            CopyEvidence: { UnspecifiedScope: false, ExecutablePath: "", ProductName: "", CompanyName: "",
                ProductVersion: "", ExecutableSha256: "", MsiRegistration: { Context: 2 } reg } copy } &&
        ValidSid(b.AccountSid) && IsSupportedClientVersion(b.ClientVersion) && reg.UserSid == b.AccountSid &&
        reg.PackageArchitecture == b.Architecture && WinGetCopyEvidenceReader.Valid(copy) &&
        MsiPackageFacts.IsCode(reg.ProductCode) && MsiPackageFacts.IsCode(reg.PackageCode) &&
        b.LocalId == $@"ARP\Machine\{b.Architecture.ToUpperInvariant()}\{reg.ProductCode.ToUpperInvariant()}" &&
        p.Name is { Length: > 0 and <= 256 } && !p.Name.Any(char.IsControl) &&
        Increasing(p.InstalledVersion, p.TargetVersion) && Increasing(copy.DisplayVersion, p.TargetDisplayVersion) &&
        MsiUpgradeRule.VersionKey(copy.DisplayVersion) is { } current &&
        MsiUpgradeRule.VersionKey(p.TargetDisplayVersion) is { } target && target > current &&
        MsiPackageFacts.IsCode(p.UpgradeCode) && MsiPackageFacts.IsCode(p.TargetProductCode) &&
        MsiPackageFacts.IsCode(p.TargetPackageCode) && !MsiPackageFacts.SameCode(p.TargetProductCode, reg.ProductCode) &&
        !MsiPackageFacts.SameCode(p.TargetPackageCode, reg.PackageCode) &&
        NsisDigest(b.ManifestSha256) && NsisDigest(p.OldManifestSha256) && NsisDigest(p.PayloadSha256) &&
        NsisDigest(p.SignerDigest) && NsisDigest(p.LayoutDigest) && NsisDigest(p.FilesDigest) && NsisDigest(p.FamiliesDigest);

    private static bool UserDatabaseMatches(UserMsiDatabase data, WinGetInstallerVariant recipe) =>
        data.Name == recipe.MappingDisplayName && data.Facts is { AllUsers: "", SafeForSameProductCopies: false } facts &&
        facts.Architecture == recipe.Architecture && MsiPackageFacts.SameCode(facts.ProductCode, recipe.ProductCode) &&
        MsiPackageFacts.SameCode(facts.UpgradeCode, recipe.MappingUpgradeCode) &&
        facts.ProductVersion == recipe.DisplayVersion && MsiPackageFacts.IsCode(facts.PackageCode);

    private static string RemovalFamilies(UserMsiDatabase db) => Digest(string.Join("|", db.OtherFamilies.Order(StringComparer.Ordinal)));

    private bool FamiliesMatch(UserMsiDatabase db, string absent) =>
        matchesMsiFamily is not null && db.OtherFamilies.Length <= 6 &&
        registrationExists?.Invoke(@"ARP\Machine\X86\" + absent) == false &&
        registrationExists?.Invoke(@"ARP\Machine\X64\" + absent) == false &&
        registrationExists?.Invoke(@"ARP\User\X86\" + absent) == false &&
        matchesMsiFamily(db.Facts.UpgradeCode, db.Facts.ProductCode, absent, "") &&
        db.OtherFamilies.All(f => MsiPackageFacts.IsCode(f) &&
            matchesMsiFamily(db.Facts.UpgradeCode, db.Facts.ProductCode, absent, f));

    private static bool SameUserCopy(UserMsiInstallation? a, UserMsiInstallation b) =>
        a is not null && a.Registration == b.Registration && a.Signer == b.Signer && a.FilesDigest == b.FilesDigest &&
        a.Database.LayoutDigest == b.Database.LayoutDigest && RemovalFamilies(a.Database) == RemovalFamilies(b.Database);

    private async Task<bool> UserMsiCatalogAsync(string id, string version, WinGetScopeBinding binding,
        WinGetInstallerMetadata metadata, CancellationToken token)
    {
        // Check both the ARP catalog projection and the exact unscoped dispatch.
        var catalog = binding with { Scope = "machine" };
        return await CatalogPayloadMatchesAsync(id, version, catalog, metadata, token).ConfigureAwait(false) &&
            await CatalogPayloadMatchesAsync(id, version, catalog, metadata, token, linkedMsi: true).ConfigureAwait(false);
    }

    private async Task<WinGetScopeBinding?> PrepareUserMsiAsync(UpdateItem item, string manifest,
        WinGetInstallerMetadata metadata, InstalledIdentity identity, string sid, string clientVersion, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (readUserMsi is null || readUserMsiTarget is null || (isAdministrator ?? CurrentIsAdministrator)() ||
                architecture != "x64" || item.HasCopyChoices || item.PackageOperation != PackageOperations.Upgrade ||
                !IsOfficialSource(item.Source) || !Increasing(item.InstalledVersion, item.AvailableVersion) ||
                UserMsiRecipe(metadata) is not { } recipe || recipe.Architecture != identity.Architecture ||
                recipe.MappingDisplayName != identity.Name ||
                !PlatformCandidates(metadata, architecture, windowsVersion).Contains(recipe) ||
                await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token)
                    .ConfigureAwait(false) is not { } previous ||
                WinGetInstallerMetadata.Parse(previous) is not { } prior || prior.Id != item.Id || prior.Version != item.InstalledVersion ||
                UserMsiRecipe(prior, historical: true) is not { } old || recipe.Type != old.Type ||
                old.Architecture != recipe.Architecture || old.MappingDisplayName != recipe.MappingDisplayName ||
                old.MappingUpgradeCode != recipe.MappingUpgradeCode || new Uri(old.Url).Host != new Uri(recipe.Url).Host ||
                old.Hash == recipe.Hash || MsiPackageFacts.SameCode(old.ProductCode, recipe.ProductCode) ||
                !Increasing(old.DisplayVersion, recipe.DisplayVersion) ||
                identity.LocalId != $@"ARP\Machine\{old.Architecture.ToUpperInvariant()}\{old.ProductCode.ToUpperInvariant()}" ||
                readUserMsi(identity.LocalId, old, item.InstalledVersion, sid) is not { } local ||
                !UserDatabaseMatches(local.Database, old) || !FamiliesMatch(local.Database, recipe.ProductCode)) return null;

            var basis = new WinGetScopeBinding("user", identity.LocalId, sid, clientVersion, Digest(manifest),
                recipe.Type, recipe.Architecture, nameof(WinGetUpgradeSafety.RemovesPreviousVersion),
                CopyEvidence: new(old.DisplayVersion, MsiRegistration: local.Registration), RegisteredInstallerCategory: identity.InstallerType);
            if (!await UserMsiCatalogAsync(item.Id, item.AvailableVersion, basis, metadata, token).ConfigureAwait(false) ||
                !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, identity.LocalId, execute, token)
                    .ConfigureAwait(false) ||
                await readUserMsiTarget(recipe, token).ConfigureAwait(false) is not { } target ||
                !UserDatabaseMatches(target.Database, recipe) || local.Signer.Length == 0 || target.Signer != local.Signer ||
                target.Database.Manufacturer != local.Database.Manufacturer ||
                target.Database.RelativeDirectory != local.Database.RelativeDirectory ||
                target.Database.LayoutDigest != local.Database.LayoutDigest ||
                RemovalFamilies(target.Database) != RemovalFamilies(local.Database) ||
                target.Database.Facts.Language != local.Registration.Language ||
                target.Database.Facts.Rules.Where(r => (r.Attributes & 2) == 0 &&
                    MsiPackageFacts.SameCode(r.Family, recipe.MappingUpgradeCode)).ToArray() is not [var rule] ||
                !rule.Removes(local.Registration)) return null;

            var binding = basis with { UserMsi = new(item.Name, item.InstalledVersion, item.AvailableVersion,
                Digest(previous), recipe.MappingUpgradeCode, recipe.ProductCode.ToUpperInvariant(), target.Database.Facts.PackageCode,
                recipe.DisplayVersion, recipe.Hash, Digest(local.Signer), local.Database.LayoutDigest, local.FilesDigest,
                RemovalFamilies(local.Database)) };
            if (!ValidBinding(binding) ||
                !AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, binding.Scope, binding, windowsVersion).CanContinue ||
                await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
                await ReadIdentity(item.Id, item.Source, "machine", token).ConfigureAwait(false) != identity ||
                !await ClientMatches(clientVersion, token).ConfigureAwait(false) || readSid() != sid ||
                !SameUserCopy(readUserMsi(identity.LocalId, old, item.InstalledVersion, sid), local) ||
                !FamiliesMatch(local.Database, recipe.ProductCode)) return null;
            token.ThrowIfCancellationRequested();
            return binding;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or CryptographicException or
            UnauthorizedAccessException or System.Security.SecurityException)
        { LogService.Write("Verifica del pacchetto MSI per utente non riuscita.", ex); return null; }
    }

    private async Task<bool> RecheckUserMsiAsync(PlanItem item, WinGetScopeBinding binding, string manifest,
        CancellationToken token) =>
        WinGetService.ValidateTarget(item) is null && Digest(manifest) == binding.ManifestSha256 &&
        await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) == binding;

    private async Task<UpdateVerificationResult> VerifyUserMsiAsync(PlanItem item, WinGetScopeBinding binding,
        CancellationToken token)
    {
        var proof = binding.UserMsi!;
        if (WinGetService.ValidateTarget(item) is not null || readUserMsi is null ||
            (isAdministrator ?? CurrentIsAdministrator)() || architecture != "x64" ||
            await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false) is not { } manifest ||
            Digest(manifest) != binding.ManifestSha256 || WinGetInstallerMetadata.Parse(manifest) is not { } metadata ||
            UserMsiRecipe(metadata) is not { } recipe || recipe.Hash != proof.PayloadSha256 ||
            recipe.ProductCode.ToUpperInvariant() != proof.TargetProductCode || recipe.MappingUpgradeCode != proof.UpgradeCode ||
            recipe.DisplayVersion != proof.TargetDisplayVersion || recipe.Architecture != binding.Architecture ||
            recipe.Type != binding.InstallerType ||
            !await UserMsiCatalogAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false) ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) is not { } identity ||
            identity.Name != proof.Name || identity.Version != proof.TargetVersion ||
            identity.InstallerType != binding.RegisteredInstallerCategory || identity.Architecture != recipe.Architecture ||
            !identity.LocalId.EndsWith(@"\" + proof.TargetProductCode, StringComparison.OrdinalIgnoreCase) ||
            registrationExists?.Invoke(binding.LocalId) != false ||
            readUserMsi(identity.LocalId, recipe, item.AvailableVersion, binding.AccountSid) is not { } current ||
            !UserDatabaseMatches(current.Database, recipe) || current.Database.LayoutDigest != proof.LayoutDigest ||
            Digest(current.Signer) != proof.SignerDigest || current.Registration.Context != 2 ||
            current.Registration.UserSid != binding.AccountSid || current.Registration.PackageCode != proof.TargetPackageCode ||
            current.Registration.ProductVersion != proof.TargetDisplayVersion || current.FilesDigest == proof.FilesDigest ||
            RemovalFamilies(current.Database) != proof.FamiliesDigest ||
            !FamiliesMatch(current.Database, binding.CopyEvidence!.MsiRegistration!.ProductCode) ||
            await ReadIdentity(item.Id, item.Source, identity.Scope, token).ConfigureAwait(false) != identity ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) || readSid() != binding.AccountSid ||
            !SameUserCopy(readUserMsi(identity.LocalId, recipe, item.AvailableVersion, binding.AccountSid), current) ||
            registrationExists?.Invoke(binding.LocalId) != false) return Unavailable();
        token.ThrowIfCancellationRequested();
        return WinGetService.EvaluateVersionEvidence(identity.Version, item.AvailableVersion);
    }
}
