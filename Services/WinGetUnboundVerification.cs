using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // Capture a verifiable target without changing the legacy execution recipe.
    // A new ARP key is accepted only as an expected postcondition, never as
    // permission to migrate, uninstall or replace an otherwise blocked product.
    internal async Task<WinGetVerificationBinding?> PrepareVerificationAsync(UpdateItem item, string manifest, CancellationToken token)
    {
        if (item.WinGetBinding is not null || item.PackageOperation != PackageOperations.Upgrade ||
            !IsOfficialSource(item.Source) || !IsSupportedClientVersion(item.WinGetClientVersion) ||
            readDisplayVersion is null || registrationExists is null) return null;
        var sid = readSid();
        var identity = await ReadVerificationIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        if (!ValidSid(sid) || identity is null || identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            identity.InstallerType != "exe" || identity.Architecture is not ("x64" or "x86" or "arm64") ||
            await ReadVerificationIdentity(item.Id, item.Source, identity.Scope, token).ConfigureAwait(false) != identity) return null;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (metadata is null || metadata.Id != item.Id || metadata.Version != item.AvailableVersion ||
            SoftwareVersionEvidence.Compare(item.AvailableVersion, item.InstalledVersion) != SoftwareVersionRelation.Greater) return null;
        var recipes = metadata.Installers.Where(x => x.Architecture == identity.Architecture &&
            (x.Scope.Length == 0 || x.Scope == identity.Scope)).ToArray();
        if (recipes is not [var recipe] || recipe.Type is not ("exe" or "burn") ||
            recipe.Behavior is not ("" or "install" or "uninstallPrevious") || !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !Regex.IsMatch(recipe.Hash, "^[A-Fa-f0-9]{64}$")) return null;
        var code = recipe.MappingProductCode.Length > 0 ? recipe.MappingProductCode : recipe.ProductCode;
        if (!Guid.TryParse(code, out _)) return null;
        var targetLocal = identity.LocalId[..(identity.LocalId.LastIndexOf('\\') + 1)] + code;
        var raw = readDisplayVersion(identity.LocalId);
        var targetRaw = recipe.DisplayVersion.Length > 0 ? recipe.DisplayVersion : item.AvailableVersion;
        string? family = null;
        if (recipe.Behavior == "uninstallPrevious")
        {
            if (metadata.Installers.Count != 1 || recipe.Type != "burn" || recipe.Scope != "machine" ||
                identity.Scope != "machine" || identity.Architecture != "x64" || recipe.NestedType.Length != 0 ||
                recipe.HasDependencies || recipe.RestrictedCapabilities.Count > 0 ||
                !Guid.TryParseExact(recipe.MappingUpgradeCode, "B", out var upgradeCode) ||
                !Guid.TryParseExact(recipe.ProductCode, "B", out var product) ||
                (recipe.MappingProductCode.Length > 0 &&
                    (!Guid.TryParseExact(recipe.MappingProductCode, "B", out var mapped) || mapped != product)) ||
                SoftwareVersionEvidence.Compare(raw, identity.Version) != SoftwareVersionRelation.Equal ||
                SoftwareVersionEvidence.Compare(targetRaw, item.AvailableVersion) != SoftwareVersionRelation.Equal) return null;
            family = upgradeCode.ToString("B").ToUpperInvariant();
        }
        var evidence = new WinGetVerificationBinding(identity.LocalId, targetLocal, identity.Scope, identity.Architecture,
            sid, Digest(manifest), raw ?? "", targetRaw, family);
        if (!ValidVerificationBinding(evidence) ||
            !BurnStateMatches(evidence, completed: false) ||
            registrationExists(identity.LocalId) != true ||
            (!SameLocalId(targetLocal, identity.LocalId) && registrationExists(targetLocal) != false) ||
            readDisplayVersion(identity.LocalId) != raw || readSid() != sid ||
            await ReadVerificationIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            !await ClientMatches(item.WinGetClientVersion, token).ConfigureAwait(false) ||
            !BurnStateMatches(evidence, completed: false)) return null;
        return evidence;
    }

    private async Task<InstalledIdentity?> ReadVerificationIdentity(string id, string source, string scope, CancellationToken token)
    {
        var args = new List<string> { "list", "--id", id, "--exact", "--source", source, "--details", "--disable-interactivity", "--nowarn" };
        if (scope.Length > 0) args.AddRange(["--scope", scope]);
        var result = await execute(args, token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var origins = Regex.Matches(result.StandardOutput, @"(?im)^(?:Source|Origin Source|Origine):[ \t]*([^\r\n]*)");
        return result.Success && origins.Count == 1 && origins[0].Groups[1].Value.Trim().Equals(source, StringComparison.OrdinalIgnoreCase)
            ? ParseIdentity(result.StandardOutput, id) : null;
    }

    private async Task<UpdateVerificationResult> VerifyUnboundAsync(PlanItem item, CancellationToken token)
    {
        UpdateVerificationResult Pending(string reason) => new() { Status = UpdateVerificationStatuses.Unavailable, Message = reason };
        var proof = item.WinGetVerification!;
        if (!ValidVerificationBinding(proof) || !IsOfficialSource(item.Source) || readSid() != proof.AccountSid ||
            (proof.RemovalUpgradeCode is not null ? item.RemovalManifestSha256 != proof.ManifestSha256 : item.RemovalManifestSha256 != "") ||
            await CheckClientAsync(item.WinGetClientVersion, token).ConfigureAwait(false) is not null)
            return Pending(LocalizationService.Text("Identità del client o dell'account non più coerente con il piano approvato.", "Client or account identity no longer matches the approved plan."));
        var identity = await ReadVerificationIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        if (identity is null || !SameLocalId(identity.LocalId, proof.TargetLocalId) || identity.Scope != proof.Scope ||
            identity.Architecture != proof.Architecture || identity.InstallerType != "exe" ||
            await ReadVerificationIdentity(item.Id, item.Source, proof.Scope, token).ConfigureAwait(false) != identity)
            return Pending(LocalizationService.Text("La copia target non è ancora identificata univocamente per origine, architettura e ambito.", "The target installation is not yet uniquely identified by source, architecture and scope."));
        if (!SameLocalId(proof.OldLocalId, proof.TargetLocalId) && registrationExists?.Invoke(proof.OldLocalId) != false)
            return Pending(LocalizationService.Text("La scomparsa della precedente registrazione non è dimostrata; possibile copia affiancata.", "Removal of the previous registration is not proven; a parallel installation may exist."));
        var raw = readDisplayVersion?.Invoke(proof.TargetLocalId);
        if (!BurnStateMatches(proof, completed: true))
            return Pending(LocalizationService.Text("La famiglia Burn non conferma la sostituzione della sola copia approvata.",
                "The Burn family cannot confirm replacement of the approved installation alone."));
        if (SoftwareVersionEvidence.Compare(identity.Version, item.AvailableVersion) != SoftwareVersionRelation.Equal ||
            SoftwareVersionEvidence.Compare(raw, proof.TargetDisplayVersion) != SoftwareVersionRelation.Equal)
            return Pending(LocalizationService.Text("La registrazione del target non conferma ancora le versioni approvate, nei rispettivi domini.", "The target registration does not yet confirm the approved versions in their respective domains."));
        if (readSid() != proof.AccountSid || readDisplayVersion?.Invoke(proof.TargetLocalId) != raw ||
            (!SameLocalId(proof.OldLocalId, proof.TargetLocalId) && registrationExists?.Invoke(proof.OldLocalId) != false) ||
            await ReadVerificationIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            await CheckClientAsync(item.WinGetClientVersion, token).ConfigureAwait(false) is not null ||
            !BurnStateMatches(proof, completed: true))
            return Pending(LocalizationService.Text("Le evidenze sono cambiate durante la verifica automatica.", "Evidence changed during automatic verification."));
        // Unlike the bound verifier this path does not fetch a manifest. The
        // displayed alias alone cannot attest the source at reconciliation.
        if (!await WinGetCommunitySource.VerifyAsync(execute, token).ConfigureAwait(false))
            return Pending(WinGetService.SourceChanged());
        return new() { Verified = true, IsDefinitive = true, Status = UpdateVerificationStatuses.Verified,
            VersionRelation = SoftwareVersionRelation.Equal,
            Message = LocalizationService.Text("Target verificato tramite identità dettagliata WinGet e registrazione locale approvata.", "Target verified using detailed WinGet identity and the approved local registration."),
            Diagnostics = $"source={item.Source}; scope={proof.Scope}; architecture={proof.Architecture}; old={proof.OldLocalId}; target={proof.TargetLocalId}; provider={identity.Version}; raw={raw}; expectedRaw={proof.TargetDisplayVersion}; manifest={proof.ManifestSha256}" };
    }

    private static bool SameLocalId(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private bool BurnStateMatches(WinGetVerificationBinding proof, bool completed)
    {
        if (proof.RemovalUpgradeCode is not { } family) return true;
        var expected = completed ? proof.TargetLocalId : proof.OldLocalId;
        if (hasUniqueBurnRegistration?.Invoke(family, expected) != true || registrationExists is null) return false;
        foreach (var local in new[] { proof.OldLocalId, proof.TargetLocalId })
        foreach (var prefix in new[] { @"ARP\Machine\X64\", @"ARP\Machine\X86\", @"ARP\User\X64\", @"ARP\User\X86\" })
        {
            var path = prefix + local[(local.LastIndexOf('\\') + 1)..];
            if (registrationExists(path) != SameLocalId(path, expected)) return false;
        }
        return true;
    }

    internal static bool ValidVerificationBinding(WinGetVerificationBinding proof) =>
        proof.Scope is "user" or "machine" && proof.Architecture is "x64" or "x86" or "arm64" &&
        ValidSid(proof.AccountSid) && ValidLocalId(proof.OldLocalId, proof.Scope) && ValidLocalId(proof.TargetLocalId, proof.Scope) &&
        proof.OldLocalId[..proof.OldLocalId.LastIndexOf('\\')] == proof.TargetLocalId[..proof.TargetLocalId.LastIndexOf('\\')] &&
        Guid.TryParse(proof.TargetLocalId.Split('\\').Last(), out _) &&
        (proof.RemovalUpgradeCode is null || proof.Scope == "machine" && proof.Architecture == "x64" &&
            Guid.TryParseExact(proof.RemovalUpgradeCode, "B", out var family) && family != Guid.Empty &&
            family.ToString("B").ToUpperInvariant() == proof.RemovalUpgradeCode &&
            Guid.TryParseExact(proof.OldLocalId.Split('\\').Last(), "B", out var oldProduct) &&
            Guid.TryParseExact(proof.TargetLocalId.Split('\\').Last(), "B", out var newProduct) &&
            oldProduct != Guid.Empty && newProduct != Guid.Empty && oldProduct != newProduct) &&
        Regex.IsMatch(proof.ManifestSha256 ?? "", "^[A-F0-9]{64}$") &&
        SoftwareVersionEvidence.IsValidVersion(proof.OldDisplayVersion) && SoftwareVersionEvidence.IsValidVersion(proof.TargetDisplayVersion) &&
        SoftwareVersionEvidence.Compare(proof.TargetDisplayVersion, proof.OldDisplayVersion) == SoftwareVersionRelation.Greater;
}
