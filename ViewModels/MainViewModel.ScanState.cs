using System.Diagnostics;
using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    private enum ScanMode { Full, Drivers, Retry }
    private enum Source { Software, Hardware, Windows, Catalog, Manufacturer, Runtime, Storage }
    private enum CheckState { Waiting, Running, Complete, Incomplete, Interrupted }
    private sealed record SourceReport(CheckState State, string Warning = "", long Start = 0, TimeSpan? Duration = null);

    private readonly Dictionary<Source, SourceReport> _checks = [];
    private DateTime? _lastFullAttempt;
    private bool _measuringScan;
    private long _untilFirstBatch;
    private long _untilCancelled;

    private static void RecordLatency(ref long start, string name)
    {
        if (start == 0) return;
        ScanDiagnostics.Count(name, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        start = 0;
    }
    private static readonly Source[] DriverChecks =
        [Source.Hardware, Source.Windows, Source.Catalog, Source.Manufacturer];

    private partial bool IsDeferredVersion(UpdateItem item);
    partial void ResetDeferredResults();
    partial void OnScanResultsReady(bool fullScan, bool complete);

    public bool LastScanFinalized { get; private set; }
    public bool LastScanSucceeded => LastScanFinalized && !HasFailedSources;
    public bool HasFailedSources => _checks.Values.Any(x => x.State == CheckState.Incomplete);
    public bool CanRetryFailedSources => !IsBusy && HasFailedSources;
    public string LastScanAttemptLabel => ScanTime(Settings.LastScanAttemptUtc ?? Settings.LastScanUtc);
    public string LastCompleteScanLabel => ScanTime(Settings.LastCompleteScanUtc);
    public string LastDriverScanLabel => ScanTime(Settings.LastDriverScanUtc);

    private string? PostponedSummary => _hiddenVersions.Count switch
    {
        0 => null,
        1 => T("Nessuna nuova proposta · 1 rimandato", "No new updates · 1 postponed"),
        var count => T($"Nessuna nuova proposta · {count} rimandati", $"No new updates · {count} postponed")
    };

    private static string ScanTime(DateTime? stamp) => stamp is DateTime time
        ? time.ToLocalTime().ToString(LocalizationService.IsEnglish ? "MM/dd/yyyy HH:mm" : "dd/MM/yyyy HH:mm",
            LocalizationService.Culture)
        : "—";

    private static string SourceName(Source source) => source switch
    {
        Source.Software => "Software",
        Source.Hardware => T("Inventario", "Inventory"),
        Source.Windows => "Windows Update",
        Source.Catalog => T("Catalogo driver", "Driver catalog"),
        Source.Manufacturer => T("Produttori", "Manufacturers"),
        Source.Runtime => "Runtime",
        _ => T("Dischi", "Storage")
    };

    private IEnumerable<string> Warnings => _checks.OrderBy(pair => pair.Key)
        .Where(pair => pair.Value.State == CheckState.Incomplete)
        .Select(pair => pair.Value.Warning);

    public string ScanSourcesDetails => string.Join(Environment.NewLine, _checks.OrderBy(pair => pair.Key).Select(pair =>
    {
        var state = pair.Value.State switch
        {
            CheckState.Complete => T("Completato", "Complete"),
            CheckState.Incomplete => T("Incompleto", "Incomplete"),
            CheckState.Running => T("In corso", "Running"),
            CheckState.Interrupted => T("Interrotto", "Interrupted"),
            _ => T("In attesa", "Waiting")
        };
        var duration = pair.Value.Duration is not TimeSpan elapsed ? "" : elapsed.TotalSeconds < 1
            ? $" · {elapsed.TotalMilliseconds:0} ms"
            : " · " + elapsed.TotalSeconds.ToString("0.0", LocalizationService.Culture) + " s";
        return $"{SourceName(pair.Key)} · {state}{duration}";
    }));

    public string ScanSourcesSummary
    {
        get
        {
            if (_checks.Count == 0) return "";
            var completed = _checks.Values.Count(x => x.State == CheckState.Complete);
            var parts = new List<string> { T($"{completed}/{_checks.Count} controlli riusciti",
                $"{completed}/{_checks.Count} checks successful") };
            void ListSources(CheckState state, string it, string en)
            {
                var names = _checks.Where(p => p.Value.State == state).OrderBy(p => p.Key)
                    .Select(p => SourceName(p.Key)).ToArray();
                if (names.Length > 0) parts.Add(T(it, en) + " " + string.Join(", ", names));
            }
            ListSources(CheckState.Running, "In corso", "Running");
            ListSources(CheckState.Incomplete, "Da riprovare", "Retry");
            ListSources(CheckState.Interrupted, "Interrotti", "Interrupted");
            return string.Join(" · ", parts);
        }
    }

    private void Report(Source source, CheckState state, string warning = "")
    {
        var start = state == CheckState.Running ? Stopwatch.GetTimestamp() : _checks.GetValueOrDefault(source)?.Start ?? 0;
        _checks[source] = new(state, warning, start, start == 0 || state == CheckState.Running
            ? null : Stopwatch.GetElapsedTime(start));
        OnPropertyChanged(nameof(ScanSourcesSummary));
        OnPropertyChanged(nameof(ScanSourcesDetails));
        OnPropertyChanged(nameof(HomeScanSummary));
        OnPropertyChanged(nameof(HasFailedSources));
        OnPropertyChanged(nameof(CanRetryFailedSources));
    }

    private void NotifyScanState()
    {
        OnPropertyChanged(nameof(LastScanFinalized));
        OnPropertyChanged(nameof(LastScanSucceeded));
        OnPropertyChanged(nameof(ScanSourcesSummary));
        OnPropertyChanged(nameof(ScanSourcesDetails));
        OnPropertyChanged(nameof(HomeScanSummary));
        OnPropertyChanged(nameof(HasFailedSources));
        OnPropertyChanged(nameof(CanRetryFailedSources));
        OnPropertyChanged(nameof(LastScanLabel));
        OnPropertyChanged(nameof(LastCompleteScanLabel));
        OnPropertyChanged(nameof(LastDriverScanLabel));
        OnPropertyChanged(nameof(LastScanAttemptLabel));
    }

    private HashSet<Source> RequestedChecks(ScanMode mode)
    {
        var requested = mode switch
        {
            ScanMode.Full => Enum.GetValues<Source>().ToHashSet(),
            ScanMode.Drivers => DriverChecks.ToHashSet(),
            _ => _checks.Where(p => p.Value.State == CheckState.Incomplete).Select(p => p.Key).ToHashSet()
        };
        if (requested.Overlaps(DriverChecks))
        {
            // A retry requires fresh physical identity, even for an OEM-only query.
            if (_driverEvidence is null || requested.Contains(Source.Hardware))
                requested.UnionWith(DriverChecks);
            requested.Add(Source.Hardware);
        }
        if (_scans.Discovery is null) requested.Remove(Source.Manufacturer);
        return requested;
    }

    private void PersistScan(ScanMode mode, bool checkedDrivers, CancellationToken token)
    {
        using var phase = ScanDiagnostics.Begin("persist.settings", token);
        var previous = (Settings.LastScanUtc, Settings.LastCompleteScanUtc, Settings.LastDriverScanUtc, Settings.LastScanAttemptUtc);
        var now = DateTime.UtcNow;
        if (mode == ScanMode.Full)
        {
            // LastScanUtc is the historical full-scan completion stamp (including partial results).
            Settings.LastScanUtc = Settings.LastScanAttemptUtc = _lastFullAttempt = now;
            if (!HasFailedSources) Settings.LastCompleteScanUtc = now;
        }
        if (checkedDrivers && DriverChecks.All(s => !_checks.TryGetValue(s, out var report) ||
            report.State == CheckState.Complete))
            Settings.LastDriverScanUtc = now;
        try
        {
            JsonStorage.SaveSettings(Settings);
            phase?.Complete();
        }
        catch
        {
            (Settings.LastScanUtc, Settings.LastCompleteScanUtc, Settings.LastDriverScanUtc, Settings.LastScanAttemptUtc) = previous;
            throw;
        }
    }

    private void RecordUnfinishedAttempt()
    {
        var previous = Settings.LastScanAttemptUtc;
        Settings.LastScanAttemptUtc = _lastFullAttempt = DateTime.UtcNow;
        try { JsonStorage.SaveSettings(Settings); }
        catch (Exception ex)
        {
            Settings.LastScanAttemptUtc = previous;
            LogService.Write("Registrazione del tentativo di scansione non riuscita.", ex);
        }
    }
}
