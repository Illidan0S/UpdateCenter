using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    private bool _changingVisibleStandard;
    private bool _selectionEnglish = LocalizationService.IsEnglish;

    // All selection actions refer to the current view, never to the realized DataGrid rows.
    // This includes virtualized rows, but excludes every filtered, blocked or individual choice.
    internal void SetVisibleStandardSelected(bool selected)
    {
        if (_changingVisibleStandard || IsBusy && !IsScanRunning) return;
        var visible = ManagedUpdatesView.Cast<UpdateItem>()
            .Where(item => item.CanInstall && !item.NeedsIndividualSelection).ToArray();
        if (visible.Length == 0) return;
        if (_initialSelectionPending) _scanSelectionOverridden = true;
        _changingVisibleStandard = true;
        try
        {
            foreach (var item in visible)
                if (item.CanInstall && !item.NeedsIndividualSelection)
                    item.IsSelected = selected;
        }
        finally
        {
            _changingVisibleStandard = false;
            NotifyCounts();
        }
    }

    public int HiddenSelectionCount => Updates.Count(item => item.CanInstall && item.IsSelected && !FilterUpdate(item));
    public bool HasHiddenSelection => HiddenSelectionCount != 0;
    public string SelectionSummary => HiddenSelectionCount is > 0 and var hidden
        ? T($"{SelectedCount} selezionati · {hidden} fuori filtro", $"{SelectedCount} selected · {hidden} hidden by filters")
        : SelectedCountLabel;

    private int PendingCopyCount => Updates.Count(item => item.NeedsCopyChoice);
    public string CompactAvailability
    {
        get
        {
            var count = AvailableCount;
            var eligible = Updates.Count(item => item.CanInstall);
            var excluded = count - eligible;
            if (PendingCopyCount is > 0 and var copies)
                return T($"Rilevati {count} · Installabili {eligible} · Scelta copia {copies} · Solo verifica {excluded - copies}",
                    $"Detected {count} · Installable {eligible} · Choose copy {copies} · Review only {excluded - copies}");
            if (excluded == 0)
                return count == 1 ? T("1 aggiornamento disponibile", "1 update available") :
                    T($"{count} aggiornamenti disponibili", $"{count} updates available");
            var detected = count == 1 ? "1 rilevato" : $"{count} rilevati";
            var installable = eligible == 1 ? "1 installabile" : $"{eligible} installabili";
            var unavailable = excluded == 1 ? "1 escluso" : $"{excluded} esclusi";
            return T($"{detected} · {installable} · {unavailable}",
                $"{count} detected · {eligible} installable · {excluded} excluded");
        }
    }

    public bool CanSelectVisibleStandard => ManagedUpdatesView.Cast<UpdateItem>().Any(item =>
        item.CanInstall && !item.NeedsIndividualSelection && !item.IsSelected);
    public bool CanDeselectVisibleStandard => ManagedUpdatesView.Cast<UpdateItem>().Any(item =>
        item.CanInstall && !item.NeedsIndividualSelection && item.IsSelected);

    internal UpdateItem? RevealSelection()
    {
        var firstHidden = Updates.FirstOrDefault(item => item.IsSelected && item.CanInstall && !FilterUpdate(item));
        SearchText = "";
        UpdateTypeFilter = "Tutti";
        return firstHidden;
    }

    private void NotifyVisibleSelection()
    {
        if (_selectionEnglish != LocalizationService.IsEnglish)
        {
            _selectionEnglish = LocalizationService.IsEnglish;
            UiLabels = CreateUiLabels();
            OnPropertyChanged(nameof(UiLabels));
        }
        OnPropertyChanged(nameof(CompactAvailability));
        OnPropertyChanged(nameof(HiddenSelectionCount));
        OnPropertyChanged(nameof(HasHiddenSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanSelectVisibleStandard));
        OnPropertyChanged(nameof(CanDeselectVisibleStandard));
    }

    // Bind static actions as well as row templates, so changing language does not
    // replace a dynamic resource with the string captured during the first layout.
    public IReadOnlyDictionary<string, string> UiLabels { get; private set; } = CreateUiLabels();

    private static IReadOnlyDictionary<string, string> CreateUiLabels() => new Dictionary<string, string>
    {
        ["Select"] = T("Seleziona standard", "Select standard"),
        ["Deselect"] = T("Deseleziona standard", "Deselect standard"),
        ["Scope"] = T("A fine scansione sono preselezionati gli aggiornamenti ordinari. Questo comando riguarda solo quelli visibili. Le voci con conferma separata si scelgono una alla volta.",
            "After scanning, routine updates are preselected. This command applies only to visible items. Choose items requiring separate confirmation individually."),
        ["ClearScope"] = T("Deseleziona solo gli aggiornamenti standard visibili.", "Deselect only visible standard updates."),
        ["Show"] = T("Mostra", "Show"),
        ["ShowHelp"] = T("Rimuovi i filtri per vedere la selezione completa", "Clear filters to see the entire selection"),
        ["Review"] = T("Rivedi selezione", "Review selection"),
        ["Preparing"] = T("Preparazione…", "Preparing…"),
        ["Advanced"] = T("Vista avanzata", "Advanced view"),
        ["AdvancedHelp"] = T("Mostra priorità, versioni e dimensioni in colonne separate", "Show priority, versions and sizes in separate columns"),
        ["Tools"] = T("Strumenti", "Tools"),
        ["Changes"] = T("Cosa è cambiato", "What changed"),
        ["Snoozed"] = T("Rimandati", "Deferred"),
        ["RetrySources"] = T("Riprova controlli falliti", "Retry failed checks"),
        ["Details"] = T("Dettagli scansione", "Scan details"),
        ["LastFull"] = T("Ultima scansione completa", "Last full scan"),
        ["LastDriver"] = T("Ultimo controllo driver", "Last driver check"),
        ["LastAttempt"] = T("Ultimo tentativo", "Last attempt"),
        ["StopScan"] = T("Annulla scansione", "Cancel scan"),
        ["Ready"] = T("Controlla gli aggiornamenti", "Check for updates"),
        ["Overview"] = T("Programmi, driver e runtime. Scegli tu cosa installare.", "Apps, drivers and runtimes. You choose what to install."),
    };
}
