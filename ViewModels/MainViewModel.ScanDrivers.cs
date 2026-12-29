using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    // In-memory only. A retry may keep successful branches if the observed physical
    // inventory is unchanged. Install, repair and a new scan invalidate the evidence.
    private sealed record DriverSnapshot(HardwareScanResult Hardware, DriverScanResult? Windows,
        OfficialDriverCatalogScanResult? Catalog);
    private DriverSnapshot? _driverEvidence;

    private static bool SameInventory(HardwareScanResult left, HardwareScanResult right)
    {
        if (left.BoardManufacturer != right.BoardManufacturer || left.BoardProduct != right.BoardProduct ||
            left.ComputerManufacturer != right.ComputerManufacturer || left.ComputerModel != right.ComputerModel ||
            left.CpuName != right.CpuName || left.CpuManufacturer != right.CpuManufacturer ||
            left.Instances.Count != right.Instances.Count) return false;
        foreach (var (a, b) in left.Instances.Zip(right.Instances))
        {
            if (a.DeviceId != b.DeviceId || a.Provider != b.Provider || a.InfName != b.InfName ||
                a.InstalledVersion != b.InstalledVersion || a.DriverDate != b.DriverDate ||
                a.DeviceErrorCode != b.DeviceErrorCode || a.DeviceClass != b.DeviceClass ||
                a.DriverService != b.DriverService || a.ParentId != b.ParentId || a.IsSigned != b.IsSigned ||
                a.IsUnbound != b.IsUnbound || a.Quantity != b.Quantity || a.MissingDriverName != b.MissingDriverName ||
                !a.HardwareIds.SequenceEqual(b.HardwareIds) || !a.CompatibleIds.SequenceEqual(b.CompatibleIds))
                return false;
        }
        return true;
    }

    private async Task CollectDriversAsync(HashSet<Source> requested, Task<HardwareScanResult?>? hardware,
        Task<QuickHardwareSnapshot>? combined, CancellationToken token)
    {
        Report(Source.Hardware, CheckState.Running);
        await SetScanPhaseAsync("Inventario di processore, chipset e driver installati…",
            "Inventorying processor, chipset and installed drivers…", token);
        var scan = await ReadInventoryAsync(hardware, combined, token);
        token.ThrowIfCancellationRequested();
        var previous = _driverEvidence;
        _driverEvidence = null;
        if (previous is null || scan is null || !SameInventory(previous.Hardware, scan))
        {
            previous = null;
            foreach (var source in DriverChecks)
            {
                if (source == Source.Manufacturer && _scans.Discovery is null) continue;
                if (requested.Add(source)) Report(source, CheckState.Waiting);
            }
            if (Updates.Any(x => x.Kind == UpdateKind.Driver)) ClearDriverUpdates();
        }
        else
        {
            // The trial policy can only revoke offers. A fresh Microsoft result requires
            // fresh local proposals if any were subject to the previous conflict veto.
            if (requested.Contains(Source.Windows) && previous.Catalog?.Updates.Count > 0)
                requested.Add(Source.Catalog);
            if (requested.Contains(Source.Windows))
                RemoveUpdates(x => x.Kind == UpdateKind.Driver && !x.IsVendorDriver);
            if (requested.Contains(Source.Catalog))
                RemoveUpdates(x => x.IsVendorDriver || previous.Catalog?.Updates.Contains(x) == true);
        }
        ClearDriverInventory();
        await SetScanPhaseAsync("Ricerca degli aggiornamenti driver…", "Searching for driver updates…", token);

        // Start WUA first. It writes availability fields on the raw rows, so local
        // conflict resolution must wait for it. OEM and deferred checks read identities.
        var offers = ReadOffersAsync(scan, previous, requested, token);
        var online = scan is not null && requested.Contains(Source.Manufacturer) && !token.IsCancellationRequested
            ? CollectManufacturerAsync(scan, token) : Task.FromResult<IReadOnlyList<OnlineFinding>>(previous?.Hardware.Online ?? []);
        var pending = token.IsCancellationRequested ? Task.CompletedTask :
            ResumePendingVerificationAsync(token, Task.FromResult(new QuickHardwareSnapshot(scan, null)),
                includeSoftware: requested.Contains(Source.Software));
        await Task.WhenAll(offers, online, pending);
        token.ThrowIfCancellationRequested();
        if (scan is null)
        {
            _inventoryQuery = InventoryQuery.Unavailable;
            if (requested.Contains(Source.Manufacturer)) Report(Source.Manufacturer, CheckState.Interrupted);
            Report(Source.Catalog, CheckState.Interrupted);
            OnPropertyChanged(nameof(InventoryCoverage));
        }
        else
        {
            var (windows, catalog) = await offers;
            scan.Online = await online;
            ApplyHardware(scan, windows, catalog, windowsAttempted: true, catalogFailed: catalog is null);
            _driverEvidence = new(scan, windows, catalog);
            ScanDiagnostics.Count("hardware.drivers", DriverCount);
            ScannedCount += DriverCount;
        }
        HardwareCheckStatus = InventoryCoverage;
        if (_checks.GetValueOrDefault(Source.Software)?.State == CheckState.Running)
            CurrentItemText = T("Ricerca degli aggiornamenti software…", "Searching for software updates…");
    }

    private async Task<HardwareScanResult?> ReadInventoryAsync(Task<HardwareScanResult?>? hardware,
        Task<QuickHardwareSnapshot>? combined, CancellationToken token)
    {
        try
        {
            HardwareScanResult? result = null;
            if (combined is not null || hardware is not null)
                result = await AwaitInventoryAsync(hardware, combined, token);
            token.ThrowIfCancellationRequested();
            ScanDiagnostics.Count("hardware.snapshot-reused", result is null ? 0 : 1);
            result ??= await ScanDiagnostics.ObserveAsync("provider.hardware-fallback", () => _scans.Hardware(token), token);
            token.ThrowIfCancellationRequested();
            Report(Source.Hardware, CheckState.Complete);
            return result;
        }
        catch (Exception ex) { SourceError(Source.Hardware, ex, token); return null; }
    }

    private static async Task<HardwareScanResult?> AwaitInventoryAsync(Task<HardwareScanResult?>? hardware,
        Task<QuickHardwareSnapshot>? combined, CancellationToken token)
    {
        // Measure the provider wait, not the delay before the WPF dispatcher is available
        // to publish another batch. The caller resumes on the dispatcher as usual.
        using var wait = ScanDiagnostics.Begin("wait.quick-hardware", token);
        var result = combined is not null
            ? (await combined.ConfigureAwait(false)).Hardware : await hardware!.ConfigureAwait(false);
        wait?.CompleteProviderWait(combined is not null ? "provider.quick-hardware" : "quick.hardware");
        return result;
    }

    private async Task<(DriverScanResult? Windows, OfficialDriverCatalogScanResult? Catalog)> ReadOffersAsync(
        HardwareScanResult? scan, DriverSnapshot? previous, HashSet<Source> requested, CancellationToken token)
    {
        var windows = previous?.Windows;
        var catalog = previous?.Catalog;
        if (requested.Contains(Source.Windows))
        {
            Report(Source.Windows, CheckState.Running);
            try
            {
                var response = await ScanDiagnostics.ObserveAsync("provider.windows-update",
                    () => _scans.Drivers(token, scan?.Instances), token);
                token.ThrowIfCancellationRequested();
                windows = CurrentRevisions(response);
                ScanDiagnostics.Count("windows-update.returned", response.Updates.Count);
                ScanDiagnostics.Count("windows-update.superseded", response.Updates.Count - windows.Updates.Count);
                ScanDiagnostics.Count("windows-update.source-warnings", windows.SourceWarnings.Count);
                await AddScanUpdatesAsync(windows.Updates, token);
                ScannedCount += response.Updates.Count;
                if (windows.SourceWarnings.Count > 0)
                    Report(Source.Windows, CheckState.Incomplete, T("Alcune sorgenti driver Microsoft non erano disponibili.",
                        "Some Microsoft driver sources were unavailable."));
                else Report(Source.Windows, CheckState.Complete);
            }
            catch (Exception ex)
            {
                windows = null;
                SourceError(Source.Windows, ex, token);
            }
        }
        if (scan is not null && requested.Contains(Source.Catalog))
        {
            token.ThrowIfCancellationRequested();
            await SetScanPhaseAsync("Confronto con il catalogo verificato dei produttori…",
                "Comparing with the verified manufacturer catalog…", token);
            Report(Source.Catalog, CheckState.Running);
            try
            {
                catalog = await ScanDiagnostics.ObserveAsync("provider.catalog", () => _scans.Catalog(scan.Instances, token), token);
                token.ThrowIfCancellationRequested();
                DriverTrial.Filter(catalog.Updates);
                OfficialDriverPolicy.ResolveSources(catalog.Updates, windows?.Updates ?? [], scan.Instances,
                    windows?.SourceWarnings.Count == 0 && catalog.Warnings.Count == 0);
                ScanDiagnostics.Count("catalog.returned", catalog.Updates.Count);
                ScanDiagnostics.Count("catalog.warnings", catalog.Warnings.Count);
                await AddScanUpdatesAsync(catalog.Updates, token);
                ScannedCount += catalog.Updates.Count;
                if (catalog.Warnings.Count > 0)
                    Report(Source.Catalog, CheckState.Incomplete, T("Alcune voci del catalogo driver sono state scartate perché non verificabili.",
                        "Some driver catalog entries could not be verified and were discarded."));
                else Report(Source.Catalog, CheckState.Complete);
            }
            catch (Exception ex)
            {
                catalog = null;
                SourceError(Source.Catalog, ex, token);
            }
        }
        return (windows, catalog);
    }

    private async Task<IReadOnlyList<OnlineFinding>> CollectManufacturerAsync(HardwareScanResult scan, CancellationToken token)
    {
        Report(Source.Manufacturer, CheckState.Running);
        var findings = await ScanDiagnostics.ObserveAsync("provider.manufacturer", () => DiscoverAsync(scan, token), token);
        token.ThrowIfCancellationRequested();
        var failed = findings.Count(x => x.State == OnlineState.Failed);
        ScanDiagnostics.Count("manufacturer.failures", failed);
        if (failed > 0)
            Report(Source.Manufacturer, CheckState.Incomplete, T("Verifica incompleta sul sito di un produttore.",
                "A manufacturer check was incomplete."));
        else Report(Source.Manufacturer, CheckState.Complete);
        return findings;
    }

    private void RetireSupersededDrivers(DriverScanResult response)
    {
        // A partial refresh cannot certify the absence of an offer. Replace only a
        // strictly older revision of the same Microsoft identity, without transferring
        // a selection or discarding error details for unrelated or unchanged rows.
        var superseded = new HashSet<UpdateItem>();
        var offers = response.Updates.Where(x => x.Kind == UpdateKind.Driver && !x.IsVendorDriver &&
            !string.IsNullOrEmpty(x.WindowsUpdateId)).ToLookup(x => x.WindowsUpdateId!, StringComparer.OrdinalIgnoreCase);
        foreach (var old in Updates.Where(x => x.Kind == UpdateKind.Driver && !x.IsVendorDriver &&
            !string.IsNullOrEmpty(x.WindowsUpdateId)))
        {
            var newer = offers[old.WindowsUpdateId!].FirstOrDefault(x =>
                string.Equals(x.Id, old.Id, StringComparison.OrdinalIgnoreCase) &&
                x.WindowsUpdateRevision > old.WindowsUpdateRevision);
            if (newer is null) continue;
            newer.IsSelected = false;
            superseded.Add(old);
        }
        if (superseded.Count == 0) return;
        RemoveUpdates(superseded.Contains);
        foreach (var old in superseded) old.CanInstall = false;
    }

    private static DriverScanResult CurrentRevisions(DriverScanResult response)
    {
        var revisions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in response.Updates)
            if (item.WindowsUpdateId is { Length: > 0 } id)
                revisions[id] = Math.Max(revisions.GetValueOrDefault(id), item.WindowsUpdateRevision);
        var current = response.Updates.Where(x => string.IsNullOrEmpty(x.WindowsUpdateId) ||
            revisions[x.WindowsUpdateId] == x.WindowsUpdateRevision).ToArray();
        if (current.Length == response.Updates.Count) return response;
        return new DriverScanResult
        {
            Updates = current, SourcesChecked = response.SourcesChecked, SourceWarnings = response.SourceWarnings,
            ReviewHardwareIds = response.ReviewHardwareIds, DriverDates = response.DriverDates
        };
    }
}
