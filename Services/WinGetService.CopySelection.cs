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

    public async Task<UpdateItem?> SelectCopyAsync(UpdateItem item, WinGetCopyChoice choice, CancellationToken token, bool silent = true)
    {
        if (item.PackageOperation != PackageOperations.Upgrade || !WinGetScopeGuard.IsOfficialSource(item.Source) ||
            !choice.Eligible || choice.ObservedBinding is null || !item.CopyChoices.Contains(choice)) return null;
        if (!IsExactPackageVersion(choice.AvailableVersion)) return null;
        var manifest = await _manifestSafety.ReadVersionManifestAsync(item.Id, choice.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null) return null;
        var prepared = await _manifestSafety.GuardFor(_execute).ResolveSelectedCopyAsync(item, choice.LocalId, manifest, null, token, choice.AvailableVersion)
            .ConfigureAwait(false);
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
