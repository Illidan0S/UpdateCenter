using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

namespace UpdateCenter;

public partial class UpdateConfirmationWindow : Window
{
    private readonly bool _preflightCanContinue;
    private readonly bool _preliminary;
    private readonly bool _requiresRiskConfirmation;
    public bool ExcludeRiskyItems { get; private set; }

    private bool _decisionMade;
    private readonly bool _authoritative;
    private readonly PreflightResult? _localChecks;
    private readonly bool _removal;
    private readonly int _rowCount;
    private bool _compact;

    internal UpdateConfirmationWindow(IReadOnlyList<RunnerPlanSnapshot> plans, PreflightResult preflight,
        IReadOnlyList<InstallationSummaryHint>? hints = null)
    {
        InitializeComponent();
        DialogPresentation.Initialize(this, () => Cancel_Click(this, new RoutedEventArgs()), () => CancelButton);
        _authoritative = true;
        _localChecks = preflight;
        // A live power block can be lifted by a verified change. Any unrelated
        // initial failure requires a new preflight, even if a list is mutated.
        _preflightCanContinue = plans.Count > 0 && (preflight.CanContinue ||
            preflight.PowerBlock is { } block && preflight.BlockingIssues is [var issue] && issue == block);
        var frozen = plans.SelectMany(plan => plan.Items).ToArray();
        if (hints is not null && (hints.Count != frozen.Length || frozen.Any(item => hints.Count(hint => hint.Matches(item)) != 1)))
            throw UnifiedConsentGate.RestartRequired();
        var rows = frozen.Select(item => InstallationSummaryRow.From(item, hints?.Single(hint => hint.Matches(item)))).ToArray();
        _rowCount = rows.Length;
        _removal = rows.Any(row => row.RemovalPlanned);
        Title = ReviewTitle.Text = LocalizationService.Text("Rivedi selezione", "Review selection");
        Width = 920;
        Height = Math.Clamp(214 + 42d * rows.Length + (_removal ? 68 : 0) +
            (preflight.Power is { LowBattery: true } ? 68 : 0) +
            (preflight.BlockingIssues.Count + preflight.Warnings.Count > 0 || plans.Any(p => p.CreateRestorePoint) ? 160 : 0), 360, 680);
        RemovalNotice.Visibility = _removal ? Visibility.Visible : Visibility.Collapsed;
        BatteryAdvice.Text = LocalizationService.Text("La carica è sotto il 30%. Collega l’alimentatore prima di aggiornare.",
            "Charge is below 30%. Plug in the power adapter before updating.");
        RemovalAdvice.Text = LocalizationService.Text("In caso di errore potrebbe essere necessario reinstallare il programma.",
            "If the update fails, you may need to reinstall the app.");
        UpdateNoticeText();
        // The remote/preliminary risk controls are not part of the local dialog.
        ((System.Windows.Controls.Panel)RiskConfirmationPanel.Parent).Children.Remove(RiskConfirmationPanel);
        SummaryText.Text = LocalizationService.Text($"{rows.Length} aggiornamenti selezionati", $"{rows.Length} updates selected");
        if (rows.Length == 1) SummaryText.Text = LocalizationService.Text("1 aggiornamento selezionato", "1 update selected");
        ImportantCountText.Text = rows.Count(row => row.IsImportant).ToString();
        SoftwareCountText.Text = frozen.Count(item => item.Kind is nameof(UpdateKind.Software) or nameof(UpdateKind.Runtime)).ToString();
        DriverCountText.Text = frozen.Count(item => item.Kind == nameof(UpdateKind.Driver)).ToString();
        ConfirmationPurposeText.Visibility = Visibility.Collapsed;
        DiskStatusText.Text = preflight.DiskStatus;
        RestorePointPanel.Visibility = plans.Any(plan => plan.CreateRestorePoint) ? Visibility.Visible : Visibility.Collapsed;
        RestorePointText.Text = LocalizationService.Text("Prima dell'installazione verrà richiesto un punto di ripristino.",
            "A restore point will be requested before installation.");
        FooterInfoText.Text = "";
        ItemsGrid.Columns.Clear();
        ItemsGrid.Columns.Add(new System.Windows.Controls.DataGridTemplateColumn
        {
            Header = LocalizationService.Text("Programma", "App"), CellTemplate = (DataTemplate)ItemsGrid.FindResource("InstallationProgramCell"),
            Width = new System.Windows.Controls.DataGridLength(2.4, System.Windows.Controls.DataGridLengthUnitType.Star), MinWidth = 150
        });
        foreach (var (header, binding) in new[] {
            (LocalizationService.Text("Versione attuale", "Current version"), "InstalledVersion"),
            (LocalizationService.Text("Nuova versione", "New version"), "AvailableVersion") })
            ItemsGrid.Columns.Add(new System.Windows.Controls.DataGridTextColumn { Header = header,
                Binding = new System.Windows.Data.Binding(binding),
                Width = new System.Windows.Controls.DataGridLength(1, System.Windows.Controls.DataGridLengthUnitType.Star), MinWidth = 85,
                ElementStyle = (Style)ItemsGrid.FindResource("VersionText") });
        ItemsGrid.ItemsSource = rows;
        ItemsGrid.AddHandler(System.Windows.Controls.ScrollViewer.ScrollChangedEvent,
            new System.Windows.Controls.ScrollChangedEventHandler((_, _) => UpdateVisibleRange()));
        ItemsGrid.LoadingRow += (_, _) => QueueRangeUpdate();
        RenderChecks();
        if (preflight.PowerProbe is not null)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(4) };
            timer.Tick += (_, _) => RefreshPower();
            Loaded += (_, _) => { RefreshPower(); timer.Start(); };
            Closed += (_, _) => timer.Stop();
        }
    }

    private void RenderChecks()
    {
        var checks = _localChecks!;
        PowerStatusText.Text = checks.PowerStatus;
        BatteryNotice.Visibility = checks.Power is { LowBattery: true } ? Visibility.Visible : Visibility.Collapsed;
        if (checks.Power is { LowBattery: true } power)
        {
            UpdateNoticeText();
            BatteryFill.Width = 28d * power.Percent / 100;
        }
        BlockingList.ItemsSource = checks.BlockingIssues.ToArray();
        BlockingPanel.Visibility = checks.CanContinue ? Visibility.Collapsed : Visibility.Visible;
        WarningsList.ItemsSource = checks.Warnings.ToArray();
        WarningsPanel.Visibility = checks.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.IsEnabled = _preflightCanContinue && checks.CanContinue && _rowCount > 0;
        ConfirmButton.Content = !ConfirmButton.IsEnabled ? LocalizationService.Text("Controlli non superati", "Pre-checks failed")
            : _removal ? LocalizationService.Text("Accetto la rimozione e aggiorno", "Accept removal and update")
            : LocalizationService.Text("Conferma e aggiorna", "Confirm and update");
    }

    // Recheck before consent as well as while the modal is open. If a new
    // warning arrives with the click, leave the plan pending for review.
    internal bool RefreshPower()
    {
        if (_localChecks is not { } checks || _decisionMade) return false;
        var low = checks.Power is { LowBattery: true };
        var warned = checks.PowerWarning is not null;
        if (!PreflightService.RefreshPower(checks)) return false;
        var changed = !checks.CanContinue || (!low && checks.Power is { LowBattery: true }) ||
            (!warned && checks.PowerWarning is not null);
        if (changed) _showChecks = null;
        RenderChecks();
        ArrangeReview();
        return changed;
    }

    private void UpdateNoticeText()
    {
        BatteryAdvice.Visibility = RemovalAdvice.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        if (_localChecks?.Power is { LowBattery: true } power)
            BatteryTitle.Text = _compact ? LocalizationService.Text($"Batteria al {power.Percent}% · Collega l’alimentatore",
                $"Battery at {power.Percent}% · Plug in the power adapter") :
                LocalizationService.Text($"Batteria al {power.Percent}% · Alimentatore scollegato",
                    $"Battery at {power.Percent}% · Power adapter unplugged");
        RemovalTitle.Text = _compact ? LocalizationService.Text("Rimozione prevista. Possibile reinstallazione.",
            "Removal planned. Reinstall may be needed.")
            : LocalizationService.Text("Gli aggiornamenti indicati rimuoveranno la versione attuale.",
                "The marked updates will remove the current version.");
    }

    private bool _rangeQueued;
    private void QueueRangeUpdate()
    {
        if (_rangeQueued) return;
        _rangeQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { _rangeQueued = false; UpdateVisibleRange(); }));
    }

    private void UpdateVisibleRange()
    {
        if (!_authoritative || !ItemsGrid.IsVisible) return;
        var first = int.MaxValue;
        var last = -1;
        foreach (var row in RealizedRows(ItemsGrid))
        {
            if (!row.IsVisible || row.ActualHeight <= 0) continue;
            if (System.Windows.Media.VisualTreeHelper.GetParent(row) is not System.Windows.Controls.Primitives.DataGridRowsPresenter viewport)
                continue;
            var bounds = row.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
            if (bounds.Bottom <= 0 || bounds.Top >= viewport.ActualHeight) continue;
            var index = row.GetIndex();
            if (index < 0) continue;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
        }
        if (last < 0) return;
        FooterInfoText.Text = LocalizationService.Text($"{first + 1}–{last + 1} di {_rowCount}", $"{first + 1}–{last + 1} of {_rowCount}");
    }

    private static IEnumerable<System.Windows.Controls.DataGridRow> RealizedRows(DependencyObject node)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); ++i)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is System.Windows.Controls.DataGridRow row) yield return row;
            else foreach (var nested in RealizedRows(child)) yield return nested;
        }
    }
    public UpdateConfirmationWindow(
        IReadOnlyList<UpdateItem> items,
        PreflightResult preflight,
        bool restorePointEnabled,
        bool restorePointWillBeCreated)
    {
        InitializeComponent();
        DialogPresentation.Initialize(this, () => Cancel_Click(this, new RoutedEventArgs()), () => CancelButton);
        _preliminary = true;
        ConfirmationPurposeText.Text = LocalizationService.Text(
            "Riepilogo preliminare. Ogni batch richiederà una nuova conferma finale nel runner sul piano effettivo.",
            "Preliminary summary. Each batch requires a new final confirmation in the runner for its effective plan.");
        ConfirmButton.Content = LocalizationService.Text("Continua alla conferma finale", "Continue to final confirmation");
        _preflightCanContinue = preflight.CanContinue;
        _requiresRiskConfirmation = items.Any(x => x.RequiresRiskConfirmation);
        ItemsGrid.ItemsSource = items;

        SummaryText.Text = items.Count == 1
            ? LocalizationService.Text("1 aggiornamento selezionato", "1 update selected")
            : LocalizationService.Text($"{items.Count} aggiornamenti selezionati", $"{items.Count} updates selected");
        ImportantCountText.Text = items.Count(x => x.IsImportant).ToString();
        SoftwareCountText.Text = items.Count(x => x.Kind is UpdateKind.Software or UpdateKind.Runtime).ToString();
        DriverCountText.Text = items.Count(x => x.Kind == UpdateKind.Driver).ToString();
        PowerStatusText.Text = preflight.PowerStatus;
        DiskStatusText.Text = preflight.DiskStatus;

        if (!preflight.CanContinue)
        {
            BlockingList.ItemsSource = preflight.BlockingIssues;
            BlockingPanel.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;
            ConfirmButton.Content = LocalizationService.Text("Controlli non superati", "Pre-checks failed");
            FooterInfoText.Text = LocalizationService.Text("Correggi i problemi indicati e riprova.", "Resolve the indicated issues and retry.");
        }

        if (_requiresRiskConfirmation)
        {
            RiskItemsList.ItemsSource = items.Where(x => x.RequiresRiskConfirmation).Select(x => x.Name).ToList();
            RiskConfirmationPanel.Visibility = Visibility.Visible;
            if (_preflightCanContinue)
            {
                ConfirmButton.IsEnabled = false;
                ConfirmButton.Content = LocalizationService.Text("Conferma il rischio", "Confirm risk");
                FooterInfoText.Text = LocalizationService.Text("La conferma aggiuntiva è necessaria per gli installer con rimozione preventiva.", "Additional confirmation is required for installers with prior removal.");
            }
        }

        RestorePointText.Text = restorePointWillBeCreated
            ? LocalizationService.Text("Verrà richiesto un solo punto di ripristino per l'intero gruppo prima di installare driver o aggiornamenti importanti.", "A single restore point will be requested for the whole group before installing drivers or important updates.")
            : restorePointEnabled
                ? LocalizationService.Text("Non necessario: il gruppo contiene soltanto aggiornamenti software non classificati come importanti.", "Not needed: the group contains only software updates not classified as important.")
                : LocalizationService.Text("Disattivato nelle Impostazioni.", "Disabled in Settings.");

        if (preflight.Warnings.Count > 0)
        {
            WarningsList.ItemsSource = preflight.Warnings;
            WarningsPanel.Visibility = Visibility.Visible;
        }
    }

    public UpdateConfirmationWindow(
        IReadOnlyList<RemoteUpdateSelectionItem> items,
        IReadOnlyList<NetworkAgentItem> agents)
    {
        InitializeComponent();
        DialogPresentation.Initialize(this, () => Cancel_Click(this, new RoutedEventArgs()), () => CancelButton);
        _preflightCanContinue = true;
        _requiresRiskConfirmation = items.Any(x => x.RequiresRiskConfirmation);
        ItemsGrid.ItemsSource = items;
        DeviceColumn.Visibility = Visibility.Visible;
        DiskHeadingText.Text = LocalizationService.Text("PACCHETTI / SPAZIO PER PC", "PACKAGES / SPACE PER PC");

        var pcCount = items.Select(x => x.AgentId).Distinct().Count();
        SummaryText.Text = items.Count == 1
            ? LocalizationService.Text("1 aggiornamento remoto selezionato", "1 remote update selected")
            : LocalizationService.Text($"{items.Count} aggiornamenti remoti selezionati su {pcCount} PC", $"{items.Count} remote updates selected on {pcCount} PCs");
        ImportantCountText.Text = items.Count(x => x.IsImportant).ToString();
        SoftwareCountText.Text = items.Count(x => x.Kind is "Software" or "Runtime").ToString();
        DriverCountText.Text = items.Count(x => x.Kind == "Driver").ToString();

        var remoteSummary = RemoteUpdateConfirmationService.Build(items, agents);
        PowerStatusText.Text = remoteSummary.PowerStatus;
        DiskStatusText.Text = remoteSummary.DiskStatus;

        RestorePointText.Text = LocalizationService.Text(
            "Gli aggiornamenti vengono eseguiti separatamente su ogni PC. Le protezioni configurate localmente restano applicate sul relativo dispositivo.",
            "Updates run separately on each PC. Locally configured protections remain applied on the respective device.");
        FooterInfoText.Text = LocalizationService.Text(
            "L'avvio e l'avanzamento resteranno separati per ciascun PC.",
            "Startup and progress will remain separate for each PC.");

        if (remoteSummary.Warnings.Count > 0)
        {
            WarningsList.ItemsSource = remoteSummary.Warnings;
            WarningsPanel.Visibility = Visibility.Visible;
        }

        if (_requiresRiskConfirmation)
        {
            RiskItemsList.ItemsSource = remoteSummary.RiskItems;
            RiskConfirmationPanel.Visibility = Visibility.Visible;
            ExcludeRiskItemsButton.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;
            ConfirmButton.Content = LocalizationService.Text("Conferma il rischio", "Confirm risk");
            FooterInfoText.Text = LocalizationService.Text("Puoi includere gli elementi rischiosi oppure continuare escludendoli.", "You can include risky items or continue excluding them.");
        }
    }

    private bool? _showChecks;

    private void ReviewSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeReview();

    private void ReviewToggle_Click(object sender, RoutedEventArgs e)
    {
        _showChecks = ChecksViewport.Visibility != Visibility.Visible;
        ArrangeReview();
    }

    private void ArrangeReview()
    {
        // Keep enough room for column headings and several rows. When checks
        // are longer, display them and the virtualized grid one at a time.
        // Hidden retains measurement so resizing can restore the inline layout.
        var wideFooter = ReviewBody.ActualWidth >= 640;
        System.Windows.Controls.Grid.SetRow(DialogActions, wideFooter ? 0 : 1);
        System.Windows.Controls.Grid.SetColumn(DialogActions, wideFooter ? 1 : 0);
        DialogActions.Margin = wideFooter ? new Thickness(12, 0, 0, 0) : new Thickness(0, 5, 0, 0);
        var compact = ReviewBody.ActualHeight < 340 || ReviewBody.ActualWidth < 570;
        if (compact != _compact)
        {
            _compact = compact;
            UpdateNoticeText();
            BatteryNotice.Margin = RemovalNotice.Margin = new Thickness(0, 0, 0, compact ? 3 : 8);
            BatteryNotice.Padding = RemovalNotice.Padding = compact ? new Thickness(8, 3, 8, 3) : new Thickness(14, 8, 14, 8);
            if (_authoritative && ItemsGrid.Columns.Count == 3)
            {
                ItemsGrid.Columns[1].Header = compact ? LocalizationService.Text("Attuale", "Current")
                    : LocalizationService.Text("Versione attuale", "Current version");
                ItemsGrid.Columns[2].Header = compact ? LocalizationService.Text("Nuova", "New")
                    : LocalizationService.Text("Nuova versione", "New version");
            }
        }
        var hasNotices = BlockingPanel.Visibility == Visibility.Visible ||
            WarningsPanel.Visibility == Visibility.Visible || RiskConfirmationPanel.Visibility == Visibility.Visible ||
            RestorePointPanel.Visibility == Visibility.Visible;
        var separate = (_authoritative && !hasNotices) || ReviewBody.ActualHeight < ReviewSummary.DesiredSize.Height + Alerts.ActualHeight + 225;
        var checksFirst = _showChecks ?? hasNotices;
        ReviewToggle.Visibility = separate ? Visibility.Visible : Visibility.Collapsed;
        ReviewToggle.Content = checksFirst
            ? LocalizationService.Text("Mostra elenco", "Show list")
            : LocalizationService.Text("Controlli e avvisi", "Checks and warnings");
        System.Windows.Controls.Grid.SetRow(ChecksViewport, separate ? 3 : 2);
        ChecksViewport.Visibility = !separate || checksFirst ? Visibility.Visible : Visibility.Hidden;
        ChecksViewport.Focusable = separate;
        ItemsGridBorder.Visibility = separate && checksFirst ? Visibility.Hidden : Visibility.Visible;
        if (_authoritative)
        {
            FooterInfoText.Visibility = !wideFooter ? Visibility.Collapsed :
                separate && checksFirst ? Visibility.Hidden : Visibility.Visible;
            if (!wideFooter) DialogActions.Margin = new Thickness(0);
            QueueRangeUpdate();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Maximize_Click(sender, e);
        else if (e.ButtonState == MouseButtonState.Pressed && WindowState != WindowState.Maximized)
            DragMove();
    }

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleBar_Loaded(object sender, RoutedEventArgs args)
    {
        StateChanged -= UpdateMaximizeLabel;
        StateChanged += UpdateMaximizeLabel;
        UpdateMaximizeLabel(this, EventArgs.Empty);
    }

    private void UpdateMaximizeLabel(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? LocalizationService.Text("Ripristina", "Restore") : LocalizationService.Text("Ingrandisci", "Maximize");
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_decisionMade || !ConfirmButton.IsEnabled || (_authoritative && !_preflightCanContinue)) return;
        if (_authoritative && (RefreshPower() || _localChecks?.CanContinue != true)) return;
        _decisionMade = true;
        ConfirmButton.IsEnabled = false;
        DialogResult = true;
    }
    private void RiskAcceptanceChanged(object sender, RoutedEventArgs e)
    {
        if (_authoritative || _decisionMade) return;
        ConfirmButton.IsEnabled = _preflightCanContinue && RiskAcceptanceCheckBox.IsChecked == true;
        ConfirmButton.Content = !_preflightCanContinue
            ? LocalizationService.Text("Controlli non superati", "Pre-checks failed")
            : ConfirmButton.IsEnabled
                ? (_preliminary
                ? LocalizationService.Text("Continua alla conferma finale", "Continue to final confirmation")
                : LocalizationService.Text("Conferma e aggiorna", "Confirm and update"))
                : LocalizationService.Text("Conferma il rischio", "Confirm risk");
    }
    private void ExcludeRiskItems_Click(object sender, RoutedEventArgs e)
    {
        if (_authoritative || _decisionMade || !_preflightCanContinue) return;
        _decisionMade = true;
        ExcludeRiskyItems = true;
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_decisionMade) return;
        _decisionMade = true;
        DialogResult = false;
    }
}
