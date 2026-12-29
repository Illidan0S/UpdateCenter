using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    internal sealed record CopyDetail(InstalledIdentity Identity, IReadOnlyList<string> Offers);
    private sealed record CopyInventory(CopyDetail[] Copies, string Sid, WinGetPackageRow[] Rows, bool Automatic = false);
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
        binding.LocalId is not (CursorLegacyLocal or CrystalLegacyLocal) &&
        (binding.LocalId != CursorLocal || CursorBinding(binding)) &&
        (binding.LocalId != CrystalLocal || CrystalBinding(binding)) &&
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
        if (id == CursorId || id == CrystalId)
        {
            // Resolve the complete pair by ID. A name filter can miss the older
            // registration and can also correlate both rows to a single name.
            var result = await execute(IdentityArguments(id, source, ""), token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            var pair = result.Success ? ParseCopyDetails(result.StandardOutput, id).ToArray() : [];
            if (matching.Length != 2 || pair.Length != 2 || !(id == CursorId ? CursorPair(pair) : CrystalPair(pair)) || readSid() != sid ||
                pair.Any(d => matching.Count(row => row.Name == d.Identity.Name &&
                    row.InstalledVersion == d.Identity.Version) != 1)) return null;
            return new(pair, sid, matching);
        }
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
        return new(copies.ToArray(), sid, matching);
    }

    private enum ReviewedSibling { None, SharedExecutable, SeparateInstallation }

    // Both reviewed relationships require the matching pair, local evidence and
    // a verified legacy hash in SiblingsDigest before a binding can be returned.
    private static ReviewedSibling Relationship(string chosen, string other) => (chosen, other) switch
    {
        (CursorLocal, CursorLegacyLocal) => ReviewedSibling.SharedExecutable,
        (CrystalLocal, CrystalLegacyLocal) => ReviewedSibling.SeparateInstallation,
        _ => ReviewedSibling.None
    };

    private string? SiblingsDigest(CopyInventory inventory, InstalledIdentity chosen)
    {
        var facts = new List<object>();
        foreach (var other in inventory.Copies.Select(x => x.Identity).Where(x => x.LocalId != chosen.LocalId)
                     .OrderBy(x => x.LocalId, StringComparer.Ordinal))
        {
            var version = readDisplayVersion?.Invoke(other.LocalId);
            if (registrationExists?.Invoke(other.LocalId) != true || string.IsNullOrWhiteSpace(version)) return null;
            if (Relationship(chosen.LocalId, other.LocalId) != ReviewedSibling.None)
            {
                var legacyHash = chosen.LocalId == CursorLocal ? CursorLegacyHash() : CrystalLegacyHash();
                if (version != other.Version || legacyHash is not { Length: 64 } || !Regex.IsMatch(legacyHash, "^[A-F0-9]{64}$")) return null;
                facts.Add(new { other, version, legacyHash });
                continue;
            }
            facts.Add(new { other, version, evidence = readCopyEvidence?.Invoke(other.LocalId) });
        }
        return Digest(JsonSerializer.Serialize(facts));
    }

    private WinGetCopyEvidence? ReadSelectedCopyEvidence(WinGetScopeBinding binding) =>
        (binding.CopySelection, binding.LocalId) switch
        {
            (not null, CursorLocal) => CursorProduct(),
            (not null, CrystalLocal) => CrystalProduct(),
            _ => readCopyEvidence?.Invoke(binding.LocalId)
        };

    private async Task<InstalledIdentity?> ReadSelectedIdentity(string id, string source, string scope, string? name,
        CancellationToken token, string? localId = null, string? requiredOffer = null)
    {
        var args = new List<string> { "list", "--id", localId ?? id, "--exact", "--source", source, "--scope", scope };
        if (name is not null) args.AddRange(["--name", name]);
        args.AddRange(["--details", "--disable-interactivity", "--nowarn"]);
        var result = await execute(args, token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        return result.Success && ParseCopyDetails(result.StandardOutput, id) is [var only] &&
            (requiredOffer is null || only.Offers.Contains(requiredOffer, StringComparer.Ordinal) &&
                (id is not (CursorId or CrystalId) || only.Offers.Count == 1)) ? only.Identity : null;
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
        var cursor = sameScope && item.Id == CursorId && CursorPair(inventory.Copies);
        var crystal = sameScope && item.Id == CrystalId && CrystalPair(inventory.Copies);
        if (item.Id == CursorId && !cursor || item.Id == CrystalId && !crystal) return (null, UnprovenRecipe());
        if (cursor && identity.LocalId != CursorLocal)
            return (null, LocalizationService.Text("Questa registrazione precedente non può essere aggiornata separatamente.",
                "This older registration cannot be updated separately."));
        if (crystal && identity.LocalId != CrystalLocal)
            return (null, LocalizationService.Text("Questa versione deve rimanere separata dalla versione più recente.",
                "This version must remain separate from the newer version."));
        if (crystal && !await WinGetClientContract.SupportsInstallerOverrideAsync(item.WinGetClientVersion, execute, token)
            .ConfigureAwait(false)) return (null, UnprovenRecipe());
        var exactName = sameScope && !cursor && !crystal && scopePeers.Count(x => x.Identity.Name.Equals(identity.Name, StringComparison.OrdinalIgnoreCase)) == 1 &&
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
        var copy = cursor ? CursorProduct() : crystal ? CrystalProduct() : readCopyEvidence?.Invoke(identity.LocalId);
        if (copy is null || !WinGetCopyEvidenceReader.Valid(copy) || copy.UnspecifiedScope ||
            registrationExists?.Invoke(identity.LocalId) != true) return (null, UnprovenRecipe());
        var selection = Select(manifest, item.Id, item.AvailableVersion, identity.Scope, identity.Architecture, identity.LocalId);
        var installedType = "";
        if (crystal)
        {
            selection ??= ("inno", WinGetUpgradeSafety.Safe);
            installedType = "exe";
        }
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
            sameScope && !(crystal && r.ProductCode.Length == 0) &&
            !r.ProductCode.Equals(identity.LocalId.Split('\\', 4).Last(), StringComparison.OrdinalIgnoreCase)))
            return (null, sameScope ? LocalizationService.Text("WinGet identifica la copia, ma l’installer non vincola l’aggiornamento a questa registrazione nello stesso ambito.",
                "WinGet identifies the copy, but the installer does not bind this upgrade to its registration within the same scope.") : UnprovenRecipe());
        // An EXE manifest's ProductCode helps catalog correlation; the executable does not receive it.
        // Windows Installer itself targets its registered ProductCode for a same-product update.
        if (sameScope && !cursor && !crystal && (copy.MsiRegistration is null || selected.Type is not ("msi" or "wix")))
            return (null, UnprovenRecipe());
        var siblings = SiblingsDigest(inventory, identity);
        if (siblings is null) return (null, IncompleteCopyList());
        var binding = new WinGetScopeBinding(identity.Scope, identity.LocalId, inventory.Sid, item.WinGetClientVersion,
            Digest(manifest), selected.Type, identity.Architecture, selected.Safety.ToString(),
            BoundElevation(metadata, identity.Scope, selected.Type, identity.Architecture), CopyEvidence: copy,
            InstalledType: installedType, RegisteredInstallerCategory: identity.InstallerType,
            CopySelection: new(inventory.Copies.Length, siblings, exactName, useLocalId));
        if ((cursor || crystal) && (!(cursor ? CursorRecipe(item, binding, detail, manifest, recipes)
                                                : CrystalRecipe(item, binding, detail, manifest, recipes)) ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false)))
            return (null, UnprovenRecipe());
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
        if (readSid() != inventory.Sid || ReadSelectedCopyEvidence(binding) != copy ||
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
        if (choices.Where(x => x.ObservedBinding is not null).ToArray() is [var active])
        {
            var index = choices.IndexOf(active);
            if (OnlyTarget(inventory, inventory.Copies[index], active.AvailableVersion))
                choices[index] = active with { SoleTargetVerified = true };
            for (var i = 0; i < choices.Count; ++i)
                if (Relationship(active.LocalId, choices[i].LocalId) == ReviewedSibling.SharedExecutable)
                    choices[i] = choices[i] with { SharesExecutable = true };
        }
        return choices;
    }

    // One apparent option is insufficient. Every other registration must be
    // independently excluded, never merely missing a manifest or failing a probe.
    private bool OnlyTarget(CopyInventory inventory, CopyDetail chosen, string target)
    {
        if (chosen.Offers is not [var offer] || offer != target ||
            inventory.Rows.Any(row => row.AvailableVersion.Length != 0 && row.AvailableVersion != target)) return false;
        foreach (var other in inventory.Copies.Where(x => x.Identity.LocalId != chosen.Identity.LocalId))
        {
            if (Relationship(chosen.Identity.LocalId, other.Identity.LocalId) != ReviewedSibling.None)
            {
                if (other.Offers.Count > 1 || other.Offers.Count == 1 && other.Offers[0] != target) return false;
                continue;
            }
            // A sibling already at the exact offered version is not a target.
            // No offer alone could equally mean an incomplete provider response.
            var id = other.Identity.LocalId;
            if (other.Offers.Count != 0 || other.Identity.Version != target || readDisplayVersion?.Invoke(id) != target ||
                readCopyEvidence?.Invoke(id) is not { UnspecifiedScope: false } evidence ||
                evidence.DisplayVersion != target || !WinGetCopyEvidenceReader.Valid(evidence)) return false;
        }
        return true;
    }

    // Domain-separate an automatic choice from the existing explicit selection
    // proof. The full sibling digest remains bound, with no change to plan JSON.
    private static string AutomaticDigest(string siblings) => Digest("SoleWinGetCopy/v1/" + siblings);

    internal static WinGetScopeBinding AutomaticCopyBinding(WinGetScopeBinding binding) =>
        binding.CopySelection is { } proof ? binding with
        {
            CopySelection = proof with { SiblingsSha256 = AutomaticDigest(proof.SiblingsSha256) }
        } : throw new InvalidOperationException("Missing copy selection proof.");

    private bool SiblingsMatch(CopyInventory inventory, InstalledIdentity identity, WinGetCopySelectionBinding proof) =>
        SiblingsDigest(inventory, identity) is { } siblings &&
        (inventory.Automatic ? AutomaticDigest(siblings) : siblings) == proof.SiblingsSha256;

    internal async Task<UpdateItem?> ResolveSelectedCopyAsync(UpdateItem item, string localId, string manifest,
        IReadOnlyList<WinGetPackageRow>? rows, CancellationToken token, string? target = null, bool requireOnlyTarget = false,
        WinGetScopeBinding? approved = null, bool preflight = false)
    {
        var inventory = await ReadCopyInventory(item.Id, item.Source, rows, token).ConfigureAwait(false);
        if (inventory?.Copies.SingleOrDefault(x => x.Identity.LocalId == localId) is not { } selected) return null;
        var candidate = ForCopy(item, selected.Identity, target ?? item.AvailableVersion);
        if (requireOnlyTarget && !OnlyTarget(inventory, selected, candidate.AvailableVersion)) return null;
        var (updated, _) = await PrepareOneCopy(candidate, manifest, inventory, selected, token).ConfigureAwait(false);
        if (approved is not null && updated?.WinGetBinding is { CopySelection: not null } current && current != approved)
        {
            if (AutomaticCopyBinding(current) != approved || !OnlyTarget(inventory, selected, candidate.AvailableVersion) ||
                preflight && !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, candidate.AvailableVersion,
                    localId, execute, token).ConfigureAwait(false)) return null;
            updated.WinGetBinding = approved;
        }
        return updated;
    }

    private async Task<bool> SiblingsUnchanged(PlanItem item, WinGetScopeBinding binding, CancellationToken token) =>
        await ReadUnchangedInventoryAsync(item, binding, token).ConfigureAwait(false) is not null;

    private async Task<CopyInventory?> ReadUnchangedInventoryAsync(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        var inventory = await ReadCopyInventory(item.Id, item.Source, null, token).ConfigureAwait(false);
        if (inventory is null || binding.CopySelection is not { } proof || inventory.Sid != binding.AccountSid ||
            inventory.Copies.Length != proof.CopyCount ||
            inventory.Copies.SingleOrDefault(x => x.Identity.LocalId == binding.LocalId) is not { } selected ||
            selected.Identity.Scope != binding.Scope || selected.Identity.Architecture != binding.Architecture ||
            SiblingsDigest(inventory, selected.Identity) is not { } siblings) return null;
        // After installation the offer will normally have disappeared. Always
        // verify the preserved copies, but only require a live offer before launch.
        if (siblings == proof.SiblingsSha256) return inventory;
        return AutomaticDigest(siblings) == proof.SiblingsSha256 ? inventory with { Automatic = true } : null;
    }

    internal async Task<bool> SelectedDispatchStillCurrentAsync(PlanItem item, CancellationToken token,
        WinGetCommand? pinReader = null)
    {
        if (item.WinGetBinding is not { CopySelection: { } proof } binding || item.ChosenLocalId != binding.LocalId ||
            !ValidBinding(binding)) return false;
        if (item.Id is CursorId or CrystalId || binding.LocalId is CursorLocal or CrystalLocal)
        {
            if (item.PackageOperation != PackageOperations.Upgrade || !IsOfficialSource(item.Source) ||
                (item.Id, binding.LocalId) is not ((CursorId, CursorLocal) or (CrystalId, CrystalLocal))) return false;
            using var source = WinGetCommunitySource.Observe(execute, token);
            var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
            if (manifest is null || Digest(manifest) != binding.ManifestSha256) return false;
            // Repeat the catalog payload, account, privileges and installer checks
            // before the final two live reads of the sibling and selected key.
            var selected = await ResolveSelectedCopyAsync(new RunnerPlanItem(item).ToUpdateItem(), binding.LocalId,
                manifest, null, token, approved: binding).ConfigureAwait(false);
            if (selected is null || selected.WinGetBinding != binding || selected.Name != item.Name ||
                selected.InstalledVersion != item.InstalledVersion) return false;
        }
        var inventory = await ReadUnchangedInventoryAsync(item, binding, token).ConfigureAwait(false);
        if (inventory is null) return false;
        var identity = await ReadSelectedIdentity(item.Id, item.Source, binding.Scope, proof.ExactName, token,
            proof.UseLocalId ? binding.LocalId : null, item.AvailableVersion).ConfigureAwait(false);
        if (inventory.Automatic && (!OnlyTarget(inventory,
                inventory.Copies.Single(x => x.Identity.LocalId == binding.LocalId), item.AvailableVersion) ||
            !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, binding.LocalId,
                pinReader ?? execute, token).ConfigureAwait(false))) return false;
        return identity is not null && identity.LocalId == binding.LocalId && identity.Name == item.Name &&
            identity.Version == item.InstalledVersion && identity.Scope == binding.Scope && identity.Architecture == binding.Architecture &&
            MatchesRegisteredCategory(binding, identity.InstallerType) && ReadSelectedCopyEvidence(binding) == binding.CopyEvidence &&
            (!inventory.Automatic && item.Id is not (CursorId or CrystalId) || SiblingsMatch(inventory, identity, proof)) &&
            readSid() == binding.AccountSid;
    }
}
