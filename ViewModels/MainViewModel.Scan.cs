using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    public Task ScanAsync() => RunScanAsync(ScanMode.Full);
    public Task ScanDriversOnlyAsync() => RunScanAsync(ScanMode.Drivers);
    public Task RetryFailedSourcesAsync() => CanRetryFailedSources ? RunScanAsync(ScanMode.Retry) : Task.CompletedTask;

    private async Task RunScanAsync(ScanMode mode)
    {
        if (IsBusy) return;
        var full = mode == ScanMode.Full;
        var requested = RequestedChecks(mode);
        var drivers = requested.Contains(Source.Hardware);
        var retrying = _checks.Where(p => p.Value.State == CheckState.Incomplete).ToDictionary();
        using var diagnostics = ScanDiagnostics.Start();
        _measuringScan = diagnostics is not null;
        _untilFirstBatch = _measuringScan ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        _untilCancelled = 0;
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        var token = cancellation.Token;
        LastScanFinalized = false;
        IsBusy = true;
        try
        {
            // A retry can replace a partially discovered WUA row. Carry only the
            // user's refusal for the same offer, never approval for a replacement.
            static (ScanOffer Offer, string? WuaId) RetryIdentity(UpdateItem item) =>
                (ScanOffer.From(item), item.WindowsUpdateId?.ToUpperInvariant());
            var previousDeselections = mode == ScanMode.Retry
                ? Updates.Where(x => x.CanInstall && !x.IsSelected)
                    .Select(RetryIdentity).ToHashSet()
                : null;
            PrepareScan(mode, requested);
            // All publication stays on the UI dispatcher. Every branch is joined before
            // releasing IsBusy, including a non-interruptible Windows Update call.
            await CollectAsync(requested, token);
            await SetScanPhaseAsync("Finalizzazione e pubblicazione dei risultati…", "Finalizing and publishing results…", token);
            PersistScan(mode, requested.Contains(Source.Windows), token);
            if (full) _hasCurrentScan = true;
            ShowScanOutcome(mode);
            if (previousDeselections is not null)
                _scanSelectionTouched.UnionWith(Updates.Where(x => previousDeselections.Contains(RetryIdentity(x))));
            ApplyInitialScanSelection();
            LastScanFinalized = true;
            OnScanResultsReady(full, !HasFailedSources);
            diagnostics?.Complete(HasFailedSources ? "partial" : "success");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            diagnostics?.Complete("cancelled");
            StatusText = T("Scansione annullata", "Scan cancelled");
            CurrentItemText = Updates.Count == 0
                ? T("Puoi avviare una nuova scansione.", "You can start a new scan.")
                : T("Risultati parziali. Avvia una nuova scansione.", "Partial results. Start a new scan.");
            if (drivers) HardwareCheckStatus = T("Controllo automatico annullato.", "Automatic check cancelled.");
        }
        catch (Exception ex)
        {
            diagnostics?.Complete("error");
            StatusText = T("Scansione non riuscita", "Scan failed");
            CurrentItemText = T("Risultati non finalizzati. Puoi riprovare la scansione.", "Results were not finalized. You can retry the scan.");
            LogService.Write("Finalizzazione della scansione fallita.", ex);
        }
        finally
        {
            if (!LastScanFinalized)
            {
                if (drivers) _driverEvidence = null;
                if (full) RecordUnfinishedAttempt();
                foreach (var source in requested)
                {
                    if (!full && retrying.TryGetValue(source, out var previous)) _checks[source] = previous;
                    // A cancelled full scan has no complete set of branches to retry.
                    // One earlier warning must not turn a single-source retry into a
                    // successful scan while the other branches were interrupted.
                    else if (_checks.GetValueOrDefault(source)?.State is CheckState.Running or CheckState.Waiting ||
                        full && _checks.GetValueOrDefault(source)?.State == CheckState.Incomplete)
                        _checks[source] = new(CheckState.Interrupted);
                }
            }
            _scanCancellation = null;
            _initialSelectionPending = false;
            IsScanRunning = false;
            IsBusy = false;
            NotifyScanState();
            NotifyCounts();
            IsProgressIndeterminate = false;
            if (LastScanFinalized) Progress = 100;
            RecordLatency(ref _untilCancelled, "scan.cancel-latency-ms");
            _scanSelectionTouched.Clear();
            ScanDiagnostics.Count("scan.warnings", Warnings.Count());
            ScanDiagnostics.Count("updates.final", Updates.Count);
        }
    }

    private void PrepareScan(ScanMode mode, HashSet<Source> requested)
    {
        _initialSelectionPending = true;
        _hasStartedScan = true;
        _scanSelectionOverridden = false;
        _scanSelectionTouched.Clear();
        Progress = 0;
        IsProgressIndeterminate = true;
        ScannedCount = 0;
        if (mode == ScanMode.Full)
        {
            _checks.Clear();
            _hasCurrentScan = false;
            _revealedBlockedQuery = null;
            IsBlockedUpdatesExpanded = false;
            ClearUpdates();
            ClearHardware();
        }
        if (requested.Contains(Source.Software))
        {
            if (mode != ScanMode.Full) RemoveUpdates(x => x.Kind != UpdateKind.Driver);
            ResetDeferredResults();
        }
        if (requested.Contains(Source.Hardware))
        {
            _startupInventorySuperseded = true;
            if (mode == ScanMode.Drivers)
            {
                ClearDriverUpdates();
                ClearDriverInventory();
            }
            if (mode != ScanMode.Retry) _driverEvidence = null;
            HardwareCheckStatus = T("Controllo automatico dei driver in corso…", "Automatic driver check in progress…");
        }
        // Kept rows belong to an earlier successful branch. Their selection, including
        // an explicit deselection, must not be changed by this scan's defaults.
        _scanSelectionTouched.UnionWith(Updates);
        foreach (var source in requested) _checks[source] = new(CheckState.Waiting);
        StatusText = T("Scansione in corso", "Scan in progress");
        CurrentItemText = T("Preparazione dei servizi di aggiornamento…", "Preparing update services…");
        IsScanRunning = true;
        NotifyScanState();
    }

    private async Task CollectAsync(HashSet<Source> requested, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task<HardwareScanResult?>? hardware = null;
        Task<StorageHealthScanResult?>? storage = null;
        Task<QuickHardwareSnapshot>? combined = null;
        if (requested.Contains(Source.Hardware) && requested.Contains(Source.Storage))
        {
            Report(Source.Storage, CheckState.Running);
            if (_scans.StartInventory is { } start)
                (hardware, storage) = start(token);
            else
                combined = ScanDiagnostics.ObserveAsync("provider.quick-hardware", () => _scans.QuickHardware(token), token);
            storage = ObserveStorageAsync(storage, combined, token);
        }

        var software = requested.Contains(Source.Software) ? CollectSoftwareAsync(token) : Task.CompletedTask;
        var driver = requested.Contains(Source.Hardware)
            ? CollectDriversAsync(requested, hardware, combined, token) : Task.CompletedTask;
        await Task.WhenAll(software, driver, (Task?)storage ?? Task.CompletedTask);
        token.ThrowIfCancellationRequested();
        if (requested.Contains(Source.Runtime) || requested.Contains(Source.Storage))
            await SetScanPhaseAsync("Controllo runtime condivisi e salute dello storage…", "Checking shared runtimes and storage health…", token);
        if (requested.Contains(Source.Runtime))
            await CollectRuntimeAsync(token);
        token.ThrowIfCancellationRequested();
        if (!requested.Contains(Source.Storage)) return;
        if (_checks[Source.Storage].State != CheckState.Complete) Report(Source.Storage, CheckState.Running);
        try
        {
            var captured = storage is not null ? await storage : null;
            token.ThrowIfCancellationRequested();
            ScannedCount += await RefreshStorageHealthAsync(token, captured);
            if (_checks[Source.Storage].State != CheckState.Complete) Report(Source.Storage, CheckState.Complete);
        }
        catch (Exception ex)
        {
            SourceError(Source.Storage, ex, token);
            StorageHealthStatus = T("Controllo della salute dello storage non completato.", "Storage health check did not complete.");
        }
    }

    private async Task<StorageHealthScanResult?> ObserveStorageAsync(Task<StorageHealthScanResult?>? storage,
        Task<QuickHardwareSnapshot>? combined, CancellationToken token)
    {
        try
        {
            var captured = storage is not null ? await storage : (await combined!).Storage;
            token.ThrowIfCancellationRequested();
            if (captured is not null) Report(Source.Storage, CheckState.Complete);
            return captured;
        }
        catch (Exception ex)
        {
            token.ThrowIfCancellationRequested();
            LogService.Write("Inventario rapido dello storage non disponibile.", ex);
            return null; // RefreshStorageHealthAsync will perform the ordinary fallback.
        }
    }

    private async Task CollectSoftwareAsync(CancellationToken token)
    {
        await SetScanPhaseAsync("Ricerca degli aggiornamenti software…", "Searching for software updates…", token);
        Report(Source.Software, CheckState.Running);
        try
        {
            var items = await ScanDiagnostics.ObserveAsync("provider.software",
                () => _scans.Software(Settings.IncludeUnknownVersions, Settings.SilentSoftwareInstall, token), token);
            token.ThrowIfCancellationRequested();
            ScanDiagnostics.Count("software.returned", items.Count);
            await AddScanUpdatesAsync(items, token, software: true);
            ScannedCount += items.Count;
            if (items is WinGetService.ScanWithMissingSource)
                Report(Source.Software, CheckState.Incomplete, T(
                    "Origine non indicata per alcuni aggiornamenti software. L’elenco potrebbe essere incompleto.",
                    "Some software updates have no reported source. The list may be incomplete."));
            else if (items is WinGetService.PartialSoftwareScan)
                Report(Source.Software, CheckState.Incomplete, T("I risultati della ricerca software potrebbero essere incompleti.",
                    "Software search results may be incomplete."));
            else Report(Source.Software, CheckState.Complete);
        }
        catch (Exception ex) { SourceError(Source.Software, ex, token); }
        if (_checks.GetValueOrDefault(Source.Windows)?.State == CheckState.Running)
            CurrentItemText = T("Ricerca degli aggiornamenti driver…", "Searching for driver updates…");
    }

    private async Task CollectRuntimeAsync(CancellationToken token)
    {
        Report(Source.Runtime, CheckState.Running);
        try
        {
            var dependencies = await ScanDiagnostics.ObserveAsync("provider.dependencies", () => _scans.Dependencies(token), token);
            token.ThrowIfCancellationRequested();
            ScanDiagnostics.Count("dependencies.returned", dependencies.Count);
            GameDependencies.Clear();
            foreach (var dependency in dependencies) GameDependencies.Add(dependency);
            var missing = MissingGameDependencyCount;
            var optional = OptionalGameDependencyCount;
            GameDependencyStatus = missing == 0
                ? optional == 0
                    ? T("Tutti i runtime controllati risultano disponibili.", "All checked runtimes are available.")
                    : T($"Dipendenze principali disponibili; {optional} componenti opzionali non rilevati.", $"Core dependencies are available; {optional} optional components were not detected.")
                : T($"{missing} dipendenze principali non rilevate.", $"{missing} core dependencies were not detected.");
            ScannedCount += dependencies.Count;
            Report(Source.Runtime, CheckState.Complete);
        }
        catch (Exception ex)
        {
            SourceError(Source.Runtime, ex, token);
            GameDependencyStatus = T("Controllo dei runtime non completato.", "Runtime check did not complete.");
        }
    }

    private void SourceError(Source source, Exception error, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Report(source, CheckState.Incomplete, LocalizationService.Compose(SourceName(source), " · ", error.Message));
        LogService.Write($"Scansione non completata ({source}).", error);
    }

    private void ShowScanOutcome(ScanMode mode)
    {
        StatusText = HasFailedSources
            ? Updates.Count == 0 ? T("Scansione incompleta", "Incomplete scan")
                : T("Scansione completata con avvisi", "Scan completed with warnings")
            : mode == ScanMode.Drivers ? T("Controllo driver completato", "Driver check complete")
            : mode == ScanMode.Retry ? T("Controlli completati", "Checks complete")
            : Updates.Count == 0 ? T("Scansione completata", "Scan completed")
                : T($"{Updates.Count} aggiornamenti disponibili", $"{Updates.Count} updates available");
        CurrentItemText = HasFailedSources
            ? LocalizationService.Compose(T("Scansione completata con avvisi: ", "Scan completed with warnings: "),
                Warnings.Aggregate((left, right) => LocalizationService.Compose(left, " · ", right)))
            : Updates.Count == 0
                ? (mode == ScanMode.Drivers ? null : PostponedSummary) ??
                    T("Nessun aggiornamento rilevato nelle fonti consultate.", "No updates found in the sources checked.")
                : T("Scansione completata. I risultati sono pronti per la verifica.", "Scan completed. Results are ready to review.");
        ShowUpdatesActivity = HasFailedSources;
    }
}
