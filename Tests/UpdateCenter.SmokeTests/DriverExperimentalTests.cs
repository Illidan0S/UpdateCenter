using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverExperimentalTests
{
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    private static void Refuses(Action operation, string why)
    {
        try { operation(); }
        catch (InvalidOperationException) { return; }
        throw new Exception(why);
    }

    private static UpdateItem Offer(string type = IntelWifiProfile.Kind) => new()
    {
        Id = "fixture", Name = "fixture", Kind = UpdateKind.Driver, DriverInstallMode = DriverInstallModes.OfficialInfPackage,
        DriverPackageType = type, IsSelected = false, CanInstall = true
    };

    internal static void Run()
    {
        var mode = new DriverExperiment();
        var old = Offer();
        var wua = new UpdateItem { Id = "fixture", Name = "fixture", Kind = UpdateKind.Driver, DriverInstallMode = DriverInstallModes.WindowsUpdate };
        mode.Filter([old, wua]);
        Check(!mode.Enabled && !old.CanInstall && !mode.Allows([old], true), "Direct offer usable without opt-in");
        Check(wua.CanInstall && wua.IsSelected && mode.Allows([wua], false), "Windows Update changed");
        mode.SetEnabled(true);
        var wifi = Offer();
        var wired = Offer(IntelConnectivity.Ethernet);
        var bt = Offer(IntelConnectivity.Bluetooth);
        var other = Offer("zip-inf");
        mode.Filter([wifi, wired, bt, other]);
        Check(wifi.CanInstall && wired.CanInstall && !wifi.IsSelected && !wired.IsSelected &&
            !bt.CanInstall && !other.CanInstall, "Profile or auto-selection");
        Check(!mode.Allows([wifi], true), "Unselected row");
        wifi.IsSelected = true;
        wired.IsSelected = true;
        Check(mode.Allows([wifi], true) && mode.Allows([wired], true) && !mode.Allows([wifi, wired], true) &&
            !mode.Allows([wifi, wua], true) && !mode.Allows([wifi], false), "Single interactive update");
        var forged = Offer(); forged.IsSelected = true;
        Check(!mode.Allows([forged], true), "Offer outside this scan");
        mode.SetEnabled(false);
        mode.SetEnabled(true);
        Check(!wifi.IsSelected && !wifi.CanInstall && !mode.Allows([wifi], true), "Revoked selection restored");
        Console.WriteLine("PASS session off, scan, revoke, profiles, one selected item, WUA unchanged");

        var plan = new PlanItem
        {
            Kind = nameof(UpdateKind.Driver), DriverInstallMode = DriverInstallModes.OfficialInfPackage,
            DriverPackageType = IntelWifiProfile.Kind, DriverDeviceId = "PCI-test", CompatibleHardwareIds = ["id-test"],
            InstalledVersion = "1.0.0.0", AvailableVersion = "2.0.0.0"
        };
        DriverExperiment.RequirePlan([plan], true);
        var grant = new DriverSessionGrant(new RunnerPlanItem(plan));
        Check(grant.Take(plan) && !grant.Take(plan), "Consent replay");
        var changed = new DriverSessionGrant(new RunnerPlanItem(plan));
        plan.InstalledVersion = "1.1.0.0";
        Check(!changed.Take(plan), "Substituted plan");
        plan.InstalledVersion = "1.0.0.0";
        Check(!changed.Take(plan), "Reused denied grant");
        Check(OfficialDriverPackageService.Install(plan).Outcome == UpdateOutcomes.ManualRequired, "Standalone installation");
        Refuses(() => DriverExperiment.RequirePlan([plan], false), "Noninteractive or standalone plan");
        Refuses(() => DriverExperiment.RequirePlan([plan, new PlanItem()], true), "Mixed plan");
        plan.DriverPackageType = IntelConnectivity.Bluetooth;
        Refuses(() => DriverExperiment.RequirePlan([plan], true), "Bluetooth");
        plan.DriverPackageType = IntelWifiProfile.Kind;
        Refuses(() => DriverExperiment.Resources(false, long.MaxValue), "No AC");
        Refuses(() => DriverExperiment.Resources(true, 0), "No space");
        DriverExperiment.Resources(true, 8L << 30);
        Console.WriteLine("PASS authenticated local selection required, AC and disk");

        foreach (var fail in new[] { "", "network", "lost", "capture", "stale", "scope", "hash", "catalog", "pause", "cancel", "pause-staged", "lost-staged", "stale-staged" })
        {
            var steps = new List<string>();
            using var cancel = new CancellationTokenSource();
            var pins = new FixturePins();
            var checks = 0;
            var reads = 0;
            var dispatched = false;
            var hash = new string('A', 64);
            try
            {
                DriverExperiment.WithBackup(plan, () =>
                {
                    steps.Add("inventory");
                    return new DriverInventoryItem { DeviceId = "PCI-test", Provider = "Intel", HardwareIds = ["id-test"],
                        InstalledVersion = "1.0.0.0", InfName = ++reads == 2 && fail == "stale" || reads == 3 && fail == "stale-staged" ? "oem8.inf" : "oem7.inf" };
                }, () =>
                {
                    steps.Add("resources");
                    if (++checks == 1 && fail == "network" || checks == 2 && fail == "lost" || checks == 3 && fail == "lost-staged") throw new InvalidOperationException();
                }, device =>
                {
                    steps.Add("backup");
                    if (fail == "capture") throw new InvalidOperationException();
                    if (fail == "cancel") cancel.Cancel();
                    return new DriverBackupLease(new(Guid.NewGuid(), DateTime.UtcNow, fail == "scope" ? "other" : "PCI-test",
                        "id-test", "Test", "1.0.0.0", "oem7.inf", hash, "2.0.0.0"), "fixture", pins);
                }, _ => fail == "hash" ? null : hash, () => () =>
                {
                    steps.Add("catalog");
                    if (fail == "catalog") throw new InvalidOperationException();
                }, () =>
                {
                    steps.Add("boundary");
                    if (fail == "pause" && steps.Contains("backup") || fail == "pause-staged" && steps.Contains("stage")) throw new InvalidOperationException();
                }, recheck =>
                {
                    steps.Add("stage");
                    recheck();
                    dispatched = true;
                    Check(!pins.Closed && steps.Last() == "boundary" && reads == 3 && checks == 3 &&
                        steps.IndexOf("backup") > 0 && steps.IndexOf("catalog") > steps.IndexOf("backup"), "Unsafe order");
                    return 1;
                }, cancel.Token);
            }
            catch (InvalidOperationException) when (fail.Length > 0) {}
            catch (OperationCanceledException) when (fail == "cancel") {}
            if (fail.EndsWith("-staged")) Check(steps.Contains("stage"), "Did not reach staging");
            Check(dispatched == (fail == ""), $"Dispatch mismatch {fail}");
            if (steps.Contains("backup") && fail != "capture") Check(pins.Closed, "Backup lease not released");
            if (fail == "network") Check(!steps.Contains("backup"), "Started export without alternate");
        }
        Console.WriteLine("PASS verified lease through simulated dispatch, 12 vetoes including changes between staging and binding, pause and cancel");
    }

    private sealed class FixturePins : IDisposable
    {
        internal bool Closed;
        public void Dispose() => Closed = true;
    }
}
