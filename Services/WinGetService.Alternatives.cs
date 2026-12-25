using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed partial class WinGetService
{
    private async Task ResolveAlternativesAsync(UpdateItem[] items, HashSet<UpdateItem> incompatible,
        WinGetCommand read, CancellationToken token)
    {
        var suppressions = WinGetApplicabilityStore.ReadForScan();
        const string suppressedIt = "WinGet ha già rifiutato questa destinazione per la stessa copia e lo stesso manifest.";
        const string suppressedEn = "WinGet previously rejected this target for the same installation and manifest.";
        var suppressionReason = LocalizationService.Text(suppressedIt, suppressedEn);
        var pins = new Lazy<Task<ProcessResult>>(() =>
            read(["pin", "list", "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(30)));
        WinGetCommand cachedPins = (args, ct, timeout) =>
            args is ["pin", "list", "--disable-interactivity", "--nowarn"] ? pins.Value : read(args, ct, timeout);

        await Parallel.ForEachAsync(Enumerable.Range(0, items.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (index, ct) =>
        {
            var latest = items[index];
            if (latest.PackageOperation != PackageOperations.Upgrade || !WinGetScopeGuard.IsOfficialSource(latest.Source)) return;
            if (latest.HasCopyChoices)
            {
                var hadChoices = latest.CopyChoices.Any(choice => choice.Eligible);
                latest.CopyChoices = latest.CopyChoices.Select(choice =>
                    choice.Eligible && WinGetApplicabilityStore.IsChoiceSuppressed(suppressions, latest, choice)
                        ? choice with { BlockReason = suppressionReason, ObservedBinding = null } : choice).ToArray();
                if (hadChoices && latest.CopyChoices.All(choice => !choice.Eligible))
                    latest.ResultDetails = LocalizationService.Text("Apri l’elenco delle copie per vedere cosa impedisce l’aggiornamento di ciascuna.",
                        "Open the installation list to see what prevents each upgrade.");
                return;
            }
            if (latest.CanInstall && WinGetApplicabilityStore.IsSuppressed(suppressions, latest))
            {
                latest.CanInstall = false;
                latest.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                latest.IsSelected = false;
                latest.ResultDetails = WinGetApplicabilityStore.IsHashRefusal(suppressions, latest)
                    ? LocalizationService.Translate(LocalizationService.InstallerHashMismatchMessage)
                    : suppressionReason;
            }
            else if (!incompatible.Contains(latest)) return;
            if (!latest.InstalledVersion.Split('.').All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return;
            try
            {
                var catalog = await read(["show", "--id", latest.Id, "--exact", "--source", latest.Source,
                    "--versions", "--disable-interactivity", "--nowarn"], ct, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
                if (!catalog.Success) return;
                var versions = AlternativeVersions(catalog.StandardOutput, latest.Id, latest.InstalledVersion, latest.AvailableVersion);
                if (versions.Count == 0) return;
                var installedManifest = await _manifestSafety.ReadInstalledManifestAsync(latest, ct).ConfigureAwait(false);
                if (installedManifest is null || !WinGetScopeGuard.HasAlternativeProduct(WinGetInstallerMetadata.Parse(installedManifest))) return;
                var pinBlocked = false;
                foreach (var version in versions)
                {
                    ct.ThrowIfCancellationRequested();
                    var candidate = new UpdateItem
                    {
                        Id = latest.Id, Name = latest.Name, Kind = latest.Kind, Source = latest.Source,
                        InstalledVersion = latest.InstalledVersion, AvailableVersion = version,
                        WinGetClientVersion = latest.WinGetClientVersion, Publisher = latest.Publisher,
                        RequiresRestart = latest.RequiresRestart, IsImportant = latest.IsImportant, IsOptional = latest.IsOptional
                    };
                    if (!await _manifestSafety.PrepareAlternativeAsync(candidate, installedManifest, read, ct).ConfigureAwait(false) ||
                        WinGetApplicabilityStore.IsSuppressed(suppressions, candidate)) continue;
                    if (!await WinGetAlternativePins.AllowsAsync(candidate.Id, candidate.Source, version,
                        candidate.WinGetBinding!.LocalId, cachedPins, ct).ConfigureAwait(false))
                    {
                        pinBlocked = true;
                        continue;
                    }
                    candidate.ResultDetails = LocalizationService.Compose(
                        LocalizationService.Text($"Versione compatibile {version}. ", $"Compatible version {version}. "),
                        candidate.ResultDetails, Environment.NewLine,
                        LocalizationService.Text($"Versione {latest.AvailableVersion} esclusa. ",
                            $"Version {latest.AvailableVersion} was excluded. "), latest.ResultDetails);
                    items[index] = candidate;
                    return;
                }
                if (pinBlocked) latest.ResultDetails = LocalizationService.Compose(latest.ResultDetails, " ", AlternativePinRejection());
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                ct.ThrowIfCancellationRequested();
                LogService.Write($"Versioni alternative WinGet non verificabili per {latest.Id}.", ex);
            }
        }).ConfigureAwait(false);
    }

    internal static string AlternativePinRejection() => LocalizationService.Text(
        "I vincoli di versione di WinGet non consentono di confermare questa alternativa.",
        "WinGet pin constraints do not allow this alternative to be confirmed.");

    internal static IReadOnlyList<string> AlternativeVersions(string output, string id, string installed, string offered)
    {
        var lines = Normalize(output).Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var divider = Array.FindIndex(lines, line => line.Length >= 3 && line.All(c => c == '-'));
        if (divider < 2 || !lines.Take(divider - 1).Any(line => line.EndsWith($"[{id}]", StringComparison.OrdinalIgnoreCase))) return [];
        var proposal = Array.IndexOf(lines, offered, divider + 1);
        if (proposal < 0) return [];
        // WinGet can list entries above a gated offer. For opaque versions its
        // order is the only upper bound. Only numeric, strictly newer targets
        // have an independent ordering relative to the installed copy.
        var versions = lines.Skip(proposal + 1).Distinct(StringComparer.Ordinal)
            .Where(v => IsExactPackageVersion(v) &&
                SoftwareVersionEvidence.Compare(v, installed) == SoftwareVersionRelation.Greater &&
                SoftwareVersionEvidence.Compare(v, offered) is SoftwareVersionRelation.Less or SoftwareVersionRelation.NotComparable)
            .ToList();
        versions.Sort((left, right) => SoftwareVersionEvidence.Compare(left, right) switch
        {
            SoftwareVersionRelation.Greater => -1,
            SoftwareVersionRelation.Less => 1,
            _ => 0
        });
        return versions;
    }
}
