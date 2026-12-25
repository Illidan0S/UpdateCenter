using System.Reflection;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class DeferredDriverTests
{
    private const string Hardware = @"PCI\VEN_8086&DEV_15F3&SUBSYS_00008086";
    private const string Wifi = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
    private const string WifiInf = "E7AA49E4A6FD20AB9ED5A8AA484E824706335D97D7898D317F9886FFBAB5C10E";
    private static readonly string EthernetInf = new('A', 64);
    private static readonly DateTime Saved = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    internal static PlanItem Plan(bool wifi = false) => new()
    {
        Id = wifi ? "fixture.intel.ax210" : "uc-exe-" + EthernetInf + "." + new string('B', 64),
        Kind = "Driver", Vendor = "Intel", Name = wifi ? "Intel(R) Wi-Fi 6E AX210 160MHz" : "Intel Ethernet",
        Source = wifi ? "Intel · Wi-Fi 24.90.0 · AX210" : "Intel · EXE",
        DriverDeviceId = (wifi ? Wifi : Hardware) + @"\INSTANCE", CompatibleHardwareIds = [wifi ? Wifi : Hardware],
        InstalledVersion = "24.80.0.2", AvailableVersion = "24.90.0.3",
        DriverPackageType = wifi ? "zip-intel-wifi-24.90.0" : "exe-net-v1",
        DriverInstallMode = DriverInstallModes.OfficialInfPackage,
        ExpectedSha256 = wifi ? "59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125" : new string('C', 64),
        ExpectedSignerSubjects = [wifi
            ? "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
            : "CN=Intel Corporation, O=Intel Corporation, C=US"],
        OfficialReleasePageUrl = wifi
            ? "https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html"
            : "https://www.intel.com/download/123/",
        OfficialDownloadUrl = wifi ? "https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip"
            : "https://downloadmirror.intel.com/123/IntelNet.exe"
    };

    private static ItemRunResult Result(bool wifi = false, bool restart = true)
    {
        var plan = Plan(wifi);
        return new ItemRunResult
        {
            Id = plan.Id, Name = plan.Name, Kind = plan.Kind, Outcome = UpdateOutcomes.Completed,
            Phase = wifi ? "official-inf-verification" : "official-exe-verification",
            ExecutionState = ItemExecutionState.Terminal, InstallerSucceeded = true, Success = true,
            TerminalDisposition = restart ? ItemTerminalDisposition.PendingRestart : ItemTerminalDisposition.PendingVerification,
            VerificationStatus = restart ? UpdateVerificationStatuses.PendingRestart : UpdateVerificationStatuses.Unavailable,
            RestartRequired = restart, ResultCode = restart ? 3010 : 0, ReportedTarget = plan,
            Diagnostics = "Original receipt"
        };
    }

    private static DriverInventoryItem Device(bool wifi = false) => new()
    {
        DeviceClass = "Net", Provider = "Intel", DeviceId = (wifi ? Wifi : Hardware) + @"\INSTANCE", HardwareIds = [wifi ? Wifi : Hardware],
        DeviceErrorCode = 0, IsSigned = true, InstalledVersion = "24.90.0.3", InfName = wifi ? "oem8.inf" : "oem9.inf"
    };

    private static HistoryEntry Row(bool wifi = false, bool restart = true)
    {
        var r = Result(wifi, restart);
        return new HistoryEntry
        {
            Kind = r.Kind, Timestamp = Saved, Name = r.Name, Result = MainViewModel.GetHistoryResultLabel(r),
            FromVersion = r.ReportedTarget!.InstalledVersion, ToVersion = r.ReportedTarget.AvailableVersion,
            PendingVerificationPlan = r.ReportedTarget, Diagnostics = r.Diagnostics
        };
    }

    private static void Check(bool state, string error)
    {
        if (!state) throw new InvalidOperationException(error);
    }

    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        var vm = new MainViewModel(null!);
        var original = Result();
        typeof(MainViewModel).GetMethod("SaveRunToHistory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, [Array.Empty<UpdateItem>(), new UpdateRunStatus { Results = [original] }]);
        original.ReportedTarget!.CompatibleHardwareIds.Clear();
        var rows = JsonStorage.LoadHistory().ToArray();
        Check(rows is [{ PendingVerificationPlan.CompatibleHardwareIds: [Hardware] }], "Deferred EXE identity was not persisted independently");
        var snapshots = rows.Select(JsonStorage.HistorySnapshot).ToArray();
        Console.WriteLine("PASS D7 frozen EXE receipt survived history reload");

        foreach (var mutate in new Action<ItemRunResult>[]
        {
            r => r.Success = false, r => r.InstallerSucceeded = false, r => r.Verified = true,
            r => r.Outcome = UpdateOutcomes.Cancelled, r => r.ResultCode = 1, r => r.ResultCode = null,
            r => r.TerminalDisposition = ItemTerminalDisposition.Failed, r => r.ExecutionState = ItemExecutionState.Pending,
            r => r.Phase = "official-exe-preflight", r => r.Id += ".other", r => r.ReportedTarget = null,
            r => r.ReportedTarget!.DriverInstallMode = DriverInstallModes.WindowsUpdate, r => r.ReportedTarget!.DriverPackageType = "zip-inf",
            r => r.ReportedTarget!.DriverDeviceId = "", r => r.ReportedTarget!.WindowsUpdateId = "other"
        })
        {
            var bad = Result();
            mutate(bad);
            Check(DeferredDriverVerification.Capture(bad) is null, "Incomplete or failed result stored for later success");
        }
        Check(DeferredDriverVerification.Capture(Result(true)) is not null &&
            DeferredDriverVerification.Capture(Result(restart:false)) is not null, "Valid pending driver not captured");

        var now = Saved.AddHours(3);
        Check(DeferredDriverVerification.BootBoundary(now, null, 1000) is null &&
            DeferredDriverVerification.BootBoundary(now, now.AddMinutes(2), 1000) is null &&
            DeferredDriverVerification.BootBoundary(now, Saved.AddMinutes(-5), 1000) <= Saved &&
            DeferredDriverVerification.BootBoundary(now, now.AddMinutes(-20), (long)TimeSpan.FromHours(5).TotalMilliseconds) <= Saved &&
            DeferredDriverVerification.BootBoundary(now, Saved.AddMinutes(1), (long)TimeSpan.FromHours(2).TotalMilliseconds) > Saved,
            "Restart requires both boot and uptime evidence");
        int scans = 0, reads = 0;
        Task<IReadOnlyList<DriverInventoryItem>> Scan(CancellationToken token)
        {
            scans++;
            return Task.FromResult<IReadOnlyList<DriverInventoryItem>>([Device(), Device(true)]);
        }
        string? Read(string file)
        {
            reads++;
            return file switch { "oem9.inf" => EthernetInf, "oem8.inf" => WifiInf, _ => null };
        }
        Task<bool> Reconcile(HistoryEntry[] entries, DateTime? boot) =>
            DeferredDriverVerification.ReconcileAsync(entries, () => boot, Scan, Read, default, _ => true);

        var unrelated = new HistoryEntry { Kind = "Software", PendingVerificationPlan = new PlanItem { Kind = "Software" } };
        var malformed = Row(); malformed.PendingVerificationPlan!.ExpectedSignerSubjects = null!;
        var mismatch = Row(); mismatch.Name += ".wrong";
        var failed = Row(); failed.Result = "Non riuscito";
        var wrong = Row(true); wrong.PendingVerificationPlan!.DriverDeviceId = @"PCI\UNKNOWN\INSTANCE";
        var mixed = Row(); mixed.PendingVerificationPlan!.DriverDeviceId = Wifi + @"\INSTANCE";
        var noTarget = Row(); noTarget.PendingVerificationPlan!.CompatibleHardwareIds.Clear();
        var invalidTime = Row(); invalidTime.Timestamp = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        Check(!await Reconcile([unrelated, malformed, mismatch, failed, wrong, mixed, noTarget, invalidTime], now) &&
            !await Reconcile(rows, null) && !await Reconcile(rows, Saved) && scans == 0 && reads == 0,
            "Malformed, failed or not restarted records caused inventory");
        Console.WriteLine("PASS D7 failed, mixed, malformed and same-boot history excluded before inventory");

        var pendingWifi = Row(true);
        var suppressed = Row();
        var pending = Row(restart:false);
        Check(await Reconcile([pendingWifi, suppressed, pending, unrelated], Saved) &&
            pending.VerifiedLaterUtc.HasValue && pendingWifi.VerifiedLaterUtc is null &&
            suppressed.VerifiedLaterUtc is null && unrelated.LastVerificationAttemptUtc is null && scans == 1 && reads == 1,
            "Pending WinGet or restart evidence mixed with a driver verification");
        var laterBoot = rows[0].Timestamp.AddMinutes(5);
        Check(await Reconcile([rows[0], pendingWifi], laterBoot) && scans == 2 && reads == 3 &&
            pendingWifi.VerifiedLaterUtc is not null && rows[0].VerifiedLaterUtc is not null &&
            rows[0].PendingVerificationPlan is null && rows[0].Diagnostics.Contains("Original receipt"),
            "EXE and D4 receipt did not share one verified inventory");
        var merged = JsonStorage.ReconcileHistory(snapshots,rows);
        Check(merged.Single().VerifiedLaterUtc is not null && JsonStorage.LoadHistory().Single().PendingVerificationPlan is null &&
            !await Reconcile(rows, laterBoot) && scans == 2, "Deferred outcome not durable or retried after success");
        Console.WriteLine("PASS D7 one simulated inventory, two active INF identities, immutable terminal history");

        foreach (var mutate in new Action<DriverInventoryItem>[]
        {
            d=>d.DeviceErrorCode=14, d=>d.DeviceErrorCode=10, d=>d.DeviceId+="other",
            d=>d.InstalledVersion="24.90.0.4", d=>d.IsSigned=false, d=>d.Quantity=2
        })
        {
            var stale = Row();
            var device = Device();
            mutate(device);
            await DeferredDriverVerification.ReconcileAsync([stale], () => now,
                _ => Task.FromResult<IReadOnlyList<DriverInventoryItem>>([device]), Read, default);
            Check(stale.VerifiedLaterUtc is null && stale.PendingVerificationPlan is not null, "False driver success");
        }
        foreach (var missing in new string?[] { null, new string('D',64) })
        {
            var stale = Row();
            await DeferredDriverVerification.ReconcileAsync([stale], () => now, Scan, _=>missing, default);
            Check(stale.VerifiedLaterUtc is null && stale.PendingVerificationPlan is not null, "Unproven INF accepted");
        }
        // A reboot may first become necessary during a later inventory (PnP 14).
        var offlineWifi = Row(true, restart:false);
        await DeferredDriverVerification.ReconcileAsync([offlineWifi], () => now, Scan, Read, default, _ => false);
        int afterCheck = scans;
        Check(offlineWifi.VerifiedLaterUtc == null && offlineWifi.PendingVerificationPlan == null &&
            offlineWifi.LastVerificationDiagnostics.Contains("bound=yes") && !await Reconcile([offlineWifi], now) &&
            scans == afterCheck, "Offline Intel link kept retrying or promoted from history");
        var waiting = Row(true, restart:false);
        var restarting = Device(true);
        restarting.DeviceErrorCode = 14;
        Task<bool> WaitForRestart(DateTime boot) => DeferredDriverVerification.ReconcileAsync([waiting], () => boot,
            _ => Task.FromResult<IReadOnlyList<DriverInventoryItem>>([restarting]), Read, default, _ => true);
        Check(await WaitForRestart(now) && waiting.PendingVerificationPlan != null && !await WaitForRestart(now),
            "An Intel reboot signal was lost or checked before reboot");
        Check(await WaitForRestart(waiting.LastVerificationAttemptUtc!.Value.AddMinutes(2)) &&
            waiting.PendingVerificationPlan == null && waiting.VerifiedLaterUtc == null &&
            !await WaitForRestart(DateTime.UtcNow.AddDays(1)), "Unbounded Intel restart checks");
        var unavailable = Row(true, restart:false);
        await DeferredDriverVerification.ReconcileAsync([unavailable], () => now, _ => throw new IOException(), Read, default);
        Check(unavailable.PendingVerificationPlan == null && unavailable.VerifiedLaterUtc == null &&
            !await Reconcile([unavailable], now), "Unbounded Intel offline check");
        Console.WriteLine("PASS D10 one deferred check, one extra only for a newly discovered restart, no automatic retry");
        offlineWifi = Row(true, restart:false);
        var wrongProvider = Device(true); wrongProvider.Provider = "Another OEM";
        await DeferredDriverVerification.ReconcileAsync([offlineWifi], () => now,
            _ => Task.FromResult<IReadOnlyList<DriverInventoryItem>>([wrongProvider]), Read, default, _ => true);
        Check(offlineWifi.VerifiedLaterUtc == null && offlineWifi.PendingVerificationPlan == null,
            "Unrelated provider promoted from history");
        Console.WriteLine("PASS D10 deferred checks require matching Intel provider and target link");
        var discoveredRestart = Row(restart:false);
        var requiresBoot = Device(); requiresBoot.DeviceErrorCode = 14;
        await DeferredDriverVerification.ReconcileAsync([discoveredRestart], () => now,
            _ => Task.FromResult<IReadOnlyList<DriverInventoryItem>>([requiresBoot]), Read, default);
        int before = scans;
        Check(!await Reconcile([discoveredRestart], now) && scans == before &&
            discoveredRestart.PendingVerificationPlan != null, "PnP 14 promoted without a subsequent reboot");
        var nextBoot = discoveredRestart.LastVerificationAttemptUtc!.Value.AddMinutes(2);
        Check(await Reconcile([discoveredRestart], nextBoot) && discoveredRestart.VerifiedLaterUtc.HasValue,
            "Driver not retried after a later reboot");
        var old = Row();
        var previous = Device(); previous.InstalledVersion = "24.80.0.2";
        await DeferredDriverVerification.ReconcileAsync([old], () => now,
            _ => Task.FromResult<IReadOnlyList<DriverInventoryItem>>([previous]),Read,default);
        Check(old.PendingVerificationPlan is null && old.VerifiedLaterUtc is null &&
            !await Reconcile([old],now.AddDays(1)) && old.VerifiedLaterUtc is null,
            "A later installation could overwrite a definitive verification failure");
        Console.WriteLine("PASS D7 terminal failure cannot become a later success");
        var retry = Row();
        await DeferredDriverVerification.ReconcileAsync([retry], () => now, _=>throw new IOException(), Read, default);
        Check(retry.PendingVerificationPlan is not null && retry.LastVerificationAttemptUtc is not null &&
            retry.VerifiedLaterUtc is null, "Unavailable inventory was not retained for retry");
        var cancelled = Row();
        try
        {
            await DeferredDriverVerification.ReconcileAsync([cancelled], () => now, Scan, Read, new CancellationToken(true));
            throw new InvalidOperationException("Cancellation lost");
        }
        catch (OperationCanceledException) { }
        Check(cancelled.LastVerificationAttemptUtc is null, "Cancelled attempt changed history");
        Console.WriteLine("PASS D7 stale, missing, ambiguous, failed postcheck and cancellation");
    }
}
