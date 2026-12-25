using System.Diagnostics.Eventing.Reader;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// History is user-writable. A pending plan can only trigger a read-only comparison with local
// driver state. It is never a source of approval, download parameters or executable arguments.
internal static class DeferredDriverVerification
{
    internal static PlanItem? Capture(ItemRunResult result)
    {
        if (result is not { Kind: nameof(UpdateKind.Driver), ReportedTarget: { } plan, Success: true,
            InstallerSucceeded: true, Verified: false, ExecutionState: ItemExecutionState.Terminal,
            Outcome: UpdateOutcomes.Completed, ResultCode: 0 or 3010 or 1641 } ||
            result.Id != plan.Id || result.Name != plan.Name || ExpectedInf(plan) is null ||
            result.Phase != (IntelDriverReport.Pilot(plan)
                ? "official-inf-verification" : "official-exe-verification")) return null;

        var pending = result.RestartRequired
            ? result.TerminalDisposition == ItemTerminalDisposition.PendingRestart &&
              result.VerificationStatus == UpdateVerificationStatuses.PendingRestart
            : result.TerminalDisposition == ItemTerminalDisposition.PendingVerification &&
              result.VerificationStatus == UpdateVerificationStatuses.Unavailable && result.ResultCode == 0;
        return pending ? new RunnerPlanItem(plan).ToPlanItem() : null;
    }

    private static string? ExpectedInf(PlanItem plan)
    {
        if (plan is not { Kind: nameof(UpdateKind.Driver), DriverInstallMode: DriverInstallModes.OfficialInfPackage,
            PackageOperation: PackageOperations.Upgrade, Id.Length: > 0 and <= 4096,
            DriverDeviceId.Length: > 0 and <= 4096, CompatibleHardwareIds: [string hardware],
            ExpectedSignerSubjects: [string], InstalledVersion: not null, AvailableVersion: not null,
            WindowsUpdateId: null or "", WindowsUpdateRevision: 0, WindowsUpdateServerSelection: 0, WindowsUpdateServiceId: "",
            WinGetBinding: null, WinGetVerification: null, WinGetClientVersion: "", WinGetSourceSha256: null,
            UnboundIdentitySha256: null, RemovalManifestSha256: "", UnboundManifestSha256: null, ChosenLocalId: null } ||
            plan.Id.Any(char.IsControl) || !OfficialDriverPolicy.Supported(hardware) ||
            !OfficialDriverPolicy.VersionValid(plan.InstalledVersion) || !OfficialDriverPolicy.VersionValid(plan.AvailableVersion) ||
            DriverVersionComparer.Compare(plan.InstalledVersion, plan.AvailableVersion) >= 0)
            return null;

        if (plan.DriverPackageType == RealtekEthernetProfile.Kind)
            return RealtekEthernetProfile.Matches(plan) ? RealtekEthernetProfile.InfHash : null;
        if (plan.DriverPackageType == IntelConnectivity.Ethernet)
            return IntelEthernetProfile.Matches(plan) ? IntelEthernetProfile.ActiveInfHash(plan) : null;
        if (plan.DriverPackageType == IntelWifiProfile.Kind)
            return IntelWifiProfile.Matches(plan) && OfficialDriverIdentity.MatchesInstance(hardware, plan.DriverDeviceId)
                ? IntelWifiProfile.ActiveInfHash : null;
        return OfficialExeProfile.IsExe(plan.DriverPackageType) ? OfficialExeProfile.InfDigest(plan) : null;
    }

    // A relaunch is not a reboot. Require both the Windows kernel startup event and
    // uptime to place the boot after the receipt, even if the clock has moved.
    internal static DateTime? BootBoundary(DateTime utcNow, DateTime? latestEvent, long uptimeMs)
    {
        if (utcNow.Kind != DateTimeKind.Utc || latestEvent is not { Kind: DateTimeKind.Utc } started ||
            started > utcNow || uptimeMs < 0 || uptimeMs >= utcNow.Ticks / TimeSpan.TicksPerMillisecond) return null;
        var estimate = utcNow.AddTicks(-uptimeMs * TimeSpan.TicksPerMillisecond);
        return started < estimate ? started : estimate;
    }

    private static DateTime? ReadBootBoundary()
    {
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12]]") { ReverseDirection = true });
        using var latest = reader.ReadEvent();
        return BootBoundary(DateTime.UtcNow, latest?.TimeCreated?.ToUniversalTime(), Environment.TickCount64);
    }

    internal static Task<bool> ReconcileAsync(IEnumerable<HistoryEntry> entries,
        Func<CancellationToken, Task<IReadOnlyList<DriverInventoryItem>>> inventory, CancellationToken token) =>
        Task.Run(() => ReconcileAsync(entries, ReadBootBoundary, inventory,
            OfficialDriverPackageService.ReadActiveInfSha256, token, id => DriverNetworkGuard.TargetLink(id, token)), token);

    internal static async Task<bool> ReconcileAsync(IEnumerable<HistoryEntry> entries, Func<DateTime?> boot,
        Func<CancellationToken, Task<IReadOnlyList<DriverInventoryItem>>> inventory,
        Func<string, string?> readActiveInf, CancellationToken token, Func<string,bool?>? link = null)
    {
        token.ThrowIfCancellationRequested();
        DateTime? boundary = null;
        bool checkedBoot = false;
        var candidates = new List<(HistoryEntry Row, PlanItem Target, string Digest)>();
        foreach (var row in entries.OrderBy(e => e.LastVerificationAttemptUtc ?? DateTime.MinValue))
        {
            if (row is not { Kind: nameof(UpdateKind.Driver), VerifiedLaterUtc: null,
                Timestamp.Kind: DateTimeKind.Utc, PendingVerificationPlan: { } plan } ||
                row.Timestamp == DateTime.MinValue || row.Timestamp > DateTime.UtcNow ||
                row.Name != plan.Name || row.FromVersion != plan.InstalledVersion ||
                row.ToVersion != plan.AvailableVersion || ExpectedInf(plan) is not { } expected) continue;

            // The existing history contract stores the original IT/EN result. Unknown or
            // failed outcomes are never reconstructed from diagnostics or free-form messages.
            if (row.Result is "Completato · riavvio richiesto" or "Completed · restart required")
            {
                if (!checkedBoot)
                {
                    checkedBoot = true;
                    try { boundary = boot(); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { LogService.Write("Avvio Windows non confermato per la verifica driver.", ex); }
                }
                // PnP code 14 can also be observed for the first time on a deferred check.
                var since = row.LastVerificationAttemptUtc ?? row.Timestamp;
                if (since < row.Timestamp || since.Kind != DateTimeKind.Utc ||
                    !boundary.HasValue || boundary.Value <= since) continue;
            }
            else if (row.Result is not ("Completato · da verificare" or "Completed · verify")) continue;
            candidates.Add((row, new RunnerPlanItem(plan).ToPlanItem(), expected));
            if (candidates.Count >= 20) break;
        }
        if (candidates.Count == 0) return false;

        IReadOnlyList<DriverInventoryItem>? devices = null;
        try { devices = await inventory(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { LogService.Write("Inventario driver non disponibile per la verifica differita.", ex); }

        foreach (var (row, plan, digest) in candidates)
        {
            token.ThrowIfCancellationRequested();
            UpdateVerificationResult? evidence = null;
            try
            {
                if (devices is not null)
                    evidence = IntelDriverReport.Pilot(plan)
                        ? IntelDriverReport.Evaluate(plan, null, false, devices, readActiveInf, link ?? (_ => null))
                        : OfficialDriverPackageService.EvaluateInstalledDrivers(plan, false, devices, digest, readActiveInf);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { LogService.Write("Verifica differita del driver non disponibile.", ex); }
            token.ThrowIfCancellationRequested();
            bool trial = IntelDriverReport.Pilot(plan);
            bool newRestart = evidence?.Status == UpdateVerificationStatuses.PendingRestart &&
                row.LastVerificationAttemptUtc == null && row.Result is "Completato · da verificare" or "Completed · verify";
            row.LastVerificationAttemptUtc = DateTime.UtcNow;
            row.LastVerificationMessage = evidence?.Message ?? (trial
                ? LocalizationService.Text("Verifica driver non disponibile.", "Driver verification unavailable.")
                : LocalizationService.Text(
                    "Verifica driver non disponibile. Verrà riprovata al prossimo avvio.",
                    "Driver verification unavailable. It will be retried on the next launch."));
            row.LastVerificationDiagnostics = evidence?.Diagnostics ?? "";
            if (evidence is { IsDefinitive:true, Verified:false, Status:UpdateVerificationStatuses.Failed })
            {
                row.Result = LocalizationService.Text("Errore di verifica", "Verification failed");
                row.Diagnostics += $"\n\nDeferred driver verification UTC={row.LastVerificationAttemptUtc:O}\n{evidence.Diagnostics}";
                row.PendingVerificationPlan = null;
                continue;
            }
            if (evidence is not { Verified: true, IsDefinitive: true, Status: UpdateVerificationStatuses.Verified })
            {
                // One deferred observation. Only a newly detected restart allows
                // one more observation, after evidence of a subsequent boot.
                if (trial && !newRestart)
                {
                    row.Result = evidence?.Status == UpdateVerificationStatuses.PendingRestart
                        ? LocalizationService.Text("Non verificato · riavvio richiesto", "Unverified · restart required")
                        : LocalizationService.Text("Non verificato", "Unverified");
                    row.LastVerificationMessage += " " + LocalizationService.Text(
                        "Verifica automatica conclusa. Controlla la scheda in Gestione dispositivi.",
                        "Automatic verification ended. Check the adapter in Device Manager.");
                    row.PendingVerificationPlan = null;
                    continue;
                }
                // A proven restart consumes the previous restart requirement. An
                // inconclusive inventory can be retried without forcing another reboot.
                row.Result = evidence?.Status == UpdateVerificationStatuses.PendingRestart
                    ? LocalizationService.Text("Completato · riavvio richiesto", "Completed · restart required")
                    : LocalizationService.Text("Completato · da verificare", "Completed · verify");
                continue;
            }
            row.VerifiedLaterUtc = row.LastVerificationAttemptUtc;
            row.Result = LocalizationService.Text("Riuscito", "Succeeded");
            row.Details += Environment.NewLine + LocalizationService.Text(
                "Verificati dispositivo, versione e impronta del driver attivo. Nessuna nuova installazione.",
                "Device, version and active driver fingerprint verified. No new installation.");
            row.Diagnostics += $"\n\nDeferred driver verification UTC={row.VerifiedLaterUtc:O}\n{evidence.Diagnostics}";
            row.PendingVerificationPlan = null;
        }
        return true;
    }
}
