using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // --scope user selects the registered bundle. The command uses the matching
    // machine recipe for its child packages. No input from the registry, XML or
    // an installer URL is ever interpolated into the command.
    internal const string BurnArguments =
        "/quiet /norestart InstallAllUsers=1 PrependPath=1 Include_launcher=0 AssociateFiles=0 Include_debug=0 Include_symbols=0";
    internal static string BurnNotice => LocalizationService.Text(
        "Il programma è registrato per il tuo account. L’installer sostituirà i componenti per tutti gli utenti, " +
        "potrà modificare il PATH di sistema e compilare le librerie. Salva il lavoro e chiudi le app collegate. " +
        "Aggiorna il launcher separatamente. In caso di errore potrebbe servire riavviare o reinstallare il programma.",
        "The bundle is registered for your account. The installer will replace components for all users and may " +
        "change the system PATH and compile libraries. Save your work and close related apps. " +
        "Update the launcher separately. A restart or reinstallation may be needed if the update fails.");

    private static string BurnLocal(string code) => @"ARP\User\X64\" + code;

    internal static WinGetInstallerVariant? DualBurnRecipe(WinGetInstallerMetadata metadata, bool historical = false)
    {
        if (metadata.Installers.Any(x => x is not { Type: "burn", Architecture: "x64" or "x86",
            Behavior: "install", Scope: "user" or "machine", PackageFamilyName: "", HasDependencies: false,
            NestedType: "", InstallerLocale: "", RestrictedCapabilities.Count: 0, UnsupportedOSArchitectures.Count: 0,
            HasVersionMapping: true, OnlyBurnSwitches: true, MappingInstallerType: "" or "burn", MappingDisplayName.Length: > 0 } ||
            !MsiPackageFacts.IsCode(x.ProductCode) || !MsiPackageFacts.IsCode(x.MappingUpgradeCode) ||
            !MsiPackageFacts.SameCode(x.ProductCode, x.MappingProductCode) || !NsisDigest(x.Hash) ||
            MsiUpgradeRule.VersionKey(x.DisplayVersion) is null) ||
            metadata.DispatchRecipes("user", "burn", "x64") is not [{ Elevation: "",
                Custom: "InstallAllUsers=0 PrependPath=1", InstallLocation: "DefaultJustForMeTargetDir=<INSTALLPATH>" or
                    "TargetDir=\"<INSTALLPATH>\"" } user] ||
            metadata.DispatchRecipes("machine", "burn", "x64") is not [{
                Custom: "InstallAllUsers=1 PrependPath=1", InstallLocation: "DefaultAllUsersTargetDir=<INSTALLPATH>" or
                    "TargetDir=\"<INSTALLPATH>\"" } machine] ||
            // Legacy manifests can omit this hint. The historical installer is
            // never run. Its actual MSI contexts are checked independently.
            !(machine.Elevation == "elevatesSelf" || historical && machine.Elevation == "") ||
            user.Url != machine.Url || user.Hash != machine.Hash || user.ProductCode != machine.ProductCode ||
            user.MappingDisplayName != machine.MappingDisplayName || user.DisplayVersion != machine.DisplayVersion ||
            user.MappingUpgradeCode != machine.MappingUpgradeCode || user.MinimumOSVersion != machine.MinimumOSVersion ||
            metadata.Installers.Any(x => x.Architecture != "x64" && (x.Hash == user.Hash ||
                MsiPackageFacts.SameCode(x.ProductCode, user.ProductCode))) ||
            !Uri.TryCreate(user.Url, UriKind.Absolute, out var u) || u.AbsoluteUri != user.Url ||
            u is not { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
                IsLoopback: false, UserInfo: "", Query: "", Fragment: "" } || !u.Host.Contains('.') ||
            !Regex.IsMatch(u.AbsolutePath, @"\A/[A-Za-z0-9._/-]+\.exe\z")) return null;
        return user;
    }

    private static bool ValidBurnBinding(WinGetScopeBinding b) =>
        b is { Scope: "user", Architecture: "x64", InstallerType: "burn", RegisteredInstallerCategory: "exe" or "burn",
            Safety: "RemovesPreviousVersion", ElevationRequirement: "elevatesSelf", CopyEvidence: null, DependencySnapshot: "",
            InstalledType: "", IsAlternative: false, UseNullsoftScopeSwitch: false, CopySelection: null, Portable: null,
            PythonBurnTransition: null, MsiMajorUpgrade: null, UserMsi: null, ExeInstallLocation: null,
            VersionedNsis: null, CompanionMsi: null, BurnChain: { } p } &&
        ValidSid(b.AccountSid) && IsSupportedClientVersion(b.ClientVersion) &&
        b.LocalId is not null && b.LocalId.StartsWith(BurnLocal(""), StringComparison.Ordinal) &&
        MsiPackageFacts.IsCode(b.LocalId[BurnLocal("").Length..]) && MsiPackageFacts.IsCode(p.TargetProduct) &&
        !SameLocalId(b.LocalId, BurnLocal(p.TargetProduct)) &&
        p.Name is { Length: > 0 and <= 256 } && !p.Name.Any(char.IsControl) &&
        Increasing(p.InstalledVersion, p.TargetVersion) && b.ManifestSha256 != p.OldManifestSha256 &&
        NsisDigest(b.ManifestSha256) && NsisDigest(p.OldManifestSha256) && NsisDigest(p.TargetHash) &&
        NsisDigest(p.Layout) && NsisDigest(p.State) && NsisDigest(p.PathState) && NsisDigest(p.LauncherState);

    private bool BurnSession() => architecture == "x64" && !(isAdministrator ?? CurrentIsAdministrator)() &&
        (hasSplitToken ?? LimitedAdminToken)() && readBurnPackage is not null && readBurnInstallation is not null;

    private async Task<(WinGetInstallerVariant Old, WinGetInstallerVariant Next, string Previous)?> BurnPairAsync(
        UpdateItem item, WinGetInstallerMetadata? current, CancellationToken token)
    {
        if (current?.Id != item.Id || current.Version != item.AvailableVersion || item.HasCopyChoices ||
            item.PackageOperation != PackageOperations.Upgrade || !IsOfficialSource(item.Source) ||
            PythonBurnTransitionService.IsCandidate(item.Id) || !Increasing(item.InstalledVersion, item.AvailableVersion) ||
            DualBurnRecipe(current) is not { } target || !BurnSession() ||
            !PlatformCandidates(current, architecture, windowsVersion).Contains(target) ||
            await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token)
                .ConfigureAwait(false) is not { } previous || WinGetInstallerMetadata.Parse(previous) is not { } prior ||
            prior.Id != item.Id || prior.Version != item.InstalledVersion || DualBurnRecipe(prior, historical: true) is not { } old ||
            old.MappingDisplayName != item.Name || old.MappingUpgradeCode != target.MappingUpgradeCode ||
            !Increasing(old.DisplayVersion, target.DisplayVersion) || old.Hash == target.Hash ||
            MsiPackageFacts.SameCode(old.ProductCode, target.ProductCode) || new Uri(old.Url).Host != new Uri(target.Url).Host)
            return null;
        return (old, target, previous);
    }

    private async Task<InstalledIdentity?> BurnIdentityAsync(UpdateItem item, WinGetInstallerVariant recipe,
        string version, CancellationToken token)
    {
        var row = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        // WinGet can omit Installed Architecture for EXE. The exact x64 ARP
        // key, both signed chains and installed PE images are still required.
        return row is { Scope: "user", InstallerType: "exe" or "burn", Architecture: "" or "x64" } &&
            row.Name == recipe.MappingDisplayName && row.Version == version && row.LocalId == BurnLocal(recipe.ProductCode) &&
            readDisplayVersion?.Invoke(row.LocalId) == recipe.DisplayVersion &&
            await ReadIdentity(item.Id, item.Source, "user", token).ConfigureAwait(false) == row ? row : null;
    }

    internal async Task<bool> OfferBurnChainAsync(UpdateItem item, WinGetInstallerMetadata? metadata, CancellationToken token) =>
        await BurnPairAsync(item, metadata, token).ConfigureAwait(false) is { } pair &&
        readScope(item.Name, item.InstalledVersion) is "" or "user" &&
        await BurnIdentityAsync(item, pair.Old, item.InstalledVersion, token).ConfigureAwait(false) is not null &&
        registrationExists?.Invoke(BurnLocal(pair.Next.ProductCode)) == false;

    internal async Task<WinGetScopeBinding?> PrepareBurnChainAsync(UpdateItem item, string manifest,
        bool download, CancellationToken token, bool post = false)
    {
        token.ThrowIfCancellationRequested();
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        var sid = readSid();
        if (!ValidSid(sid) || metadata is null ||
            await BurnPairAsync(item, metadata, token).ConfigureAwait(false) is not { } pair) return null;
        var recipe = post ? pair.Next : pair.Old;
        var other = post ? pair.Old : pair.Next;
        var version = post ? item.AvailableVersion : item.InstalledVersion;
        var client = await ReadClientVersionAsync(IdentityArguments(item.Id, item.Source, "user"), token).ConfigureAwait(false);
        if (client is null || item.WinGetClientVersion != client || readScope(recipe.MappingDisplayName, version) is not ("" or "user") ||
            await BurnIdentityAsync(item, recipe, version, token).ConfigureAwait(false) is not { } identity ||
            registrationExists?.Invoke(BurnLocal(other.ProductCode)) != false) return null;

        var basis = new WinGetScopeBinding("user", BurnLocal(pair.Old.ProductCode), sid, client, Digest(manifest),
            "burn", "x64", nameof(WinGetUpgradeSafety.RemovesPreviousVersion), "elevatesSelf",
            RegisteredInstallerCategory: identity.InstallerType);
        if (!await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, basis, metadata, token).ConfigureAwait(false) ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, basis with { Scope = "machine" },
                metadata, token).ConfigureAwait(false) ||
            !post && !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, basis.LocalId, execute, token)
                .ConfigureAwait(false)) return null;
        if (await readBurnPackage!(pair.Old, item.InstalledVersion, !post, download, token).ConfigureAwait(false) is not { } old ||
            await readBurnPackage(pair.Next, item.AvailableVersion, post, download, token).ConfigureAwait(false) is not { } next ||
            old.Signer != next.Signer || old.Publisher != next.Publisher || old.Layout != next.Layout ||
            old.Directory != next.Directory || old.Provider != next.Provider || old.Features != next.Features ||
            old.Upgrade != next.Upgrade || old.LauncherFamily != next.LauncherFamily ||
            !old.Parts.Select(x => (x.Family, x.Language)).SequenceEqual(next.Parts.Select(x => (x.Family, x.Language))) ||
            old.Parts.Select(x => x.Code).Intersect(next.Parts.Select(x => x.Code)).Any()) return null;

        var current = post ? next : old;
        var opposite = post ? old : next;
        current = current with { LauncherVersion = next.Version,
            Absent = current.Absent.Concat(opposite.Absent).Concat(opposite.Parts.Select(x => x.Code)).Distinct().ToArray() };
        if (readBurnInstallation!(current, sid) is not { } state || !BurnSession() ||
            await BurnIdentityAsync(item, recipe, version, token).ConfigureAwait(false) != identity ||
            registrationExists?.Invoke(BurnLocal(other.ProductCode)) != false ||
            !await ClientMatches(client, token).ConfigureAwait(false) || readSid() != sid ||
            readBurnInstallation(current, sid) != state) return null;
        token.ThrowIfCancellationRequested();
        var binding = basis with { BurnChain = new(item.Name, item.InstalledVersion, item.AvailableVersion, Digest(pair.Previous),
            pair.Next.ProductCode, pair.Next.Hash, old.Layout, state.State, state.PathState, state.LauncherState) };
        if (!ValidBinding(binding) ||
            !AssessRequirements(metadata, item.Id, item.AvailableVersion, architecture, "user", binding, windowsVersion).CanContinue)
            return null;
        return binding;
    }

    private async Task<bool> BurnStillCurrentAsync(PlanItem item, WinGetScopeBinding binding, string manifest, CancellationToken token) =>
        WinGetService.ValidateTarget(item) is null && Digest(manifest) == binding.ManifestSha256 &&
        await PrepareBurnChainAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, false, token).ConfigureAwait(false) == binding;

    private async Task<UpdateVerificationResult> VerifyBurnChainAsync(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        if (WinGetService.ValidateTarget(item) is not null ||
            await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false) is not { } manifest ||
            Digest(manifest) != binding.ManifestSha256 ||
            await PrepareBurnChainAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, false, token, post: true)
                .ConfigureAwait(false) is not { BurnChain: { } observed } current ||
            observed.State == binding.BurnChain!.State ||
            current with { BurnChain = observed with { State = binding.BurnChain.State } } != binding) return Unavailable();
        return WinGetService.EvaluateVersionEvidence(observed.TargetVersion, item.AvailableVersion);
    }
}
