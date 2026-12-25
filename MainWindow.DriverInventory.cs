using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter;

public partial class MainWindow
{
    private FrameworkElement? _driverFocusAnchor;
    private CancellationTokenSource? _driverPageRequest;
    internal Action<string>? DriverPageOpener { get; set; }
    internal Func<VendorApplication,bool>? VendorAppTestOpen { get; set; }
    internal Func<string,CancellationToken,Task<bool>>? DriverPageTestCheck { get; set; }
    internal Task DriverPagePending { get; private set; } = Task.CompletedTask;

    private void RefreshDriverLabels()
    {
        static string T(string it, string en) => LocalizationService.Text(it, en);
        // Keep filter keys stable across live language changes.
        HardwarePage.Tag = new Dictionary<string, string>
        {
            ["Title"] = T("Driver e chipset", "Drivers and chipset"),
            ["Advanced"] = T("Avanzate", "Advanced"),
            ["Scan"] = T("Scansiona", "Scan"),
            ["Cancel"] = T("Annulla scansione", "Cancel scan"),
            ["Updates"] = T("Aggiornamenti", "Updates"),
            ["Review"] = T("Da verificare", "Needs review"),
            ["Problems"] = T("Problemi PnP", "PnP problems"),
            ["Search"] = T("Cerca nei dispositivi", "Search devices"),
            ["Category"] = T("Categoria", "Category"),
            ["Categories"] = T("Tutte le categorie", "All categories"),
            ["Chipset"] = T("CPU e chipset", "CPU and chipset"),
            ["Graphics"] = T("Grafica", "Graphics"),
            ["Network"] = T("Rete", "Network"),
            ["Storage"] = T("Archiviazione", "Storage"),
            ["Other"] = T("Altro", "Other"),
            ["Status"] = T("Stato", "Status"),
            ["Statuses"] = T("Tutti gli stati", "All statuses"),
            ["WithUpdate"] = T("Con aggiornamenti", "With updates"),
            ["NoOffer"] = T("Nessun aggiornamento", "No update found"),
            ["Incomplete"] = T("Ricerca incompleta", "Incomplete search"),
            ["Candidate"] = T("Da confermare", "Version to confirm"),
            ["Ambiguous"] = T("Casi dubbi", "Ambiguous matches"),
            ["Managed"] = T("Gestito dal produttore", "Manufacturer managed"),
            ["Unchecked"] = T("Non verificato", "Not checked"),
            ["Aligned"] = T("Allineato alla fonte", "Matches source"),
            ["ProblemFilter"] = T("Problemi PnP", "PnP problems"),
            ["NoMatch"] = T("Nessun dispositivo corrisponde ai filtri.", "No devices match these filters."),
            ["Empty"] = T("Nessun dispositivo rilevato. Avvia una scansione.", "No devices detected. Run a scan."),
            ["Visible"] = T("Dispositivi", "Devices"),
            ["KeyboardHint"] = T("Premi Invio per i dettagli", "Press Enter for details"),
            ["OpenUpdate"] = T("Vedi in Aggiornamenti", "View in Updates"),
            ["Instance"] = T("Identificativi del dispositivo", "Device identifiers"),
            ["Guides"] = T("Strumenti dei produttori", "Manufacturer tools"),
            ["GuideHint"] = T("Queste risorse aiutano nella verifica manuale. La presenza di un link non indica un aggiornamento disponibile.",
                "These resources help with manual checks. A link does not indicate that an update is available.")
        };
        HardwarePage.Resources["DriverPnpText"] = T("Problema PnP", "PnP problem");
        HardwarePage.Resources["DriverDetailsText"] = T("Dettagli", "Details");
        var columns = DriverInventoryGrid.Columns;
        columns[0].Header = T("Dispositivo", "Device");
        DriverInstalledColumn.Header = T("Installata", "Installed");
        DriverAvailableColumn.Header = T("Disponibile", "Available");
        columns[3].Header = T("Stato", "Status");
        DriverSourceColumn.Header = T("Fonte", "Source");
        if (DriverDetailsPane.Visibility == Visibility.Visible && DriverEvidenceCard.DataContext is DriverInventoryItem row)
        {
            DriverDetailsTitle.Text = row.DisplayName;
            SetDriverEvidence(row);
        }
    }

    private static Visibility DriverVisible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void RefreshDriverColumns()
    {
        // Use the effective viewport, not screen pixels or a fixed navigation width.
        var width = DriverInventoryGrid.ActualWidth;
        if (width <= 0) return;
        DriverSourceColumn.Visibility = DriverVisible(width >= 846);
        DriverInstalledColumn.Visibility = DriverVisible(width >= 600);
        DriverAvailableColumn.Visibility = DriverVisible(width >= 718);
        DriverMachineName.Visibility = DriverVisible(width >= 685);
        DriverMachineName.MaxWidth = Math.Min(260, width * .23);
        DriverFilterColumn.Width = new GridLength(width < 690 ? 158 : 184);
        DriverStatusFilterColumn.Width = new GridLength(width < 690 ? 174 : 220);
        DriverCoverage.Visibility = DriverVisible(width >= 805);
        DriverFooterHint.Visibility = DriverVisible(width >= 805);
        DriverFooterCoverage.Visibility = DriverVisible(width < 805);
    }

    private async void DriverScan_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || _driverRepairInProgress) return;
        await _viewModel.ScanAsync();
        if (IsVisible) ShowUpdatesNotification();
    }

    private void DriverInventoryGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None ||
            DriverInventoryGrid.SelectedItem is not DriverInventoryItem row) return;
        e.Handled = true;
        OpenDriverDetails(row);
    }

    private void DriverDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DriverInventoryItem row }) OpenDriverDetails(row);
    }

    private void DriverAdvanced_Click(object sender, RoutedEventArgs e) => OpenDriverDetails(null);

    private void OpenDriverDetails(DriverInventoryItem? row)
    {
        if (DriverDetailsPane.Visibility == Visibility.Visible) return;
        if (row != null && !DriverInventoryGrid.Items.Contains(row)) return;
        _driverFocusAnchor = Keyboard.FocusedElement as FrameworkElement;
        DriverAdvancedContent.Visibility = DriverVisible(row == null);
        DriverDetailContent.Visibility = DriverVisible(row != null);
        DriverDetailsTitle.Text = row?.DisplayName ?? LocalizationService.Text("Opzioni avanzate", "Advanced options");
        if (row != null)
        {
            DriverInventoryGrid.SelectedItem = row;
            DriverEvidenceCard.DataContext = row;
            SetDriverEvidence(row);
            DriverIdsSection.IsExpanded = false;
            var problem = row.IsProblem && !string.IsNullOrWhiteSpace(row.DeviceId)
                ? _viewModel.DriverProblems.FirstOrDefault(p => string.Equals(p.DeviceId, row.DeviceId, StringComparison.OrdinalIgnoreCase))
                : null;
            DriverDiagnosis.DataContext = problem;
            DriverDiagnosis.Visibility = DriverVisible(problem != null);
            DriverOpenUpdate.Visibility = DriverVisible(row.CanOpenUpdate && row.MatchedOffer != null &&
                _viewModel.Updates.Contains(row.MatchedOffer));
            // Parent containers gate presentation; the existing controls retain their own additional checks.
            DriverNvidiaProfile.Visibility = DriverVisible(row.ProfileKey == "nvidia");
            DriverRadeonProfile.Visibility = DriverVisible(row.ProfileKey == "radeon");
            DriverChipsetProfile.Visibility = DriverVisible(row.ProfileKey == "chipset");
            if (row.ProfileKey=="chipset") AmdChipset.Refresh();
            var board = row.ProfileKey is "hdxmsi" or "mtkwl6ex" or "bth";
            DriverBoardProfile.Visibility = DriverVisible(board);
            if (board) BoardDevices.Details.IsExpanded = true;
        }
        DriversContent.IsEnabled = false;
        DriverDetailsPane.Visibility = Visibility.Visible;
        DriverDetailsScroll.ScrollToTop();
        DriverDetailsClose.Focus();
    }

    private void SetDriverEvidence(DriverInventoryItem row)
    {
        static string T(string it, string en) => LocalizationService.Text(it, en);
        static string Value(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s;
        ResetDriverSupport();
        var pages = DriverSupportPolicy.ForRow(row);
        DriverRowGuides.ItemsSource = pages;
        DriverSupportHint.Text = pages.FirstOrDefault()?.Description ??
            (row.Assessment is DriverAssessment.Candidate or DriverAssessment.Review or DriverAssessment.Managed or DriverAssessment.Incomplete
                ? T("Nessuna pagina ufficiale verificata per questo dispositivo.", "No verified official page for this device.")
                : "");
        DriverSupportHint.Visibility = DriverVisible(DriverSupportHint.Text.Length != 0);

        var installed = row.IsUnbound ? T("Nessun driver associato", "No bound driver") : Value(row.InstalledVersion);
        var available = Value(row.AvailableVersion);
        var label = row.CanOpenUpdate ? T("Disponibile", "Available") : T("Versione segnalata", "Reported version");
        DriverEvidenceVersions.Text = $"{T("Installata", "Installed")}  ·  {installed}" +
            (available == "—" ? "" : $"     {label}  ·  {available}");
        var check = row.CheckedAt?.ToLocalTime().ToString("g") ?? T("Non eseguito", "Not run");
        DriverEvidenceSource.Text = string.Join(Environment.NewLine,
            $"{T("Fonte", "Source")}  ·  {Value(row.AvailableSource)}",
            $"{T("Controllo", "Checked")}  ·  {check}",
            $"{T("Attendibilità", "Confidence")}  ·  {Value(row.SourceConfidence)}");
        if (row.Assessment is DriverAssessment.Incomplete or DriverAssessment.Unchecked || row.CheckedAt == null)
            DriverEvidenceSource.Text += Environment.NewLine + T("Esegui una nuova scansione per completare la ricerca.",
                "Run another scan to complete the search.");
        else if (row.Assessment is DriverAssessment.Candidate or DriverAssessment.Review)
            DriverEvidenceSource.Text += Environment.NewLine + T("I dati risalgono all’ultimo controllo. Ripeti la scansione per aggiornarli.",
                "These results reflect the last check. Scan again to refresh them.");
        var signature = row.IsUnbound ? "—" : row.IsSigned
            ? T("Firmato secondo Windows", "Signed according to Windows") : T("Firma non confermata", "Signature not confirmed");
        DriverEvidenceMetadata.Text = string.Join(Environment.NewLine,
            $"{T("Fornitore driver", "Driver provider")}  ·  {Value(row.Provider)}",
            $"{T("Classe", "Class")}  ·  {Value(row.DeviceClass)}",
            $"INF  ·  {Value(row.InfName)}     {T("Data driver", "Driver date")}  ·  {row.DriverDateLabel}",
            $"{T("Firma installata", "Installed signature")}  ·  {signature}",
            $"{T("Installazione", "Installation")}  ·  {(row.CanOpenUpdate ? T("Vedi Aggiornamenti", "See Updates") : T("Non disponibile da questa verifica", "Unavailable from this check"))}");
        DriverInstanceMetadata.Text = string.Join(Environment.NewLine,
            $"{T("Istanza", "Instance")}  ·  {Value(row.DeviceId)}",
            $"Hardware ID  ·  {Value(string.Join(Environment.NewLine, row.HardwareIds))}",
            $"{T("ID compatibili", "Compatible IDs")}  ·  {Value(string.Join(Environment.NewLine, row.CompatibleIds))}");
    }

    private void ShowDriverPageStatus(string text)
    {
        DriverManualAddress.Text = "";
        DriverManualAddress.Visibility = Visibility.Collapsed;
        DriverSupportError.Text = text;
        DriverSupportError.Visibility = DriverVisible(text.Length != 0);
    }

    private void ResetDriverSupport()
    {
        var previous = _driverPageRequest;
        _driverPageRequest = null;
        previous?.Cancel();
        DriverRowGuides.ItemsSource = null;
        DriverRowGuides.IsEnabled = true;
        DriverSupportHint.Text = "";
        ShowDriverPageStatus("");
    }

    private bool CurrentDriverPage(Button button, DriverInventoryItem row, string url)
    {
        // A rescan or a language change may replace the item while the page is being checked.
        if (_viewModel.IsBusy || DriverDetailsPane.Visibility != Visibility.Visible ||
            DriverDetailContent.Visibility != Visibility.Visible || !ReferenceEquals(DriverEvidenceCard.DataContext, row) ||
            !ReferenceEquals(DriverInventoryGrid.SelectedItem, row) || !DriverInventoryGrid.Items.Contains(row) ||
            button.DataContext is not VendorSupportItem { ApplicationPath.Length: 0 } shown ||
            !Equals(button.Tag, url) || shown.Url != url || !Equals(button.Content, shown.ActionLabel) ||
            ItemsControl.ContainerFromElement(DriverRowGuides, button) is not { } container) return false;
        var index = DriverRowGuides.ItemContainerGenerator.IndexFromContainer(container);
        if (index < 0 || !ReferenceEquals(DriverRowGuides.Items[index], shown)) return false;
        var approved = DriverSupportPolicy.ForRow(row).ElementAtOrDefault(index);
        return approved!=null && approved.Url==url && approved.ActionLabel==shown.ActionLabel &&
            approved.Tool==shown.Tool && approved.LocalApplication==shown.LocalApplication;
    }

    private bool HandleApplication(VendorSupportItem item)
    {
        if (item.LocalApplication is not { } app) return false;
        if (DriverSupportPolicy.ApplicationFor(item.Url)!=app || item.ApplicationPath.Length!=0) return true;
        bool opened;
        try { opened=VendorAppTestOpen?.Invoke(app) ?? VendorApplications.TryOpen(app); }
        catch (Exception) { opened=false; }
        if (opened) return true;

        // The failed app becomes a website action for this scan. Opening the
        // browser always requires another, explicit click on the updated label.
        item.Applications?.Remove(app);
        foreach (var guide in _viewModel.VendorTools.Where(x=>x.Tool==app)) guide.NotifyLanguageChanged();
        item.NotifyLanguageChanged();
        if (DriverEvidenceCard.DataContext is DriverInventoryItem)
        {
            DriverSupportHint.Text=item.Description;
            ShowDriverPageStatus(LocalizationService.Text(
                "Impossibile aprire l’app. Puoi usare la pagina ufficiale.",
                "Could not open the app. You can use the official website."));
        }
        return true;
    }

    private void AdvancedApplicationClick(Button button,VendorSupportItem item,string target)
    {
        bool Current() => !_viewModel.IsBusy && DriverDetailsPane.Visibility==Visibility.Visible &&
            DriverAdvancedContent.Visibility==Visibility.Visible && DriverDetailContent.Visibility==Visibility.Collapsed &&
            ReferenceEquals(button.DataContext,item) && Equals(button.Tag,target) && Equals(button.Content,item.ActionLabel) &&
            target==item.Url && item.ApplicationPath.Length==0 && DriverSupportPolicy.ApplicationFor(target)==item.Tool &&
            _viewModel.VendorTools.Contains(item) &&
            ItemsControl.ContainerFromElement(DriverAdvancedGuides,button) is { } container &&
            ReferenceEquals(DriverAdvancedGuides.ItemContainerGenerator.ItemFromContainer(container),item);
        if (!button.IsEnabled || _supportPageBusy || !Current() || HandleApplication(item)) return;
        if (DriverPageOpener is { } testOpen) testOpen(target);
        else DriverPagePending=OpenApprovedPageAsync(target,Current);
    }

    private void DriverSupport_Click(object sender, RoutedEventArgs e)
    {
        if (_driverPageRequest != null || sender is not Button { IsEnabled: true, Tag: string url } button ||
            DriverEvidenceCard.DataContext is not DriverInventoryItem row || !CurrentDriverPage(button, row, url)) return;
        if (HandleApplication((VendorSupportItem)button.DataContext)) return;
        _driverPageRequest = new CancellationTokenSource();
        DriverPagePending = OpenDriverPageAsync(button, row, url, _driverPageRequest);
    }

    private async Task OpenDriverPageAsync(Button button, DriverInventoryItem row, string url, CancellationTokenSource request)
    {
        var open = DriverPageOpener;
        var failed = LocalizationService.Text("Pagina non aperta. Verifica la connessione e riprova.",
            "Page not opened. Check your connection and try again.");
        try
        {
            ShowDriverPageStatus("");
            var testCheck = open == null ? null : DriverPageTestCheck;
            if (open == null || testCheck != null)
            {
                if (open == null && !IsVisible) return;
                DriverRowGuides.IsEnabled = false;
                ShowDriverPageStatus(LocalizationService.Text("Verifica della pagina ufficiale…", "Checking the official page…"));
                bool safe = await (testCheck?.Invoke(url, request.Token) ?? DriverSupportPolicy.CheckPageAsync(url, request.Token));
                if (request.IsCancellationRequested || _driverPageRequest != request) return;
                ShowDriverPageStatus("");
                if (open == null && !IsVisible) return;
                if (!safe)
                {
                    ShowDriverPageStatus(failed);
                    if (url == DriverSupportPolicy.MsiBoard && CurrentDriverPage(button,row,url))
                    {
                        ShowDriverPageStatus(LocalizationService.Text(
                            "Il sito MSI non ha confermato la pagina. Puoi copiare l’indirizzo ufficiale per il controllo manuale.",
                            "MSI did not confirm the page. Copy the official address to check it manually."));
                        DriverManualAddress.Text = url;
                        DriverManualAddress.Visibility = Visibility.Visible;
                        DriverManualAddress.SelectAll();
                    }
                    return;
                }
            }
            if (_driverPageRequest != request || !CurrentDriverPage(button, row, url)) return;
            if (open != null) open(url);
            else
            {
                using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
        }
        catch (Exception)
        {
            if (_driverPageRequest == request) ShowDriverPageStatus(failed);
        }
        finally
        {
            if (_driverPageRequest == request)
            {
                _driverPageRequest = null;
                DriverRowGuides.IsEnabled = true;
            }
            request.Dispose();
        }
    }

    private void DriverDetailsPane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CloseDriverDetails(restoreFocus: true);
    }

    private void DriverDetailsClose_Click(object sender, RoutedEventArgs e) => CloseDriverDetails(restoreFocus: true);

    private void DriverDetailsBackdrop_Click(object sender, MouseButtonEventArgs e) => CloseDriverDetails(restoreFocus: true);

    private void CloseDriverDetails(bool restoreFocus = false)
    {
        if (DriverDetailsPane.Visibility != Visibility.Visible) return;
        var anchor = _driverFocusAnchor;
        _driverFocusAnchor = null;
        var item = DriverEvidenceCard.DataContext as DriverInventoryItem;
        DriverDetailsPane.Visibility = Visibility.Collapsed;
        ResetDriverSupport();
        DriversContent.IsEnabled = true;
        DriverEvidenceCard.DataContext = null;
        DriverDiagnosis.DataContext = null;
        if (!restoreFocus) return;
        if (item == null)
        {
            DriverAdvancedButton.Focus();
            return;
        }
        if (!DriverInventoryGrid.Items.Contains(item)) return;
        if (anchor is { IsVisible: true } && ReferenceEquals(anchor.DataContext, item) && anchor.Focus()) return;
        var column = DriverInventoryGrid.CurrentColumn is { Visibility: Visibility.Visible } current
            ? current : DriverInventoryGrid.Columns[0];
        DriverInventoryGrid.CurrentCell = new DataGridCellInfo(item, column);
        if (DriverInventoryGrid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow)
        {
            DriverInventoryGrid.ScrollIntoView(item);
            DriverInventoryGrid.UpdateLayout();
        }
        DependencyObject? cell = column.GetCellContent(item);
        while (cell != null && cell is not DataGridCell) cell = VisualTreeHelper.GetParent(cell);
        if (cell is DataGridCell target) target.Focus();
        else DriverInventoryGrid.Focus();
    }

    private void DriverOpenUpdate_Click(object sender, RoutedEventArgs e)
    {
        // Navigation only. Never check an update or route an install from inventory evidence.
        if (DriverEvidenceCard.DataContext is not DriverInventoryItem { CanOpenUpdate: true, MatchedOffer: { } offer } ||
            !_viewModel.Updates.Any(update => ReferenceEquals(update, offer))) return;
        _viewModel.SearchText = "";
        _viewModel.UpdateTypeFilter = "Tutti";
        var table = UpdatesGrid.Items.Contains(offer) ? UpdatesGrid :
            BlockedUpdatesGrid.Items.Contains(offer) ? BlockedUpdatesGrid : null;
        if (table == null) return;
        ShowPage(UpdatesPage, "Aggiornamenti");
        if (ReferenceEquals(table, BlockedUpdatesGrid)) BlockedUpdatesExpander.IsExpanded = true;
        table.SelectedItem = offer;
        table.ScrollIntoView(offer);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (table.IsVisible && table.ItemContainerGenerator.ContainerFromItem(offer) is DataGridRow target)
                target.BringIntoView();
        }));
    }
}
