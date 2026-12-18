using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class InstallationOutcomeTests
{
    private const int NotApplicable = unchecked((int)0x8A15002B);
    private const int TechnologyMismatch = unchecked((int)0x8A15008E);
    private const string EnglishMismatch = "The install technology of the newer version specified is different from the current version installed. Please uninstall the package and install the newer version.";
    private const string ItalianMismatch = "La tecnologia di installazione della versione più recente specificata è diversa dalla versione corrente installata. Disinstallare il pacchetto e installare la versione più recente.";
    private const string Command = "winget upgrade --id Audacity.Audacity --exact --version 4.0.2.263060742 --source winget --accept-package-agreements --accept-source-agreements --nowarn --disable-interactivity --silent";

    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production data root selected");
        Console.WriteLine("Isolated data root: " + AppPaths.DataDirectory);
        var failures = new List<string>();
        var thread = new Thread(() =>
        {
            try
            {
                JsonStorage.SaveSettings(new AppSettings { ScanAtStartup = false, AutomaticScanInterval = "Off", CheckAppUpdatesAutomatically = false });
                var app = VisualQaSafety.CreateApplication(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                foreach (var test in new Action[] { PersistedOutcomeTranslations, MixedBatch, Diagnostics, Preflight,
                             RetryAndFiltering, CancellationAndVerification, VerifiedDespiteExit, PendingRestartStatus, VerificationFailureFilter })
                {
                    try { test(); Console.WriteLine("PASS " + test.Method.Name); }
                    catch (Exception ex) { failures.Add(test.Method.Name + ": " + ex); Console.WriteLine("FAIL " + failures[^1]); }
                }
            }
            catch (Exception ex) { failures.Add(ex.ToString()); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        Console.WriteLine("PASS installation outcomes: simulated WinGet, terminal ledger, WPF summary, item state and persisted history IT/EN; no installs/scans.");
    }

    private static PlanItem Audacity() => new() { Id = "Audacity.Audacity", Name = "Audacity", Kind = "Software", Source = "winget", InstalledVersion = "3.7.8", AvailableVersion = "4.0.2.263060742",
        WinGetClientVersion = "v1.29.380", WinGetVerification = WinGetSuppressionTests.AudacityVerification() };
    private static UpdateItem Proposal(PlanItem item) => new() { Id = item.Id, Name = item.Name, Kind = UpdateKind.Software, Source = item.Source, InstalledVersion = item.InstalledVersion, AvailableVersion = item.AvailableVersion,
        WinGetClientVersion = item.WinGetClientVersion, WinGetVerification = item.WinGetVerification, CanInstall = true };
    private static UpdateVerificationResult Verified() => new() { IsDefinitive = true, Verified = true, Status = UpdateVerificationStatuses.Verified };
    private static ItemRunResult Complete(ItemRunResult result)
    {
        var state = new ItemExecutionStateMachine(); state.BeginInitialAttempt(); return state.Complete(result);
    }
    private static ItemRunResult Evaluate(PlanItem plan, ProcessResult process, Func<PlanItem, UpdateVerificationResult>? verification = null) =>
        Complete(ElevatedUpdateRunner.EvaluateInteractiveResultForTest(plan, process, verification ?? (_ => new() { IsDefinitive = true, Status = UpdateVerificationStatuses.Failed })));

    private static void MixedBatch()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var old = new HistoryEntry { Timestamp = new DateTime(2025, 1, 1), Name = "Legacy", Result = "Non applicabile", Details = "Saved historical detail", Diagnostics = "legacy raw output" };
            JsonStorage.SaveHistory([old]);
            var plan = Audacity(); var proposal = Proposal(plan);
            var success = Evaluate(new() { Id = "Fixture.Bionic", Name = "Bionic", Kind = "Software" }, new(0, "", ""), _ => Verified());
            var audacity = Evaluate(plan, new(NotApplicable, EnglishMismatch, "", Command, 123, TimeSpan.FromSeconds(1)), _ => throw new Exception("Unexpected verification of applicability rejection"));
            var ledger = new UpdateSessionResultLedger(); ledger.Record(success); ledger.Record(audacity);
            var summary = UpdateSessionSummary.From(ledger.Results);
            Check(summary.ProcessedTerminalCount == 2 && summary.SucceededCount == 1 && summary.FailedCount == 1 && summary.NotAutomaticallyApplicableCount == 0,
                $"Audacity batch miscounted: {summary}");
            Check(audacity.Outcome == "Failed" && !audacity.Success && audacity.FailureReason == "InstallerTechnologyMismatch", "Failed attempt lost its technical cause");
            Check(audacity.ResultCode == NotApplicable && audacity.Diagnostics.Contains(Command) && audacity.Diagnostics.Contains(EnglishMismatch) && audacity.Diagnostics.Contains("0x8A15002B"), "Raw command/output/exit code lost");
            var frozen = JsonSerializer.Serialize(audacity);
            Check(WinGetApplicabilityStore.ExcludeSuppressed([proposal]).Count == 0, "Known version pair not suppressed");
            var nextPlan = Audacity(); nextPlan.AvailableVersion = "4.1"; var next = Proposal(nextPlan);
            Check(WinGetApplicabilityStore.ExcludeSuppressed([next]).Count == 1 && JsonSerializer.Serialize(audacity) == frozen, "Future suppression changed terminal result or suppressed a new version");
            var vm = new MainViewModel(ScanServices.Create()); vm.Updates.Add(proposal);
            vm.ApplyRunResults([proposal], [audacity], isFinal: true);
            var failedLabel = language == "it" ? "Non riuscito" : "Failed";
            Check(proposal.Status == failedLabel && !proposal.CanInstall && !proposal.CanRetry && vm.Updates.Contains(proposal), "Item state disagrees with failed but suppressed attempt");
            var status = new UpdateRunStatus { State = "Completed", Results = [success, audacity] };
            typeof(MainViewModel).GetMethod("SaveRunToHistory", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [new[] { proposal }, status]);
            var history = JsonStorage.LoadHistory(); var saved = history.Single(x => x.Name == "Audacity");
            Check(saved.DisplayResult == failedLabel && saved.Diagnostics == audacity.Diagnostics && saved.FromVersion == "3.7.8" && saved.ToVersion == plan.AvailableVersion, "History disagrees with terminal result");
            Check(history.Single(x => x.Name == "Legacy").Result == old.Result && history.Single(x => x.Name == "Legacy").Details == old.Details, "Existing history was reclassified");
            Check(!saved.Details.Contains(language == "it" ? "nuovo tentativo" : "retry", StringComparison.OrdinalIgnoreCase), "Suppressed failure offers a retry");
            foreach (var theme in new[] { "Chiaro", "Scuro" })
            {
                ThemeService.Apply(theme);
                ShowSummary(vm, status, window =>
                {
                    Check(Text(window, "SucceededCountText") == "1" && Text(window, "FailedCountText") == "1", "WPF counters disagree");
                    var grid = (DataGrid)window.FindName("OperationItemsGrid");
                    Check((string)grid.Items[1].GetType().GetProperty("Status")!.GetValue(grid.Items[1])! == failedLabel, "Operation row disagrees");
                    Capture(window, language + "-" + theme);
                });
            }
            LocalizationService.Initialize(language == "it" ? "en" : "it");
            Check(saved.DisplayDetails.Contains(language == "it" ? "installation technology" : "tecnologia di installazione"), "Persisted reason does not follow IT/EN switch");
        }
    }

    private static void Diagnostics()
    {
        foreach (var (code, output, reason) in new[] {
            (NotApplicable, "", "NotApplicable"), (NotApplicable, "unrecognized locale", "NotApplicable"),
            (NotApplicable, EnglishMismatch, "InstallerTechnologyMismatch"), (NotApplicable, ItalianMismatch, "InstallerTechnologyMismatch"),
            (TechnologyMismatch, "", "InstallerTechnologyMismatch"),
            (unchecked((int)0x8A150114), "", "UpgradeNotSupported"), (1, "Generic WinGet error", ""),
            (1, EnglishMismatch, ""), (NotApplicable, "Install technology metadata unavailable", "NotApplicable") })
        {
            foreach (var stderr in new[] { false, true })
            {
                var result = Evaluate(Audacity(), new(code, stderr ? "" : output, stderr ? output : ""));
                Check(result.Outcome == "Failed" && result.TerminalDisposition == ItemTerminalDisposition.Failed && result.FailureReason == reason, $"Wrong cause/outcome: 0x{code:X8}, {reason}");
                Check(result.ResultCode == code && !result.Message.Contains("questo PC") && !result.Message.Contains("hardware"), "Unsupported compatibility inference");
            }
        }
        Check(WinGetService.ClassifyOutcome(new(NotApplicable, EnglishMismatch, "")) == "NotApplicable", "Generic code was redefined as specific technology error");
        Check(WinGetService.ClassifyFailureReason(new(0, EnglishMismatch, ""), true) == "", "Output overrode successful verification");
    }

    private static void Preflight()
    {
        var result = Evaluate(Audacity(), new ProcessResult(1, "", "Binding changed; rescan required") { PreflightRejected = true }, _ => throw new Exception("Preflight reached verification"));
        var summary = UpdateSessionSummary.From([result]);
        Check(!result.Success && !result.InstallerSucceeded && summary.NotAutomaticallyApplicableCount == 1 && summary.FailedCount == 0, "Preflight exclusion counted as attempted installation failure");
        Check(result.Message.Contains("Binding changed"), "Preflight reason lost");
        var invalid = Audacity(); invalid.AvailableVersion = "Unknown";
        var calls = 0;
        var rejected = WinGetService.Upgrade(invalid, true, (_, _, _) => { calls++; throw new Exception("Invalid target dispatched"); });
        Check(calls == 0 && rejected.PreflightRejected && Evaluate(invalid, rejected).TerminalDisposition == ItemTerminalDisposition.NotAutomaticallyApplicable, "Pre-launch rejection lost its provenance");
    }

    private static void CancellationAndVerification()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var cancelled = Complete(new() { Id = "Cancelled", Outcome = "Cancelled" });
            var pending = Evaluate(Audacity(), new(3010, "", ""), _ => new() { Status = "PendingRestart" });
            Check(pending.Success && !pending.Verified && pending.VerificationStatus == "PendingRestart" && !MainViewModel.ShouldRemoveCompletedUpdate(pending), "Pending verification promoted or lost");
            var failedVerification = Evaluate(Audacity(), new(0, "", ""));
            Check(!failedVerification.Success && failedVerification.TerminalDisposition == ItemTerminalDisposition.Failed, "Installer exit zero bypassed evidence");
            ShowSummary(new MainViewModel(ScanServices.Create()), new() { Results = [cancelled, pending] }, window =>
            {
                Check(Text(window, "FailedCountText") == "0" && Text(window, "StateDetailText").Contains(language == "it" ? "1 annullato" : "1 cancelled"), "Cancellation folded into failures");
                Check(Text(window, "StateDetailText").Contains(language == "it" ? "1 in attesa di riavvio" : "1 awaiting restart"), "Unverified completion lost");
            });
        }
    }

    private static void RetryAndFiltering()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var plan = Audacity(); var item = Proposal(plan);
            var vm = new MainViewModel(ScanServices.Create()); vm.Updates.Add(item);
            var failed = Evaluate(plan, new(1, "Generic WinGet error", ""));
            vm.ApplyRunResults([item], [failed], isFinal: true);
            vm.UpdateTypeFilter = "Errori";
            Check(item.CanRetry && vm.UpdatesView.Cast<UpdateItem>().Single() == item, "Failed label broke retry or error filter");
            Check(MainViewModel.GetHistoryResultLabel(failed) == item.Status, "Generic failure labels disagree");
        }
    }

    // Run before any outcome has registered its translations in this process.
    private static void PersistedOutcomeTranslations()
    {
        const string restartIt = "Completato · riavvio richiesto", restartEn = "Completed · restart required";
        const string unavailableIt = "Verifica automatica non disponibile; nuovo tentativo al prossimo avvio.";
        const string unavailableEn = "Automatic verification unavailable; retry on the next launch.";
        const string freeText = "Vendor: add a path to a file.";
        foreach (var language in new[] { "en", "it" })
        {
            LocalizationService.Initialize(language);
            var en = language == "en";
            var entry = new HistoryEntry { Result = en ? restartIt : restartEn, LastVerificationMessage = en ? unavailableIt : unavailableEn };
            Check(entry.DisplayResult == (en ? restartEn : restartIt), "Restart label needs a prior run to translate");
            Check(entry.DisplayDetails.Trim() == (en ? unavailableEn : unavailableIt), "Deferred verification message stayed in the old language");
            entry.LastVerificationMessage = freeText;
            Check(entry.DisplayDetails.Trim() == freeText, "Free-form verification output was rewritten");
            const string itCode = "WinGet ha restituito il codice -1, ma la versione target risulta installata.";
            const string enCode = "WinGet returned code -1, but the target version is installed.";
            var detail = (en ? " Dettaglio tecnico: " + itCode : " Technical detail: " + enCode) + " " + freeText;
            var localized = LocalizationService.TranslateHistoryDetails(detail);
            Check(localized.EndsWith((en ? enCode : itCode) + " " + freeText, StringComparison.Ordinal) &&
                localized.StartsWith(en ? " Technical detail" : " Dettaglio tecnico", StringComparison.Ordinal),
                "Stored exit code, technical label or provider text lost on language switch.");
        }
    }

    private static HistoryEntry SaveOutcome(MainViewModel vm, UpdateItem item, ItemRunResult result)
    {
        var status = new UpdateRunStatus { State = "Completed", Results = [result] };
        var save = typeof(MainViewModel).GetMethod("SaveRunToHistory", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Check(save.Invoke(vm, [new[] { item }, status]) is true, "Could not save the test outcome");
        return JsonStorage.LoadHistory().First(x => x.Name == item.Name);
    }

    private static void VerifiedDespiteExit()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var it = language == "it";
            var plan = Audacity();
            var verifiedDespiteExit = Evaluate(plan, new(1, "vendor output", ""), _ => Verified());
            Check(verifiedDespiteExit.Success && verifiedDespiteExit.Verified, "Existing definitive verification policy changed");
            Check(!verifiedDespiteExit.InstallerSucceeded && verifiedDespiteExit.ResultCode == 1 &&
                  verifiedDespiteExit.Diagnostics.Contains("0x00000001") && verifiedDespiteExit.Diagnostics.Contains("vendor output"),
                "Missing original nonzero installer evidence");
            var frozen = JsonSerializer.Serialize(verifiedDespiteExit);
            var vm = new MainViewModel(ScanServices.Create());
            var item = Proposal(plan);
            vm.Updates.Add(item);
            vm.ApplyRunResults([item], [verifiedDespiteExit], isFinal: true);
            var entry = SaveOutcome(vm, item, verifiedDespiteExit);
            var code = it ? "codice 1" : "code 1";
            Check(item.Status == (it ? "Aggiornato" : "Updated") && !item.CanRetry && !vm.Updates.Contains(item) &&
                  item.ResultDetails.Contains(code, StringComparison.OrdinalIgnoreCase), "Verified result disagrees with row or lacks the original code");
            Check(entry.DisplayResult == (it ? "Riuscito" : "Succeeded") && entry.Diagnostics == verifiedDespiteExit.Diagnostics &&
                  entry.DisplayDetails.Contains(code, StringComparison.OrdinalIgnoreCase) &&
                  !entry.DisplayDetails.Contains(it ? "nuovo tentativo" : "retry", StringComparison.OrdinalIgnoreCase) &&
                  !entry.DisplayDetails.Contains(it ? "non è riuscito" : "failed", StringComparison.OrdinalIgnoreCase),
                "History turned a verified result into a failed attempt or lost diagnostics");
            Check(JsonSerializer.Serialize(verifiedDespiteExit) == frozen, "Presentation changed the terminal result");
        }
    }

    private static void PendingRestartStatus()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var plan = Audacity();
            // The verification provider can require a restart even after installer exit zero.
            var result = Evaluate(plan, new(0, "", ""), _ => new() { Status = UpdateVerificationStatuses.PendingRestart });
            var vm = new MainViewModel(ScanServices.Create());
            var item = Proposal(plan);
            vm.Updates.Add(item);
            vm.ApplyRunResults([item], [result], isFinal: true);
            var entry = SaveOutcome(vm, item, result);
            var label = language == "it" ? "Completato · riavvio richiesto" : "Completed · restart required";
            Check(item.Status == label && entry.DisplayResult == label && vm.Updates.Contains(item) && !item.CanRetry,
                "Restart pending is indistinguishable from ordinary verification pending");
            Check(!entry.DisplayDetails.Contains(language == "it" ? "Non è richiesto alcun riavvio" : "No restart is required"),
                "History contradicts the restart requirement");
        }
    }

    private static void VerificationFailureFilter()
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var vm = new MainViewModel(ScanServices.Create());
            UpdateItem Add(string id, ProcessResult process, Func<PlanItem, UpdateVerificationResult>? verify = null)
            {
                var plan = Audacity();
                plan.Id = "Fixture." + id;
                var item = Proposal(plan);
                vm.Updates.Add(item);
                vm.ApplyRunResults([item], [Evaluate(plan, process, verify)], isFinal: true);
                return item;
            }
            var failed = Add("Failed", new(0, "", ""));
            var pending = Add("Pending", new(0, "", ""), _ => new() { Status = UpdateVerificationStatuses.Unavailable });
            var blocked = Add("Blocked", new(1, "", "Binding changed") { PreflightRejected = true });
            var cancelled = Add("Cancelled", new(1223, "", ""));
            var it = language == "it";
            Check(vm.Updates.Count == 4 && failed.Status == (it ? "Errore di verifica" : "Verification failed") &&
                  pending.Status == (it ? "Completato · da verificare" : "Completed · verify") &&
                  blocked.Status == (it ? "Non eseguibile automaticamente" : "Cannot run automatically") && !blocked.CanInstall &&
                  cancelled.Status == (it ? "Annullato" : "Cancelled") && vm.Updates.All(x => !x.CanRetry),
                "Verification, preflight or cancellation row mislabeled or made retryable");
            vm.UpdateTypeFilter = "Errori";
            Check(vm.UpdatesView.Cast<UpdateItem>().SequenceEqual([failed]), "Error filter must show only the verification failure");
        }
    }

    private static void Capture(Window window, string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UpdateCenter.sln"))) directory = directory.Parent;
        var output = Path.Combine(directory!.FullName, "_output", "outcome-consistency-20261110", "screenshots");
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name + ".png")); png.Save(file);
    }

    private static void ShowSummary(MainViewModel vm, UpdateRunStatus status, Action<UpdateProgressWindow> verify)
    {
        var window = new UpdateProgressWindow(vm); VisualQaSafety.Attach(window);
        try
        {
            window.ShowCompleted(status);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Check(window.ActualWidth > 0 && window.ActualHeight > 0, "Summary window did not lay out");
            verify(window);
        }
        finally { window.Close(); }
    }
    private static string Text(Window window, string name) => window.FindName(name) switch
    {
        TextBlock block => block.Text,
        TextBox box => box.Text,
        _ => throw new InvalidOperationException("Missing text: " + name)
    };
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
