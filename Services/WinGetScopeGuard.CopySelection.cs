using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    internal sealed record CopyDetail(InstalledIdentity Identity, IReadOnlyList<string> Offers);
    private sealed record CopyInventory(CopyDetail[] Copies, string Sid);
    internal static string IncompleteCopyList() => LocalizationService.Text(
        "WinGet non ha confermato tutte le registrazioni dell’inventario.", "WinGet could not confirm all inventory registrations.");
    private static string UnprovenRecipe() => LocalizationService.Text(
        "Il manifest o la tecnologia installata non confermano una ricetta per aggiornare questa copia.",
        "The manifest or installed technology does not establish an upgrade recipe for this copy.");

    internal static IReadOnlyList<CopyDetail> ParseCopyDetails(string output, string id)
    {
        output = Regex.Replace(output, "\\x1B(?:[@-Z\\\\-_]|\\[[0-?]*[ -/]*[@-~])", "").Replace("\r", "");
        var headers = Regex.Matches(output, @"(?m)^(?:\(([0-9]+)/([0-9]+)\) )?([^\s\n][^\n]*) \[([^\]\n]+)\]$");
        if (headers.Count is 0 or > 64) return [];
        var copies = new List<CopyDetail>();
        for (int i = 0; i < headers.Count; i++)
        {
            var h = headers[i];
            if (h.Groups[4].Value != id ||
                (headers.Count > 1 || h.Groups[1].Success) &&
                (h.Groups[1].Value != (i + 1).ToString() || h.Groups[2].Value != headers.Count.ToString())) return [];
            var end = i + 1 == headers.Count ? output.Length : headers[i + 1].Index;
            var block = output[h.Groups[3].Index..end];
            var sources = Regex.Matches(block, @"(?im)^(?:Source|Origin Source|Origine):[ \t]*([^\n]+)$");
            if (sources.Count != 1 || !IsOfficialSource(sources[0].Groups[1].Value.Trim()) ||
                ParseIdentity(block, id) is not { } identity || !ValidCopyName(identity.Name)) return [];
            var offers = Regex.Matches(block, @"(?m)^[ \t]+winget \[([^\]\r\n]+)\][ \t]*$")
                .Select(m => m.Groups[1].Value).ToArray();
            copies.Add(new(identity, offers));
        }
        return copies.Select(x => x.Identity.LocalId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == copies.Count ? copies : [];
    }

    private static bool ValidCopyName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 256 &&
        !name.StartsWith('-') && !name.Any(char.IsControl) && name == name.Trim();

    internal static bool ValidCopySelection(WinGetScopeBinding binding) => binding.CopySelection is not { } proof ||
        proof.CopyCount is >= 2 and <= 64 && proof.SiblingsSha256 is { Length: 64 } &&
        Regex.IsMatch(proof.SiblingsSha256, "^[A-F0-9]{64}$") && (proof.ExactName is null || ValidCopyName(proof.ExactName)) &&
        !(proof.UseLocalId && proof.ExactName is not null) &&
        (proof.TargetMsiPackageCode is null || binding.CopyEvidence?.MsiRegistration is not null && MsiPackageFacts.IsCode(proof.TargetMsiPackageCode)) &&
        binding.CopyEvidence is { UnspecifiedScope: false } && binding.Safety == "Safe" &&
        binding.PythonBurnTransition is null && binding.MsiMajorUpgrade is null && binding.DependencySnapshot == "" &&
        binding.InstallerType is "exe" or "inno" or "nullsoft" or "msi" or "wix";

    private async Task<CopyInventory?> ReadCopyInventory(string id, string source, IReadOnlyList<WinGetPackageRow>? rows,
        CancellationToken token)
    {
        if (!WinGetService.IsSafePackageId(id) || !IsOfficialSource(source)) return null;
        var sid = readSid();
        if (!ValidSid(sid)) return null;
        if (rows is null)
        {
            var inventory = await execute(["list", "--accept-source-agreements", "--disable-interactivity", "--nowarn"],
                token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            if (!inventory.Success) return null;
            rows = WinGetService.ParsePackageRows(inventory.StandardOutput);
        }
        var matching = rows.Where(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length is < 2 or > 64 || matching.Any(x => !ValidCopyName(x.Name) || !IsOfficialSource(x.Source))) return null;
        var copies = new List<CopyDetail>();
        foreach (var group in matching.GroupBy(x => x.Name, StringComparer.Ordinal))
        {
            var result = await execute(["list", "--name", group.Key, "--exact", "--source", source, "--details",
                "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            if (!result.Success) return null;
            var details = ParseCopyDetails(result.StandardOutput, id);
            if (details.Any(d => d.Identity.Name != group.Key) ||
                !details.Select(x => x.Identity.Version).Order(StringComparer.Ordinal)
                    .SequenceEqual(group.Select(x => x.InstalledVersion).Order(StringComparer.Ordinal))) return null;
            copies.AddRange(details);
        }
        if (copies.Select(x => x.Identity.LocalId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != matching.Length ||
            readSid() != sid) return null;
        return new(copies.ToArray(), sid);
    }

    private string? SiblingsDigest(CopyInventory inventory, InstalledIdentity chosen)
    {
        var facts = new List<object>();
        foreach (var other in inventory.Copies.Select(x => x.Identity).Where(x => x.LocalId != chosen.LocalId)
                     .OrderBy(x => x.LocalId, StringComparer.Ordinal))
        {
            var version = readDisplayVersion?.Invoke(other.LocalId);
            if (registrationExists?.Invoke(other.LocalId) != true || string.IsNullOrWhiteSpace(version)) return null;
            facts.Add(new { other, version, evidence = readCopyEvidence?.Invoke(other.LocalId) });
        }
        return Digest(JsonSerializer.Serialize(facts));
    }

    private async Task<InstalledIdentity?> ReadSelectedIdentity(string id, string source, string scope, string? name,
        CancellationToken token, string? localId = null, string? requiredOffer = null)
    {
        var args = new List<string> { "list", "--id", localId ?? id, "--exact", "--source", source, "--scope", scope };
        if (name is not null) args.AddRange(["--name", name]);
        args.AddRange(["--details", "--disable-interactivity", "--nowarn"]);
        var result = await execute(args, token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        return result.Success && ParseCopyDetails(result.StandardOutput, id) is [var only] &&
            (requiredOffer is null || only.Offers.Contains(requiredOffer, StringComparer.Ordinal)) ? only.Identity : null;
    }

    private static UpdateItem ForCopy(UpdateItem item, InstalledIdentity copy, string target) => new()
    {
        Id = item.Id, Source = item.Source, Kind = item.Kind, Name = copy.Name, InstalledVersion = copy.Version,
        AvailableVersion = target, PackageOperation = item.PackageOperation,
        WinGetClientVersion = item.WinGetClientVersion, Size = item.Size, DownloadSizeBytes = item.DownloadSizeBytes,
        Publisher = item.Publisher, IsImportant = item.IsImportant, IsOptional = item.IsOptional,
        RequiresRestart = item.RequiresRestart, ProviderReleaseNotes = item.ProviderReleaseNotes, IsSelected = false
    };

    private async Task<(UpdateItem? Item, string Reason)> PrepareOneCopy(UpdateItem item, string? manifest,
        CopyInventory inventory, CopyDetail detail, CancellationToken token)
    {
        var identity = detail.Identity;
        var scopePeers = inventory.Copies.Where(x => x.Identity.Scope == identity.Scope).ToArray();
        var sameScope = scopePeers.Length > 1;
        if (!detail.Offers.Contains(item.AvailableVersion, StringComparer.Ordinal)) return (null, LocalizationService.Text(
            "WinGet non offre questa versione per la copia selezionata.", "WinGet does not offer this target for the selected copy."));
        if (manifest is null || WinGetInstallerMetadata.Parse(manifest) is not { } metadata ||
            metadata.Id != item.Id || metadata.Version != item.AvailableVersion ||
            !IsSupportedClientVersion(item.WinGetClientVersion) || PythonBurnTransitionService.IsCandidate(item.Id)) return (null, UnprovenRecipe());
        var exactName = sameScope && scopePeers.Count(x => x.Identity.Name.Equals(identity.Name, StringComparison.OrdinalIgnoreCase)) == 1 &&
            await WinGetClientContract.SupportsNamedUpgradeAsync(item.WinGetClientVersion, execute, token).ConfigureAwait(false)
            ? identity.Name : null;
        var useLocalId = sameScope && exactName is null;
        var observed = useLocalId ? null : await ReadSelectedIdentity(item.Id, item.Source, identity.Scope, exactName, token,
            requiredOffer: item.AvailableVersion).ConfigureAwait(false);
        if (observed != identity)
        {
            useLocalId = true;
            exactName = null;
            observed = await ReadSelectedIdentity(item.Id, item.Source, identity.Scope, null, token, identity.LocalId,
                item.AvailableVersion).ConfigureAwait(false);
        }
        if (observed != identity)
            return (null, LocalizationService.Text("Il selettore esatto di WinGet non restituisce questa singola copia.",
                "The exact WinGet selector does not return this single copy."));
        var copy = readCopyEvidence?.Invoke(identity.LocalId);
        if (copy is null || !WinGetCopyEvidenceReader.Valid(copy) || copy.UnspecifiedScope ||
            registrationExists?.Invoke(identity.LocalId) != true) return (null, UnprovenRecipe());
        var selection = Select(manifest, item.Id, item.AvailableVersion, identity.Scope, identity.Architecture, identity.LocalId);
        var installedType = "";
        if (selection is null && ExactCopyRecipe(metadata, item.Id, identity.Version, item.AvailableVersion, identity, copy) is { } recipe)
        {
            installedType = identity.InstallerType;
            selection = (recipe.Type, WinGetUpgradeSafety.Safe);
        }
        if (selection is not { Safety: WinGetUpgradeSafety.Safe } selected || identity.InstallerType.Length == 0 ||
            !InstalledTechnologyMatches(identity.InstallerType, selected.Type))
        {
            var types = metadata.Installers.Where(x => x.Scope == identity.Scope && x.Architecture == identity.Architecture)
                .Select(x => x.Type).Distinct(StringComparer.Ordinal).ToArray();
            if (types is [var targetType] && !InstalledTechnologyMatches(identity.InstallerType, targetType))
                return (null, LocalizationService.Text($"Copia installata di tipo {identity.InstallerType}; il target richiede {targetType}.",
                    $"The installed copy uses {identity.InstallerType}; the target requires {targetType}."));
            if (sameScope && copy.MsiRegistration is not null)
                return (null, LocalizationService.Text("Il ProductCode MSI cambia e la sostituzione di questa sola copia non è dimostrata.",
                    "The MSI product code changes and replacement of just this installation is unproven."));
            return (null, UnprovenRecipe());
        }
        if (LocaleRejection(metadata, identity) is { } localeReason) return (null, localeReason);
        var recipes = metadata.DispatchRecipes(identity.Scope, selected.Type, identity.Architecture);
        // A same-scope selector identifies the registered app; the installer must also bind to its product key.
        if (recipes.Length == 0 || recipes.Any(r => r.HasDependencies || r.Scope != identity.Scope || r.Type != selected.Type ||
            sameScope && !r.ProductCode.Equals(identity.LocalId.Split('\\', 4).Last(), StringComparison.OrdinalIgnoreCase)))
            return (null, sameScope ? LocalizationService.Text("WinGet identifica la copia, ma l’installer non vincola l’aggiornamento a questa registrazione nello stesso ambito.",
                "WinGet identifies the copy, but the installer does not bind this upgrade to its registration within the same scope.") : UnprovenRecipe());
        // An EXE manifest's ProductCode helps catalog correlation; the executable does not receive it.
        // Windows Installer itself targets its registered ProductCode for a same-product update.
        if (sameScope && (copy.MsiRegistration is null || selected.Type is not ("msi" or "wix")))
            return (null, UnprovenRecipe());
        var siblings = SiblingsDigest(inventory, identity);
        if (siblings is null) return (null, IncompleteCopyList());
        var binding = new WinGetScopeBinding(identity.Scope, identity.LocalId, inventory.Sid, item.WinGetClientVersion,
            Digest(manifest), selected.Type, identity.Architecture, selected.Safety.ToString(),
            BoundElevation(metadata, identity.Scope, selected.Type, identity.Architecture), CopyEvidence: copy,
            InstalledType: installedType, RegisteredInstallerCategory: identity.InstallerType,
            CopySelection: new(inventory.Copies.Length, siblings, exactName, useLocalId));
        if (selected.Type is "msi" or "wix")
        {
            if (copy.MsiRegistration is not { } registration) return (null, UnprovenRecipe());
            var old = MsiRegistrationReader.WithPackageArchitecture(registration);
            if (readMsiPackage is null || recipes is not [var msi] || msi.HasExecutionSwitches ||
                msi.Custom.Length > 0 || identity.Scope != "machine" || old.Context != 4 ||
                !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false))
                return (null, UnprovenRecipe());
            var target = await readMsiPackage(msi.Url, msi.Hash, token).ConfigureAwait(false);
            if (target is not { SafeForSameProductCopies: true } || !MsiPackageFacts.SameCode(target.ProductCode, old.ProductCode) || !MsiPackageFacts.IsCode(target.PackageCode) ||
                MsiPackageFacts.SameCode(target.PackageCode, old.PackageCode) || target.AllUsers != "1" || target.Language != old.Language ||
                target.Architecture != identity.Architecture || old.PackageArchitecture != target.Architecture ||
                SoftwareVersionEvidence.Compare(target.ProductVersion, item.AvailableVersion) != SoftwareVersionRelation.Equal ||
                target.Rules.Any(rule => (rule.Attributes & 2) == 0)) return (null, UnprovenRecipe());
            binding = binding with { CopySelection = binding.CopySelection! with { TargetMsiPackageCode = target.PackageCode } };
        }
        if (!ValidBinding(binding) || CertainlyLowerTarget(item.AvailableVersion, binding, metadata, copy) ||
            PreparedCopyIsCurrent(binding, manifest, item.AvailableVersion)) return (null, UnprovenRecipe());
        var selectedItem = ForCopy(item, identity, item.AvailableVersion);
        selectedItem.WinGetBinding = binding;
        WinGetManifestSafetyService.ApplyInstallationRequirements(selectedItem, AssessRequirements(metadata, item.Id,
            item.AvailableVersion, architecture, identity.Scope, binding, windowsVersion, (isAdministrator ?? CurrentIsAdministrator)()));
        if (!selectedItem.CanInstall) return (null, selectedItem.ResultDetails);
        if (readSid() != inventory.Sid || readCopyEvidence?.Invoke(identity.LocalId) != copy ||
            SiblingsDigest(inventory, identity) != siblings || !await ClientMatches(item.WinGetClientVersion, token).ConfigureAwait(false))
            return (null, IncompleteCopyList());
        return (selectedItem, "");
    }

    internal async Task<IReadOnlyList<WinGetCopyChoice>> DescribeCopiesAsync(UpdateItem item, string? manifest,
        IReadOnlyList<WinGetPackageRow> rows, CancellationToken token)
    {
        var inventory = await ReadCopyInventory(item.Id, item.Source, rows, token).ConfigureAwait(false);
        if (inventory is null) return item.CopyChoices;
        var choices = new List<WinGetCopyChoice>();
        foreach (var detail in inventory.Copies)
        {
            var id = detail.Identity;
            var target = detail.Offers.Count == 1 && WinGetService.IsExactPackageVersion(detail.Offers[0]) ?
                detail.Offers[0] : item.AvailableVersion;
            var targetManifest = target == item.AvailableVersion ? manifest :
                await readManifest(item.Id, target, token).ConfigureAwait(false);
            var (prepared, reason) = await PrepareOneCopy(ForCopy(item, id, target), targetManifest, inventory, detail, token).ConfigureAwait(false);
            choices.Add(new(id.Name, id.Version, id.Scope, id.Architecture, id.LocalId, reason)
                { AvailableVersion = target, ObservedBinding = prepared?.WinGetBinding });
        }
        return choices;
    }

    internal async Task<UpdateItem?> ResolveSelectedCopyAsync(UpdateItem item, string localId, string manifest,
        IReadOnlyList<WinGetPackageRow>? rows, CancellationToken token, string? target = null)
    {
        var inventory = await ReadCopyInventory(item.Id, item.Source, rows, token).ConfigureAwait(false);
        if (inventory?.Copies.SingleOrDefault(x => x.Identity.LocalId == localId) is not { } selected) return null;
        var candidate = ForCopy(item, selected.Identity, target ?? item.AvailableVersion);
        var (updated, _) = await PrepareOneCopy(candidate, manifest, inventory, selected, token).ConfigureAwait(false);
        return updated;
    }

    private async Task<bool> SiblingsUnchanged(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        var inventory = await ReadCopyInventory(item.Id, item.Source, null, token).ConfigureAwait(false);
        return inventory is not null && binding.CopySelection is { } proof && inventory.Sid == binding.AccountSid &&
            inventory.Copies.Length == proof.CopyCount &&
            inventory.Copies.SingleOrDefault(x => x.Identity.LocalId == binding.LocalId) is { } selected &&
            selected.Identity.Scope == binding.Scope && selected.Identity.Architecture == binding.Architecture &&
            SiblingsDigest(inventory, selected.Identity) == proof.SiblingsSha256;
    }

    internal async Task<bool> SelectedDispatchStillCurrentAsync(PlanItem item, CancellationToken token)
    {
        if (item.WinGetBinding is not { CopySelection: { } proof } binding || item.ChosenLocalId != binding.LocalId ||
            !ValidBinding(binding) || !await SiblingsUnchanged(item, binding, token).ConfigureAwait(false)) return false;
        var identity = await ReadSelectedIdentity(item.Id, item.Source, binding.Scope, proof.ExactName, token,
            proof.UseLocalId ? binding.LocalId : null, item.AvailableVersion).ConfigureAwait(false);
        return identity is not null && identity.LocalId == binding.LocalId && identity.Name == item.Name &&
            identity.Version == item.InstalledVersion && identity.Scope == binding.Scope && identity.Architecture == binding.Architecture &&
            MatchesRegisteredCategory(binding, identity.InstallerType) && readCopyEvidence?.Invoke(binding.LocalId) == binding.CopyEvidence &&
            readSid() == binding.AccountSid;
    }
}
