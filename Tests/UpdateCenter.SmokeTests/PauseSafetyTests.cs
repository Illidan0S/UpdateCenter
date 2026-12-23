using System.Diagnostics;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static UnifiedConsentTests;

internal static class PauseSafetyTests
{
    // Other runner fixtures exercise the real pause channel in-process, using
    // the same GUID for their plan, status and signal as before.
    internal static int RunFixture(string path, bool admin, IRunnerConsent? consent, IRunnerEffects effects, CancellationToken token)
    {
        var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(path)["update-plan-".Length..], "N");
        using var controller = new UpdatePauseController(AppPaths.DataDirectory, id);
        using var channel = RunnerPauseChannel.Listen(controller, Path.Combine(AppPaths.DataDirectory, $"update-status-{id:N}.json"), Environment.ProcessId);
        return ElevatedUpdateRunner.Run(path, admin, consent, effects, token);
    }

    internal static async Task RunAsync(bool owner)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        if (owner) { await Scenario("exit"); return; }
        var failures = new List<string>();
        foreach (var scenario in new[] { "delete", "locked", "foreign", "replay", "resume", "mixed", "owner",
                     "unresponsive", "recovery", "recovery-unresponsive", "between-batches", "driver", "missing-before-start", "occupied", "diagnostics" })
        {
            try
            {
                if (scenario == "owner") await OwnerExit();
                else if (scenario is "unresponsive" or "recovery-unresponsive")
                    await UnresponsiveDispatcher(scenario == "recovery-unresponsive");
                else if (scenario == "recovery") await Recovery();
                else if (scenario == "occupied") OccupiedSignal();
                else if (scenario == "diagnostics") Diagnostics();
                else await Scenario(scenario);
                Console.WriteLine("PASS pause " + scenario);
            }
            catch (Exception ex) { failures.Add(scenario); Console.Error.WriteLine($"FAIL pause {scenario}: {ex.Message}"); }
        }
        Check(failures.Count == 0, "Pause failures: " + string.Join(", ", failures));
    }

    private static async Task UnresponsiveDispatcher(bool recovery)
    {
        // The owner process and pipe stay live, but its WPF dispatcher stops pumping.
        var ready = new TaskCompletionSource<UpdatePauseController>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? waiter = null;
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var controller = new UpdatePauseController(Dispatcher.CurrentDispatcher);
            if (recovery)
            {
                controller.RequestPause();
                waiter = UpdateCoordinator.WaitForRecoveryAsync(controller, new(), new(), _ => { }, default);
            }
            ready.SetResult(controller);
            release.Wait(TimeSpan.FromSeconds(15));
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            using var controller = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (!recovery) await Scenario("unresponsive", controller);
            else Check(!await waiter!.WaitAsync(TimeSpan.FromSeconds(6)) && controller.IsStopped,
                "Unresponsive UI left recovery pending or authorized it");
        }
        finally { release.Set(); thread.Join(TimeSpan.FromSeconds(2)); }
    }

    private static async Task Recovery()
    {
        var results = new Dictionary<string, ItemRunResult>();
        UpdateCoordinator.RecordAttempt(results, new() { Id = "Test", Kind = "Software", FailureReason = UpdateFailureReasons.FilesInUse });
        UpdateCoordinator.RecordAttempt(results, new() { Id = "Test", Kind = "Software", Outcome = UpdateOutcomes.Cancelled, Phase = "pause-stopped" });
        Check(results.Values.Single().FailureReason == UpdateFailureReasons.FilesInUse, "Unstarted retry replaced the original failure");
        UpdateCoordinator.RecordAttempt(results, new() { Id = "Test", Kind = "Software", Verified = true, RestartRequired = true });
        Check(results.Values.Single() is { Verified: true, RestartRequired: true }, "Lost a completed retry");
        foreach (var resume in new[] { false, true })
        {
            using var pause = new UpdatePauseController();
            pause.RequestPause();
            var states = new List<string>();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var allowed = await UpdateCoordinator.WaitForRecoveryAsync(pause, new(), new(), status =>
            {
                states.Add(status.State);
                if (status.State != "Paused") return;
                if (resume) pause.Resume();
                else File.Delete(pause.SignalPath);
            }, limit.Token);
            Check(allowed == resume && states.SequenceEqual(resume ? ["Paused", "Running"] : new[] { "Paused" }),
                "Owner-side recovery ignored a pause or permitted a retry after signal loss");
        }
    }

    private static void OccupiedSignal()
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(AppPaths.DataDirectory, $"update-pause-{id:N}.signal");
        File.WriteAllText(path, "existing");
        try
        {
            using var unexpected = new UpdatePauseController(AppPaths.DataDirectory, id);
            throw new Exception("Existing signal was overwritten");
        }
        catch (IOException ex)
        {
            Check(!ex.ToString().Contains(path) && File.ReadAllText(path) == "existing",
                "Signal initialization leaked a path or modified a pre-existing file");
        }
    }

    private static void Diagnostics()
    {
        using var pause = new UpdatePauseController();
        pause.RequestPause();
        pause.Resume();
        Check(pause.CheckBoundary() == PauseDecision.Paused, "Unconfirmed resume was accepted");
        pause.Resume();
        pause.Resume();
        File.Delete(pause.SignalPath);
        Check(pause.CheckBoundary() == PauseDecision.Stop, "Lost signal permitted a pending resume");
        var lines = Directory.GetFiles(AppPaths.LogsDirectory, "*.log").SelectMany(File.ReadLines).ToArray();
        Check(!lines.Any(x => x.Contains("update-pause-")), "Signal path leaked to diagnostics");
        var events = lines.Where(x => x.Contains("operation=pause |")).ToArray();
        foreach (var (command, outcome, previous, reason) in new[]
        {
            ("initialize", "stopped", "Starting", "signal-unavailable"),
            ("stop", "stopped", "Paused", "owner-unresponsive"),
            ("pause", "accepted", "Running", "explicit"),
            ("pause", "confirmed", "Requested", "boundary"),
            ("resume", "consumed", "ResumeRequested", "boundary"),
            ("resume", "ignored", "ResumeRequested", "unexpected-state"),
            ("check", "stopped", "Paused", "signal-missing"),
            ("check", "stopped", "Paused", "signal-unavailable"),
            ("check", "stopped", "Paused", "wrong-revision")
        })
            Check(events.Any(x => DateTimeOffset.TryParse(x.Split(' ')[0], out _) &&
                x.Contains($"phase={command} | outcome={outcome}") && x.Contains($"previous={previous} reason={reason}")),
                $"Missing pause diagnostic {command} {outcome} {reason}");
        Check(!events.Any(x => x.Contains(AppPaths.DataDirectory) || x.Contains("Contoso")), "Sensitive diagnostic");
    }

    private static async Task OwnerExit()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var start = new ProcessStartInfo(Environment.ProcessPath!, "--pause-owner")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using var owner = Process.Start(start)!;
        var line = await owner.StandardOutput.ReadLineAsync(limit.Token);
        var parts = line?.Split('|') ?? [];
        Check(parts.Length == 4 && parts[0] == "paused", "Missing pause handshake: " + line);
        using var runner = Process.GetProcessById(int.Parse(parts[1]));
        _ = runner.SafeHandle;
        await owner.StandardInput.WriteLineAsync("exit");
        await owner.WaitForExitAsync(limit.Token);
        await runner.WaitForExitAsync(limit.Token);
        Check(owner.ExitCode == 0, "Owner fixture failed");
        CheckStopped(parts[2], JsonStorage.Read<UpdateRunStatus>(parts[3])!);
    }

    private static async Task Scenario(string scenario, UpdatePauseController? controller = null)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var items = Enumerable.Range(1, 3).Select(i => new UpdateItem { Id = "Contoso.Tool" + i,
            Name = "Synthetic", Kind = UpdateKind.Software, Source = "winget", InstalledVersion = "1.0",
            AvailableVersion = "2.0", PackageOperation = PackageOperations.Upgrade }).ToList();
        if (scenario is "mixed" or "driver" or "between-batches")
        {
            if (scenario == "driver") items.Clear();
            if (scenario == "between-batches") items.RemoveRange(1, 2);
            var id = Guid.NewGuid().ToString();
            items.Add(new() { Id = id, Name = "Synthetic driver", Kind = UpdateKind.Driver,
                Source = "Windows Update", InstalledVersion = "1", AvailableVersion = "2",
                DriverInstallMode = DriverInstallModes.WindowsUpdate, WindowsUpdateId = id,
                WindowsUpdateRevision = 1, WindowsUpdateServerSelection = 2 });
        }
        var paths = new List<string>();
        var processes = new List<int>();
        Process Launch(ProcessStartInfo supplied)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--pause-child");
            start.ArgumentList.Add(AppPaths.DataDirectory);
            foreach (var arg in supplied.ArgumentList) start.ArgumentList.Add(arg);
            paths.Add(supplied.ArgumentList[1]);
            var child = Process.Start(start)!;
            processes.Add(child.Id);
            return child;
        }
        var pause = controller ?? new UpdatePauseController();
        var settings = new AppSettings { CreateRestorePoint = false };
        void Begin()
        {
            if (scenario == "driver") pause.RequestPause();
            if (scenario == "missing-before-start") File.Delete(pause.SignalPath);
        }
        var running = new UpdateCoordinator().RunAsync(items, settings, pause, _ => { }, limit.Token,
            null, _ => true, Begin, Launch);
        FileStream? block = null;
        try
        {
            if (scenario is "driver" or "missing-before-start")
            {
                if (scenario == "driver")
                {
                    await Until(() => paths.Count > 0 && JsonStorage.ReadSnapshot<UpdatePlan>(paths[0], false) is { } plan &&
                        JsonStorage.ReadSnapshot<UpdateRunStatus>(plan.StatusFile, false)?.State == "Paused", running);
                    File.Delete(pause.SignalPath);
                }
                var stopped = await running.WaitAsync(TimeSpan.FromSeconds(7));
                CheckStopped(paths[0], stopped, 0, items.Count);
                return;
            }
            await Until(() => paths.Count > 0 && File.Exists(paths[0] + ".entered"), running);
            var path = paths[0];
            if (scenario == "between-batches")
            {
                var driver = paths[1];
                var driverStatus = JsonStorage.Read<UpdatePlan>(driver)!.StatusFile;
                pause.RequestPause();
                File.WriteAllText(path + ".finish1", "");
                await Until(() => JsonStorage.ReadSnapshot<UpdateRunStatus>(driverStatus, false)?.State == "Paused", running);
                Check(Count(driver) == 0, "Driver started across a pending software pause");
                File.Delete(pause.SignalPath);
                var outcome = await running.WaitAsync(TimeSpan.FromSeconds(5));
                CheckStopped(path, outcome, 1, 2);
                Check(Count(driver) == 0, "Signal loss started the paused driver");
                return;
            }
            var statusPath = JsonStorage.Read<UpdatePlan>(path)!.StatusFile;
            async Task PauseAfter(int count)
            {
                pause.RequestPause();
                File.WriteAllText(path + ".finish" + count, "");
                await Until(() => JsonStorage.ReadSnapshot<UpdateRunStatus>(statusPath, false) is
                    { State: "Paused" } s && s.Results.Count == count, running);
                Check(Count(path) == count, "Pause interrupted the current update or allowed the next one");
            }
            if (scenario is not ("resume" or "replay")) File.WriteAllText(path + ".finish2", "");
            await PauseAfter(1);
            switch (scenario)
            {
                case "exit":
                    Console.WriteLine($"paused|{processes[0]}|{path}|{statusPath}");
                    Console.Out.Flush();
                    if (await Console.In.ReadLineAsync(limit.Token) == "exit") Environment.Exit(0);
                    throw new Exception("Exit signal missing");
                case "unresponsive": break;
                case "locked":
                    block = File.Open(pause.SignalPath, FileMode.Open, FileAccess.Read, FileShare.None);
                    break;
                case "foreign":
                    var other = new UpdatePauseController();
                    try
                    {
                        other.RequestPause();
                        File.Copy(other.SignalPath, pause.SignalPath, true);
                    }
                    finally { other.Cleanup(); }
                    break;
                case "replay":
                case "resume":
                    var old = File.ReadAllBytes(pause.SignalPath);
                    pause.Resume();
                    pause.Resume();
                    await Until(() => File.Exists(path + ".second"), running);
                    await PauseAfter(2);
                    if (scenario == "replay") File.WriteAllBytes(pause.SignalPath, old);
                    else
                    {
                        await Task.Delay(750);
                        Check(Count(path) == 2 && !running.IsCompleted, "Duplicate resume released another pause");
                        pause.Resume();
                        var final = await running.WaitAsync(TimeSpan.FromSeconds(5));
                        Check(final.State == "Completed" && final.Results.Count == 3 && final.Results.All(x => x.Verified)
                            && Count(path) == 3, "Explicit resume did not finish exactly once");
                        return;
                    }
                    break;
                default: File.Delete(pause.SignalPath); break;
            }
            var result = await running.WaitAsync(TimeSpan.FromSeconds(7));
            CheckStopped(path, result, scenario == "replay" ? 2 : 1, items.Count);
            if (scenario == "mixed") Check(Count(paths[1]) == 0, "Started driver after stop");
        }
        finally
        {
            block?.Dispose();
            // Release the simulated installer even if an assertion fails.
            foreach (var path in paths)
            {
                File.WriteAllText(path + ".finish1", "");
                File.WriteAllText(path + ".finish2", "");
            }
            if (!running.IsCompleted)
            {
                pause.Resume();
                try { await running.WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { limit.Cancel(); }
            }
            pause.Cleanup();
        }
    }

    private static int Count(string path) => File.Exists(path + ".calls") ? File.ReadAllLines(path + ".calls").Length : 0;

    private static void CheckStopped(string path, UpdateRunStatus result, int completed = 1, int total = 3)
    {
        Check(Count(path) == completed, $"Unauthorized starts after pause: {Count(path) - completed}");
        Check(result.Phase == "pause-stopped", "Missing safe stop phase");
        Check(result.State == "Cancelled" && result.Results.Count == total && result.RestartRequired == (completed > 0) &&
            result.Results.Take(completed).All(x => x.Verified && x.Success) &&
            result.Results.Skip(completed).All(x => x.Outcome == UpdateOutcomes.Cancelled && x.ReportedTarget != null),
            "Safe stop lost outcomes, targets or restart requirement");
    }

    private static async Task Until(Func<bool> ready, Task running)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (running.IsCompleted) { await running; throw new Exception("Runner finished before the expected boundary"); }
            if (clock.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Missing fixture handshake");
            await Task.Delay(20);
        }
    }

    internal sealed class Effects(string path) : IRunnerEffects
    {
        public bool IsAdministrator => true;
        public (bool Created, string Message) CreateRestorePoint() => throw new Exception("Unexpected restore point");
        public ItemRunResult InstallDriver(PlanItem item, Action<int, string> progress) => Execute(item);
        public ItemRunResult InstallSoftware(PlanItem item, bool silent, bool interactive) => Execute(item);
        private ItemRunResult Execute(PlanItem item)
        {
            File.AppendAllText(path + ".calls", item.Id + Environment.NewLine);
            var count = Count(path);
            if (count < 3)
            {
                File.WriteAllText(path + (count == 1 ? ".entered" : ".second"), "");
                if (!SpinWait.SpinUntil(() => File.Exists(path + ".finish" + count), TimeSpan.FromSeconds(7)))
                    throw new TimeoutException("Simulated installer deadline");
            }
            return new() { Id = item.Id, Name = item.Name, Kind = item.Kind, Success = true,
                InstallerSucceeded = true, Verified = true, RestartRequired = count == 1,
                VerificationStatus = UpdateVerificationStatuses.Verified };
        }
    }
}
