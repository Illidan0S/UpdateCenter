using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Models;
using UpdateCenter.Services;
namespace UpdateCenter;
public partial class MainWindow
{
    private int _navigationVersion;
    private bool _preparingSummary;

    private void InitializeUpdateGroups()
    {
        // A null group precedes the standard and individual groups. It never grants selection.
        var groups = new PropertyGroupDescription(nameof(UpdateItem.SelectionGroup));
        groups.SortDescriptions.Add(new SortDescription(nameof(CollectionViewGroup.Name), ListSortDirection.Ascending));
        _viewModel.ManagedUpdatesView.GroupDescriptions.Add(groups);
        if (_viewModel.ManagedUpdatesView is ICollectionViewLiveShaping { CanChangeLiveGrouping: true } live)
        {
            live.LiveGroupingProperties.Add(nameof(UpdateItem.SelectionGroup));
            live.IsLiveGrouping = true;
        }
        UpdatesGrid.SizeChanged += UpdateGridSizeChanged;
        BlockedUpdatesGrid.SizeChanged += UpdateGridSizeChanged;
        ApplyUpdateColumns();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.HasHiddenSelection))
                ArrangeSelectionFooter();
        };
    }

    private void AdvancedUpdates_Click(object sender, RoutedEventArgs e) => ApplyUpdateColumns();

    private void ApplyUpdateColumns()
    {
        CloseUpdateStatus();
        var advanced = AdvancedUpdates.IsChecked == true;
        ArrangeSelectionFooter();
        foreach (var grid in new[] { UpdatesGrid, BlockedUpdatesGrid })
        {
            grid.Tag = advanced;
            foreach (var column in grid.Columns)
            {
                if (column.SortMemberPath is "PriorityLabel" or "AvailableVersion" or "Size")
                    column.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
                if (column.SortMemberPath == "Name")
                {
                    column.MinWidth = advanced ? 190 : 275;
                    column.Width = new DataGridLength(advanced ? 2.2 : 3.8, DataGridLengthUnitType.Star);
                }
                if (column.SortMemberPath == "Status")
                    column.Width = new DataGridLength(1.8, DataGridLengthUnitType.Star);
            }
            FitCompactColumns(grid);
        }
    }

    private void UpdateGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitCompactColumns((DataGrid)sender);
    }

    private void FitCompactColumns(DataGrid grid)
    {
        // With grouped data already loaded before navigation, WPF may leave both
        // star columns at their minimum until the next resize. Split the real
        // viewport once it is available, reserving room for status and its link.
        if (AdvancedUpdates.IsChecked == true || grid.ActualWidth <= 0 || grid.Columns.Count < 2) return;
        // Reserve the grouped row inset and whole-pixel rounding at 125% DPI.
        var available = Math.Floor(grid.ActualWidth - grid.Columns[0].MinWidth - 10);
        var status = Math.Clamp(Math.Round(available * .32), 235, 330);
        grid.Columns[1].Width = new DataGridLength(Math.Max(grid.Columns[1].MinWidth, available - status));
        grid.Columns[^1].Width = new DataGridLength(status);
    }

    private void ArrangeSelectionFooter()
    {
        bool stacked = ActualWidth < 1200 || _viewModel.HasHiddenSelection;
        var dock = AdvancedUpdates.IsChecked == true || ActualWidth < 1110 ? Dock.Bottom : Dock.Right;
        if (!Equals(Resources["UpdateActionsDock"], dock)) Resources["UpdateActionsDock"] = dock;
        UpdatesHeaderTitle.Visibility = ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
        UpdatesFooterSecondRow.Height = stacked ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(UpdatesFooterRight, stacked ? 1 : 0);
        Grid.SetColumn(UpdatesFooterRight, stacked ? 0 : 2);
        Grid.SetColumnSpan(UpdatesFooterRight, stacked ? 3 : 1);
        UpdatesFooterRight.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        VisibleUpdatesText.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowHidden_Click(object sender, RoutedEventArgs e)
    {
        var item = _viewModel.RevealSelection();
        if (item == null || !UpdatesGrid.Items.Contains(item)) return;
        UpdatesGrid.SelectedItem = item;
        UpdatesGrid.ScrollIntoView(item, UpdatesGrid.Columns[0]);
        UpdatesGrid.Focus();
    }

    private async void ReleaseNotes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UpdateItem item } anchor) await UpdateReleaseNotes.OpenAsync(item, anchor);
    }
    private void UpdateSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { IsLoaded: true } box) UiMotion.Reveal(box);
    }

    private async void RecheckWinGet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, DataContext: UpdateItem { CanRecheckWinGet: true } item } ||
            !_viewModel.CanScan || _driverRepairInProgress || _preparingSummary || !_viewModel.Updates.Contains(item)) return;
        await _viewModel.RecheckWinGetAsync(item);
    }

    private async void ChooseCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: UpdateItem item } ||
            _viewModel.IsBusy || _driverRepairInProgress || _preparingSummary ||
            !_viewModel.Updates.Contains(item) || !item.HasCopyChoices) return;
        var choices = item.CopyChoices;
        var dialog = new WinGetCopyWindow(item) { Owner = this };
        if (dialog.ShowDialog() != true || !IsVisible || _driverRepairInProgress || _preparingSummary ||
            _viewModel.IsBusy || !_viewModel.Updates.Contains(item) || !ReferenceEquals(choices, item.CopyChoices)) return;
        if (dialog.ConfirmedCopy is { } choice)
        {
            await _viewModel.SelectCopyAsync(item, choice);
            return;
        }
        if (dialog.RemovalToCheck is not { } target) return;
        bool Confirm(CopyRemovalPlan plan)
        {
            if (!IsVisible || _driverRepairInProgress || _preparingSummary) return false;
            var prompt = CopyRemovalDialog(plan);
            prompt.Owner = this;
            return prompt.ShowDialog() == true && IsVisible && !_driverRepairInProgress && !_preparingSummary;
        }
        var result = await _viewModel.CheckAndRemoveCopyAsync(item, target, new CopyRemovalService(), Confirm);
        if (result is null || !IsVisible) return;
        var title = result.Verified ? LocalizationService.Text("Disinstallazione verificata", "Uninstall verified")
            : result.Started ? LocalizationService.Text("Esito da verificare", "Result not verified")
            : LocalizationService.Text("Disinstallazione non avviata", "Uninstall not started");
        if (result.Started)
        {
            if (DecisionDialog.Ask(this, title, result.Message, LocalizationService.Text("Nuova scansione", "Scan again")) &&
                IsVisible && _viewModel.CanScan && !_driverRepairInProgress && !_preparingSummary)
                await _viewModel.ScanAsync();
        }
        else
        {
            DecisionDialog.Inform(this, title, $"{target.Name} · {target.InstalledVersion}\n{target.LocalId}\n\n{result.Message}");
        }
    }

    internal static DecisionDialog CopyRemovalDialog(CopyRemovalPlan plan)
    {
        var c = plan.Target;
        var scope = c.Scope == "machine" ? LocalizationService.Text("Tutti gli utenti", "All users")
            : LocalizationService.Text("Utente corrente", "Current user");
        var others = string.Join("\n", plan.Keep.Select(copy =>
            $"• {copy.Choice.Name} · {copy.Choice.InstalledVersion}\n  {copy.Directory}"));
        var difference = plan.Keep.Any(copy => copy.Signer != plan.Signer) ? LocalizationService.Text(
            "\nLe copie hanno firmatari diversi. Controlla l’editore prima di procedere.",
            "\nThe copies have different signers. Check the publisher before proceeding.") : "";
        var lastEligible = c.Eligible && !plan.Keep.Any(copy => copy.Choice.Eligible) ? LocalizationService.Text(
            "\nStai rimuovendo l’unica copia che risulta aggiornabile dall’app.",
            "\nYou are removing the only copy currently eligible for an in-app update.") : "";
        return new DecisionDialog(LocalizationService.Text("Disinstallare questa copia?", "Uninstall this copy?"),
            $"{c.Name} · {c.InstalledVersion} · {scope} · {c.Architecture}\n{plan.Directory}\n{c.LocalId}\n{lastEligible}\n" +
            LocalizationService.Text("Da conservare\n", "To keep\n") + others + difference + "\n\n" +
            LocalizationService.Text($"Editore · {plan.Publisher}\nFirma · {plan.Signer}\n", $"Publisher · {plan.Publisher}\nSigner · {plan.Signer}\n") +
            $"{plan.Executable}\n\n" + LocalizationService.Text(
                "Salva il lavoro e chiudi il programma. Si aprirà il disinstallatore di questa copia. Windows potrebbe chiedere l’autorizzazione. " +
                "Potresti perdere dati e impostazioni condivise con altre copie. Non è previsto il ripristino automatico. " +
                "Verifica la cartella anche nella finestra del disinstallatore. Dopo l’operazione ripeti la scansione.",
                "Save your work and close the app. This opens the uninstaller for this copy. Windows may ask for permission. " +
                "You could lose data or settings shared with other copies. There is no automatic rollback. " +
                "Check the folder in the uninstaller as well. Scan again afterwards."),
            LocalizationService.Text("Disinstalla questa copia", "Uninstall this copy"));
    }

    internal static DecisionDialog InstallerInspectionDialog(UpdateItem item) => item.InspectBurnChain ? new(
        LocalizationService.Text("Verificare entrambi i pacchetti?", "Check both packages?"),
        $"{item.Id} · {item.InstalledVersion} → {item.AvailableVersion}\n\n" + LocalizationService.Text(
            "Verificheremo i due pacchetti senza eseguirli. Download massimo di 32 MiB ciascuno, 64 MiB in totale.\n\n" +
            "L’app è registrata nel tuo account e ha componenti per tutti gli utenti. L’aggiornamento richiede una conferma separata. " +
            "WinGet può ripetere il download.\n\n" +
            "Salva il lavoro e chiudi le app collegate. L’installer può chiedere UAC o un riavvio, modificare il PATH, compilare librerie e " +
            "rimuovere componenti. In caso di errore potrebbe servire reinstallare l’app.",
            "We’ll download both signed packages to check them without running them. Up to 32 MiB each, 64 MiB in total.\n\n" +
            "The app is registered to your account and its components are installed for all users. " +
            "Updating requires separate confirmation. WinGet may download the package again.\n\n" +
            "Before updating, save your work and close related apps. Installation may require UAC approval or a restart, " +
            "change PATH, compile libraries and remove previous components. If the update fails, you may need to reinstall the app."),
        LocalizationService.Text("Scarica e verifica", "Download and check")) : new(
        LocalizationService.Text("Verificare il pacchetto MSI?", "Check the MSI package?"),
        $"{item.Id} · {item.AvailableVersion}\n\n" + LocalizationService.Text(
            "Scaricheremo fino a 384 MiB solo per verificare il pacchetto. Nessun programma verrà installato. " +
            "L’installazione richiederà una conferma separata e WinGet potrebbe scaricare di nuovo il file.",
            "Up to 384 MiB will be downloaded for verification only. Nothing will be installed. " +
            "Installation requires separate confirmation and WinGet may download the file again."),
        LocalizationService.Text("Scarica e verifica", "Download and check"));

    private async void InspectInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: UpdateItem { CanInspectInstaller: true } item } ||
            _viewModel.IsBusy || _driverRepairInProgress || _preparingSummary || !_viewModel.Updates.Contains(item)) return;
        if (!_viewModel.Settings.SilentSoftwareInstall)
        {
            var title = item.InspectBurnChain ? LocalizationService.Text("Verifica pacchetti", "Check packages")
                : LocalizationService.Text("Verifica MSI", "Check MSI");
            DecisionDialog.Inform(this, title, LocalizationService.Text(
                "Per questa verifica, attiva l’installazione silenziosa dei programmi nelle impostazioni e ripeti la scansione.",
                "To run this check, enable silent software installation in Settings and scan again."));
            return;
        }
        var digest = item.CompanionManifestDigest;
        var burn = item.InspectBurnChain;
        var dialog = InstallerInspectionDialog(item);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || !IsVisible || _driverRepairInProgress || _preparingSummary ||
            item.InspectBurnChain != burn) return;
        await _viewModel.InspectInstallerAsync(item, digest,
            static (row, token, silent) => new WinGetService().InspectCompanionAsync(row, token, silent));
    }
}
