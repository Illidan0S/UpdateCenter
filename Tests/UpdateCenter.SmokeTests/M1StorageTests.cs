using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M1StorageTests
{
    private const int UnableToRemoveReplaced = 1175;
    private const int UnableToMoveReplacement = 1176;
    private const int UnableToMoveReplacementWithRenamedOriginal = 1177;
    private static readonly TimeSpan ConcurrentTimeout = TimeSpan.FromSeconds(10);

    internal static void Run()
    {
        var root = IsolatedRoot();
        var planPath = Path.Combine(root, "update-plan-m1.json");
        var statusPath = Path.Combine(root, "update-status-m1.json");
        var repairRequestPath = Path.Combine(root, "driver-repair-m1.json");
        var repairStatusPath = Path.Combine(root, "driver-repair-status-m1.json");
        var oldSettings = new AppSettings { LanguageMode = "it" };
        var newSettings = new AppSettings { LanguageMode = "en" };
        List<HistoryEntry> oldHistory = [new() { Name = "M1 saved history", Timestamp = DateTime.UnixEpoch }];
        List<HistoryEntry> newHistory = [new() { Name = "M1 new history", Timestamp = DateTime.UnixEpoch }];

        Check1175("settings", AppPaths.SettingsFile, oldSettings, newSettings, JsonStorage.SaveSettings);
        Check1175("history", AppPaths.HistoryFile, oldHistory, newHistory, JsonStorage.SaveHistory);
        Check1175("winget-applicability", AppPaths.WinGetApplicabilityFile,
            new List<WinGetApplicabilitySuppression> { Suppression("Fixture.Saved") },
            new List<WinGetApplicabilitySuppression> { Suppression("Fixture.New") });
        Check1175("update-plan", planPath,
            new UpdatePlan { StatusFile = statusPath, Items = [new() { Id = "Fixture.Saved" }] },
            new UpdatePlan { StatusFile = statusPath, Items = [new() { Id = "Fixture.New" }] });
        Check1175("update-status", statusPath, Status("saved", 1), Status("new", 2));
        Check1175("driver-repair-request", repairRequestPath,
            new DriverRepairRequest { DeviceName = "Fixture saved device", StatusFile = repairStatusPath },
            new DriverRepairRequest { DeviceName = "Fixture new device", StatusFile = repairStatusPath });
        Check1175("driver-repair-status", repairStatusPath,
            new DriverRepairResult { Message = "saved" }, new DriverRepairResult { Message = "new" });

        CheckHeartbeatRecovery(Path.Combine(root, "update-status-m1-heartbeat.json"));
        CheckRequiredStatusPropagation(Path.Combine(root, "update-status-m1-final.json"));
        CheckConcurrentReplacement(Path.Combine(root, "update-status-m1-concurrent.json"));
        ObservePartialReplacement(UnableToMoveReplacement);
        ObservePartialReplacement(UnableToMoveReplacementWithRenamedOriginal);
    }

    internal static void RunPreservationInvariant(int win32Code)
    {
        var (path, _, savedBytes) = SimulatePartialReplacement(win32Code);
        var name = $"m1-storage-{win32Code}-canonical-preservation";
        Check(File.Exists(path), name, "the canonical file disappeared after the failed write");
        Check(File.ReadAllBytes(path).SequenceEqual(savedBytes), name, "the canonical file changed after the failed write");
        Console.WriteLine($"PASS {name}");
    }

    private static void Check1175<T>(string label, string path, T saved, T replacement, Action<T>? seed = null)
    {
        var singleName = $"m1-storage-1175-single-{label}";
        if (seed is null) JsonStorage.WriteAtomic(path, saved);
        else seed(saved);
        AssertPayload(path, saved, singleName);
        var savedBytes = File.ReadAllBytes(path);
        var injected = Win32Failure(UnableToRemoveReplaced);
        var remainingFailures = 1;
        var once = new TestFileOperations((source, destination) =>
        {
            if (remainingFailures-- > 0) throw injected;
            new AtomicFileOperations().MoveReplace(source, destination);
        });

        Assert1175Preserves(singleName, path, replacement, savedBytes, once, injected);
        Write(singleName, path, replacement, once);
        Check(once.MoveCalls == 2, singleName, "a later explicit write did not publish on its first attempt");
        AssertPayload(path, replacement, singleName);
        AssertNoStagedFiles(path, singleName);
        Console.WriteLine($"PASS {singleName}");

        var persistentName = $"m1-storage-1175-persistent-{label}";
        var latestBytes = File.ReadAllBytes(path);
        var persistent = new TestFileOperations((_, _) => throw injected);
        Assert1175Preserves(persistentName, path, saved, latestBytes, persistent, injected);
        Assert1175Preserves(persistentName, path, saved, latestBytes, persistent, injected);
        Console.WriteLine($"PASS {persistentName}");
    }

    private static void Assert1175Preserves<T>(
        string name, string path, T replacement, byte[] savedBytes, TestFileOperations operations, IOException injected)
    {
        var previousCalls = operations.MoveCalls;
        var failure = Throws<AtomicWriteException>(() => Write(name, path, replacement, operations), name);
        AssertWriteFailure(failure, path, injected, name);
        Check(operations.MoveCalls == previousCalls + 1, name, "1175 did not stop the write after one attempt");
        Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(savedBytes), name,
            "1175 changed or removed the previous destination");
        Check(JsonStorage.Read<T>(path) is not null, name, "the previous destination no longer deserializes");
        AssertNoStagedFiles(path, name);
    }

    private static void CheckHeartbeatRecovery(string path)
    {
        const string name = "m1-storage-1175-heartbeat-recovery";
        var first = true;
        var operations = new TestFileOperations((source, destination) =>
        {
            if (first)
            {
                first = false;
                throw Win32Failure(UnableToRemoveReplaced);
            }
            new AtomicFileOperations().MoveReplace(source, destination);
        });
        using var publisher = new ElevatedUpdateRunner.RunnerStatusPublisher(path, Status("initial", 1),
            Timeout.InfiniteTimeSpan, (target, status, stage) =>
            {
                if (stage == "initial") JsonStorage.WriteAtomic(target, status);
                else if (stage == "heartbeat") Write(name, target, status, operations);
                else throw new InvalidOperationException(name + ": unexpected publication");
            });
        var initialBytes = File.ReadAllBytes(path);
        publisher.Update(s => s.Message = "pending", stage: "heartbeat");
        Check(operations.MoveCalls == 1 && File.ReadAllBytes(path).SequenceEqual(initialBytes), name,
            "a failed optional heartbeat must leave the last status readable");
        AssertNoStagedFiles(path, name);
        publisher.Update(_ => { }, stage: "heartbeat");
        Check(operations.MoveCalls == 2 && JsonStorage.Read<UpdateRunStatus>(path)?.Message == "pending", name,
            "the next heartbeat did not publish the pending status");
        AssertNoStagedFiles(path, name);
        Console.WriteLine($"PASS {name}");
    }

    private static void CheckRequiredStatusPropagation(string path)
    {
        const string name = "m1-storage-1175-required-status-propagation";
        var injected = Win32Failure(UnableToRemoveReplaced);
        var operations = new TestFileOperations((_, _) => throw injected);
        using var publisher = new ElevatedUpdateRunner.RunnerStatusPublisher(path, Status("initial", 1),
            Timeout.InfiniteTimeSpan, (target, status, stage) =>
            {
                if (stage == "initial") JsonStorage.WriteAtomic(target, status);
                else Write(name, target, status, operations);
            });
        var initialBytes = File.ReadAllBytes(path);
        var failure = Throws<UpdateStatusChannelException>(
            () => publisher.Complete(status => status.State = "Completed"), name);
        Check(failure.Stage == "final" && failure.Path == path && failure.FailureCount == 1 &&
              failure.HResult == injected.HResult &&
              failure.InnerException is AtomicWriteException, name,
            "the required status writer did not propagate the final publication failure");
        AssertWriteFailure((AtomicWriteException)failure.InnerException!, path, injected, name);
        Check(operations.MoveCalls == 1, name, "the final status write did not stop after one failed attempt");
        Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(initialBytes), name,
            "failed final publication changed the last readable status");
        AssertNoStagedFiles(path, name);
        Console.WriteLine($"PASS {name}");
    }

    private static void CheckConcurrentReplacement(string path)
    {
        const string name = "m1-storage-1175-concurrent-readers-and-writers";
        var initial = Status("initial", 1);
        var rejected = Status("rejected", 2);
        var published = Status("published", 3);
        JsonStorage.WriteAtomic(path, initial);
        var injected = Win32Failure(UnableToRemoveReplaced);
        var staged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var failingOperations = new TestFileOperations((source, _) =>
        {
            staged.SetResult(source);
            Check(release.Wait(ConcurrentTimeout), name, "timed out waiting for the second writer");
            throw injected;
        });
        var failingWriter = Task.Run(() =>
            Throws<AtomicWriteException>(() => Write(name, path, rejected, failingOperations), name));

        AtomicWriteException failure;
        try
        {
            var rejectedStage = staged.Task.WaitAsync(ConcurrentTimeout).GetAwaiter().GetResult();
            AssertPayload(path, initial, name);
            AssertPayload(rejectedStage, rejected, name);
            var publishingOperations = new TestFileOperations((source, destination) =>
            {
                Check(!string.Equals(source, rejectedStage, StringComparison.OrdinalIgnoreCase), name,
                    "two writers staged into the same file");
                AssertPayload(source, published, name);
                new AtomicFileOperations().MoveReplace(source, destination);
            });
            Write(name, path, published, publishingOperations);
            Check(publishingOperations.MoveCalls == 1, name, "the second writer did not publish once");
            AssertPayload(path, published, name);
            AssertPayload(rejectedStage, rejected, name);
        }
        finally
        {
            release.Set();
            failure = failingWriter.WaitAsync(ConcurrentTimeout).GetAwaiter().GetResult();
        }

        AssertWriteFailure(failure, path, injected, name);
        Check(failingOperations.MoveCalls == 1, name, "the failed writer attempted another publication");
        AssertPayload(path, published, name);
        AssertNoStagedFiles(path, name);
        Console.WriteLine($"PASS {name}");
    }

    private static void ObservePartialReplacement(int win32Code)
    {
        var (path, renamedOriginal, savedBytes) = SimulatePartialReplacement(win32Code);
        Console.WriteLine($"PASS m1-storage-{win32Code}-propagation-and-staged-cleanup");
        var name = $"m1-storage-{win32Code}-partial-replacement-observation";
        // Characterize today's behavior without making loss of the canonical file a requirement.
        // The separate preservation probe expresses the stronger postcondition.
        if (File.Exists(path))
        {
            Check(File.ReadAllBytes(path).SequenceEqual(savedBytes), name, "the restored JSON bytes changed");
            Console.WriteLine($"OBSERVATION {name} canonical=preserved staged=removed");
            return;
        }
        Check(JsonStorage.Read<UpdateRunStatus>(path) is null, name, "a missing status returned a stale success");
        if (win32Code == UnableToMoveReplacement)
        {
            var retained = Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
                .Any(file => File.ReadAllBytes(file).SequenceEqual(savedBytes));
            Console.WriteLine($"OBSERVATION {name} canonical=missing original={(retained ? "retained" : "lost")} staged=removed");
        }
        else
        {
            Check(File.Exists(renamedOriginal) && File.ReadAllBytes(renamedOriginal).SequenceEqual(savedBytes), name,
                "the renamed original did not preserve the previous JSON bytes");
            Console.WriteLine($"OBSERVATION {name} canonical=missing original=renamed staged=removed");
        }
    }

    private static (string Path, string RenamedOriginal, byte[] SavedBytes) SimulatePartialReplacement(int win32Code)
    {
        var name = $"m1-storage-{win32Code}-partial-replacement";
        var directory = Path.Combine(IsolatedRoot(), name);
        var path = Path.Combine(directory, "update-status-m1.json");
        var renamedOriginal = Path.Combine(directory, "simulated-renamed-original.json");
        var replacement = Status("replacement", 2);
        JsonStorage.WriteAtomic(path, Status("saved", 1));
        var savedBytes = File.ReadAllBytes(path);
        var injected = Win32Failure(win32Code);
        var operations = new TestFileOperations((source, destination) =>
        {
            AssertPayload(source, replacement, name);
            // ReplaceFileW with a null backup can remove the destination (1176) or leave it renamed (1177).
            // The simulated 1177 exercises file contents and paths. Stream and attribute transfer is native behavior.
            // https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-replacefilew#return-value
            switch (win32Code)
            {
                case UnableToMoveReplacement:
                    File.Delete(destination);
                    break;
                case UnableToMoveReplacementWithRenamedOriginal:
                    File.Move(destination, renamedOriginal);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(win32Code));
            }
            throw injected;
        });
        var failure = Throws<AtomicWriteException>(() => Write(name, path, replacement, operations), name);
        AssertWriteFailure(failure, path, injected, name);
        Check(operations.MoveCalls == 1, name, "the partial replacement was attempted more than once");
        AssertNoStagedFiles(path, name);
        return (path, renamedOriginal, savedBytes);
    }

    private static string IsolatedRoot()
    {
        var root = AppPaths.DataDirectory;
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests"));
        Check(string.Equals(Path.GetDirectoryName(root), parent, StringComparison.OrdinalIgnoreCase) &&
              Guid.TryParseExact(Path.GetFileName(root), "N", out _) && !AppPaths.UpdateStartupPending,
            "m1-storage-root", "a GUID smoke data root is required before storage I/O");
        return root;
    }

    private static UpdateRunStatus Status(string message, int index) => new()
    {
        State = "Running",
        Message = message,
        CurrentIndex = index,
        LastHeartbeatUtc = DateTime.UnixEpoch,
        LastProgressUtc = DateTime.UnixEpoch
    };

    private static WinGetApplicabilitySuppression Suppression(string id) => new()
    {
        PackageId = id,
        Source = "winget",
        InstalledVersion = "1.0",
        AvailableVersion = "2.0",
        EvidenceSha256 = new string('A', 64),
        RecordedUtc = DateTime.UnixEpoch
    };

    private static IOException Win32Failure(int code) => new($"Injected Win32 error {code}.", unchecked((int)0x80070000) | code);

    private static void Write<T>(string name, string path, T value, IAtomicFileOperations operations) =>
        JsonStorage.WriteAtomic(path, value, name, operations,
            _ => throw new InvalidOperationException($"{name} attempted an unexpected retry delay"));

    private static void AssertWriteFailure(AtomicWriteException failure, string path, IOException injected, string name) =>
        Check(failure.Path == path && failure.Attempts == 1 && !failure.WasTransient &&
              failure.HResult == injected.HResult && ReferenceEquals(failure.InnerException, injected), name,
            "the writer lost the destination, attempt count, classification or original Win32 error");

    private static void AssertPayload<T>(string path, T expected, string name)
    {
        var actual = JsonStorage.Read<JsonElement>(path);
        Check(actual.ValueKind != JsonValueKind.Undefined &&
              JsonElement.DeepEquals(actual, JsonSerializer.SerializeToElement(expected)), name,
            "the reader did not see the complete expected JSON payload");
    }

    private static void AssertNoStagedFiles(string path, string name) =>
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.*.tmp").Any(), name,
            "a staged file remained after the write terminated");

    private static TException Throws<TException>(Action action, string name) where TException : Exception
    {
        try { action(); }
        catch (TException exception) { return exception; }
        throw new InvalidOperationException($"{name} expected {typeof(TException).Name}");
    }

    private static void Check(bool condition, string name, string message)
    {
        if (!condition) throw new InvalidOperationException($"{name} {message}");
    }

    private sealed class TestFileOperations(Action<string, string> moveReplace) : IAtomicFileOperations
    {
        private readonly AtomicFileOperations _files = new();
        public int MoveCalls { get; private set; }

        public void WriteAndFlush(string path, string contents) => _files.WriteAndFlush(path, contents);

        public void MoveReplace(string source, string destination)
        {
            MoveCalls++;
            moveReplace(source, destination);
        }

        public void DeleteIfExists(string path) => _files.DeleteIfExists(path);
    }
}
