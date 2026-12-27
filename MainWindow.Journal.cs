using System.Windows;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class MainWindow
{
    private void SnoozeUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || sender is not FrameworkElement { Tag: UpdateItem item } || !item.IsDeferrable) return;
        var offer = ScanOffer.From(item);
        var description = $"{offer.Name}  ·  {offer.Installed} → {offer.Available}  ·  {offer.Source}" +
            Environment.NewLine + Environment.NewLine + Text(
                "Questa versione resterà in Rimandati per 7 giorni. Le versioni successive compariranno subito alla scansione.",
                "This version will be deferred for 7 days. Later versions will appear on the next scan.");
        if (!DecisionDialog.Ask(this, Text("Rimandare questa versione?", "Defer this version?"), description,
                Text("Rimanda 7 giorni", "Defer for 7 days"))) return;
        try
        {
            if (!_viewModel.DeferVersion(item, offer))
                DecisionDialog.Inform(this, offer.Name, Text("La selezione è cambiata. Riprova.", "The selection has changed. Try again."));
        }
        catch (Exception ex) when (IsJournalError(ex)) { JournalError(ex); }
    }

    private void OpenSnoozed_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var title = Text("Aggiornamenti rimandati", "Deferred updates");
        try
        {
            var deferred = JsonStorage.DeferredVersions(DateTime.UtcNow).OrderBy(x => x.UntilUtc).ToArray();
            if (deferred.Length == 0)
            {
                DecisionDialog.Inform(this, title, Text("Nessuna versione rimandata.", "No deferred versions."));
                return;
            }
            var choice = DecisionDialog.Choose(this, title,
                Text("Seleziona una versione per mostrarla di nuovo.", "Select a version to show it again."),
                Text("Mostra di nuovo", "Show again"), deferred.Select(x =>
                    $"{x.Offer.Name} · {x.Offer.Available} · {x.Offer.Source} · " +
                    Text("fino al ", "until ") + x.UntilUtc.ToLocalTime().ToString("g", LocalizationService.Culture)).ToArray());
            if (choice >= 0 && !_viewModel.IsBusy && !_viewModel.RestoreVersion(deferred[choice].Offer))
                DecisionDialog.Inform(this, title, Text("Preferenza rimossa. Ripeti la scansione per verificare la versione.",
                    "Preference removed. Scan again to check the version."));
        }
        catch (Exception ex) when (IsJournalError(ex)) { JournalError(ex); }
    }

    private void OpenChanges_Click(object sender, RoutedEventArgs e)
    {
        var title = Text("Cosa è cambiato", "What changed");
        try
        {
            var changes = JsonStorage.LastChanges();
            if (changes is not { PreviousUtc: DateTime previous, Added: not null, Gone: not null })
            {
                DecisionDialog.Inform(this, title, Text("Completa due scansioni senza avvisi per confrontare i risultati.",
                    "Complete two scans without warnings to compare results."));
                return;
            }
            string Date(DateTime utc) => utc.ToLocalTime().ToString("g", LocalizationService.Culture);
            string Section(string heading, ScanOffer[] offers) => heading + " (" + offers.Length + ")" +
                string.Concat(offers.Where(x => x is { Valid: true }).Select(x =>
                    Environment.NewLine + $"• {x.Name} · {x.Installed} → {x.Available} · {x.Source}" +
                    (x.Revision is int revision ? $" · rev. {revision}" : "")));
            var gap = Environment.NewLine + Environment.NewLine;
            var text = Text("Ultime due scansioni complete", "Last two complete scans") + Environment.NewLine +
                Date(previous) + " → " + Date(changes.CheckedUtc) + gap +
                Section(Text("Nuove offerte", "New offers"), changes.Added) + gap +
                Section(Text("Offerte non più rilevate", "Offers no longer detected"), changes.Gone) + gap +
                Text("Le versioni rimandate sono incluse. Un’offerta scomparsa non conferma l’installazione.",
                    "Deferred versions are included. A missing offer does not prove installation.");
            if (_viewModel.HasFailedSources) text += gap + Text("Ultima verifica incompleta. ", "Last check incomplete. ") +
                _viewModel.ScanSourcesSummary;
            DecisionDialog.Inform(this, title, text);
        }
        catch (Exception ex) when (IsJournalError(ex)) { JournalError(ex); }
    }

    private static bool IsJournalError(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or System.Text.Json.JsonException or InvalidDataException;

    private void JournalError(Exception error)
    {
        LogService.Write("Dati locali degli aggiornamenti non disponibili.", error);
        DecisionDialog.Inform(this, "Update Center", Text("Impossibile leggere o salvare i dati locali. Riprova.",
            "Could not read or save local data. Try again."));
    }
}
