using System.Diagnostics;
using System.Reflection;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static UnifiedConsentTests;

internal static class CancelRemainingTests
{
    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        var failures = new List<string>();
        foreach (var scenario in new[] { "during", "paused", "pending", "preflight", "verification", "between",
                     "driver", "before", "grant", "last", "control" })
        {
            try
            {
                await Scenario(scenario);
                Console.WriteLine($"PASS cancel remaining {scenario}");
            }
            catch (Exception ex) { failures.Add(scenario); Console.Error.WriteLine($"FAIL {scenario}: {ex.Message}"); }
        }
        Check(failures.Count == 0, "Cancellation failures: " + string.Join(", ", failures));
    }

    internal static async Task RecoveryAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        var item = new UpdateItem { Id = "Contoso.Tool", Name = "Synthetic", Kind = UpdateKind.Software,
            Source = "winget", InstalledVersion = "1.0", AvailableVersion = "2.0" };
        foreach (var interactive in new[] { false, true })
        {
            using var controller = new UpdatePauseController();
            var initial = new ItemRunResult { Id = item.Id, Kind = "Software", FailureReason = UpdateFailureReasons.FilesInUse,
                Outcome = UpdateOutcomes.Failed, RestartRequired = true, Diagnostics = "original" };
            var calls = 0;
            var lease = new Lease();
            Task<ItemRunResult> Start()
            {
                calls++;
                return Task.FromResult(new ItemRunResult { Id = item.Id, Kind = "Software", Success = true });
            }
            var result = await WinGetSingleRetryPolicy.ExecuteAsync(item, initial, () =>
            {
                controller.CancelRemaining();
                return new(!interactive, "simulated", ShouldRunInteractive: interactive, Lease: lease);
            }, Start, interactiveFallback: Start, cancelRemaining: () => controller.IsCancelRemainingRequested);
            Check(calls == 0 && result.FailureReason == UpdateFailureReasons.FilesInUse && result.RestartRequired &&
                result.Diagnostics.Contains("original") && lease.Restored == 1, "Recovery ran after cancellation or lost evidence");
            Console.WriteLine($"PASS recovery suppressed, lease restored, original retained, interactive={interactive}");
        }
        foreach (var phase in new[] { "consent-cancelled", "consent", "cancel-remaining", "winget-upgrade", "fallback-wait" })
        {
            using var queue = new UpdatePauseController();
            var initial = new ItemRunResult { Id = item.Id, Kind = "Software", FailureReason = UpdateFailureReasons.FilesInUse,
                Outcome = UpdateOutcomes.Failed, RestartRequired = true, Diagnostics = "original" };
            Task<ItemRunResult> Attempt()
            {
                queue.CancelRemaining();
                if (phase == "fallback-wait") return Task.FromResult(initial);
                var finished = phase == "winget-upgrade";
                return Task.FromResult(new ItemRunResult { Id = item.Id, Kind = "Software", Phase = phase,
                    Outcome = finished ? UpdateOutcomes.Completed : UpdateOutcomes.Cancelled, Success = finished, Verified = finished });
            }
            var lease = new Lease();
            var fallback = phase is "consent" or "fallback-wait";
            var result = await WinGetSingleRetryPolicy.ExecuteAsync(item, initial,
                () => new(!fallback, "simulated", ShouldRunInteractive: fallback, Lease: lease),
                Attempt, interactiveFallback: Attempt, cancelRemaining: () => queue.IsCancelRemainingRequested);
            Check((phase == "winget-upgrade" ? result.Verified : result.FailureReason == UpdateFailureReasons.FilesInUse &&
                result.RestartRequired) && result.Diagnostics.Contains("restored") && lease.Restored == 1,
                $"Cancellation during {phase} replaced the last completed attempt or lost service restoration");
            if (phase == "fallback-wait")
                Check(result.Diagnostics == "original" + Environment.NewLine + Environment.NewLine + "restored",
                    "An unstarted fallback was added to the original diagnostics");
            Console.WriteLine($"PASS preserve last real outcome during {phase}");
        }

        var recoveryLog = Directory.GetFiles(AppPaths.LogsDirectory, "*.log").SelectMany(File.ReadLines)
            .Where(line => line.Contains("operation=winget-recovery | phase=")).ToList();
        Check(recoveryLog.Count(line => line.Contains("phase=retry | outcome=skipped")) == 2 &&
            recoveryLog.Count(line => line.Contains("phase=interactive-installer | outcome=skipped")) == 2 &&
            recoveryLog.Count(line => line.Contains("phase=retry | outcome=success")) == 1 &&
            !recoveryLog.Any(line => line.Contains("outcome=started") || line.Contains("outcome=failure")),
            "Recovery log must distinguish skipped launches from attempts and failures");
        Console.WriteLine("PASS recovery log distinguishes four skipped launches and one completed attempt");

        foreach (var when in new[] { "confirm", "decline", "dispatch", "verification" })
        {
            using var queue = new UpdatePauseController();
            var effects = new InteractiveEffects(queue, when);
            var result = ElevatedUpdateRunner.InstallSoftwareInteractive(item, new InteractiveConsent(queue, when), effects, default, queue);
            if (when == "verification")
                Check(effects.Starts == 1 && result.Verified && result.RestartRequired, "Active fallback lost its result");
            else
                Check(effects.Starts == 0 && result.Phase == "cancel-remaining" && result.Outcome == UpdateOutcomes.Cancelled,
                    $"Fallback cancellation during {when} dispatched or lost its cause");
            Console.WriteLine($"PASS interactive boundary {when}");
        }

        using var waiting = new UpdatePauseController();
        waiting.RequestPause();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var allowed = await UpdateCoordinator.WaitForRecoveryAsync(waiting, new(), new(), status =>
        {
            Check(status.State == "Paused", "Cancelled recovery published a resume");
            waiting.CancelRemaining();
            waiting.Resume();
        }, timeout.Token);
        Check(!allowed && waiting.IsCancelRemainingRequested && !waiting.IsStopped, "Recovery cancellation became a resume or fault");
        Console.WriteLine("PASS cancel during recovery pause");
    }

    private sealed class InteractiveConsent(UpdatePauseController queue, string when) : IRunnerConsent
    {
        public bool Confirm(RunnerPlanSnapshot plan, CancellationToken token)
        {
            if (when is "confirm" or "decline") queue.CancelRemaining();
            return when != "decline";
        }
    }

    private sealed class InteractiveEffects(UpdatePauseController queue, string when) : IRunnerEffects
    {
        internal int Starts;
        public bool IsAdministrator => false;
        public (bool Created, string Message) CreateRestorePoint() => throw new Exception("Unexpected restore");
        public ItemRunResult InstallDriver(PlanItem item, Action<int, string> progress) => throw new Exception("Unexpected driver");
        public ItemRunResult InstallSoftware(PlanItem item, bool silent, bool interactive) => throw new Exception("Missing callback");
        public ItemRunResult InstallSoftware(PlanItem item, bool silent, bool interactive, CancellationToken token, Action<string> phase)
        {
            if (when == "dispatch") queue.CancelRemaining();
            phase("winget-installer");
            Starts++;
            if (when == "verification") queue.CancelRemaining();
            phase("winget-verification");
            return new() { Id = item.Id, Kind = item.Kind, Success = true, Verified = true, RestartRequired = true };
        }
    }

    private sealed class Lease : IWinGetRecoveryLease
    {
        internal int Restored;
        public string Restore() { Restored++; return "restored"; }
    }

    private static async Task Scenario(string scenario)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var controller = new UpdatePauseController();
        var softwareCount = scenario switch { "between" or "last" => 1, "driver" => 0, _ => 3 };
        var items = Enumerable.Range(1, softwareCount).Select(i => new UpdateItem { Id = $"Contoso.Tool{i}",
            Name = $"Synthetic {i}", Kind = UpdateKind.Software, Source = "winget", InstalledVersion = "1.0",
            AvailableVersion = "2.0", PackageOperation = PackageOperations.Upgrade }).ToList();
        while (scenario != "last" && items.Count < 5)
        {
            var id = Guid.NewGuid().ToString();
            items.Add(new() { Id = id, Name = $"Synthetic driver {items.Count}", Kind = UpdateKind.Driver,
                Source = "Windows Update", InstalledVersion = "1", AvailableVersion = "2",
                DriverInstallMode = DriverInstallModes.WindowsUpdate, WindowsUpdateId = id,
                WindowsUpdateRevision = 1, WindowsUpdateServerSelection = 2 });
        }

        // Always start the console fixture, including the nominal administrator batch.
        var paths = new List<string>();
        Process Launch(ProcessStartInfo supplied)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--cancel-child");
            start.ArgumentList.Add(AppPaths.DataDirectory);
            foreach (var arg in supplied.ArgumentList) start.ArgumentList.Add(arg);
            var path = supplied.ArgumentList[1];
            if (paths.Count == 0) File.WriteAllText(path + ".scenario", scenario);
            paths.Add(path);
            return Process.Start(start)!;
        }
        var grants = 0;
        var prompts = 0;
        void Observe(UpdateRunStatus state)
        {
            if (scenario == "between" && state.Results.Count == 1 && state.Results[0].Verified)
                controller.CancelRemaining();
        }
        var running = new UpdateCoordinator().RunAsync(items, new AppSettings { CreateRestorePoint = false },
            controller, Observe, limit.Token, null, _ => { prompts++; return true; },
            () => { if (scenario == "before") controller.CancelRemaining(); }, Launch,
            () => { grants++; if (scenario == "grant") controller.CancelRemaining(); });
        try
        {
            if (scenario is not ("before" or "between" or "grant" or "control"))
            {
                var path = paths[0];
                await Until(() => File.Exists(path + ".waiting"), running);
                if (scenario is "paused" or "pending") controller.RequestPause();
                if (scenario == "paused")
                {
                    var status = JsonStorage.Read<UpdatePlan>(path)!.StatusFile;
                    File.WriteAllText(path + ".release", "");
                    await Until(() => JsonStorage.ReadSnapshot<UpdateRunStatus>(status, false)?.State == "Paused", running);
                }
                controller.CancelRemaining();
                controller.CancelRemaining();
                controller.Resume(); // Late commands cannot undo cancellation.
                if (scenario != "paused")
                {
                    Check(!running.IsCompleted, "Cancellation aborted the in-flight provider");
                    File.WriteAllText(path + ".release", "");
                }
            }

            var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            string[] Events(string suffix) => paths.Where(p => File.Exists(p + suffix))
                .SelectMany(p => File.ReadAllLines(p + suffix)).ToArray();
            int expected = scenario switch { "before" or "grant" or "preflight" => 0, "control" => 5, _ => 1 };
            var starts = Events(".starts");
            var verified = Events(".verified");
            Check(starts.SequenceEqual(items.Take(expected).Select(x => x.Id)),
                $"Expected {expected} start(s), got {starts.Length}");
            Check(verified.SequenceEqual(starts), "An active installer lost verification");
            Check(prompts == 1 && grants == (scenario switch { "before" => 0, "control" => 2, _ => 1 }),
                $"Unexpected grants {grants}, summaries {prompts}");
            var summary = UpdateSessionSummary.From(result.Results);
            Check(result.Total == items.Count && summary.SucceededCount == expected &&
                summary.CancelledCount == items.Count - expected && result.RestartRequired == (expected > 0),
                "Lost terminal outcomes or restart requirement");
            Check(result.Results.Select(x => x.ReportedTarget?.Id).SequenceEqual(items.Select(x => x.Id)),
                "Cancelled results do not match the confirmed targets");
            if (expected == items.Count)
                Check(result.State == "Completed" && result.Results.All(x => x.Verified), "Completed work was cancelled");
            else
                Check(result.State == "Cancelled" && result.Phase == "cancel-remaining" &&
                    result.Results.Skip(expected).All(x => x.Outcome == UpdateOutcomes.Cancelled &&
                        x.Phase == "cancel-remaining" && !x.InstallerSucceeded && !x.Verified),
                    "Pending items not distinguished from installer failure or pause loss");
            if (scenario == "during") VerifyHistory(items, result);
        }
        finally
        {
            foreach (var path in paths) File.WriteAllText(path + ".release", "");
            if (!running.IsCompleted)
            {
                controller.Resume();
                try { await running.WaitAsync(TimeSpan.FromSeconds(4)); } catch (Exception) { limit.Cancel(); }
            }
        }
    }

    private static void VerifyHistory(List<UpdateItem> items, UpdateRunStatus result)
    {
        var vm = new MainViewModel(null!);
        var save = typeof(MainViewModel).GetMethod("SaveRunToHistory", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Check(save.Invoke(vm, [items, result]) is true, "Failed to write isolated history");
        var history = JsonStorage.LoadHistory();
        var cancelled = LocalizationService.Text("Annullato", "Cancelled");
        Check(history.Count == 5 && history.Count(h => h.Result == cancelled) == 4 &&
            history.Single(h => h.Name == items[0].Name).Result == MainViewModel.GetHistoryResultLabel(result.Results[0]) &&
            history.All(h => h.PendingVerificationPlan == null), "1/5 history lost the verified entry or the four cancellations");
        Console.WriteLine("PASS 1/5 history reloaded, 1 verified + 4 cancelled, restart preserved");
    }

    private static async Task Until(Func<bool> ready, Task running)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (running.IsCompleted) { await running; throw new Exception("Missing fixture boundary"); }
            if (watch.Elapsed > TimeSpan.FromSeconds(6)) throw new TimeoutException("Fixture boundary timed out");
            await Task.Delay(20);
        }
    }

    internal sealed class Effects(string path) : IRunnerEffects
    {
        private readonly string _scenario = File.Exists(path + ".scenario") ? File.ReadAllText(path + ".scenario") : "";
        public bool IsAdministrator => true;
        public (bool Created, string Message) CreateRestorePoint() => throw new Exception("Unexpected restore point");
        public ItemRunResult InstallDriver(PlanItem item, Action<int, string> progress) => Execute(item, null);
        public ItemRunResult InstallSoftware(PlanItem item, bool silent, bool interactive) => throw new Exception("Missing phase callback");
        public ItemRunResult InstallSoftware(PlanItem item, bool silent, bool interactive, CancellationToken token,
            Action<string> phase) => Execute(item, phase);

        private ItemRunResult Execute(PlanItem item, Action<string>? phase)
        {
            var first = !File.Exists(path + ".starts");
            void Wait()
            {
                File.WriteAllText(path + ".waiting", "");
                if (!SpinWait.SpinUntil(() => File.Exists(path + ".release"), TimeSpan.FromSeconds(9)))
                    throw new TimeoutException("Synthetic provider timed out");
            }
            phase?.Invoke("winget-preflight");
            if (first && _scenario == "preflight") Wait();
            phase?.Invoke("winget-installer");
            File.AppendAllText(path + ".starts", item.Id + Environment.NewLine);
            if (first && _scenario is "during" or "paused" or "pending" or "last" or "driver") Wait();
            phase?.Invoke("winget-verification");
            if (first && _scenario == "verification") Wait();
            File.AppendAllText(path + ".verified", item.Id + Environment.NewLine);
            return new() { Id = item.Id, Name = item.Name, Kind = item.Kind, Success = true,
                Verified = true, InstallerSucceeded = true, RestartRequired = true,
                VerificationStatus = UpdateVerificationStatuses.Verified };
        }
    }
}
