using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class DeferredWinGetVerification
{
    internal static Task<bool> ReconcileAsync(IEnumerable<HistoryEntry> entries, CancellationToken token) =>
        ReconcileAsync(entries, VerifySavedAsync, token);

    // A previous build can have approved the raw installer manifest before native merged manifests were supported.
    // This path only reconciles recorded outcomes. It is never used to select or dispatch an installer.
    private static Task<UpdateVerificationResult> VerifySavedAsync(PlanItem plan, CancellationToken token)
    {
        if (plan.WinGetBinding is null && plan.WinGetVerification is null)
            return Task.FromResult(WinGetService.VerifyInstallation(plan, token: token));
        Task<string?> Read(string id, string version, CancellationToken ct) => ReadApprovedAsync(plan, id, version, ct,
            WinGetManifestSafetyService.ReadManifestAsync, WinGetManifestSafetyService.ReadCurrentRawAsync);
        return WinGetScopeGuard.Native(WinGetService.ExecuteAsync, Read).VerifyAsync(plan, token);
    }

    internal static async Task<string?> ReadApprovedAsync(PlanItem plan, string id, string version, CancellationToken token,
        Func<string, string, CancellationToken, Task<string?>> current, Func<string, string, CancellationToken, Task<string?>> raw)
    {
        var manifest = await current(id, version, token).ConfigureAwait(false);
        if (id != plan.Id) return manifest;
        var expected = version == plan.AvailableVersion ? plan.WinGetBinding?.ManifestSha256 ?? plan.WinGetVerification?.ManifestSha256 :
            version == plan.InstalledVersion ? plan.WinGetBinding?.PythonBurnTransition?.OldManifestSha256 ??
                plan.WinGetBinding?.Portable?.InstalledManifestSha256 : null;
        if (expected is null || manifest is not null && WinGetScopeGuard.Digest(manifest) == expected) return manifest;
        var original = await raw(id, version, token).ConfigureAwait(false);
        return original is not null && WinGetScopeGuard.Digest(original) == expected ? original : null;
    }

    internal static async Task<bool> ReconcileAsync(IEnumerable<HistoryEntry> entries,
        Func<PlanItem, CancellationToken, Task<UpdateVerificationResult>> verify, CancellationToken token)
    {
        var changed = false;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        foreach (var entry in entries.Where(x => x.PendingVerificationPlan is not null)
                     .OrderBy(x => x.LastVerificationAttemptUtc ?? DateTime.MinValue).Take(20).ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) break;
            entry.LastVerificationAttemptUtc = DateTime.UtcNow;
            changed = true;
            var plan = new RunnerPlanItem(entry.PendingVerificationPlan!).ToPlanItem();
            if (WinGetService.ValidateTarget(plan) is not null) continue;
            UpdateVerificationResult evidence;
            try { evidence = await verify(plan, budget.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                entry.LastVerificationMessage = LocalizationService.Text("Verifica automatica non disponibile; nuovo tentativo al prossimo avvio.",
                    "Automatic verification unavailable; retry on the next launch.");
                entry.LastVerificationDiagnostics = ex.ToString();
                entry.NotifyLanguageChanged();
                LogService.Write("Verifica differita WinGet non disponibile.", ex);
                continue;
            }
            token.ThrowIfCancellationRequested();
            entry.LastVerificationMessage = evidence.Message;
            entry.LastVerificationDiagnostics = evidence.Diagnostics;
            entry.NotifyLanguageChanged();
            LogService.Write($"Verifica automatica differita {plan.Id}: {evidence.Status}; {evidence.Message}\n{evidence.Diagnostics}");
            if (!evidence.Verified || !evidence.IsDefinitive || evidence.Status != UpdateVerificationStatuses.Verified) continue;
            entry.VerifiedLaterUtc = DateTime.UtcNow;
            entry.Result = LocalizationService.Text("Riuscito", "Succeeded");
            entry.Details += Environment.NewLine + LocalizationService.Text(
                "Verifica differita: target confermato sulla copia approvata; nessun nuovo installer avviato.",
                "Deferred verification: target confirmed on the approved installation; no new installer started.");
            entry.Diagnostics += $"\n\nDeferred verification UTC={entry.VerifiedLaterUtc:O}:\n{evidence.Diagnostics}";
            entry.PendingVerificationPlan = null;
            entry.NotifyLanguageChanged();
            changed = true;
        }
        return changed;
    }
}
