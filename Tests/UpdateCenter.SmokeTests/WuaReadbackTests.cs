using UpdateCenter.Models;
using UpdateCenter.Services;
using static RunnerWaitTests;

// WUA and both inventory observations are fakes. This suite never touches the real installer.
internal static class WuaReadbackTests
{
    private const string Hardware = @"PCI\VEN_1234&DEV_5678&SUBSYS_12345678&REV_01";
    private static readonly DateTime Date = new(2026, 9, 8);

    internal static M5WuaSession Session()
    {
        var env = new M5WuaSession { ReturnFresh = true };
        env.Before.DriverHardwareID = env.Fresh.DriverHardwareID = Hardware;
        env.Before.DriverVerDate = env.Fresh.DriverVerDate = Date;
        env.Fresh.IsInstalled = true;
        return env;
    }

    private static DriverInventoryItem Bound(bool updated) => new()
    {
        DeviceClass = "Display", DeviceId = Hardware + @"\ONLY_LOCAL", HardwareIds = [Hardware],
        InstalledVersion = updated ? "2.3.4.5" : "1.2.3.4", InfName = updated ? "oem2.inf" : "oem1.inf",
        DriverDate = updated ? Date : Date.AddDays(-90), IsSigned = true, DeviceErrorCode = 0
    };

    internal static ItemRunResult Simulate(M5WuaSession env,
        Action<List<DriverInventoryItem>>? after = null, Action<List<DriverInventoryItem>>? before = null)
    {
        int reads = 0;
        var result = WindowsUpdateService.InstallDriver(env.Plan(), null, env.Create, () =>
        {
            reads++;
            var changed = env.InstallCalls == 1;
            var rows = new List<DriverInventoryItem> { Bound(changed) };
            (changed ? after : before)?.Invoke(rows);
            return rows;
        });
        Check(env.InstallCalls==1 && env.DownloadCalls==1 && reads<=2, "WUA must never repeat an attempt");
        return result;
    }

    private static ItemTerminalDisposition Disposition(ItemRunResult result) =>
        ItemExecutionStateMachine.ResolveDisposition(result);

    internal static void Run()
    {
        var quiet=Session();
        Simulate(quiet);
        Check(quiet.QuietObserved,"WUA ran without a confirmed quiet, non-forced configuration");
        foreach (var modify in new Action<M5WuaSession>[] {
            x=>x.RequiresRestartBefore=true, x=>x.Busy=true, x=>x.UnsupportedQuiet=true })
        {
            var blocked=Session();
            modify(blocked);
            var stopped=WindowsUpdateService.InstallDriver(blocked.Plan(),null,blocked.Create,()=>[Bound(false)]);
            Check(!stopped.Verified && !stopped.Success && blocked.InstallCalls==0 &&
                  stopped.Phase=="windows-update-preflight","Unconfirmed WUA mode, busy state or reboot ignored");
        }
        Console.WriteLine("PASS WuaQuietWithoutForcing");

        var restart = Session();
        restart.Reboot = true;
        var pending = Simulate(restart);
        Check(pending.InstallerSucceeded && pending.RestartRequired && !pending.Verified &&
            pending.VerificationStatus==UpdateVerificationStatuses.PendingRestart &&
            Disposition(pending)==ItemTerminalDisposition.PendingRestart,
            "An installed WUA snapshot must not override a required restart");
        var state = new ItemExecutionStateMachine();
        state.BeginInitialAttempt();
        var summary = UpdateSessionSummary.From([state.Complete(pending)]);
        Check(summary.PendingRestartCount==1 && summary.SucceededCount==0 && summary.FailedCount==0,
            "Restart was counted as an updated driver");
        var pnpRestart = Simulate(Session(),x=>x[0].DeviceErrorCode=14);
        Check(pnpRestart.RestartRequired && Disposition(pnpRestart)==ItemTerminalDisposition.PendingRestart,
            "PnP restart must be retained even if the WUA operation does not flag it");
        Console.WriteLine("PASS WuaInstalledButRestartPending");

        var good = Session();
        var stages = new List<string>();
        var success = Simulate(good,_=>stages.Add("after"),_=>stages.Add("before"));
        Check(success.Success && success.Verified && Disposition(success)==ItemTerminalDisposition.Succeeded &&
              stages.SequenceEqual(["before","after"]) && success.Diagnostics.Contains("2.3.4.5") &&
              !success.Diagnostics.Contains("ONLY_LOCAL"),"A fresh WUA and active signed device must agree");
        Console.WriteLine("PASS WuaActiveVersionBoundToInstance");

        void Inconclusive(string name, Action<List<DriverInventoryItem>>? after = null,
            Action<List<DriverInventoryItem>>? before = null, Action<M5WuaSession>? modify = null)
        {
            var env = Session();
            modify?.Invoke(env);
            var result = Simulate(env,after,before);
            Check(!result.Verified && Disposition(result)!=ItemTerminalDisposition.Succeeded &&
                !result.Diagnostics.Contains("PRIVATE"), "False WUA success or private diagnostic for "+name);
        }
        Inconclusive("missing",x=>x.Clear());
        Inconclusive("no baseline",before:x=>x.Clear());
        Inconclusive("unchanged",x=>x[0]=Bound(false));
        Inconclusive("older version",x=>x[0].InstalledVersion="1.0.0.0");
        Inconclusive("unknown version",x=>x[0].InstalledVersion="—");
        Inconclusive("same version",x=>x[0].InstalledVersion="1.2.3.4");
        Inconclusive("missing offer date",modify:x=>x.Fresh.DriverVerDate=x.Before.DriverVerDate=default);
        Inconclusive("wrong date",x=>x[0].DriverDate=Date.AddDays(1));
        Inconclusive("different instance",x=>x[0].DeviceId+=@"_OTHER");
        Inconclusive("different class",x=>x[0].DeviceClass="Net");
        Inconclusive("compatible only",x=>{x[0].HardwareIds=[];x[0].CompatibleIds=[Hardware];});
        Inconclusive("conflicting inventory",x=>x.Add(Bound(true)));
        Inconclusive("ambiguous baseline",before:x=>x.Add(Bound(false)));
        Inconclusive("PnP problem",x=>x[0].DeviceErrorCode=28);
        Inconclusive("unbound",x=>x[0].IsUnbound=true);
        Inconclusive("unsigned",x=>x[0].IsSigned=false);
        Inconclusive("missing INF",x=>x[0].InfName="");
        Inconclusive("read failed", _=>throw new IOException("PRIVATE"));
        Inconclusive("baseline read failed",before:_=>throw new IOException("PRIVATE"));
        Inconclusive("fresh hardware changed",modify:x=>x.Fresh.DriverHardwareID+=@"&REV_02");
        Inconclusive("fresh revision changed",modify:x=>x.Fresh.Identity.RevisionNumber++);
        Inconclusive("fresh ID changed",modify:x=>x.Fresh.Identity.UpdateID=Guid.NewGuid().ToString());
        Inconclusive("fresh date changed",modify:x=>x.Fresh.DriverVerDate=Date.AddDays(-1));
        Inconclusive("fresh duplicate",modify:x=>x.DuplicateFresh=true);
        Inconclusive("partial verification",modify:x=>x.VerificationCode=3);
        Inconclusive("failed verification",modify:x=>x.VerificationCode=4);
        Inconclusive("no installed evidence",modify:x=>x.ReturnFresh=false);
        Console.WriteLine("PASS WuaStaleAmbiguousOrUnavailable");

        foreach (var modify in new Action<M5WuaSession>[]
        {
            x=>x.InstallHResult=unchecked((int)0x80004005),x=>x.InstallCode=4,x=>x.InstallItemCode=4,
            x=>x.InstallCode=3,x=>x.Fresh.IsInstalled=false
        })
        {
            var env=Session();
            modify(env);
            var failed = Simulate(env);
            Check(!failed.Success && !failed.Verified && Disposition(failed)==ItemTerminalDisposition.Failed,
                "Fresh snapshot or driver state masked a WUA error");
        }
        Console.WriteLine("PASS WuaFailureCannotBecomeVerified");
    }
}
