using System.IO;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class Features213Tests
{
    private static void Check(bool value, string what)
    {
        if (!value) throw new InvalidOperationException(what);
    }

    private static UpdateItem Package(string version, bool important = false) => new()
    {
        Name = "Fixture", Id = "Fixture.App", Source = "winget", Kind = UpdateKind.Software,
        InstalledVersion = "1", AvailableVersion = version, IsImportant = important
    };

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        var now = DateTime.UtcNow;
        var app = Package("2");
        var vm = new MainViewModel(null!);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var store = typeof(NetworkManagementViewModel).GetField("_identityStore", fields)!.GetValue(vm.Network)!;
        var directory = (string)store.GetType().GetField("_rootDirectory", fields)!.GetValue(store)!;
        Check(Path.GetFullPath(directory) == Path.Combine(AppPaths.DataDirectory, "Controller") &&
            !directory.Equals(Path.Combine(AppPaths.ResolveDefaultRoot(), "Controller"), StringComparison.OrdinalIgnoreCase),
            "The UI controller must follow the isolated application profile.");
        var key = ScanOffer.From(app);
        vm.Updates.Add(app);
        Check(!vm.DeferVersion(app, key with { Available = "9" }), "Target changed before deferral.");
        Check(vm.DeferVersion(app, key) && vm.Updates.Count == 0, "Deferral failed.");
        Check(!Package("2", true).IsDeferrable, "Important offer may not be deferred.");
        Check(JsonStorage.DeferredVersions(now).Single().Offer == key, "Missing saved offer.");
        Check(JsonStorage.DeferredVersions(now.AddDays(8)).Length == 0, "Expired snooze.");
        Check(JsonStorage.DeferredVersions(now).All(x => x.Offer != ScanOffer.From(Package("3"))), "New version was hidden.");
        Check(vm.RestoreVersion(key) && vm.Updates.Single() == app && !app.IsSelected, "Restoration must be unselected.");
        JsonStorage.EditDeferred(key, true, now);
        var fresh = new MainViewModel(null!);
        Check(!fresh.RestoreVersion(key) && fresh.Updates.Count == 0, "Persisted data became an installable offer.");
        JsonStorage.RecordCompleteScan([key], now);
        JsonStorage.RecordCompleteScan([ScanOffer.From(Package("3"))], now.AddSeconds(1));
        var changes = JsonStorage.LastChanges();
        Check(changes?.Gone is [var gone] && gone == key && changes.Added.Single().Available == "3", "Version diff.");
        var wua = ScanOffer.From(new UpdateItem { Name = "Driver", Kind = UpdateKind.Driver, Id = "wua-id",
            WindowsUpdateId = "wua-id", WindowsUpdateRevision = 8 });
        var prior = ScanJournal.Compare(null, [wua], now);
        var next = ScanJournal.Compare(prior, [wua with { Revision = 9 }], now.AddMinutes(1));
        Check(next.Gone.Single().Revision == 8 && next.Added.Single().Revision == 9, "WUA revision diff.");
        JsonStorage.SaveHistory([new() { Name = "Done" }, new() { Name = "Pending", PendingVerificationPlan = new PlanItem { Id = "T" } }]);
        fresh.ClearConcludedHistory();
        Check(JsonStorage.LoadHistory().Single().PendingVerificationPlan?.Id == "T" && fresh.History.Single().Name == "Pending",
            "Pending confirmation was cleared.");
        var calls = 0;
        DeferredDownloadSize.Register(app, _ => { calls++; return Task.FromResult(1234L); });
        await DeferredDownloadSize.FillAsync([], default);
        Check(calls == 0, "Unselected item queried.");
        await DeferredDownloadSize.FillAsync([app,app], default);
        await DeferredDownloadSize.FillAsync([app], default);
        Check(calls == 1 && app.DownloadSizeBytes == 1234, "Size was not resolved exactly once.");
        var win = new WindowsSystemCheck.Offer(Guid.NewGuid().ToString(), 1, "KB", [WindowsSystemCheck.Family], [WindowsSystemCheck.Security]);
        var other = win with { Id = Guid.NewGuid().ToString(), Families = [Guid.NewGuid().ToString()] };
        var firmware = win with { Id = Guid.NewGuid().ToString(), Title = "UEFI firmware" };
        var driver = win with { Id = Guid.NewGuid().ToString(), Type = 2 };
        Check(WindowsSystemCheck.Evaluate([win,win,other,firmware,driver], true, now).Count == 1, "Mixed WUA result.");
        var alternate = win with { Families = [Guid.Parse(WindowsSystemCheck.Family).ToString("B")],
            Classifications = [Guid.Parse(WindowsSystemCheck.Security).ToString("N")] };
        Check(WindowsSystemCheck.Evaluate([alternate], true, now).Count == 1, "WUA GUID notation.");
        Check(WindowsSystemCheck.Evaluate([win with { Families = [Guid.Empty.ToString()] }], true, now).Count is null &&
              WindowsSystemCheck.Evaluate([win with { Classifications = [Guid.Empty.ToString()] }], true, now).Count is null,
              "Empty category GUID reported a definite count.");
        Check(WindowsSystemCheck.Evaluate([other], true, now).Count == 0, "Other product counted.");
        Check(WindowsSystemCheck.Evaluate([], false, now).Count is null, "Incomplete zero.");
        Check(WindowsSystemCheck.Evaluate([win with { Families = [] }], true, now).Count is null, "Incomplete category.");
        Check(WindowsSystemCheck.Evaluate([win with { Classifications = [] }], true, now).Count is null, "Incomplete classification.");
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var outcome = WindowsSystemCheck.Evaluate([win], true, now);
            Check(outcome.Describe(now).Contains("Windows") && outcome.Describe(now.AddDays(2)) != outcome.Describe(now),
                "Stale system status.");
        }
        Console.WriteLine("PASS 2.1.3 snooze, restore, changes, pending history, deferred sizes and Windows status.");
    });
}
