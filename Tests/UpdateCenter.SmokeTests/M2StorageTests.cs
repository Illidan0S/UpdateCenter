using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M2StorageTests
{
    internal static void Run()
    {
        var root = AppPaths.DataDirectory;
        Check(Guid.TryParseExact(Path.GetFileName(root), "N", out _) &&
            Path.GetDirectoryName(root) == Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests") &&
            !Directory.Exists(root), "fresh GUID root required");
        Directory.CreateDirectory(root);
        var aged = PathFor("update-status-aged");
        File.WriteAllText(aged, "\"previous\"");
        File.SetLastWriteTimeUtc(aged, DateTime.UtcNow.AddDays(-2));
        JsonStorage.WithFileLock(aged, () =>
        {
            AppPaths.EnsureCreated();
            LogService.Write("M2 retention fixture");
            Check(File.Exists(aged), "retention deleted a channel inside its transaction");
            return true;
        });
        var orphan = JsonStorage.StagePath(PathFor("update-plan-abandoned"), null);
        var active = JsonStorage.StagePath(PathFor("update-status-active"), null);
        File.WriteAllText(orphan, "partial");
        File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddDays(-2));
        File.WriteAllText(active, "pending");
        AppPaths.EnsureCreated();
        Check(!File.Exists(aged) && !File.Exists(orphan) && File.Exists(active), "incorrect channel retention");
        File.Delete(active);
        Console.WriteLine("PASS FirstPublicationSkipsRetention");
        foreach (Action test in new Action[]
        {
            AllFamiliesPreservePrevious, RetryOnlyUnchangedSharingViolations,
            NoSuccessWithoutPublication, InterruptedReplacementAndStaleBackup,
            UnrecoverablePairIsRetained, BrokenReadsCannotOverwriteArchives,
            HistoryMergeHonorsNewerDecisions, SettingsAndSuppressionTransactions,
            ProtectedDaclSurvivesReplace, ValidatedChannelOnly, CleanupAfterCommitNeverRepublishes,
            InvalidBackupAndChangedDaclStayIsolated, PinnedDirectoryCannotMove, BoundedContention
        })
        {
            test();
            Console.WriteLine("PASS " + test.Method.Name);
        }
    }

    private static string PathFor(string name) => Path.Combine(AppPaths.DataDirectory, name + ".json");

    private static void AllFamiliesPreservePrevious()
    {
        Exercise("settings", new AppSettings { LanguageMode = "it" }, new AppSettings { LanguageMode = "en" });
        Exercise("history", new List<HistoryEntry> { new() { Name = "old" } }, [new() { Name = "new" }]);
        Exercise("suppressions", new List<WinGetApplicabilitySuppression> { new() { PackageId = "old" } },
            [new() { PackageId = "new" }]);
        Exercise("plan", new UpdatePlan { StatusFile = "old" }, new UpdatePlan { StatusFile = "new" });
        Exercise("status", new UpdateRunStatus { Message = "old" }, new UpdateRunStatus { Message = "new" });
        Exercise("driver-request", new DriverRepairRequest { DeviceName = "old" }, new DriverRepairRequest { DeviceName = "new" });
        Exercise("driver-status", new DriverRepairResult { Message = "old" }, new DriverRepairResult { Message = "new" });

        static void Exercise<T>(string family, T old, T next)
        {
            var path = PathFor("family-" + family);
            JsonStorage.WriteAtomic(path, old);
            var prior = File.ReadAllBytes(path);
            foreach (var code in new[] { 1175, 1176, 1177 })
            {
                var operations = new Ops((source, dest) =>
                {
                    if (code == 1177) File.Move(dest, Path.ChangeExtension(source, "bak"));
                    throw Error(code);
                });
                var failure = Throws<AtomicWriteException>(() => Write(path, next, operations));
                Check(failure.Attempts == 1 && (failure.HResult & 65535) == code &&
                    File.ReadAllBytes(path).SequenceEqual(prior), family + " lost prior bytes " + code);
                NoArtifacts(path);
            }
            JsonStorage.WriteAtomic(path, next);
            Check(!File.ReadAllBytes(path).SequenceEqual(prior) &&
                JsonElement.DeepEquals(JsonStorage.Read<JsonElement>(path), JsonSerializer.SerializeToElement(next)),
                family + " next publication failed");
            NoArtifacts(path);
        }
    }

    private static void RetryOnlyUnchangedSharingViolations()
    {
        var path = PathFor("retry");
        foreach (var code in new[] { 32, 33 })
        foreach (var persistent in new[] { false, true })
        {
            JsonStorage.WriteAtomic(path, "old");
            int calls = 0, waits = 0;
            var ops = new Ops((source, dest) =>
            {
                if (++calls < 3 || persistent) throw Error(code);
                new AtomicFileOperations().MoveReplace(source, dest);
            });
            void Attempt() => JsonStorage.WriteAtomic(path, "next", "test-retry", ops, d =>
            {
                Check(d.TotalMilliseconds == 25, "unbounded delay");
                waits++;
            });
            if (persistent) Check(Throws<AtomicWriteException>(Attempt) is { Attempts: 3, WasTransient: true },
                "sharing failure did not propagate");
            else Attempt();
            Check(waits == 2 && calls == 3 && JsonStorage.Read<string>(path) == (persistent ? "old" : "next"),
                "wrong retry policy");
            NoArtifacts(path);
        }
        var changed = new Ops((_, dest) => { File.WriteAllText(dest, "\"newer\""); throw Error(32); });
        Throws<AtomicWriteException>(() => Write(path, "stale", changed));
        Check(changed.Calls == 1 && JsonStorage.Read<string>(path) == "newer", "retry overwrote a successor");
        NoArtifacts(path);
    }

    private static void NoSuccessWithoutPublication()
    {
        var path = PathFor("noop");
        JsonStorage.WriteAtomic(path, "old");
        Throws<AtomicWriteException>(() => Write(path, "new", new Ops((_, _) => { })));
        Check(JsonStorage.Read<string>(path) == "old", "no-op changed old JSON");
        JsonStorage.WriteAtomic(path, "again");
        NoArtifacts(path);
        // Keep evidence if an operation returns without publishing the intended bytes.
        Throws<AtomicWriteException>(() => Write(path, "new", new Ops((source, dest) =>
        {
            File.Replace(source, dest, Path.ChangeExtension(source, "bak"));
            File.WriteAllText(dest, "{");
        })));
        Check(Artifacts(path).Count() == 1 && File.ReadAllText(Artifacts(path).Single()) == "\"again\"",
            "verification failure discarded the recoverable previous data");
        Throws<IOException>(() => JsonStorage.ReadPersistent<string>(path));
        Check(Artifacts(path).Count() == 1, "failed read discarded evidence");
    }

    private static void InterruptedReplacementAndStaleBackup()
    {
        var path = PathFor("restart");
        JsonStorage.WriteAtomic(path, "A");
        var previous = File.ReadAllBytes(path);
        var stage = JsonStorage.StagePath(path, previous);
        var backup = Path.ChangeExtension(stage, "bak");
        File.WriteAllText(stage, "\"B\"");
        File.Move(path, backup);
        Check(JsonStorage.ReadPersistent<string>(path) == "A", "unfinished replacement not recovered");
        NoArtifacts(path);

        File.WriteAllText(stage, "\"B\"");
        File.Replace(stage, path, backup, ignoreMetadataErrors: false);
        Check(JsonStorage.ReadPersistent<string>(path) == "B", "stale A replaced published B");
        NoArtifacts(path);

        // Interrupted after moving a backup back, before deleting the stage.
        File.WriteAllText(stage, "\"uncommitted\"");
        Check(JsonStorage.ReadPersistent<string>(path) == "B", "uncommitted staging was promoted");
        NoArtifacts(path);
        var first = PathFor("never-committed");
        File.WriteAllText(JsonStorage.StagePath(first, null), "{");
        Check(JsonStorage.ReadPersistent<string>(first) is null && !File.Exists(first), "failed create was promoted");
        NoArtifacts(first);
        for (var i = 0; i < 40; i++) JsonStorage.WriteAtomic(path, i.ToString());
        NoArtifacts(path);
    }

    private static void UnrecoverablePairIsRetained()
    {
        var path = PathFor("interrupted");
        JsonStorage.WriteAtomic(path, "old");
        var stage = JsonStorage.StagePath(path, Encoding.UTF8.GetBytes("\"old\""));
        File.Delete(path);
        var backup = Path.ChangeExtension(stage, "bak");
        File.WriteAllText(stage, "\"pending\"");
        File.WriteAllText(backup, "\"other\"");
        Throws<IOException>(() => JsonStorage.ReadPersistent<string>(path));
        Throws<IOException>(() => JsonStorage.WriteAtomic(path, "default"));
        Check(!File.Exists(path) && File.Exists(backup) && File.Exists(stage), "bad backup restored or evidence lost");
        File.WriteAllText(backup, "\"old\"");
        using (new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.None))
            Throws<IOException>(() => JsonStorage.ReadPersistent<string>(path));
        Check(!File.Exists(path) && File.Exists(backup) && File.Exists(stage), "interrupted recovery not retryable");
        Check(JsonStorage.ReadPersistent<string>(path) == "old", "second recovery failed");
        NoArtifacts(path);
    }

    private static void BrokenReadsCannotOverwriteArchives()
    {
        foreach (var corrupt in new[] { "{", "null", "[]" })
        {
            File.WriteAllText(AppPaths.SettingsFile, corrupt);
            var fallback = JsonStorage.LoadSettings();
            fallback.LanguageMode = "en";
            Throws<IOException>(() => JsonStorage.SaveSettings(fallback));
            Check(File.ReadAllText(AppPaths.SettingsFile) == corrupt, "settings overwritten by defaults");
        }
        File.WriteAllText(AppPaths.SettingsFile, """{"ThemeMode":"Scuro"}""");
        AppSettings unavailable;
        using (new FileStream(AppPaths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            unavailable = JsonStorage.LoadSettings();
            unavailable.LanguageMode = "en";
            Throws<IOException>(() => JsonStorage.SaveSettings(unavailable));
        }
        JsonStorage.SaveSettings(unavailable);
        Check(JsonStorage.LoadSettings() is { ThemeMode: "Scuro", LanguageMode: "en" },
            "retry of one preference erased valid settings");
        File.WriteAllText(AppPaths.HistoryFile, "{");
        Throws<IOException>(() => JsonStorage.SaveHistory([]));
        Throws<IOException>(() => JsonStorage.AppendHistory([new() { Name = "new" }]));
        Check(File.ReadAllText(AppPaths.HistoryFile) == "{", "corrupt history overwritten");
        File.WriteAllText(AppPaths.HistoryFile, "[]");
        File.WriteAllText(AppPaths.WinGetApplicabilityFile, "null");
        Check(!WinGetApplicabilityStore.RecordNotApplicable(SuppressionItem(0)) &&
            File.ReadAllText(AppPaths.WinGetApplicabilityFile) == "null", "failed suppression reported success");
        File.WriteAllText(AppPaths.WinGetApplicabilityFile, "[]");
    }

    private static void HistoryMergeHonorsNewerDecisions()
    {
        var row = new HistoryEntry { Name = "pending", Result = "pending", Timestamp = DateTime.UnixEpoch };
        JsonStorage.SaveHistory([row]);
        var old = JsonStorage.HistorySnapshot(row);
        JsonStorage.AppendHistory([new() { Name = "another" }]);
        row.Result = "verified";
        var rows = JsonStorage.ReconcileHistory([old], [row]);
        Check(rows.Count == 2 && rows.Single(x => x.Name == row.Name).Result == "verified", "concurrent append lost");
        row.Result = "stale";
        Check(JsonStorage.ReconcileHistory([old], [row]).Single(x => x.Name == row.Name).Result == "verified",
            "late verification regressed an outcome");
        JsonStorage.SaveHistory([]);
        Check(JsonStorage.ReconcileHistory([old], [row]).Count == 0, "clear undone by stale verification");
        JsonStorage.SaveHistory([row, row]);
        var ambiguous = JsonStorage.HistorySnapshot(row);
        row.Result = "other";
        Check(JsonStorage.ReconcileHistory([ambiguous], [row]).All(x => x.Result == "stale"), "ambiguous row replaced");
        var bounded = JsonStorage.AppendHistory(Enumerable.Range(1, 510).Select(i =>
            new HistoryEntry { Name = i.ToString(), Timestamp = DateTime.UnixEpoch.AddDays(i) }));
        Check(bounded.Count == 500 && bounded[0].Name == "510" && bounded[^1].Name == "11", "history retention");
    }

    private static PlanItem SuppressionItem(int id) => new()
    {
        Id = "Fixture.App" + id, Source = "winget", InstalledVersion = "1.0", AvailableVersion = "2.0",
        WinGetBinding = new("user", "fixture", "S-1-5-21-1", "v1.30.310", "", "exe", "x64", "Safe")
    };

    private static void SettingsAndSuppressionTransactions()
    {
        var a = JsonStorage.LoadSettings();
        var b = JsonStorage.LoadSettings();
        a.LastScanUtc = DateTime.UnixEpoch;
        b.ThemeMode = "Chiaro";
        JsonStorage.SaveSettings(a);
        JsonStorage.SaveSettings(b);
        Check(JsonStorage.LoadSettings() is { ThemeMode: "Chiaro" } s && s.LastScanUtc == DateTime.UnixEpoch,
            "a stale settings snapshot erased the scan");
        var earlier = JsonStorage.LoadSettings();
        var later = JsonStorage.LoadSettings();
        earlier.PendingAppUpdateVersion = "1.2.3";
        earlier.LastAppUpdateCheckUtc = DateTime.UnixEpoch;
        JsonStorage.SaveSettings(earlier);
        later.LastAppUpdateCheckUtc = DateTime.UnixEpoch.AddDays(1);
        JsonStorage.SaveSettings(later);
        Check(JsonStorage.LoadSettings() is { PendingAppUpdateVersion: "" } last &&
            last.LastAppUpdateCheckUtc == later.LastAppUpdateCheckUtc, "mixed observations from two checks");
        Parallel.For(0, 8, i => Check(WinGetApplicabilityStore.RecordNotApplicable(SuppressionItem(i)), "record failed"));
        Check(WinGetApplicabilityStore.RecordNotApplicable(SuppressionItem(2)), "upsert failed");
        var persisted = WinGetApplicabilityStore.ReadForScan();
        Check(persisted.Count == 8 && persisted.Select(x => x.PackageId).Distinct().Count() == 8, "lost upserts");
    }

    private static void ProtectedDaclSurvivesReplace()
    {
        var path = PathFor("protected");
        JsonStorage.WriteAtomic(path, "old");
        var info = new FileInfo(path);
        var acl = info.GetAccessControl(AccessControlSections.Access);
        acl.SetAccessRuleProtection(true, true);
        info.SetAccessControl(acl);
        string Dacl() => info.GetAccessControl(AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var initial = Dacl();
        JsonStorage.WriteAtomic(path, "next");
        Check(Dacl() == initial, "protected DACL changed");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Throws<IOException>(() => JsonStorage.WriteAtomic(path, "blocked"));
        Check(Dacl() == initial && JsonStorage.Read<string>(path) == "next", "locked destination was corrupted");
        NoArtifacts(path);
    }

    private static void ValidatedChannelOnly()
    {
        string Validate(string path) => AppPaths.ValidateStorageChannelPath(path, "update-status-", ".json", "invalid");
        var good = PathFor("update-status-valid");
        Check(Validate(good) == good, "valid channel rejected");
        Throws<UnauthorizedAccessException>(() => Validate(good + ":alt.json"));
        Throws<UnauthorizedAccessException>(() => Validate(PathFor("nested/update-status-invalid")));
        var dir = PathFor("update-status-directory");
        Directory.CreateDirectory(dir);
        Throws<UnauthorizedAccessException>(() => Validate(dir));
        var id = Guid.NewGuid().ToString("N");
        var request = PathFor("driver-repair-" + id);
        var invalid = PathFor("nested/driver-repair-status-rejected");
        // Both payloads lack a device ID and INF. They must fail before privilege or device operations.
        JsonStorage.WriteAtomic(request, new DriverRepairRequest { StatusFile = invalid });
        Check(DriverRepairService.RunAdministrator(request) == 1 && !File.Exists(invalid), "unvalidated error channel written");
        var wrong = PathFor("driver-repair-status-" + Guid.NewGuid().ToString("N"));
        JsonStorage.WriteAtomic(request, new DriverRepairRequest { StatusFile = wrong });
        Check(DriverRepairService.RunAdministrator(request) == 1 && !File.Exists(wrong), "cross-request status written");
        var valid = PathFor("driver-repair-status-" + id);
        Throws<UnauthorizedAccessException>(() =>
            AppPaths.PairedStatusPath(valid, valid, "driver-repair-", "driver-repair-status-"));
        Throws<UnauthorizedAccessException>(() => AppPaths.PairedStatusPath(PathFor("update-plan-" + id),
            PathFor("update-status-" + Guid.NewGuid().ToString("N")), "update-plan-", "update-status-"));
        JsonStorage.WriteAtomic(request, new DriverRepairRequest { StatusFile = valid });
        Check(DriverRepairService.RunAdministrator(request) == 1 &&
            JsonStorage.Read<DriverRepairResult>(valid) is { Success: false }, "validated failure not persisted");
    }

    private static void CleanupAfterCommitNeverRepublishes()
    {
        var path = PathFor("update-status-cleanup");
        JsonStorage.WriteAtomic(path, "old");
        FileStream? blocked = null;
        try
        {
            var ops = new Ops((source, dest) =>
            {
                var old = Path.ChangeExtension(source, "bak");
                File.Replace(source, dest, old);
                blocked = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read);
            });
            Write(path, "committed", ops);
            Check(ops.Calls == 1 && JsonStorage.ReadPersistent<string>(path) == "committed",
                "cleanup failure invalidated a verified publication");
            Throws<IOException>(() => JsonStorage.WriteAtomic(path, "another"));
            JsonStorage.TryDeleteChannel(path);
            Check(File.Exists(path) && Artifacts(path).Count() == 1, "cleanup orphaned backup or accumulated sidecars");
        }
        finally { blocked?.Dispose(); }
        Check(JsonStorage.ReadPersistent<string>(path) == "committed", "stale backup replaced a verified publication");
        NoArtifacts(path);
        JsonStorage.TryDeleteChannel(path, DateTime.UtcNow.AddDays(-1));
        Check(File.Exists(path), "retention deleted a fresh channel");
        JsonStorage.TryDeleteChannel(path);
        Check(!File.Exists(path), "completed channel not deleted");
    }

    private static void InvalidBackupAndChangedDaclStayIsolated()
    {
        var path = PathFor("invalid-history");
        File.WriteAllText(path, "[null]");
        var stage = JsonStorage.StagePath(path, File.ReadAllBytes(path));
        var backup = Path.ChangeExtension(stage, "bak");
        File.WriteAllText(stage, "[]");
        File.Move(path, backup);
        Throws<IOException>(() => JsonStorage.ReadPersistent<List<HistoryEntry>>(path));
        Check(!File.Exists(path) && File.Exists(backup) && File.Exists(stage), "null history entry promoted");
        File.WriteAllText(AppPaths.HistoryFile, "[null]");
        Check(JsonStorage.LoadHistory().Count == 0, "invalid row escaped into UI");
        Throws<IOException>(() => JsonStorage.SaveHistory([]));
        Check(File.ReadAllText(AppPaths.HistoryFile) == "[null]", "fallback erased invalid archive");
        File.WriteAllText(AppPaths.HistoryFile, "[]");

        path = PathFor("acl-drift");
        JsonStorage.WriteAtomic(path, "original");
        stage = JsonStorage.StagePath(path, File.ReadAllBytes(path));
        backup = Path.ChangeExtension(stage, "bak");
        File.WriteAllText(stage, "\"new\"");
        File.Move(path, backup);
        var info = new FileInfo(backup);
        var acl = info.GetAccessControl(AccessControlSections.Access);
        acl.SetAccessRuleProtection(!acl.AreAccessRulesProtected, true);
        info.SetAccessControl(acl);
        Throws<IOException>(() => JsonStorage.ReadPersistent<string>(path));
        Check(!File.Exists(path) && File.Exists(backup) && File.Exists(stage), "altered ACL restored from backup");
    }

    private static void PinnedDirectoryCannotMove()
    {
        var dir = Path.Combine(AppPaths.DataDirectory, "pinned");
        var moved = dir + "-moved";
        var path = Path.Combine(dir, "snapshot.json");
        JsonStorage.WriteAtomic(path, "old");
        JsonStorage.WithFileLock(path, () =>
        {
            try { Directory.Move(dir, moved); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
            throw new InvalidOperationException("The locked directory was redirected.");
        });
        Directory.Move(dir, moved);
        Check(File.ReadAllText(Path.Combine(moved, "snapshot.json")) == "\"old\"", "pin outlived its transaction");
    }

    internal static async Task ViewModelAsync()
    {
        await InitialSelectionTests.OnDispatcherAsync(async () =>
        {
            var vm = new UpdateCenter.ViewModels.MainViewModel(InitialSelectionTests.Sources([]));
            var other = JsonStorage.LoadSettings();
            other.ThemeMode = "Scuro";
            JsonStorage.SaveSettings(other);
            await vm.ScanAsync();
            Check(vm.Progress == 100 && vm.Settings.LastScanUtc is not null &&
                JsonStorage.LoadSettings() is { ThemeMode: "Scuro" } saved &&
                saved.LastScanUtc == vm.Settings.LastScanUtc, "scan save lost concurrent preferences");
            Console.WriteLine("PASS ScanTimestampPreservesConcurrentPreferences");
            File.WriteAllText(AppPaths.HistoryFile, "[null]");
            var status = new UpdateRunStatus { State = "Completed",
                Results = [new ItemRunResult { Id = "Fixture.Result", Name = "Session result", Success = true }] };
            var record = typeof(UpdateCenter.ViewModels.MainViewModel).GetMethod("SaveRunToHistory",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            Check(record.Invoke(vm, new object[] { Array.Empty<UpdateItem>(), status }) is false &&
                vm.History.Single().Name == "Session result" && File.ReadAllText(AppPaths.HistoryFile) == "[null]",
                "failed history publication hid or relabeled the result");
            Throws<IOException>(vm.ClearHistory);
            Check(vm.History.Count == 1, "failed clear erased visible results");
            Console.WriteLine("PASS HistoryFailureKeepsSessionResults");
        });
    }

    private static void BoundedContention()
    {
        var path = PathFor("timeout");
        JsonStorage.WriteAtomic(path, "prior");
        using var locked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = Task.Run(() => JsonStorage.WithFileLock(path, () =>
        {
            locked.Set();
            Check(release.Wait(TimeSpan.FromSeconds(10)), "contention owner timed out");
            return true;
        }));
        try
        {
            Check(locked.Wait(TimeSpan.FromSeconds(5)), "mutex not acquired");
            var failure = Throws<IOException>(() => JsonStorage.WriteAtomic(path, "stale"));
            Check(failure.Message.Contains("Timeout"), "contention not reported");
        }
        finally { release.Set(); owner.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        JsonStorage.WriteAtomic(path, "recovered");
        Check(JsonStorage.Read<string>(path) == "recovered", "mutex was not released");
        NoArtifacts(path);
    }

    private static IEnumerable<string> Artifacts(string path) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + ".uc-*");

    private static void NoArtifacts(string path) => Check(!Artifacts(path).Any(), "residual files for " + path);

    private static void Write<T>(string path, T next, Ops ops) => JsonStorage.WriteAtomic(path, next, "m2", ops,
        _ => throw new InvalidOperationException("unexpected retry"));

    private static IOException Error(int code) => new("Controlled failure", unchecked((int)0x80070000) | code);

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private sealed class Ops(Action<string, string> publish) : IAtomicFileOperations
    {
        public int Calls { get; private set; }
        public void WriteAndFlush(string path, string contents) => new AtomicFileOperations().WriteAndFlush(path, contents);
        public void MoveReplace(string source, string destination) { Calls++; publish(source, destination); }
        public void DeleteIfExists(string path) => File.Delete(path);
    }
}
