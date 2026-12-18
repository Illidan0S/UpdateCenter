using System.Security.Principal;
using System.Text.Json;
using UpdateCenter.Agent;
using UpdateCenter.Contracts;
using UpdateCenter.Core;

internal static class M3BStoreTests
{
    private sealed class Clock : TimeProvider
    {
        private readonly DateTimeOffset _start = new(2026, 12, 16, 8, 0, 0, TimeSpan.Zero);
        public TimeSpan Elapsed { get; set; }
        public override DateTimeOffset GetUtcNow() => _start + Elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS M3BStore." + name);
    }

    private static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    internal static async Task RunAsync()
    {
        var clock = new Clock();
        var store = new ScanEvidenceStore(clock);
        var owner = new ApprovalIdentity(new SecurityIdentifier("S-1-5-21-111-222-333-1001"), 7);
        var other = owner with { UserSid = new SecurityIdentifier("S-1-5-21-111-222-333-1002") };
        var app = Item("Software", "Fixture.Tool");
        var runtime = Item("Runtime", "Fixture.Runtime");
        var driver = Item("Driver", "Fixture.Driver");
        var changed = Item("Runtime", runtime.Id, "2.1");

        static RemoteUpdateItem Item(string kind, string id, string version = "2.0") => new()
        {
            Kind = kind, Id = id, AvailableVersion = version, CanInstall = true
        };
        void Save(Guid id, int marker, params RemoteUpdateItem[] items)
        {
            var scan = new ScanResult { CompletedUtc = clock.GetUtcNow().UtcDateTime, Updates = items };
            var evidence = items.Where(x => x.Kind != "Driver").ToDictionary(
                SessionEvidence.Key, _ => JsonSerializer.SerializeToElement(new { marker }));
            store.Remember(id, owner, scan, evidence);
        }
        static int Marker(IReadOnlyDictionary<string, JsonElement> result, RemoteUpdateItem item) =>
            result[SessionEvidence.Key(item)].GetProperty("marker").GetInt32();

        var origin = Guid.NewGuid();
        Save(origin, 1, app, runtime, driver);
        Require(Rejected(() => store.Take(origin, other, [app])), "WrongSid");
        Require(Rejected(() => store.Take(origin, owner with { SessionId = 8 }, [app])), "WrongSession");
        Require(Rejected(() => new ScanEvidenceStore(clock).Take(origin, owner, [app])), "EmptyAfterRestart");
        Require(Rejected(() => store.Take(origin, owner, [app, changed])), "ChangedTargetRejectsWholeBatch");
        var mixed = store.Take(origin, owner, [driver, app]);
        Require(mixed.Count == 1 && Marker(mixed, app) == 1, "MixedBatchAfterRejections");
        Require(Rejected(() => store.Take(origin, owner, [app])), "Replay");
        Require(Marker(store.Take(origin, owner, [runtime]), runtime) == 1, "UnselectedReceiptSurvives");
        Require(store.Take(Guid.NewGuid(), owner, [driver]).Count == 0, "DriverWithoutReceipt");
        Require(Rejected(() => Save(Guid.NewGuid(), 2, runtime, changed)), "AmbiguousScan");
        Require(Rejected(() => store.Remember(Guid.NewGuid(), owner,
            new ScanResult { CompletedUtc = clock.GetUtcNow().UtcDateTime, Updates = [app] },
            new Dictionary<string, JsonElement>())), "IncompleteHelperFrame");

        var expiry = Guid.NewGuid();
        Save(expiry, 3, app, runtime);
        clock.Elapsed = TimeSpan.FromHours(2) - TimeSpan.FromSeconds(1);
        Require(Marker(store.Take(expiry, owner, [app]), app) == 3, "BeforeExpiry");
        clock.Elapsed += TimeSpan.FromSeconds(2);
        Require(Rejected(() => store.Take(expiry, owner, [runtime])), "Expired");

        // All scans describe exactly the same public item. Only their private markers differ.
        var ids = Enumerable.Range(0, 16).Select(_ => Guid.NewGuid()).ToArray();
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scans = ids.Select(async (id, index) => { await begin.Task; Save(id, index, app); }).ToArray();
        begin.SetResult();
        await Task.WhenAll(scans).WaitAsync(TimeSpan.FromSeconds(10));
        Require(ids.Select((id, i) => Marker(store.Take(id, owner, [app]), app) == i).All(x => x),
            "ConcurrentScansStaySeparate");

        var contested = Guid.NewGuid();
        Save(contested, 4, app);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = ids.Select(async _ =>
        {
            await release.Task;
            try { return Marker(store.Take(contested, owner, [app]), app); }
            catch (InvalidDataException) { return -1; }
        }).ToArray();
        release.SetResult();
        var winners = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10));
        Require(winners.Count(x => x == 4) == 1 && winners.Count(x => x == -1) == attempts.Length - 1,
            "ConcurrentTakeHasOneWinner");
    }
}
