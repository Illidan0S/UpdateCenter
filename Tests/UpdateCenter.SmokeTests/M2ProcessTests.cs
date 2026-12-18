using System.Diagnostics;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M2ProcessTests
{
    private const string ChildMode = "--m2-storage-child";
    private const string OwnerFile = ".m2-storage-owner";
    private const string UnchangedSetting = "m2-settings-fixture";
    private const int AbortExitCode = 73;
    private const int RowsPerRound = 6;
    private const int Rounds = 2;
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync()
    {
        var root = ValidateRootName(AppPaths.DataDirectory);
        Check(!AppPaths.UpdateStartupPending && !Directory.Exists(root), "a fresh smoke root is required");
        var parent = Path.GetDirectoryName(root)!;
        ValidateDirectoryChain(Path.GetDirectoryName(parent)!);
        Directory.CreateDirectory(parent);
        ValidateDirectoryChain(parent);
        Directory.CreateDirectory(root);
        ValidateDirectoryChain(root);
        var token = Guid.NewGuid().ToString("N");
        using (var marker = new StreamWriter(new FileStream(Path.Combine(root, OwnerFile), FileMode.CreateNew)))
            marker.Write(token);

        var children = new List<Process>();
        try
        {
            JsonStorage.SaveSettings(new AppSettings { PendingAppUpdateVersion = UnchangedSetting });
            JsonStorage.SaveHistory([HistoryRow("seed", 0)]);
            var left = StartChild(children, root, token, "left");
            var right = StartChild(children, root, token, "right");
            await Task.WhenAll(ExpectLineAsync(left, "ready"), ExpectLineAsync(right, "ready"));
            await CheckConcurrentWritesAsync(left, right);
            Console.WriteLine("PASS m2-storage-interprocess-settings-history-and-readers");

            await CheckCrashAsync(children, root, token);
            Console.WriteLine("PASS m2-storage-interprocess-lock-crash-and-recovery");
            await CheckInterruptedWritesAsync(children, root, token);
        }
        finally
        {
            try
            {
                await Task.WhenAll(children.Select(StopAsync));
                ValidateOwner(root, token);
                Directory.Delete(root, recursive: true);
            }
            finally
            {
                foreach (var child in children) child.Dispose();
            }
        }
    }

    internal static async Task ChildAsync(string[] args)
    {
        if (args is not [ChildMode, var rootArg, var token, var role] ||
            !Guid.TryParseExact(token, "N", out _) || role is not ("left" or "right" or "abort" or "recover" or
                "staged" or "renamed" or "restored" or "published"))
            throw new ArgumentException("Invalid M2 storage child arguments.", nameof(args));

        var root = ValidateRootName(rootArg);
        AppPaths.InitializeRoot(root);
        ValidateOwner(root, token);
        using var input = new StreamReader(Console.OpenStandardInput());

        switch (role)
        {
            case "left" or "right":
                await WriteFromOriginalSnapshotAsync(input, role);
                break;
            case "staged" or "renamed" or "restored" or "published":
                var path = Path.Combine(root, "checkpoint-" + role + ".json");
                JsonStorage.WithFileLock(path, () =>
                {
                    JsonStorage.WriteAtomic(path, "next", "test-abort", new ExitDuringPublish(role),
                        _ => throw new InvalidOperationException("Unexpected file retry"));
                    return true;
                });
                throw new InvalidOperationException("Interrupted writer returned unexpectedly.");
            case "abort":
                JsonStorage.WithFileLock(AppPaths.SettingsFile, () =>
                {
                    Report("locked");
                    ExpectCommandAsync(input, "abort").GetAwaiter().GetResult();
                    Environment.Exit(AbortExitCode);
                    return 0;
                });
                throw new InvalidOperationException("M2 storage crash child returned from its lock callback.");
            case "recover":
                var settings = JsonStorage.LoadSettings();
                settings.IncludeUnknownVersions = true;
                JsonStorage.SaveSettings(settings);
                Report("published");
                break;
        }
    }

    private static async Task CheckInterruptedWritesAsync(List<Process> children, string root, string token)
    {
        foreach (var phase in new[] { "staged", "renamed", "restored", "published" })
        {
            var path = Path.Combine(root, "checkpoint-" + phase + ".json");
            JsonStorage.WriteAtomic(path, "prior");
            var child = StartChild(children, root, token, phase);
            await ExpectExitAsync(child, AbortExitCode);
            var pattern = "." + Path.GetFileName(path) + ".uc-*";
            var files = Directory.GetFiles(root, pattern);
            Check(File.Exists(path) == (phase != "renamed") &&
                files.Count(x => x.EndsWith(".tmp")) == (phase == "published" ? 0 : 1) &&
                files.Count(x => x.EndsWith(".bak")) == (phase is "renamed" or "published" ? 1 : 0),
                "unexpected crash state " + phase);
            var expected = phase == "published" ? "next" : "prior";
            Check(JsonStorage.ReadPersistent<string>(path) == expected &&
                File.ReadAllText(path) == "\"" + expected + "\"" && Directory.GetFiles(root, pattern).Length == 0,
                "restart failed to reconcile " + phase);
            JsonStorage.WriteAtomic(path, "successor");
            Check(JsonStorage.ReadPersistent<string>(path) == "successor", "crash left a blocked writer");
            Console.WriteLine($"PASS m2-storage-child-exit-{phase} recovered={expected}");
        }
    }

    private sealed class ExitDuringPublish(string phase) : IAtomicFileOperations
    {
        private readonly AtomicFileOperations _files = new();
        public void WriteAndFlush(string path, string contents) => _files.WriteAndFlush(path, contents);
        public void DeleteIfExists(string path) => _files.DeleteIfExists(path);
        public void MoveReplace(string source, string destination)
        {
            // Real child termination and NTFS I/O. Only the two intermediate names
            // are arranged explicitly, without inducing a kernel ReplaceFile failure.
            if (phase == "published") _files.MoveReplace(source, destination);
            if (phase is "renamed" or "restored")
            {
                var old = Path.ChangeExtension(source, "bak");
                File.Move(destination, old);
                if (phase == "restored") File.Move(old, destination);
            }
            Environment.Exit(AbortExitCode);
        }
    }

    private static async Task WriteFromOriginalSnapshotAsync(StreamReader input, string role)
    {
        var settings = JsonStorage.LoadSettings();
        Check(settings.LanguageMode == "it" && settings.ThemeMode == "Chiaro" &&
              settings.PendingAppUpdateVersion == UnchangedSetting, $"{role} failed to load the seeded settings");
        if (role == "left") settings.ThemeMode = "Scuro";
        else settings.LanguageMode = "en";
        Report("ready");

        for (var round = 0; round < Rounds; round++)
        {
            await ExpectCommandAsync(input, "publish");
            if (round == 0) JsonStorage.SaveSettings(settings);
            for (var index = round * RowsPerRound + 1; index <= (round + 1) * RowsPerRound; index++)
                JsonStorage.AppendHistory([HistoryRow(role, index)]);
            Report("published");
        }
        await ExpectCommandAsync(input, "finish");
    }

    private static async Task CheckConcurrentWritesAsync(Process left, Process right)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            var previouslyRead = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var (_, rows) = ReadSnapshot();
                    Check(previouslyRead.IsSubsetOf(rows), "a reader saw a history entry disappear");
                    previouslyRead = rows;
                    started.TrySetResult();
                    await Task.Delay(TimeSpan.FromMilliseconds(5), stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                started.TrySetException(ex);
                throw;
            }
        });

        try
        {
            await started.Task.WaitAsync(ProcessTimeout);
            for (var round = 1; round <= Rounds; round++)
            {
                await Task.WhenAll(SendAsync(left, "publish"), SendAsync(right, "publish"));
                await Task.WhenAll(ExpectLineAsync(left, "published"), ExpectLineAsync(right, "published"));
                AssertCommittedSnapshot(round * RowsPerRound, includeUnknownVersions: false);
            }
            await Task.WhenAll(SendAsync(left, "finish"), SendAsync(right, "finish"));
            await Task.WhenAll(ExpectExitAsync(left, 0), ExpectExitAsync(right, 0));
        }
        finally
        {
            await stop.CancelAsync();
            await reader.WaitAsync(ProcessTimeout);
        }
    }

    private static async Task CheckCrashAsync(List<Process> children, string root, string token)
    {
        var aborting = StartChild(children, root, token, "abort");
        await ExpectLineAsync(aborting, "locked");
        // Keep the mutex alive after the owning process exits so the successor encounters abandonment.
        using var mutex = Mutex.OpenExisting(JsonStorage.MutexName(AppPaths.SettingsFile));
        if (mutex.WaitOne(0))
        {
            mutex.ReleaseMutex();
            throw new InvalidOperationException("M2 storage: the crash child does not own the mutex.");
        }
        await SendAsync(aborting, "abort");
        await ExpectExitAsync(aborting, AbortExitCode);
        var successor = StartChild(children, root, token, "recover");
        await ExpectLineAsync(successor, "published");
        await ExpectExitAsync(successor, 0);
        AssertCommittedSnapshot(RowsPerRound * Rounds, includeUnknownVersions: true);
    }

    private static (AppSettings Settings, HashSet<string> Rows) ReadSnapshot()
    {
        var settings = JsonStorage.Read<AppSettings>(AppPaths.SettingsFile);
        Check(settings is { LanguageMode: "it" or "en", ThemeMode: "Chiaro" or "Scuro",
                PendingAppUpdateVersion: UnchangedSetting }, "a reader saw missing or invalid settings");
        var history = JsonStorage.Read<List<HistoryEntry>>(AppPaths.HistoryFile);
        Check(history is { Count: > 0 }, "a reader saw missing or empty history");
        var rows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in history!)
        {
            var index = (entry.Timestamp - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerSecond;
            var role = entry.Kind;
            Check((role == "seed" && index == 0) ||
                  (role is "left" or "right" && index is > 0 and <= RowsPerRound * Rounds),
                "a reader saw an unexpected history entry");
            var expected = HistoryRow(role, (int)index);
            Check(entry.Name == expected.Name && entry.Timestamp == expected.Timestamp && entry.Details == expected.Details &&
                  rows.Add(entry.Name), "a reader saw an incomplete or repeated history entry");
        }
        Check(rows.Contains("seed-0"), "a reader lost the pre-existing history entry");
        return (settings!, rows);
    }

    private static void AssertCommittedSnapshot(int rowsPerWriter, bool includeUnknownVersions)
    {
        var (settings, rows) = ReadSnapshot();
        Check(settings.LanguageMode == "en" && settings.ThemeMode == "Scuro" &&
              settings.IncludeUnknownVersions == includeUnknownVersions,
            "independent settings updates were lost");
        Check(rows.Count == 1 + 2 * rowsPerWriter, "concurrent history changes were lost");
        for (var index = 1; index <= rowsPerWriter; index++)
            Check(rows.Contains($"left-{index}") && rows.Contains($"right-{index}"), $"history entry {index} is missing");
    }

    private static HistoryEntry HistoryRow(string role, int index) => new()
    {
        Name = $"{role}-{index}",
        Kind = role,
        Timestamp = DateTime.UnixEpoch.AddSeconds(index),
        Details = $"Fixture payload for {role}-{index}"
    };

    private static string ValidateRootName(string root)
    {
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests"));
        Check(Path.IsPathFullyQualified(root) && Guid.TryParseExact(Path.GetFileName(root), "N", out _) &&
              string.Equals(root, Path.Combine(parent, Path.GetFileName(root)), StringComparison.OrdinalIgnoreCase),
            "the data root must be a GUID directory directly under the smoke temp directory");
        return root;
    }

    private static void ValidateDirectoryChain(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            Check((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) ==
                  FileAttributes.Directory, "the smoke directory must be a regular directory");
    }

    private static void ValidateOwner(string root, string token)
    {
        ValidateRootName(root);
        ValidateDirectoryChain(root);
        var marker = new FileInfo(Path.Combine(root, OwnerFile));
        Check((File.GetAttributes(marker.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
              marker.Length == token.Length && File.ReadAllText(marker.FullName) == token,
            "the smoke root ownership marker is invalid");
    }

    private static Process StartChild(List<Process> children, string root, string token, string role)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing smoke executable path.");
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(M2ProcessTests).Assembly.Location);
        foreach (var argument in new[] { ChildMode, root, token, role }) startInfo.ArgumentList.Add(argument);
        var child = Process.Start(startInfo) ?? throw new InvalidOperationException($"Unable to start M2 child {role}.");
        children.Add(child);
        return child;
    }

    private static async Task SendAsync(Process child, string command)
    {
        using var limit = new CancellationTokenSource(ProcessTimeout);
        await child.StandardInput.WriteLineAsync(command.AsMemory(), limit.Token);
        await child.StandardInput.FlushAsync(limit.Token);
    }

    private static async Task ExpectCommandAsync(StreamReader input, string expected)
    {
        using var limit = new CancellationTokenSource(ProcessTimeout);
        Check(await input.ReadLineAsync(limit.Token) == expected, $"child expected command '{expected}'");
    }

    private static async Task ExpectLineAsync(Process child, string expected)
    {
        using var limit = new CancellationTokenSource(ProcessTimeout);
        var actual = await child.StandardOutput.ReadLineAsync(limit.Token);
        Check(actual == expected, $"child {child.Id} expected '{expected}', got '{actual ?? "<EOF>"}'");
    }

    private static void Report(string message)
    {
        Console.WriteLine(message);
        Console.Out.Flush();
    }

    private static async Task ExpectExitAsync(Process child, int expected)
    {
        using var limit = new CancellationTokenSource(ProcessTimeout);
        await child.WaitForExitAsync(limit.Token);
        Check(child.ExitCode == expected, $"child {child.Id} exited with {child.ExitCode}, expected {expected}");
    }

    private static async Task StopAsync(Process child)
    {
        try
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (child.HasExited) { }
        using var limit = new CancellationTokenSource(ProcessTimeout);
        await child.WaitForExitAsync(limit.Token);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"M2 storage: {message}.");
    }
}
