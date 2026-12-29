using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    // This foreground flow is deliberately separate from update selection, queued
    // work, scheduled scans, runner plans and remote commands.
    internal async Task<CopyRemovalResult?> CheckAndRemoveCopyAsync(UpdateItem item, WinGetCopyChoice target,
        CopyRemovalService service, Func<CopyRemovalPlan, bool> confirm)
    {
        if (IsBusy || !Updates.Contains(item) || !CopyRemovalService.IsCandidate(item, target)) return null;
        var previousActivity = ShowUpdatesActivity;
        var previousStatus = _statusText;
        var previousText = _currentItemText;
        var choices = item.CopyChoices;
        var snapshot = choices.ToArray();
        var selected = item.SelectedCopy;
        var binding = item.WinGetBinding;
        var wasSelected = item.IsSelected;
        var wasInstallable = item.CanInstall;
        var client = item.WinGetClientVersion;
        bool Current() => Updates.Contains(item) && ReferenceEquals(choices, item.CopyChoices) &&
            snapshot.SequenceEqual(item.CopyChoices) && item.SelectedCopy == selected && item.WinGetBinding == binding &&
            item.IsSelected == wasSelected && item.CanInstall == wasInstallable && item.WinGetClientVersion == client &&
            CopyRemovalService.IsCandidate(item, target);
        using var cancel = new CancellationTokenSource();
        _inspectionCancellation = cancel;
        IsBusy = true;
        IsProgressIndeterminate = true;
        ShowUpdatesActivity = true;
        OnPropertyChanged(nameof(IsInspectingInstaller));
        StatusText = T("Verifica della disinstallazione", "Checking uninstall options");
        CurrentItemText = T($"Controllo le copie di {target.Name}. Nessuna modifica.",
            $"Checking copies of {target.Name}. No changes will be made.");
        var dispatched = false;
        try
        {
            var check = await RunnerReadOnlyWait.RunAsync(ct => service.PrepareAsync(item, target, ct),
                cancel.Token, TimeSpan.FromMinutes(2), T("verifica delle copie", "copy check"));
            if (!Current() || cancel.IsCancellationRequested) return null;
            if (check.Plan is not { } plan) return new(false, false, check.Reason);
            if (plan.Target != target || !confirm(plan) || cancel.IsCancellationRequested || !Current()) return null;
            _inspectionCancellation = null;
            OnPropertyChanged(nameof(IsInspectingInstaller));
            StatusText = T("Disinstallazione della copia", "Uninstalling copy");
            CurrentItemText = T($"Controlla la finestra del disinstallatore di {target.Name}.",
                $"Check the uninstaller window for {target.Name}.");
            dispatched = true;
            var result = await service.RemoveAsync(item, plan, CancellationToken.None);
            dispatched = result.Started;
            return result;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            LogService.Write("Verifica disinstallazione della copia non riuscita.", ex);
            return new(dispatched, false, T("Verifica non completata. Ripeti la scansione.",
                "Verification did not complete. Scan again."));
        }
        finally
        {
            if (dispatched && Updates.Contains(item))
            {
                // Even a cancelled uninstaller may have changed the sibling set.
                // An in-place retry cannot replace a full fresh inventory here.
                item.WinGetClientVersion = "";
                ApplyCopyResolution(item, null);
                item.ResultDetails = T("L’elenco delle copie potrebbe essere cambiato. Avvia una nuova scansione.",
                    "The list of copies may have changed. Start a new scan.");
            }
            _inspectionCancellation = null;
            StatusText = previousStatus;
            CurrentItemText = previousText;
            ShowUpdatesActivity = previousActivity;
            OnPropertyChanged(nameof(IsInspectingInstaller));
            IsProgressIndeterminate = false;
            IsBusy = false;
        }
    }
}
