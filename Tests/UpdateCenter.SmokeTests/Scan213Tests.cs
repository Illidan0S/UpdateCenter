using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class Scan213Tests
{
    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        var language = LocalizationService.IsEnglish;
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(JsonStorage.LoadSettings()))!;
        var history = JsonStorage.LoadHistory();
        try
        {
            LocalizationService.Initialize("en");
            JsonStorage.SaveHistory([]);
            await InventoryStartsDriversIndependently();
            await DriverOnlyPreservesSoftware();
            await PartialSoftwareAndSchedule();
            await RetryManufacturer();
            await RetryWindows();
            await RetrySameDriver();
            await LateResultAfterCancellation();
            await OnlyPostponed();
            await IncrementalViews();
            await PartialDriverRefresh();
            Console.WriteLine("PASS 2.1.3 scan branches, stale revisions, driver-only, partial checks, retry and cancellation.");
        }
        finally
        {
            LocalizationService.Initialize(language ? "en" : "it");
            JsonStorage.SaveSettings(settings);
            JsonStorage.SaveHistory(history);
        }
    });

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static UpdateItem App(string name = "Fixture.App") =>
        new() { Id = name, Name = name, Kind = UpdateKind.Software, InstalledVersion = "1", AvailableVersion = "2" };

    private static UpdateItem Driver(int revision) => new()
    {
        Id = "Fixture.Driver", Name = "Driver", Kind = UpdateKind.Driver, WindowsUpdateId = "Fixture.Driver",
        WindowsUpdateRevision = revision
    };

    private static DriverScanResult Windows(params UpdateItem[] rows) =>
        new() { SourcesChecked = ["fixture"], Updates = rows };

    private static async Task OnlyPostponed()
    {
        var app = new UpdateItem { Name = "Deferred test", Id = "Fixture.Deferred", Kind = UpdateKind.Software,
            InstalledVersion = "1", AvailableVersion = "2", Source = "winget" };
        var offer = ScanOffer.From(app);
        JsonStorage.EditDeferred(offer, true, DateTime.UtcNow);
        try
        {
            var vm = new MainViewModel(InitialSelectionTests.Sources([app]));
            await vm.ScanAsync();
            Check(vm.LastScanSucceeded && vm.Updates.Count == 0 && vm.HomeScanSummary.Contains("1 postponed") &&
                vm.CurrentItemText == vm.HomeScanSummary, "A postponed-only scan reported no updates.");
        }
        finally { JsonStorage.EditDeferred(offer, false, DateTime.UtcNow); }
    }

    private static async Task IncrementalViews()
    {
        var blocked = App("OnlyManual");
        blocked.CanInstall = false;
        var managed = App("Other");
        var vm = new MainViewModel(InitialSelectionTests.Sources([managed, blocked])) { SearchText = "OnlyManual" };
        var resets = 0;
        foreach (var view in new[] { vm.UpdatesView, vm.ManagedUpdatesView, vm.BlockedUpdatesView })
            view.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset && vm.Updates.Count != 0)
                    resets++;
            };
        await vm.ScanAsync();
        Check(vm.LastScanSucceeded && resets == 0 && vm.VisibleUpdateCount == 1 && vm.ManagedUpdatesView.IsEmpty &&
            vm.BlockedUpdatesView.Contains(blocked) && vm.IsBlockedUpdatesExpanded && vm.HiddenSelectionCount == 1,
            "Incremental publication reset a view, lost a hidden selection or left a blocked match hidden.");
        blocked.CanInstall = true;
        Check(vm.BlockedUpdatesView.IsEmpty && vm.ManagedUpdatesView.Contains(blocked) && !blocked.IsSelected,
            "Eligibility changes no longer refresh the filtered views safely.");
    }

    private static async Task PartialDriverRefresh()
    {
        var old = Driver(1);
        var current = Driver(4);
        var blocked = new UpdateItem { Id = "Failed", Name = "Failed", Kind = UpdateKind.Driver,
            WindowsUpdateId = "Failed", WindowsUpdateRevision = 1, CanInstall = false, ResultDetails = "needs review" };
        var pass = 0;
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            Drivers = (_, _) => Task.FromResult(++pass == 1 ? Windows(old, blocked) : new DriverScanResult
            {
                SourcesChecked = ["fixture"], SourceWarnings = ["partial"], Updates = [Driver(2), current, Driver(3)]
            })
        });
        await vm.ScanDriversOnlyAsync();
        Check(old.IsSelected && vm.ManagedUpdatesView.Contains(old), "Driver fixture did not publish the initial offer.");
        // Only invoke the view-model refresh with simulated observations. No installer is dispatched.
        var refresh = typeof(MainViewModel).GetMethod("RefreshDriversAfterUpdateRunAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await (Task)refresh.Invoke(vm, [new[] { new ItemRunResult { Kind = nameof(UpdateKind.Driver), InstallerSucceeded = true } }])!;
        Check(!old.CanInstall && !old.IsSelected && !vm.Updates.Contains(old) &&
            vm.ManagedUpdatesView.Cast<UpdateItem>().Single() == current && !current.IsSelected &&
            vm.BlockedUpdatesView.Cast<UpdateItem>().Single() == blocked &&
            blocked.ResultDetails == "needs review" && !blocked.CanInstall,
            "A partial refresh retained a superseded revision, transferred a choice or erased unrelated failure evidence.");
    }

    private static async Task InventoryStartsDriversIndependently()
    {
        JsonStorage.SaveSettings(new AppSettings());
        var storage = new TaskCompletionSource<StorageHealthScanResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var software = new TaskCompletionSource<IReadOnlyList<UpdateItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Driver(1);
        var latest = Driver(4);
        var app = App();
        var raw = new DriverInventoryItem { DeviceId = "device" };
        var snapshot = new HardwareScanResult { Instances = [raw] };
        var entered = false;
        var usedRaw = false;
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            StartInventory = _ => (Task.FromResult<HardwareScanResult?>(snapshot), storage.Task),
            QuickHardware = _ => throw new InvalidOperationException("unexpected combined inventory"),
            Software = (_, _, _) => software.Task,
            Drivers = (_, rows) =>
            {
                entered = !software.Task.IsCompleted && !storage.Task.IsCompleted;
                usedRaw = rows is [var item] && ReferenceEquals(raw, item);
                return Task.FromResult(Windows(first, latest, Driver(3)));
            }
        });
        vm.Updates.CollectionChanged += (_, _) => { if (vm.Updates.Contains(latest)) published.TrySetResult(); };
        var scan = vm.ScanAsync();
        try
        {
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(entered && usedRaw && vm.Updates.SequenceEqual([latest]) && vm.IsBusy && !vm.CanUpdate &&
                !latest.IsSelected, "WUA waited for unrelated work, used projected rows or published an obsolete revision.");
        }
        finally
        {
            software.TrySetResult([app]);
            storage.TrySetResult(new StorageHealthScanResult { Status = "disk" });
            await scan;
        }
        var saved = JsonStorage.LoadSettings();
        Check(vm.LastScanSucceeded && vm.Updates.SequenceEqual([app, latest]) && vm.StorageHealthStatus == "disk" &&
            vm.SelectedCount == 2 && saved.LastScanUtc.HasValue && saved.LastCompleteScanUtc == saved.LastScanUtc &&
            saved.LastDriverScanUtc == saved.LastScanUtc && saved.LastScanAttemptUtc == saved.LastScanUtc,
            "Completion order, selection or scan timestamps changed.");
    }

    private static async Task DriverOnlyPreservesSoftware()
    {
        JsonStorage.SaveSettings(new AppSettings());
        var software = 0;
        var storage = 0;
        var runtime = 0;
        var revision = 0;
        var app = App();
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware = _ => { storage++; return Task.FromResult(new QuickHardwareSnapshot(new(), new())); },
            Software = (_, _, _) => { software++; return Task.FromResult<IReadOnlyList<UpdateItem>>([app]); },
            Drivers = (_, _) => Task.FromResult(Windows(Driver(++revision))),
            Dependencies = _ => { runtime++; return Task.FromResult<IReadOnlyList<GameDependencyItem>>([]); }
        });
        await vm.ScanAsync();
        var lastFull = vm.Settings.LastCompleteScanUtc;
        app.IsSelected = false;
        vm.SearchText = "Fixture.App";
        vm.UpdateTypeFilter = "Software";
        vm.DriverSearchText = "Net";
        await vm.ScanDriversOnlyAsync();
        Check(vm.LastScanSucceeded && software == 1 && storage == 1 && runtime == 1 && revision == 2 &&
            vm.Updates is [var retained, { WindowsUpdateRevision: 2 }] && retained == app && !app.IsSelected &&
            vm.SearchText == "Fixture.App" && vm.UpdateTypeFilter == "Software" && vm.DriverSearchText == "Net" &&
            vm.Settings.LastCompleteScanUtc == lastFull, "Driver-only scan lost choices, ran unrelated providers or kept an old revision.");
    }

    private static async Task PartialSoftwareAndSchedule()
    {
        var previous = DateTime.UtcNow.AddDays(-8);
        JsonStorage.SaveSettings(new AppSettings { LastCompleteScanUtc = previous, AutomaticScanInterval = "Weekly" });
        var calls = 0;
        var drivers = 0;
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            Software = (_, _, _) => Task.FromResult<IReadOnlyList<UpdateItem>>(++calls switch
            {
                1 => new WinGetService.PartialSoftwareScan([]),
                2 => new WinGetService.ScanWithMissingSource([App("Incomplete")]),
                _ => [App("Incomplete"), App("Verified")]
            }),
            Drivers = (_, _) => { drivers++; return Task.FromResult(Windows()); }
        });
        Check(vm.IsScheduledScanDue, "Stale full scan should be due.");
        await vm.ScanAsync();
        Check(vm.LastScanFinalized && !vm.LastScanSucceeded && vm.CanRetryFailedSources &&
            vm.HomeScanSummary.Contains("Incomplete") && !vm.IsScheduledScanDue &&
            vm.Settings.LastCompleteScanUtc == previous && vm.Settings.LastScanAttemptUtc.HasValue,
            "Empty partial result appeared current or immediately triggered another scheduled scan.");
        await vm.RetryFailedSourcesAsync();
        Check(vm.HasFailedSources && vm.Updates is [{ Id: "Incomplete" }] && vm.CurrentItemText.Contains("source"),
            "Missing WinGet source was treated as successful.");
        vm.Updates[0].IsSelected = false;
        await vm.RetryFailedSourcesAsync();
        await vm.RetryFailedSourcesAsync();
        Check(vm.LastScanSucceeded && !vm.CanRetryFailedSources && drivers == 1 && calls == 3 &&
            vm.Updates is [{ Id: "Incomplete", IsSelected: false }, { Id: "Verified", IsSelected: true }] &&
            JsonStorage.LoadSettings().LastCompleteScanUtc == previous,
            "Software-only retry refreshed unrelated sources, kept stale rows or fabricated a full scan.");
    }

    private static async Task RetryManufacturer()
    {
        JsonStorage.SaveSettings(new AppSettings());
        int windows = 0, software = 0, catalog = 0, online = 0;
        var existing = Driver(1);
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            Drivers = (_, _) => { windows++; return Task.FromResult(Windows(existing)); },
            Software = (_, _, _) => { software++; return Task.FromResult<IReadOnlyList<UpdateItem>>([App()]); },
            Catalog = (_, _) => { catalog++; return Task.FromResult(new OfficialDriverCatalogScanResult()); },
            Discovery = (_, _) => Task.FromResult<IReadOnlyList<OnlineFinding>>(
                [new("", "OEM", ++online == 1 ? OnlineState.Failed : OnlineState.Checked, "", "", "", "")])
        });
        await vm.ScanAsync();
        Check(vm.HasFailedSources && vm.LastScanFinalized && !vm.LastScanSucceeded &&
            vm.ScanSourcesSummary.Contains("Manufacturers") && vm.Settings.LastDriverScanUtc is null,
            "OEM failure did not reach scan status.");
        existing.IsSelected = false;
        await vm.RetryFailedSourcesAsync();
        Check(vm.LastScanSucceeded && online == 2 && catalog == 1 && windows == 1 && software == 1 &&
            vm.Updates.Contains(existing) && !existing.IsSelected && vm.Settings.LastCompleteScanUtc is null,
            "Metadata retry repeated successful branches or changed an existing selection.");
    }

    private static async Task RetryWindows()
    {
        JsonStorage.SaveSettings(new AppSettings());
        int windows = 0, online = 0, catalog = 0;
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            Drivers = (_, _) => Task.FromResult(new DriverScanResult
            {
                SourcesChecked = ["fixture"], Updates = [Driver(++windows)], SourceWarnings = windows == 1 ? ["partial"] : []
            }),
            Hardware = _ => Task.FromResult(new HardwareScanResult { Instances = [new() { DeviceId = "new" }] }),
            Catalog = (_, _) => { catalog++; return Task.FromResult(new OfficialDriverCatalogScanResult()); },
            Discovery = (_, _) => { online++; return Task.FromResult<IReadOnlyList<OnlineFinding>>([]); }
        });
        await vm.ScanAsync();
        Check(vm.HasFailedSources, "WUA warning was not reported.");
        await vm.RetryFailedSourcesAsync();
        Check(vm.LastScanSucceeded && windows == 2 && online == 2 && catalog == 2 &&
            vm.Updates is [{ WindowsUpdateRevision: 2 }], "A physical change left stale offers in the retry context.");
    }

    private static async Task RetrySameDriver()
    {
        JsonStorage.SaveSettings(new AppSettings());
        int calls = 0;
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            Drivers = (_, _) => Task.FromResult(new DriverScanResult
            {
                SourcesChecked = ["fixture"], Updates = [Driver(1)], SourceWarnings = ++calls == 1 ? ["partial"] : []
            })
        });
        await vm.ScanAsync();
        var previous = vm.Updates.Single();
        Check(vm.CanRetryFailedSources && previous.IsSelected, "Partial WUA must be retryable.");
        previous.IsSelected = false;
        await vm.RetryFailedSourcesAsync();
        Check(vm.LastScanSucceeded && calls == 2 && vm.Updates is [{ WindowsUpdateRevision: 1, IsSelected: false }] &&
              !ReferenceEquals(vm.Updates[0], previous), "Retry overrode an explicit WUA deselection.");
    }

    private static async Task LateResultAfterCancellation()
    {
        JsonStorage.SaveSettings(new AppSettings());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<DriverScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new MainViewModel(InitialSelectionTests.Sources(new WinGetService.PartialSoftwareScan([App()])) with
        {
            Drivers = (_, _) => { entered.TrySetResult(); return result.Task; }
        });
        var scan = vm.ScanAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(vm.HasFailedSources, "Expected partial software before cancelling the driver scan.");
            vm.CancelScan();
        }
        finally { result.TrySetResult(Windows(Driver(7))); await scan; }
        await vm.RetryFailedSourcesAsync();
        Check(!vm.CanRetryFailedSources && !vm.LastScanFinalized && !vm.LastScanSucceeded &&
            vm.Updates is [{ Kind: UpdateKind.Software }] &&
            vm.SelectedCount == 0 && vm.Settings.LastScanUtc is null && vm.Settings.LastScanAttemptUtc.HasValue &&
            vm.Settings.LastCompleteScanUtc is null && vm.Settings.LastDriverScanUtc is null,
            "Cancelled scan published a late provider result, applied checkboxes or advanced a completion stamp.");
    }
}
