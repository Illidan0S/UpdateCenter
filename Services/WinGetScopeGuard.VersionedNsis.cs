using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private const string Machine64 = @"ARP\Machine\X64\";

    private static bool Increasing(string? old, string? next) =>
        Version.TryParse(old, out var from) && from.ToString() == old &&
        Version.TryParse(next, out var to) && to.ToString() == next &&
        SoftwareVersionEvidence.Compare(old, next) == SoftwareVersionRelation.Less;

    private static bool NsisDigest(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private static bool ValidVersionedNsis(WinGetScopeBinding b) =>
        b is { Scope: "machine", Architecture: "x64", InstallerType: "nullsoft", RegisteredInstallerCategory: "exe" or "nullsoft",
            Safety: "RemovesPreviousVersion", ElevationRequirement: "elevationRequired", InstalledType: "", DependencySnapshot: "",
            IsAlternative: false, UseNullsoftScopeSwitch: false, CopySelection: null, Portable: null, MsiMajorUpgrade: null,
            PythonBurnTransition: null, ExeInstallLocation: null,
            CopyEvidence: { MsiRegistration: null, UnspecifiedScope: false, ExecutablePath: "" } copy,
            VersionedNsis: { Installed: { } state } transition } &&
        NsisDigest(transition.OldManifestSha256) &&
        b.LocalId == Machine64 + transition.Product + " " + transition.InstalledVersion &&
        VersionedNsisRegistration.SafeName(transition.Product) && VersionedNsisRegistration.SafeName(state.VendorDirectory) &&
        state.AppFile is { Length: > 4 and <= 90 } && Regex.IsMatch(state.AppFile, @"\A(?:bin\\)?[A-Za-z0-9][A-Za-z0-9_.-]*\.exe\z") &&
        state.Publisher is { Length: > 0 and <= 160 } && !state.Publisher.Any(char.IsControl) &&
        NsisDigest(state.SignerSha256) && NsisDigest(state.AppSha256) && NsisDigest(state.UninstallerSha256) &&
        Increasing(transition.InstalledVersion, transition.TargetVersion) && Increasing(copy.DisplayVersion, transition.TargetDisplayVersion);

    // Both releases must describe a single machine package. Never infer scope
    // from identical installer bytes, an ARP name or the elevation flag alone.
    private static WinGetInstallerVariant? VersionedRecipe(WinGetInstallerMetadata? metadata, string id, string version, string product)
    {
        if (metadata is null || metadata.Id != id || metadata.Version != version ||
            metadata.DispatchRecipes("machine", "nullsoft", "x64") is not [var x] ||
            x is not { Type: "nullsoft", Scope: "machine", Architecture: "x64", Elevation: "elevationRequired",
                Behavior: "uninstallPrevious", HasVersionMapping: true, HasDependencies: false, InstallerLocale: "",
                RestrictedCapabilities.Count: 0, NestedType: "", Custom: "", InstallLocation: "", PackageFamilyName: "",
                MappingUpgradeCode: "", NoSwitchesExceptNsisLog: true } ||
            x.ProductCode != product + " " + version || x.MappingProductCode != "" && x.MappingProductCode != x.ProductCode ||
            x.MappingDisplayName != "" && x.MappingDisplayName != x.ProductCode ||
            !NsisDigest(x.Hash) || !Uri.TryCreate(x.Url, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.IsDefaultPort || url.UserInfo != "" || url.Query != "" || url.Fragment != "" ||
            !url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            x.MinimumOSVersion != "" && !TryWindowsVersion(x.MinimumOSVersion, out _) ||
            metadata.Installers.Any(r => r.Type != "nullsoft" || r.Scope is not ("user" or "machine") ||
                r.Architecture is not ("x64" or "arm64" or "x86") || r.Behavior != x.Behavior ||
                r.Architecture == "x64" && r.Scope == "user" && (r.Elevation != "" || r.HasDependencies ||
                    r.Url != x.Url || r.Hash != x.Hash || r.ProductCode != x.ProductCode || r.DisplayVersion != x.DisplayVersion ||
                    r.Custom != "" || !r.NoSwitchesExceptNsisLog))) return null;
        return x;
    }

    private async Task<(WinGetInstallerVariant Old, WinGetInstallerVariant Next, string Digest)?> NsisPairAsync(
        string id, string product, string from, string to, WinGetInstallerMetadata metadata, CancellationToken token)
    {
        if (!VersionedNsisRegistration.SafeName(product) || !Increasing(from, to) ||
            VersionedRecipe(metadata, id, to, product) is not { } target) return null;
        var historical = await WinGetCommunitySource.ReadHistoricalAsync(readManifest, id, from, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (historical is null ||
            VersionedRecipe(WinGetInstallerMetadata.Parse(historical), id, from, product) is not { } old ||
            !Increasing(old.DisplayVersion, target.DisplayVersion) || old.Hash.Equals(target.Hash, StringComparison.OrdinalIgnoreCase) ||
            !SameNsisReleasePath(old.Url, target.Url, from, to)) return null;
        return (old, target, Digest(historical));
    }

    internal static bool SameNsisReleasePath(string oldUrl, string newUrl, string from, string to)
    {
        var old = new Uri(oldUrl);
        var next = new Uri(newUrl);
        if (old.GetLeftPart(UriPartial.Authority) != next.GetLeftPart(UriPartial.Authority) ||
            old.AbsoluteUri != oldUrl || next.AbsoluteUri != newUrl || old.AbsolutePath == next.AbsolutePath) return false;
        // A release must occupy a whole dotted number, including in file names.
        var version = @"(?<![0-9])(?<![0-9]\.)" + Regex.Escape(from) + @"(?![0-9]|\.[0-9])";
        return Regex.Replace(old.AbsolutePath, version, to) == next.AbsolutePath;
    }

    private SignedNsisCopy? ReadNsis(string product, string version, string display, string vacantVersion) =>
        (readVersionedNsis ?? VersionedNsisRegistration.Read)(product, version, display, vacantVersion);

    private async Task<WinGetScopeBinding?> PrepareVersionedNsisAsync(UpdateItem item, string manifest,
        WinGetInstallerMetadata metadata, InstalledIdentity identity, WinGetCopyEvidence? copy, string sid, string client,
        CancellationToken token)
    {
        if (architecture != "x64" || identity.Architecture != "x64" || identity.LocalId != Machine64 + item.Name ||
            !item.Name.EndsWith(" " + item.InstalledVersion, StringComparison.Ordinal) ||
            (isAdministrator ?? CurrentIsAdministrator)() || !(hasSplitToken ?? LimitedAdminToken)() ||
            copy is not { MsiRegistration: null, ExecutablePath: "" } || item.WinGetClientVersion != client) return null;
        var product = item.Name[..^(item.InstalledVersion.Length + 1)];
        var from = item.InstalledVersion;
        var to = item.AvailableVersion;
        if (await NsisPairAsync(item.Id, product, from, to, metadata, token).ConfigureAwait(false) is not { } pair ||
            pair.Old.DisplayVersion != copy.DisplayVersion ||
            ReadNsis(product, from, copy.DisplayVersion, to) is not { } current) return null;
        var transition = new VersionedNsisBinding(product, from, to, pair.Next.DisplayVersion, pair.Digest, current);
        var binding = new WinGetScopeBinding("machine", identity.LocalId, sid, client, Digest(manifest), "nullsoft", "x64",
            nameof(WinGetUpgradeSafety.RemovesPreviousVersion), "elevationRequired", CopyEvidence: copy,
            RegisteredInstallerCategory: identity.InstallerType, VersionedNsis: transition);
        if (!ValidBinding(binding) ||
            !AssessRequirements(metadata, item.Id, to, architecture, "machine", binding, windowsVersion).CanContinue ||
            !await WinGetClientContract.SupportsInstallerOverrideAsync(client, execute, token).ConfigureAwait(false) ||
            !await CatalogPayloadMatchesAsync(item.Id, to, binding, metadata, token).ConfigureAwait(false) ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            await ReadIdentity(item.Id, item.Source, "machine", token).ConfigureAwait(false) != identity ||
            !await ClientMatches(client, token).ConfigureAwait(false) || readCopyEvidence?.Invoke(identity.LocalId) != copy ||
            ReadNsis(product, from, copy.DisplayVersion, to) != current || readSid() != sid) return null;
        token.ThrowIfCancellationRequested();
        return binding;
    }

    private async Task<bool> RecheckVersionedNsisAsync(PlanItem item, string manifest, WinGetScopeBinding binding, CancellationToken token) =>
        WinGetService.ValidateTarget(item) is null && Digest(manifest) == binding.ManifestSha256 &&
        await PrepareAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false) == binding;

    private async Task<UpdateVerificationResult> VerifyVersionedNsisAsync(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        var change = binding.VersionedNsis!;
        var before = change.Installed;
        var product = change.Product;
        var to = change.TargetVersion;
        var manifest = await readManifest(item.Id, to, token).ConfigureAwait(false);
        if (WinGetService.ValidateTarget(item) is not null || manifest is null || Digest(manifest) != binding.ManifestSha256 ||
            WinGetInstallerMetadata.Parse(manifest) is not { } metadata ||
            await NsisPairAsync(item.Id, product, change.InstalledVersion, to, metadata, token).ConfigureAwait(false) is not { } pair ||
            pair.Digest != change.OldManifestSha256 || pair.Next.DisplayVersion != change.TargetDisplayVersion ||
            pair.Old.DisplayVersion != binding.CopyEvidence!.DisplayVersion ||
            !await CatalogPayloadMatchesAsync(item.Id, to, binding, metadata, token).ConfigureAwait(false)) return Unavailable();
        var identity = await ReadIdentity(item.Id, item.Source, "machine", token).ConfigureAwait(false);
        if (identity is not { Scope: "machine", Architecture: "x64" } || identity.Name != pair.Next.ProductCode ||
            identity.Version != to || identity.LocalId != Machine64 + identity.Name || identity.InstallerType != binding.RegisteredInstallerCategory ||
            // NSIS can relaunch its remover from TEMP. Require the previous directory
            // to be gone as well as the old registration before reporting success.
            ReadNsis(product, to, change.TargetDisplayVersion, change.InstalledVersion) is not { } after ||
            after.AppSha256 == before.AppSha256 || after.UninstallerSha256 == before.UninstallerSha256 ||
            after with { AppSha256 = before.AppSha256, UninstallerSha256 = before.UninstallerSha256 } != before ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) || readSid() != binding.AccountSid ||
            registrationExists?.Invoke(binding.LocalId) != false ||
            ReadNsis(product, to, change.TargetDisplayVersion, change.InstalledVersion) != after)
            return Unavailable();
        token.ThrowIfCancellationRequested();
        return WinGetService.EvaluateVersionEvidence(identity.Version, to);
    }
}
