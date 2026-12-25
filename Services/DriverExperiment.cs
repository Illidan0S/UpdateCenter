using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

// Instance-local, never restored from settings, plans, history or a remote request.
internal sealed class DriverExperiment
{
    private readonly HashSet<UpdateItem> _offers = [];
    internal bool Enabled { get; private set; }

    internal static string SelectionMessage => Text(
        "Per la prova attiva la modalità sperimentale, ripeti la scansione e seleziona un solo driver di rete autorizzato, senza altri aggiornamenti.",
        "Enable experimental mode, scan again and select just one authorized network driver with no other updates.");

    private static bool Supported(string type) => type is IntelWifiProfile.Kind or IntelConnectivity.Ethernet or RealtekEthernetProfile.Kind;

    internal void SetEnabled(bool value)
    {
        if (value == Enabled) return;
        Enabled = value;
        if (!value) Filter([]);
    }

    // Never re-enable an offer vetoed by the catalog, device identity or Windows Update.
    internal void Filter(IEnumerable<UpdateItem> rows)
    {
        foreach (var old in _offers) Revoke(old);
        _offers.Clear();
        foreach (var row in rows.Where(row => row.IsVendorDriver && row.CanInstall))
        {
            row.IsSelected = false;
            if (Enabled && Supported(row.DriverPackageType)) _offers.Add(row);
            else Revoke(row);
        }
    }

    private static void Revoke(UpdateItem row)
    {
        row.IsSelected = false;
        row.CanInstall = false;
        row.Status = Text("Solo verifica", "Review only");
        row.ResultDetails = Supported(row.DriverPackageType) ? SelectionMessage :
            Text("Fuori dalla prova dei driver di rete.", "Outside the network driver trial.");
    }

    internal bool Allows(IReadOnlyList<UpdateItem> rows, bool summary) =>
        !rows.Any(x => x.IsVendorDriver) ||
        Enabled && summary && rows is [var item] && item.IsSelected && item.CanInstall && _offers.Contains(item);

    internal static void RequirePlan(IReadOnlyList<PlanItem> rows, bool interactivePipe)
    {
        if (!rows.Any(r => r.DriverInstallMode == DriverInstallModes.OfficialInfPackage)) return;
        if (!interactivePipe || rows is not [var driver] || driver.Kind != nameof(UpdateKind.Driver) ||
            !Supported(driver.DriverPackageType)) throw new InvalidOperationException(SelectionMessage);
    }

    internal static void Resources(bool ac, long bytes)
    {
        if (!ac || bytes < (1L << 30))
            throw new InvalidOperationException(Text(
                "Collega l’alimentatore e verifica che sia disponibile almeno 1 GiB sull’unità di sistema.",
                "Connect AC power and check that at least 1 GiB is available on the system drive."));
    }

    internal static void CheckMachine(PlanItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Resources(PreflightService.OnVerifiedAcPower(),
            new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace);
        DriverNetworkGuard.RequireAlternate(item.DriverDeviceId, token);
    }

    // One transaction. The verified files remain pinned through native execution.
    internal static T WithBackup<T>(PlanItem plan, Func<DriverInventoryItem> inventory, Action resources,
        Func<DriverInventoryItem, DriverBackupLease> capture, Func<string, string?> active, Func<Action> refreshCatalog,
        Action boundary, Func<Action, T> dispatch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var original = inventory();
        resources();
        boundary();
        token.ThrowIfCancellationRequested();
        using var backup = capture(original);
        token.ThrowIfCancellationRequested();
        var info = backup.Info;
        var catalog = refreshCatalog();
        void Recheck()
        {
            token.ThrowIfCancellationRequested();
            var current = inventory();
            if (!OfficialDriverPolicy.Same(current.Provider, IntelDriverReport.Provider(plan)) ||
                plan.DriverPackageType == RealtekEthernetProfile.Kind &&
                    (!RealtekEthernetProfile.Matches(plan) || !OfficialDriverPolicy.Same(info.InfSha256, RealtekEthernetProfile.OriginalInfHash)) ||
                info.Id == Guid.Empty || !OfficialDriverPolicy.Same(info.DeviceId, plan.DriverDeviceId) ||
                !OfficialDriverPolicy.Same(info.DeviceId, current.DeviceId) ||
                !OfficialDriverPolicy.Same(info.HardwareId, plan.CompatibleHardwareIds.Single()) ||
                !OfficialDriverPolicy.HardwareMatches(current, info.HardwareId) ||
                info.Version != plan.InstalledVersion || current.InstalledVersion != info.Version ||
                info.TargetVersion != plan.AvailableVersion || !OfficialDriverPolicy.Same(current.InfName, info.InfName) ||
                !OfficialDriverPolicy.Same(active(current.InfName), info.InfSha256))
                throw new InvalidOperationException(Text(
                    "Il backup non corrisponde più al driver attivo. Ripeti la scansione.",
                    "The backup no longer matches the active driver. Scan again."));
            resources();
            catalog();
            boundary();
            token.ThrowIfCancellationRequested();
        }
        Recheck();
        return dispatch(Recheck);
    }

    // Held across update/restore (including verification), never across two threads.
    internal static IDisposable EnterOperation()
    {
        var mutex = new Mutex(false, @"Global\UpdateCenter.DriverBackup.v1");
        try
        {
            try
            {
                if (!mutex.WaitOne(0)) throw new InvalidOperationException(Text(
                    "Un’altra operazione sui driver è in corso.", "Another driver operation is in progress."));
            }
            catch (AbandonedMutexException)
            {
                mutex.ReleaseMutex();
                throw new InvalidOperationException(Text("Operazione precedente interrotta. Verifica prima il dispositivo.",
                    "Previous operation interrupted. Check the device first."));
            }
            return new Operation(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }

    private sealed class Operation(Mutex mutex) : IDisposable
    {
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }
}

// Only the live, authenticated consent channel supplies this one-use authorization.
internal sealed class DriverSessionGrant(RunnerPlanItem frozen)
{
    private int _used;
    internal bool Take(PlanItem item) => Interlocked.Exchange(ref _used, 1) == 0 &&
        System.Text.Json.JsonSerializer.Serialize(frozen.ToPlanItem()) == System.Text.Json.JsonSerializer.Serialize(item);
}
