using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed partial class WinGetService
{
    internal static async Task PrepareCopyChoicesAsync(UpdateItem item, IReadOnlyList<WinGetPackageRow> rows,
        WinGetScopeGuard guard, string? manifest, CancellationToken token)
    {
        try
        {
            item.CopyChoices = await guard.DescribeCopiesAsync(item, manifest, rows, token).ConfigureAwait(false);
            item.ResultDetails = item.CopyChoices.Any(x => x.Eligible)
                ? LocalizationService.Text("Scegli la copia da aggiornare.", "Choose the installation to update.")
                : LocalizationService.Text("Apri l’elenco delle copie per vedere cosa impedisce l’aggiornamento di ciascuna.",
                    "Open the installation list to see what prevents each upgrade.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        { LogService.Write("WinGet copy inventory unavailable.", ex); }
    }

    private async Task<UpdateItem> ResolveUniqueCopyAsync(UpdateItem item, WinGetCopyChoice choice,
        bool complete, bool silent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (complete && choice.SoleTargetVerified && item.WinGetClientIssue.Length == 0 &&
                choice.AvailableVersion == item.AvailableVersion &&
                choice.ObservedBinding?.CopySelection?.CopyCount == item.CopyChoices.Count &&
                await WinGetCommunitySource.IsCurrentAsync(token).ConfigureAwait(false) &&
                await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, choice.AvailableVersion, choice.LocalId, _execute, token)
                    .ConfigureAwait(false) &&
                await ResolveCopyAsync(item, choice, token, silent, requireOnlyTarget: true).ConfigureAwait(false) is { } selected)
            {
                token.ThrowIfCancellationRequested();
                selected.WinGetBinding = WinGetScopeGuard.AutomaticCopyBinding(selected.WinGetBinding!);
                selected.IsCopyAutoSelected = true;
                return selected;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception
            or IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException)
        { LogService.Write("WinGet unique copy verification unavailable.", ex); }

        token.ThrowIfCancellationRequested();
        // Keep the entire inventory available for inspection and a fresh recheck.
        // A failed probe must not turn an ambiguous set into a single radio button.
        var retry = LocalizationService.Text("Impossibile confermare una sola copia aggiornabile. Ricontrolla le installazioni.",
            "Could not confirm a single updatable installation. Check the installations again.");
        item.CopyChoices = item.CopyChoices.Select(c => c.Eligible
            ? c with { BlockReason = retry, ObservedBinding = null } : c with { SharesExecutable = false }).ToArray();
        item.Status = LocalizationService.Text("Verifica necessaria", "Check required");
        item.ResultDetails = retry;
        return item;
    }

    public Task<UpdateItem?> SelectCopyAsync(UpdateItem item, WinGetCopyChoice choice, CancellationToken token, bool silent = true) =>
        ResolveCopyAsync(item, choice, token, silent, requireOnlyTarget: false);

    private async Task<UpdateItem?> ResolveCopyAsync(UpdateItem item, WinGetCopyChoice choice, CancellationToken token,
        bool silent, bool requireOnlyTarget)
    {
        if (item.PackageOperation != PackageOperations.Upgrade || !WinGetScopeGuard.IsOfficialSource(item.Source) ||
            !choice.Eligible || choice.ObservedBinding is null || !item.CopyChoices.Contains(choice)) return null;
        if (!IsExactPackageVersion(choice.AvailableVersion)) return null;
        var manifest = await _manifestSafety.ReadVersionManifestAsync(item.Id, choice.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null) return null;
        var prepared = await _manifestSafety.GuardFor(_execute).ResolveSelectedCopyAsync(item, choice.LocalId,
            manifest, null, token, choice.AvailableVersion, requireOnlyTarget).ConfigureAwait(false);
        if (prepared is null || prepared.WinGetBinding != choice.ObservedBinding || prepared.Name != choice.Name ||
            prepared.InstalledVersion != choice.InstalledVersion) return null;
        if (WinGetApplicabilityStore.IsChoiceSuppressed(WinGetApplicabilityStore.ReadForScan(), item, choice) ||
            await _manifestSafety.RejectConflictAsync(prepared, WinGetInstallerMetadata.Parse(manifest), token).ConfigureAwait(false))
            return null;
        await CheckSelectionCapabilitiesAsync(prepared, silent, _execute, token).ConfigureAwait(false);
        if (!prepared.CanInstall) return null;
        prepared.CopyChoices = item.CopyChoices;
        prepared.SelectedCopy = choice;
        return prepared;
    }

    internal static async Task<bool> HasSingleInventoryRowAsync(PlanItem item, WinGetCommand execute, CancellationToken token)
    {
        var inventory = await execute(["list", "--accept-source-agreements", "--disable-interactivity", "--nowarn"],
            token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        if (!inventory.Success) return false;
        var rows = ParsePackageRows(inventory.StandardOutput)
            .Where(r => r.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        return rows is [var row] && MatchesInventory(row, item.Id, item.Name, item.InstalledVersion, item.Source);
    }
}
