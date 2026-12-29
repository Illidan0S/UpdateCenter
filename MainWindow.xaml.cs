using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

namespace UpdateCenter;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _hardwareTimer;
    private readonly DispatcherTimer _scheduledScanTimer;
    private readonly DispatcherTimer _networkStatusTimer;
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private FrameworkElement? _updateStatusAnchor;
    private bool _appUpdateDialogOpen;
    private bool _scheduledScanRunning;
    private bool _driverRepairInProgress;
    private UpdateProgressWindow? _activeProgressWindow;
    private string _currentPageTitle = "Home";
    private readonly Task? _updateStartup;

    public MainWindow() : this(null) { }

    internal MainWindow(Task? updateStartup, MainViewModel? fixtureModel = null)
    {
        _updateStartup = updateStartup;
        InitializeComponent();
        AttachHomeLayout(HomePage);
        InitializeBlockedUpdatesGrid();
        new NativeCaptionBridge(this, () => MaximizeWindowButton).Attach();
        VersionText.Text = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        _viewModel = fixtureModel ?? new MainViewModel();
        DataContext = _viewModel;
        HomeViewUpdatesButton.IsVisibleChanged += (_, _) => UpdateHomeActions();
        HomeRetryButton.IsVisibleChanged += (_, _) => UpdateHomeActions();
        InitializeUpdateGroups();
        DriverSafety.BindTrial(_viewModel, ConfirmDriverTrial);
        NvidiaDisplay.Bind(_viewModel);
        BoardDevices.Bind(_viewModel, BoardDeviceProfile.VerifyFiles, OpenProfilePage);
        AmdChipset.Bind(_viewModel, AmdChipsetProfile.VerifyFiles, OpenProfilePage);
        RadeonDisplay.Bind(_viewModel, AmdDisplayProfile.VerifyFiles, OpenProfilePage);
        DriverSafety.RecoveryButton.Click += OpenDriverRecovery;
        UpdateOperationsLabels();
        UpdateManagementLabels();
        _hardwareTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hardwareTimer.Tick += async (_, _) => await _viewModel.RefreshHardwareMetricsAsync();
        InitializeDriverHistoryUi();
        _scheduledScanTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _scheduledScanTimer.Tick += ScheduledScanTimer_Tick;
        _networkStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _networkStatusTimer.Tick += async (_, _) => await _viewModel.Network.RefreshNetworkPageStatusAsync();
        HistoryDetailPopup.CustomPopupPlacementCallback = PlaceHistoryDetailPopup;
        UpdateStatusPopup.CustomPopupPlacementCallback = PlaceHistoryDetailPopup;
        UpdatesGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(UpdatesGrid_ScrollChanged));
        BlockedUpdatesGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(UpdatesGrid_ScrollChanged));
        UpdatesSectionsViewport.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(UpdatesGrid_ScrollChanged));
        _viewModel.UpdatesView.CollectionChanged += (_, _) => CloseUpdateStatus();
        _viewModel.ManagedUpdatesView.CollectionChanged += (_, _) => CloseUpdateStatus();
        _viewModel.BlockedUpdatesView.CollectionChanged += (_, _) => CloseUpdateStatus();
        LocationChanged += (_, _) => CloseUpdateStatus();
        SizeChanged += (_, _) => CloseUpdateStatus();
        Deactivated += (_, _) => CloseUpdateStatus();
        StateChanged += (_, _) =>
        {
            WindowBorder.CornerRadius = new CornerRadius(0);
            UpdateWindowControlLabels();
        };
        Loaded += MainWindow_Loaded;
        SizeChanged += MainWindow_SizeChanged;
        Closed += (_, _) =>
        {
            _viewModel.CancelInstallerInspection();
            CloseUpdateStatus();
            _hardwareTimer.Stop();
            CloseHistoryDetail();
            _scheduledScanTimer.Stop();
            _networkStatusTimer.Stop();
            _viewModel.Network.Dispose();
            if (_notifyIcon is not null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
        };
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowMessageHook);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ShowPage(HomePage, "Home");
        AboutVersionText.Text = VersionText.Text;
        UpdateThemeChoices();
        UpdateFontSizeChoices();
        UpdateLanguageChoices();
        ApplyResponsiveLayout();
        LocalizationService.ApplyTo(this);
        UpdateNavigationLabels();
        InitializeNotificationIcon();
        if (_updateStartup is not null) await _updateStartup;
        _scheduledScanTimer.Start();
        _ = CheckForAppUpdatesAsync(false);
        if (_viewModel.Settings.ScanAtStartup || _viewModel.IsScheduledScanDue)
            await RunScanAsync(navigateToResults: false);
        else
        {
            _ = _viewModel.EnsureQuickHardwareDataAsync();
            _ = _viewModel.ResumePendingVerificationAsync();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void HomeNav_Click(object sender, RoutedEventArgs e) => ShowPage(HomePage, "Home");
    private void UpdatesNav_Click(object sender, RoutedEventArgs e) => ShowPage(UpdatesPage, "Aggiornamenti");
    private void OpenUpdates_Click(object sender, RoutedEventArgs e) => ShowPage(UpdatesPage, "Aggiornamenti");
    private async void SystemInfoNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(SystemInfoPage, "Hardware");
        await _viewModel.LoadHardwareOverviewAsync();
    }

    private void HardwareNav_Click(object sender, RoutedEventArgs e) => ShowPage(HardwarePage, "Driver e chipset");
    private void HistoryNav_Click(object sender, RoutedEventArgs e) => ShowPage(HistoryPage, "Cronologia");
    private async void NetworkNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(NetworkPage, "Gestione rete");
        await _viewModel.Network.RefreshNetworkPageStatusAsync();
    }
    private void SettingsNav_Click(object sender, RoutedEventArgs e) => ShowPage(SettingsPage, "Impostazioni");

    private async void CheckForAppUpdates_Click(object sender, RoutedEventArgs e) =>
        await CheckForAppUpdatesAsync(true);

    private async Task CheckForAppUpdatesAsync(bool manual)
    {
        if (_appUpdateDialogOpen) return;
        var update = await _viewModel.CheckForAppUpdateAsync(manual);
        if (manual && update is not null)
            ShowAppUpdate(update);
    }

    private async void OpenAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_appUpdateDialogOpen || !_viewModel.CanViewAppUpdateNotes) return;
        var notesOnly = _viewModel.IsBusy;
        var update = await _viewModel.GetAppUpdateNotesAsync();
        if (update is not null)
            ShowAppUpdate(update, notesOnly || _viewModel.IsScanRunning);
        else if (IsVisible)
        {
            ShowPage(SettingsPage, "Impostazioni");
            AppUpdateSettingsCard.BringIntoView();
        }
    }

    private void ShowAppUpdate(AppUpdateInfo update, bool notesOnly = false)
    {
        if (!IsVisible || _appUpdateDialogOpen) return;
        if (_viewModel.IsBusy && !(notesOnly && _viewModel.IsScanRunning)) return;
        _appUpdateDialogOpen = true;
        try
        {
            var window = new AppUpdateWindow(update, _viewModel.AppUpdateService, notesOnly) { Owner = this };
            window.ShowDialog();
            if (window.IgnoreRequested)
                _viewModel.IgnoreAppUpdate(update.AvailableVersion);
        }
        finally
        {
            _appUpdateDialogOpen = false;
        }
    }

    private void ShowPage(UIElement page, string title)
    {
        CloseUpdateStatus();
        CloseHistoryDetail();
        CloseDriverDetails();
        HomePage.Visibility = Visibility.Collapsed;
        UpdatesPage.Visibility = Visibility.Collapsed;
        SystemInfoPage.Visibility = Visibility.Collapsed;
        HardwarePage.Visibility = Visibility.Collapsed;
        HistoryPage.Visibility = Visibility.Collapsed;
        NetworkPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        if (page == NetworkPage || page == SystemInfoPage) ToolsMenu.IsExpanded = true;
        page.Visibility = Visibility.Visible;
        _navigationVersion++;
        _currentPageTitle = title;
        UpdateNavigationLabels();
        if (ReferenceEquals(page, SystemInfoPage))
            _hardwareTimer.Start();
        else
            _hardwareTimer.Stop();
        if (ReferenceEquals(page, NetworkPage))
            _networkStatusTimer.Start();
        else
            _networkStatusTimer.Stop();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        await RunScanAsync(navigateToResults: true);
    }

    private async Task RunScanAsync(bool navigateToResults)
    {
        if (_viewModel.IsBusy || _preparingSummary || _driverRepairInProgress) return;
        var origin = _navigationVersion;
        await _viewModel.ScanAsync();
        ShowUpdatesNotification();
        // Keep scheduled scans in the background. Respect any navigation since a manual start.
        if (navigateToResults && origin == _navigationVersion && HomePage.IsVisible &&
            _viewModel.LastScanFinalized && _viewModel.AvailableCount > 0)
            ShowPage(UpdatesPage, "Aggiornamenti");
    }

    private async void RetrySources_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanRetryFailedSources || _preparingSummary || _driverRepairInProgress) return;
        await _viewModel.RetryFailedSourcesAsync();
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e) => _viewModel.CancelScan();

    private void CancelInspection_Click(object sender, RoutedEventArgs e) => _viewModel.CancelInstallerInspection();

    private async void NetworkDiscover_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.Network.DiscoverAsync();
    }

    private async void NetworkSelectForPair_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: NetworkAgentItem agent }) return;
        if (agent.ConnectionRequestsEnabled)
        {
            await _viewModel.Network.RequestConnectionsAsync(RequestFingerprint, agent);
            return;
        }
        ShowNetworkPairingDialog(agent);
    }

    private async void NetworkRequestConnections_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.Network.RequestConnectionsAsync(RequestFingerprint);

    private void ShowNetworkPairingDialog(NetworkAgentItem agent)
    {
        var dialog = new NetworkPairingWindow(_viewModel.Network, agent) { Owner = this };
        dialog.ShowDialog();
    }

    private async void NetworkPair_Click(object sender, RoutedEventArgs e)
    {
        var network = _viewModel.Network;
        var pin = RequestFingerprint($"{network.Address}:{network.Port}");
        if (pin is not null) await network.PairAsync(pin);
    }

    private string? RequestFingerprint(string endpoint) => AgentFingerprintWindow.Prompt(this, endpoint);

    private async void NetworkStatus_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.Network.RefreshStatusAsync();

    private async void NetworkScan_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.Network.StartScanAsync();

    private async void NetworkScanSelected_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.Network.StartSelectedScansAsync();

    private async void NetworkUpdateCurrent_Click(object sender, RoutedEventArgs e)
    {
        var agent = _viewModel.Network.SelectedAgent;
        if (agent is null) return;
        var selected = _viewModel.Network.GetSelectedUpdatesForAgent(agent);
        await ConfirmAndStartRemoteUpdatesAsync(selected, [agent], _viewModel.Network.StartUpdateCurrentAsync);
    }

    private async void NetworkUpdateSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _viewModel.Network.GetSelectedUpdatesForConfirmation();
        if (selected.Count == 0) return;
        await ConfirmAndStartRemoteUpdatesAsync(
            selected,
            _viewModel.Network.GetAgentsForUpdates(selected),
            _viewModel.Network.StartUpdatesSelectedAsync);
    }

    private async Task ConfirmAndStartRemoteUpdatesAsync(
        IReadOnlyList<RemoteUpdateSelectionItem> selected,
        IReadOnlyList<NetworkAgentItem> agents,
        Func<Task> startUpdates)
    {
        if (selected.Count == 0) return;
        var confirmation = new UpdateConfirmationWindow(selected, agents)
        {
            Owner = this
        };
        if (confirmation.ShowDialog() != true) return;

        _viewModel.Network.ApplyRiskDecision(selected, includeRiskyUpdates: !confirmation.ExcludeRiskyItems);
        if (!selected.Any(x => x.IsSelected && x.CanInstall))
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Gestione rete", "Network management"),
                LocalizationService.Text("Dopo aver escluso gli aggiornamenti con rimozione preventiva non rimangono elementi da installare.", "After excluding updates with prior removal, no items remain to install."));
            return;
        }
        await startUpdates();
    }

    private void NetworkSelectVisibleUpdates_Click(object sender, RoutedEventArgs e) =>
        _viewModel.Network.SelectVisibleUpdates();

    private void NetworkDeselectVisibleUpdates_Click(object sender, RoutedEventArgs e) =>
        _viewModel.Network.DeselectVisibleUpdates();

    private async void NetworkCancelCurrent_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.Network.CancelCurrentAsync();

    private void ConfigureThisPc_Click(object sender, RoutedEventArgs e)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Gestione rete", "Network management"),
                LocalizationService.Text("Impossibile individuare l'eseguibile di Update Center.", "Cannot locate the Update Center executable."));
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory
            };
            startInfo.ArgumentList.Add("--agent-setup");
            Process.Start(startInfo);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // L'utente ha annullato la richiesta UAC.
        }
        catch (Exception ex)
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Gestione rete", "Network management"),
                LocalizationService.Text($"Impossibile aprire la configurazione del componente di rete:\n\n{ex.Message}", $"Cannot open network component configuration:\n\n{ex.Message}"));
        }
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e) => _viewModel.SetVisibleStandardSelected(true);
    private void DeselectAll_Click(object sender, RoutedEventArgs e) => _viewModel.SetVisibleStandardSelected(false);

    private async void InstallSelected_Click(object sender, RoutedEventArgs e) =>
        await RunUpdatesAsync(_viewModel.SelectedItems, requireSameSelection: true);

    private void UpdateStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: UpdateItem item } anchor) return;
        CloseUpdateStatus();
        CloseHistoryDetail();
        _updateStatusAnchor = anchor;
        anchor.Unloaded += UpdateStatusAnchor_Unloaded;
        anchor.DataContextChanged += UpdateStatusAnchor_DataContextChanged;
        UpdateStatusContent.DataContext = item;
        UpdateStatusPopup.PlacementTarget = anchor;
        SizeDetailPopup(UpdateStatusContent, anchor);
        UpdateStatusPopup.IsOpen = true;
        e.Handled = true;
    }

    private void UpdateStatusPopup_Opened(object? sender, EventArgs e)
    {
        // Focusing a long TextBox scrolls its heading out of view. Keep the top visible;
        // Tab reaches the read-only text for keyboard selection/copy.
        UpdateStatusScrollViewer.ScrollToTop();
        UpdateStatusCloseButton.Focus();
    }

    private void UpdateStatusPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseUpdateStatus(restoreFocus: true);
            e.Handled = true;
            return;
        }
        // The read-only TextBox is measured by the outer viewer. Its own caret scrolling
        // cannot reveal clipped paragraphs; route document navigation to that viewer.
        // Keep Shift shortcuts available for selecting/copying text.
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
        switch (e.Key)
        {
            case Key.PageDown: UpdateStatusScrollViewer.PageDown(); break;
            case Key.PageUp: UpdateStatusScrollViewer.PageUp(); break;
            case Key.Home: UpdateStatusScrollViewer.ScrollToTop(); break;
            case Key.End: UpdateStatusScrollViewer.ScrollToEnd(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void CloseUpdateStatus_Click(object sender, RoutedEventArgs e) => CloseUpdateStatus(restoreFocus: true);

    private void CloseUpdateStatus(bool restoreFocus = false)
    {
        var anchor = _updateStatusAnchor;
        var item = UpdateStatusContent.DataContext;
        UpdateStatusPopup.IsOpen = false;
        if (restoreFocus && anchor is { IsVisible: true, IsEnabled: true } && ReferenceEquals(anchor.DataContext, item))
            anchor.Focus();
    }

    private void UpdateStatusPopup_Closed(object? sender, EventArgs e)
    {
        if (_updateStatusAnchor is { } anchor)
        {
            anchor.Unloaded -= UpdateStatusAnchor_Unloaded;
            anchor.DataContextChanged -= UpdateStatusAnchor_DataContextChanged;
        }
        _updateStatusAnchor = null;
        UpdateStatusContent.DataContext = null;
        UpdateStatusPopup.PlacementTarget = null;
    }

    private void UpdateStatusAnchor_Unloaded(object sender, RoutedEventArgs e) => CloseUpdateStatus();
    private void UpdateStatusAnchor_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => CloseUpdateStatus();

    private void UpdatesGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Popup content participates in the logical route, but scrolling its
        // own details does not move the row anchor in the page.
        if (ReferenceEquals(sender, UpdatesSectionsViewport) && !ReferenceEquals(e.OriginalSource, sender)) return;
        // A resized cell or recycled row must never retain a popup for the previous item.
        if (e.HorizontalChange != 0 || e.VerticalChange != 0 || e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0)
            CloseUpdateStatus();
    }

    private void InitializeBlockedUpdatesGrid()
    {
        // Share the existing cell templates, bindings and commands, not a second
        // set of update objects. WPF columns themselves can have only one owner.
        foreach (var source in UpdatesGrid.Columns)
        {
            DataGridColumn column = source switch
            {
                DataGridTemplateColumn template => new DataGridTemplateColumn { CellTemplate = template.CellTemplate },
                DataGridTextColumn text => new DataGridTextColumn { Binding = text.Binding, ElementStyle = text.ElementStyle },
                _ => throw new InvalidOperationException("Unsupported update column.")
            };
            column.Header = source.Header;
            column.SortMemberPath = source.SortMemberPath;
            column.CanUserSort = source.CanUserSort;
            column.Width = source.Width;
            column.MinWidth = source.MinWidth;
            column.MaxWidth = source.MaxWidth;
            column.IsReadOnly = true;
            BlockedUpdatesGrid.Columns.Add(column);
        }
    }

    private void BlockedUpdatesExpansion_Changed(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, BlockedUpdatesExpander)) return;
        CloseUpdateStatus();
        if (!BlockedUpdatesExpander.IsExpanded) return;

        // Search can expose the only matching section offscreen. A manual
        // expansion leaves the page where the user clicked the header.
        if (!_viewModel.ManagedUpdatesView.IsEmpty || string.IsNullOrWhiteSpace(_viewModel.SearchText))
        {
            // Replace a pending ScrollToEnd with its current pixel position.
            UpdatesSectionsViewport.ScrollToVerticalOffset(UpdatesSectionsViewport.VerticalOffset);
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (BlockedUpdatesExpander.IsExpanded && UpdatesSectionsViewport.Content is UIElement content)
                UpdatesSectionsViewport.ScrollToVerticalOffset(BlockedUpdatesExpander.TranslatePoint(new Point(), content).Y);
        }));
    }

    private async void RetryUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UpdateItem item })
            await RunUpdatesAsync([item]);
    }

    private async Task RunUpdatesAsync(IReadOnlyList<UpdateItem> items, bool requireSameSelection = false)
    {
        if (items.Count == 0 || _viewModel.IsBusy || _preparingSummary || _driverRepairInProgress) return;
        var origin = _navigationVersion;
        _preparingSummary = true;
        InstallUpdatesButton.IsEnabled = false;
        InstallUpdatesButton.SetCurrentValue(ContentControl.ContentProperty, _viewModel.UiLabels["Preparing"]);
        try
        {
            await DeferredDownloadSize.FillAsync(items, CancellationToken.None);
        }
        finally
        {
            _preparingSummary = false;
            InstallUpdatesButton.SetBinding(IsEnabledProperty, nameof(MainViewModel.CanUpdate));
            InstallUpdatesButton.SetBinding(ContentControl.ContentProperty, "UiLabels[Review]");
        }
        if (_viewModel.IsBusy || !IsVisible || origin != _navigationVersion ||
            items.Any(item => !item.CanInstall || !_viewModel.Updates.Contains(item)) ||
            requireSameSelection && !_viewModel.SelectedItems.SequenceEqual(items)) return;

        var summaryHints = items.Select(item => new InstallationSummaryHint(item)).ToArray();
        var preflight = PreflightService.Check(items);
        if (!preflight.CanContinue)
        {
            _viewModel.ReportPreflightBlocked(preflight);
            return;
        }

        var progressWindow = new UpdateProgressWindow(_viewModel, items) { Owner = this };
        var progressShown = false;

        var result = await _viewModel.InstallItemsAsync(
            items,
            new WpfWinGetProcessRecoveryPrompt(progressWindow),
            plans =>
            {
                if (!WpfRunnerConsent.HasInteractiveSession()) return false;
                var confirmation = new UpdateConfirmationWindow(plans, PreflightService.Check(items), summaryHints) { Owner = this };
                return confirmation.ShowDialog() == true && WpfRunnerConsent.HasInteractiveSession();
            },
            () =>
            {
                ShowProgressWindow(progressWindow);
                progressShown = true;
            });
        if (!progressShown)
        {
            progressWindow.Close();
            return;
        }
        if (result is null)
        {
            progressWindow.ShowFailure(_viewModel.StatusText, _viewModel.CurrentItemText);
            UpdateProgressRecallButton();
            return;
        }

        progressWindow.ShowCompleted(result);
        UpdateProgressRecallButton();
    }

    internal void ShowProgressWindow(UpdateProgressWindow progressWindow)
    {
        _activeProgressWindow = progressWindow;
        progressWindow.PresentationChanged += (_, _) => UpdateProgressRecallButton();
        progressWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeProgressWindow, progressWindow))
                _activeProgressWindow = null;
            UpdateProgressRecallButton();
        };
        progressWindow.BringToFront();
    }

    private void ShowProgress_Click(object sender, RoutedEventArgs e) => _activeProgressWindow?.BringToFront();

    private void UpdateProgressRecallButton()
    {
        ShowProgressButton.Visibility = _activeProgressWindow is { IsOperationInProgress: true, IsHiddenOrMinimized: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ThemeChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string mode }) return;
        _viewModel.Settings.ThemeMode = ThemeService.Normalize(mode);
        ThemeService.Apply(_viewModel.Settings.ThemeMode);
        SavePreferences();
        UpdateThemeChoices();
    }

    private void UpdateThemeChoices()
    {
        UpdateAppearanceTheme();
        var mode = ThemeService.Normalize(_viewModel.Settings.ThemeMode);
        SystemThemeChoice.IsChecked = mode == "Sistema";
        LightThemeChoice.IsChecked = mode == "Chiaro";
        DarkThemeChoice.IsChecked = mode == "Scuro";
    }

    private void UpdateAppearanceTheme()
    {
        var scrollOffset = SettingsScrollViewer.VerticalOffset;
        UpdateSettingsCardTheme(SettingsPage, "Settings");
        UpdateSettingsCardTheme(HomeContent, "Settings");
        InstallUpdatesButton.SetResourceReference(FrameworkElement.StyleProperty,
            ThemeService.IsDark ? "HomeScanButtonDark" : "HomeScanButtonLight");
        UpdateHomeActions();
        UpdateSettingsCardTheme(UpdatesPage, "Operations");
        UpdateSettingsCardTheme(HardwarePage, "Operations");
        UpdateSettingsCardTheme(HistoryPage, "Operations");
        UpdateSettingsCardTheme(SystemInfoContent, "HardwareNetwork");
        UpdateSettingsCardTheme(NetworkPage, "HardwareNetwork");
        UpdateSettingsCardTheme(AppearanceCard);
        UpdateSettingsCardTheme(LanguageCard);
        UpdateOperationsLabels();
        UpdateManagementLabels();
        // Replacing the Fluent ScrollViewer template resets its offset; retain the section in view.
        SettingsScrollViewer.UpdateLayout();
        SettingsScrollViewer.ScrollToVerticalOffset(scrollOffset);
    }

    internal static void UpdateSettingsCardTheme(FrameworkElement card, string dictionaryName = "Appearance")
    {
        // Keep Fluent local to the modernized content. Other pages retain their templates.
        var theme = ThemeService.IsDark ? "Fluent.Dark.xaml" : "Fluent.Light.xaml";
        var source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/{theme}");
        var currentAppearance = dictionaryName switch
        {
            "Dialogs" => card.Resources.MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0],
            "HardwareNetwork" => card.Resources.MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0],
            "Operations" => card.Resources.MergedDictionaries[0].MergedDictionaries[0],
            "Settings" => card.Resources.MergedDictionaries[0],
            _ => card.Resources
        };
        if (currentAppearance.MergedDictionaries[0].Source == source) return;

        // Recreate the derived styles too: their BasedOn references retain the original
        // Fluent dictionary. DynamicResource on the controls picks up the new styles.
        var resources = new ResourceDictionary
        {
            Source = new Uri($"/UpdateCenter;component/Styles/{dictionaryName}.xaml", UriKind.Relative)
        };
        var appearanceResources = dictionaryName switch
        {
            "Dialogs" => resources.MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0],
            "HardwareNetwork" => resources.MergedDictionaries[0].MergedDictionaries[0].MergedDictionaries[0],
            "Operations" => resources.MergedDictionaries[0].MergedDictionaries[0],
            "Settings" => resources.MergedDictionaries[0],
            _ => resources
        };
        appearanceResources.MergedDictionaries[0] = new ResourceDictionary { Source = source };
        if (ThemeService.IsDark)
            appearanceResources["AppearanceSecondaryBrush"] = System.Windows.Application.Current.Resources["MutedTextBrush"];
        card.Resources = resources;
    }

    private void FontSizeChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string mode }) return;
        _viewModel.Settings.FontSizeMode = TypographyService.Normalize(mode);
        TypographyService.Apply(_viewModel.Settings.FontSizeMode);
        SavePreferences();
        UpdateFontSizeChoices();
        ApplyResponsiveLayout();
    }

    private void AutomaticScanInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || e.AddedItems.Count == 0) return;
        ScanFrequencyChoice.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateSource();
        SavePreferences();
    }

    private void UpdateFontSizeChoices()
    {
        var mode = TypographyService.Normalize(_viewModel.Settings.FontSizeMode);
        SmallFontChoice.IsChecked = mode == "Piccola";
        MediumFontChoice.IsChecked = mode == "Media";
        LargeFontChoice.IsChecked = mode == "Grande";
    }

    private void LanguageChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string language }) return;
        var normalized = LocalizationService.Normalize(language);
        if (_viewModel.Settings.LanguageMode == normalized && LocalizationService.CurrentLanguage == normalized)
        {
            UpdateLanguageChoices();
            return;
        }

        _viewModel.Settings.LanguageMode = normalized;
        LocalizationService.Initialize(normalized);
        SavePreferences();
        LocalizationService.ApplyTo(this);
        UpdateNavigationLabels();
        UpdateLanguageChoices();
        _viewModel.NotifyLanguageChanged();
    }

    private void UpdateLanguageChoices()
    {
        RefreshSettingsSaveStatus();
        UpdateOperationsLabels();
        UpdateManagementLabels();
        var language = LocalizationService.Normalize(_viewModel.Settings.LanguageMode);
        ItalianLanguageChoice.IsChecked = language == "it";
        EnglishLanguageChoice.IsChecked = language == "en";
    }

    private void UpdateOperationsLabels()
    {
        Resources["IndividualChoiceText"] = LocalizationService.Text("Da scegliere singolarmente", "Choose individually");
        Resources["SnoozeText"] = LocalizationService.Text("Rimanda", "Defer");
        Resources["DetailsLinkText"] = LocalizationService.Text("Dettagli", "Details");
        Resources["OperationsReleaseNotesText"] = LocalizationService.Text("Novità", "What’s new");
        Resources["OperationsChooseCopyText"] = LocalizationService.Text("Scegli copia", "Choose copy");
        Resources["OperationsCopiesGroup"] = LocalizationService.Text("Più installazioni", "Multiple installations");
        Resources["OperationsManageCopiesText"] = LocalizationService.Text("Gestisci copie", "Manage copies");
        Resources["OperationsCopiesHelp"] = LocalizationService.Text("Verifica le copie e le opzioni di disinstallazione.", "Review copies and uninstall options.");
        Resources["OperationsRemovalHint"] = LocalizationService.Text("Possibile rimozione", "May uninstall first");
        Resources["OperationsRecheckWinGetText"] = LocalizationService.Text("Ricontrolla", "Check again");
        Resources["OperationsRecheckWinGetHelp"] = LocalizationService.Text(
            "Ricontrolla le copie installate e l’aggiornamento offerto da WinGet. Non installa nulla e conserva le altre selezioni.",
            "Recheck installed copies and the update offered by WinGet. Nothing is installed and your other selections are kept.");
        Resources["OperationsInspectInstallerText"] = LocalizationService.Text("Verifica MSI", "Check MSI");
        Resources["OperationsInspectInstallerHelp"] = LocalizationService.Text(
            "Verifica il pacchetto prima di decidere se installarlo. Download fino a 384 MiB.",
            "Check the package before deciding whether to install it. Downloads up to 384 MiB.");
        Resources["OperationsInspectPackagesText"] = LocalizationService.Text("Verifica pacchetti", "Check packages");
        Resources["OperationsInspectPackagesHelp"] = LocalizationService.Text(
            "Verifica i due pacchetti firmati senza eseguirli. Download facoltativo fino a 64 MiB in totale.",
            "Check both signed packages without running them. Optional download of up to 64 MiB in total.");
        Resources["OperationsCancelInspectionText"] = LocalizationService.Text("Annulla verifica", "Cancel check");
        Resources["OperationsReleaseNotesLabel"] = LocalizationService.Text("Novità della versione", "Release notes");
        // DataTemplate contents are deliberately excluded from the static localization cache.
        // Local dynamic resources update realized and recycled rows without walking the visual tree.
        (string Key, string Italian)[] labels =
        [
            ("OperationsOpenSourceText", "Apri fonte"), ("OperationsRetryText", "Riprova"),
            ("OperationsViewUpdatesText", "Vedi aggiornamenti"), ("OperationsRestartText", "Riavvio richiesto"),
            ("OperationsInstalledText", "Installata"), ("OperationsAvailableText", "Disponibile"),
            ("OperationsUpdatesText", "Aggiornamenti"), ("OperationsInventoryText", "Inventario driver installati"),
            ("OperationsProblemsText", "Diagnosi driver problematici"), ("OperationsHistoryText", "Cronologia"),
            ("OperationsSearchUpdatesText", "Cerca aggiornamenti"), ("OperationsSearchDriversText", "Cerca nei dispositivi"),
            ("OperationsUpdateFilterText", "Filtra gli aggiornamenti"), ("OperationsDriverFilterText", "Filtra i dispositivi"),
            ("OperationsProgressText", "Avanzamento"), ("OperationsVisibleDriversText", "Dispositivi visibili"),
            ("OperationsCloseText", "Chiudi"), ("OperationsDetailsText", "Dettaglio attività")
        ];
        foreach (var scope in new FrameworkElement[] { UpdatesPage, HardwarePage, HistoryPage })
            foreach (var (key, italian) in labels)
                scope.Resources[key] = LocalizationService.Translate(italian);
        HistoryPage.Resources["OperationsHistoryDetailsHintText"] = LocalizationService.Text("Dettagli: fai clic o premi Invio.", "Details: click or press Enter.");
        RefreshDriverLabels();
        DriverSafety.Refresh(_viewModel.DriverTrial.Enabled);
        NvidiaDisplay.Refresh();
        RadeonDisplay.Refresh();
        AmdChipset.Refresh();
        BoardDevices.Refresh();
        RefreshHistoryDetailText();
        UpdatesPage.Resources["OperationsStatusDetailsText"] = LocalizationService.Text("Dettagli dello stato", "Status details");
        UpdatesPage.Resources["OperationsOpenStatusText"] = LocalizationService.Text("Apri dettagli dello stato", "Open status details");
        UpdatesPage.Resources["OperationsNoReasonText"] = LocalizationService.Text("Nessuna motivazione disponibile.", "No reason available.");
    }

    private void UpdateManagementLabels()
    {
        NetworkPage.Language = System.Windows.Markup.XmlLanguage.GetLanguage(LocalizationService.CurrentLanguage);
        foreach (var scope in new FrameworkElement[] { SystemInfoContent, NetworkPage })
        {
            scope.Resources["ManagementStorageText"] = LocalizationService.Translate("Salute dello storage");
            scope.Resources["ManagementDevicesText"] = LocalizationService.Translate("Dispositivi rilevati");
            scope.Resources["ManagementResultsText"] = LocalizationService.Translate("Aggiornamenti trovati");
            scope.Resources["ManagementScopeText"] = LocalizationService.Text("Filtra i risultati per dispositivo", "Filter results by device");
            scope.Resources["ManagementRiskText"] = LocalizationService.Text(" · richiede conferma", " · confirmation required");
            scope.Resources["ManagementInstalledText"] = LocalizationService.Text("Installata: ", "Installed: ");
            scope.Resources["ManagementAvailableText"] = LocalizationService.Text("Disponibile: ", "Available: ");
        }
    }

    private void UpdateHomeActions()
    {
        var primary = _viewModel.CanRetryFailedSources ? HomeRetryButton :
            _viewModel.HasScanResults ? HomeViewUpdatesButton : HomeScanButton;
        var accent = ThemeService.IsDark ? "HomeScanButtonDark" : "HomeScanButtonLight";
        foreach (var button in new[] { HomeScanButton, HomeViewUpdatesButton, HomeRetryButton })
            button.SetResourceReference(FrameworkElement.StyleProperty, button == primary ? accent : "SettingsButton");
    }

    internal static void AttachHomeLayout(ScrollViewer page)
    {
        var board = (Grid)page.FindName(nameof(HomeBoard));
        var columns = (Grid)page.FindName(nameof(HomeColumns));
        var summary = (StackPanel)page.FindName(nameof(HomeSummary));
        var tables = (StackPanel)page.FindName(nameof(HomeTables));
        var selection = (Border)page.FindName(nameof(HomeSelectionCard));
        var metrics = (Grid)page.FindName(nameof(HomeMetrics));
        var available = (Border)page.FindName(nameof(HomeAvailableCard));
        var selected = (Border)page.FindName(nameof(HomeSelectedCard));

        var preview = (ItemsControl)page.FindName(nameof(HomeSelectionPreview));
        var others = (ItemsControl)page.FindName(nameof(HomeOtherPreview));
        var otherCard = (Border)page.FindName(nameof(HomeOtherCard));
        var notice = (Border)page.FindName(nameof(HomeAppUpdateNotice));
        var content = (StackPanel)page.Content;

        // The outer viewport remains stable when the vertical scrollbar appears.
        // Move only the read-only preview. All buttons keep their parents and tab order.
        (bool Panoramic, bool Tall)? mode = null;
        (int Card, int Group, int Row) extra = default;
        bool dense = false;
        (Size Viewport, double Notice, int Rows, int Groups)? fitContext = null;
        (int Card, int Group, int Row)? previousSpacing = null;
        void SetSpacing(int card, int group, int row)
        {
            extra = (card, group, row);
            int baseRow = dense ? 5 : mode is { Tall: true } ? 20 : mode is { Panoramic: true } ? 15 : 8;
            static Thickness Inset(int x, int y) => new(x, y, x, y);
            board.Resources["HomeCardPadding"] = Inset(24, 24 + card);
            board.Resources["HomeMetricPadding"] = Inset(20, 16 + card);
            board.Resources["HomeTablePadding"] = Inset(24, 24 + group);
            board.Resources["HomeRowPadding"] = Inset(12, baseRow + row);
        }

        void FitCards(object sender, SizeChangedEventArgs args)
        {
            if (mode is not { Panoramic: true } current || !board.IsMeasureValid) return;
            int rows = preview.Items.Count + others.Items.Count;
            int groups = (preview.Items.Count > 0 ? 1 : 0) + (others.Items.Count > 0 ? 1 : 0);
            if (groups == 0)
            {
                fitContext = null;
                if (extra != default) SetSpacing(0, 0, 0);
                return;
            }

            // Recover each column's natural height before distributing spare space.
            // Applying the same layout twice must not consume the previous allowance again.
            int bands = current.Tall ? 6 : 5;
            double height = page.ActualHeight - notice.DesiredSize.Height - 20;
            double left = columns.DesiredSize.Height - 2 * bands * extra.Card;
            // The final table's bottom margin already provides part of the clearance.
            var lastTable = others.Items.Count > 0 ? otherCard : selection;
            double right = tables.DesiredSize.Height - lastTable.Margin.Bottom
                - 2 * (groups * extra.Group + rows * extra.Row);
            // At 125% DPI, 20 extra DIP on each side push the large-text
            // summary past its height budget. Keep the extra space at medium size.
            var cardLimit = board.TryFindResource("FontSize13") is double font && font > 16 ? 19 : 20;
            int card = (int)Math.Clamp((height - left) / (2 * bands), 0, cardLimit);
            // Aim for the bottom of the summary even when a translation wraps to fewer lines.
            // Allow half a row step for rounding the padding down to whole units.
            double target = Math.Min(height, left + 2 * bands * card + rows);
            double space = Math.Max(0, target - right);
            int group = (int)Math.Min(12, 1.5 * space / (3 * groups + 2 * rows));
            int row = (int)Math.Clamp((space - 2 * groups * group) / (2 * rows), 0, 26);
            // At fractional DPI, adding one DIP to each row can take more
            // physical pixels than removing it frees in our estimate. If the
            // same viewport alternates between two fits, keep the smaller one.
            var context = (page.RenderSize, notice.DesiredSize.Height, rows, groups);
            if (context != fitContext) previousSpacing = null;
            fitContext = context;
            if (extra == (card, group, row)) return;
            if (previousSpacing == (card, group, row) &&
                extra.CompareTo((card, group, row)) < 0) return;
            previousSpacing = extra;
            SetSpacing(card, group, row);
        }

        void UpdateDensity()
        {
            var compact = mode is { Panoramic: true } && preview.Items.Count + others.Items.Count > 7;
            if (dense == compact) return;
            dense = compact;
            board.Resources["HomeSourceWidth"] = dense ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            board.Resources["HomeSourceVisibility"] = dense ? Visibility.Visible : Visibility.Collapsed;
            board.Resources["HomeRowDetailVisibility"] = dense ? Visibility.Collapsed : Visibility.Visible;
            SetSpacing(0, 0, 0);
        }

        void UpdateRows()
        {
            // Reserve both table headers and margins, then budget one compact line per update.
            int capacity = mode is { Panoramic: true } ? (int)((page.ActualHeight - 260) / 39) : 0;
            if (page.DataContext is MainViewModel vm)
                vm.SetHomeTableCapacity(capacity);
            UpdateDensity();
        }

        void ArrangeHome(Size size)
        {
            var expanded = size.Height >= 880 && size.Width >= 1940 && size.Width >= 2 * size.Height;
            var tall = expanded && size.Height >= 1200;
            if (mode == (expanded, tall))
            {
                UpdateRows();
                return;
            }
            if (expanded && mode?.Panoramic != true)
            {
                summary.Children.Remove(selection);
                tables.Children.Insert(0, selection);
            }
            else if (!expanded && mode?.Panoramic == true)
            {
                tables.Children.Remove(selection);
                summary.Children.Add(selection);
            }
            fitContext = null;
            mode = (expanded, tall);
            board.ColumnDefinitions[0].MaxWidth = expanded ? 1040 : double.PositiveInfinity;
            board.ColumnDefinitions[1].Width = new GridLength(expanded ? 16 : 0);
            board.ColumnDefinitions[2].Width = expanded ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
            tables.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            selection.Margin = expanded ? new Thickness(0, 0, 0, 14) : new Thickness(0, 14, 0, 0);

            metrics.ColumnDefinitions[1].Width = new GridLength(tall ? 0 : 12);
            metrics.ColumnDefinitions[2].Width = tall ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(available, tall ? 1 : 0);
            Grid.SetColumn(available, tall ? 0 : 2);
            available.Margin = tall ? new Thickness(0, 14, 0, 0) : new Thickness(0);
            metrics.ColumnDefinitions[3].Width = new GridLength(expanded ? 0 : 12);
            metrics.ColumnDefinitions[4].Width = expanded ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(selected, tall ? 2 : expanded ? 1 : 0);
            Grid.SetColumn(selected, expanded ? 0 : 4);
            Grid.SetColumnSpan(selected, expanded ? 5 : 1);
            selected.Margin = expanded ? new Thickness(0, 14, 0, 0) : new Thickness(0);
            SetSpacing(0, 0, 0);
            board.Resources["HomeDetailWidth"] = expanded ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            board.Resources["HomeDetailVisibility"] = expanded ? Visibility.Visible : Visibility.Collapsed;
            UpdateRows();
        }
        board.Resources["HomeSourceWidth"] = new GridLength(0);
        board.Resources["HomeSourceVisibility"] = Visibility.Collapsed;
        board.Resources["HomeRowDetailVisibility"] = Visibility.Visible;
        ((System.Collections.Specialized.INotifyCollectionChanged)preview.Items).CollectionChanged += (_, _) => UpdateDensity();
        ((System.Collections.Specialized.INotifyCollectionChanged)others.Items).CollectionChanged += (_, _) => UpdateDensity();
        page.DataContextChanged += (_, _) => UpdateRows();
        ArrangeHome(page.RenderSize);
        page.SizeChanged += (_, e) => ArrangeHome(e.NewSize);
        page.SizeChanged += FitCards;
        columns.SizeChanged += FitCards;
        tables.SizeChanged += FitCards;
        content.SizeChanged += FitCards;

        // Use the arranged content, after the sidebar, margins and scrollbar.
        // Keep the same controls, bindings, reading order and keyboard focus.
        columns.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            var wide = e.NewSize.Width >= 1320;
            columns.ColumnDefinitions[1].Width = new GridLength(wide ? 16 : 0);
            columns.ColumnDefinitions[2].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetRow(summary, wide ? 0 : 1);
            Grid.SetColumn(summary, wide ? 2 : 0);
        };
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        if (!IsInitialized) return;
        var iconOnly = ActualWidth < 900;
        var compact = ActualWidth < 1120;
        var narrow = ActualWidth < 1000;
        var stackedNetworkActions = ActualWidth < 860;
        var stackedNetworkPageHeader = ActualWidth < 1320;
        var stackedNetworkDeviceHeader = ActualWidth < 1280;
        var ultraCompactNetwork = ActualWidth < 900;
        var stackedNetworkResultTools = !ultraCompactNetwork && ActualWidth < 1500;
        var sidebarWidth = iconOnly ? 76d : narrow ? 205d : compact ? 230d : 260d;
        HardwareSummaryGap.Width = new GridLength(narrow ? 0 : 14);
        HardwareSummarySecondColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(HardwareSecondaryDetails, narrow ? 1 : 0);
        Grid.SetColumn(HardwareSecondaryDetails, narrow ? 0 : 2);
        foreach (var (details, action) in new[] { (HardwareHeaderText, HardwareHeaderButton), (HardwareCopyText, HardwareCopyButton) })
        {
            Grid.SetColumnSpan(details, compact ? 2 : 1);
            Grid.SetRow(action, compact ? 1 : 0);
            Grid.SetColumn(action, compact ? 0 : 1);
            Grid.SetColumnSpan(action, compact ? 2 : 1);
            action.HorizontalAlignment = HorizontalAlignment.Left;
            action.Margin = compact ? new Thickness(0, 12, 0, 0) : new Thickness(20, 0, 0, 0);
        }
        Grid.SetRow(NetworkResultsFooterActions, compact ? 1 : 0);
        Grid.SetColumn(NetworkResultsFooterActions, compact ? 0 : 2);
        Grid.SetColumnSpan(NetworkResultsFooterActions, compact ? 3 : 1);
        NetworkResultsFooterActions.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        NetworkVisibleResultsText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = new GridLength(sidebarWidth);
        ContentHost.Margin = iconOnly ? new Thickness(8, 0, 8, 8) :
            narrow ? new Thickness(10, 0, 10, 10) : new Thickness(18, 0, 18, 18);
        NetworkDevicesColumn.Width = new GridLength(1, GridUnitType.Star);
        NetworkTopCardsColumnGap.Width = new GridLength(0);
        NetworkPairingColumn.Width = new GridLength(0);
        NetworkTopCardsRowGap.Height = new GridLength(0);
        NetworkTopCardsSecondRow.Height = new GridLength(0);
        Grid.SetRow(NetworkDevicesCard, 0);
        Grid.SetColumn(NetworkDevicesCard, 0);
        Grid.SetColumnSpan(NetworkDevicesCard, 3);
        NetworkDevicesCard.MaxHeight = double.PositiveInfinity;

        NetworkDeviceHeaderActionsRow.Height = stackedNetworkDeviceHeader ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(NetworkDeviceHeaderActions, stackedNetworkDeviceHeader ? 1 : 0);
        Grid.SetColumn(NetworkDeviceHeaderActions, stackedNetworkDeviceHeader ? 0 : 1);
        Grid.SetColumnSpan(NetworkDeviceHeaderActions, stackedNetworkDeviceHeader ? 2 : 1);
        NetworkDeviceHeaderActions.Margin = stackedNetworkDeviceHeader
            ? new Thickness(0, 10, 0, 0)
            : new Thickness(0);

        NetworkPageHeaderActionsRow.Height = stackedNetworkPageHeader ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(NetworkPageHeaderActions, stackedNetworkPageHeader ? 1 : 0);
        Grid.SetColumn(NetworkPageHeaderActions, stackedNetworkPageHeader ? 0 : 1);
        Grid.SetColumnSpan(NetworkPageHeaderActions, stackedNetworkPageHeader ? 2 : 1);
        Grid.SetColumnSpan(NetworkPageHeaderTitle, stackedNetworkPageHeader ? 2 : 1);
        NetworkPageHeaderActions.Margin = stackedNetworkPageHeader
            ? new Thickness(0, 10, 0, 0)
            : new Thickness(0);
        NetworkPageHeaderActions.HorizontalAlignment = stackedNetworkPageHeader
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;

        NetworkActionButtonsRow.Height = stackedNetworkActions ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(NetworkActionButtons, stackedNetworkActions ? 1 : 0);
        Grid.SetColumn(NetworkActionButtons, stackedNetworkActions ? 0 : 1);
        Grid.SetColumnSpan(NetworkActionButtons, stackedNetworkActions ? 2 : 1);
        NetworkActionButtons.Margin = stackedNetworkActions ? new Thickness(0, 9, 0, 0) : new Thickness(0);

        NetworkResultsToolsRow.Height = stackedNetworkResultTools ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(NetworkResultsTools, stackedNetworkResultTools ? 1 : 0);
        Grid.SetColumn(NetworkResultsTools, stackedNetworkResultTools ? 0 : 1);
        Grid.SetColumnSpan(NetworkResultsTools, stackedNetworkResultTools ? 2 : 1);
        NetworkResultsTools.Margin = stackedNetworkResultTools ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        NetworkActionHint.Visibility = ActualWidth < 860 ? Visibility.Collapsed : Visibility.Visible;
        NetworkStatusBar.Visibility = Visibility.Visible;

        NetworkResultNameColumn.MinWidth = 230;
        NetworkVersionsColumn.MinWidth = 210;
        UpdateFilterColumn.Width = new GridLength(iconOnly ? 130d : narrow ? 145d : 165d);
        ArrangeSelectionFooter();
        ToolsHeading.Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;
        SidebarHeading.Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;
        SidebarSourceCard.Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;
        HistoryHintBadge.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        NetworkPreviewBadge.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        RefreshDriverColumns();

        UpdateNavigationLabels();
    }

    private void UpdateNavigationLabels()
    {
        // These values depend on the current page/width, not the first localization snapshot.
        PageTitle.Text = LocalizationService.Translate(_currentPageTitle);
        var iconOnly = ActualWidth < 900;
        SetNavigationAppearance(HomeNav, "Home", iconOnly);
        SetNavigationAppearance(UpdatesNav, "Aggiornamenti", iconOnly);
        SetNavigationAppearance(SystemInfoNav, "Hardware", iconOnly);
        SetNavigationAppearance(HardwareNav, "Driver e chipset", iconOnly);
        SetNavigationAppearance(HistoryNav, "Cronologia", iconOnly);
        SetNavigationAppearance(NetworkNav, "Gestione rete", iconOnly);
        SetNavigationAppearance(SettingsNav, "Impostazioni", iconOnly);
        UpdateWindowControlLabels();
    }

    private void SetNavigationAppearance(System.Windows.Controls.Button button, string title, bool centered)
    {
        var label = LocalizationService.Translate(title);
        button.Content = centered ? string.Empty : label;
        var selected = _currentPageTitle == title;
        button.Tag = selected;
        button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        System.Windows.Automation.AutomationProperties.SetItemStatus(button,
            selected ? LocalizationService.Text("Pagina corrente", "Current page") : string.Empty);
        button.Padding = centered ? new Thickness(8, 10, 8, 10) : new Thickness(10, 10, 10, 10);
    }

    private void UpdateWindowControlLabels()
    {
        SetWindowControlLabel(MinimizeWindowButton, LocalizationService.Text("Riduci a icona", "Minimize"));
        SetWindowControlLabel(MaximizeWindowButton, WindowState == WindowState.Maximized
            ? LocalizationService.Text("Ripristina finestra", "Restore window")
            : LocalizationService.Text("Ingrandisci finestra", "Maximize window"));
        SetWindowControlLabel(CloseWindowButton, LocalizationService.Text("Chiudi", "Close"));
    }

    private static void SetWindowControlLabel(System.Windows.Controls.Button button, string label)
    {
        button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmSettingChange = 0x001A;
        const int wmThemeChanged = 0x031A;
        if ((msg == wmSettingChange || msg == wmThemeChanged) &&
            ThemeService.Normalize(_viewModel.Settings.ThemeMode) == "Sistema")
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ThemeService.Apply("Sistema");
                UpdateAppearanceTheme();
            }));
        }
        return IntPtr.Zero;
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.EnsureCreated();
        Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.LogsDirectory) { UseShellExecute = true });
    }

    private void StorageHealthCard_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        => ScrollPage(SystemInfoPage, e);

    private static void ScrollPage(ScrollViewer page, MouseWheelEventArgs e)
    {
        if (page.Visibility != Visibility.Visible || page.ScrollableHeight <= 0) return;
        page.ScrollToVerticalOffset(page.VerticalOffset - (e.Delta / 3d));
        e.Handled = true;
    }

    private bool ConfirmDriverTrial() => DecisionDialog.Ask(this,
        LocalizationService.Text("Modalità sperimentale", "Experimental mode"), LocalizationService.Text(
        $"Consentire una prova locale con un solo driver {(IntelTrialCatalog.RealtekBuild ? "Realtek Ethernet" : "Intel Wi-Fi o Ethernet")} alla volta? La rete potrebbe interrompersi. Il recupero manuale non è garantito. Servono una nuova scansione e una conferma per installare. La prova termina chiudendo l’app.",
        $"Allow a local trial of one {(IntelTrialCatalog.RealtekBuild ? "Realtek Ethernet" : "Intel Wi-Fi or Ethernet")} driver at a time? Network access may be interrupted. Manual recovery is not guaranteed. A new scan and confirmation are required to install. The trial ends when you close the app."),
        LocalizationService.Text("Attiva prova locale", "Enable local trial"));

    private async void OpenDriverRecovery(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || _driverRepairInProgress) return;
        try
        {
            var recovery = _viewModel.RunDriverRecoveryAsync();
            DriverSafety.Refresh(_viewModel.DriverTrial.Enabled);
            await recovery;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception)
        {
            DecisionDialog.Inform(this, "Update Center", LocalizationService.Text(
                "Impossibile aprire il recupero dei driver. Verifica i privilegi di amministratore.",
                "Could not open driver recovery. Check administrator privileges."));
        }
    }

    private async void RepairDriver_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || _driverRepairInProgress || sender is not Button { Tag: DriverProblemItem problem } repairButton ||
            !problem.CanManageDriverProblem)
            return;

        if (!problem.CanRepairWithInstalledDriver)
        {
            await RunScanFromProblemAsync(problem);
            return;
        }

        var confirmation = DecisionDialog.Ask(
            this, LocalizationService.Text("Riparazione driver con Windows", "Windows driver repair"),
            LocalizationService.Text(
                $"Update Center riapplicherà il pacchetto driver già registrato e scelto da Windows per:\n\n" +
                $"{problem.DeviceName}\n{problem.InstalledInfName}\n\n" +
                "Il dispositivo verrà riavviato e controllato nuovamente. Il pacchetto non verrà eliminato dal sistema. Continuare?",
                $"Update Center will reapply the driver package already registered and selected by Windows for:\n\n" +
                $"{problem.DeviceName}\n{problem.InstalledInfName}\n\n" +
                "The device will be restarted and checked again. The package will not be removed from the system. Continue?"),
            LocalizationService.Text("Ripara driver", "Repair driver"));
        if (!confirmation || _viewModel.IsBusy || _driverRepairInProgress) return;

        _driverRepairInProgress = true;
        repairButton.Content = LocalizationService.Text("Riparazione in corso…", "Repairing…");
        repairButton.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var result = await DriverRepairService.RunElevatedAsync(
                problem.DeviceId,
                problem.DeviceName,
                problem.InstalledInfName);
            DecisionDialog.Inform(this, result.Success
                    ? LocalizationService.Text("Driver riparato", "Driver repaired")
                    : LocalizationService.Text("Driver ancora da controllare", "Driver still needs checking"),
                LocalizationService.Translate(result.Message));
            await _viewModel.RefreshDriverDiagnosticsAsync();
        }
        catch (OperationCanceledException)
        {
            // L'utente ha annullato la richiesta amministratore.
        }
        catch (Exception ex)
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Riparazione driver", "Driver repair"),
                LocalizationService.Text($"Riparazione non riuscita:\n\n{ex.Message}", $"Repair failed:\n\n{ex.Message}"));
        }
        finally
        {
            Mouse.OverrideCursor = null;
            repairButton.ClearValue(ContentControl.ContentProperty);
            repairButton.ClearValue(UIElement.IsEnabledProperty);
            _driverRepairInProgress = false;
        }
    }

    private async Task RunScanFromProblemAsync(DriverProblemItem problem)
    {
        if (_viewModel.IsBusy) return;
        DecisionDialog.Inform(this, LocalizationService.Text("Ricerca driver", "Driver search"),
            LocalizationService.Text(
                $"Update Center cercherà un driver compatibile e verificato per {problem.DeviceName} tramite Windows Update e il catalogo ufficiale dei produttori.",
                $"Update Center will search for a compatible and verified driver for {problem.DeviceName} via Windows Update and the official vendor catalog."));
        if (_viewModel.IsBusy || _driverRepairInProgress || _preparingSummary) return;
        CloseDriverDetails();
        await _viewModel.ScanDriversOnlyAsync();
    }

    private async void ScheduledScanTimer_Tick(object? sender, EventArgs e)
    {
        if (_appUpdateDialogOpen || _scheduledScanRunning || _viewModel.IsBusy || !_viewModel.IsScheduledScanDue) return;
        _scheduledScanRunning = true;
        try
        {
            await RunScanAsync(navigateToResults: false);
        }
        finally
        {
            _scheduledScanRunning = false;
        }
    }

    private void InitializeNotificationIcon()
    {
        try
        {
            var executable = Environment.ProcessPath;
            var icon = string.IsNullOrWhiteSpace(executable)
                ? null
                : System.Drawing.Icon.ExtractAssociatedIcon(executable);
            _notifyIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = icon ?? System.Drawing.SystemIcons.Information,
                Text = "Update Center",
                Visible = _viewModel.Settings.NotifyWhenUpdatesAreAvailable
            };
            _notifyIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Show();
                Activate();
                ShowPage(UpdatesPage, "Aggiornamenti");
            }));
        }
        catch (Exception ex)
        {
            LogService.Write("Icona notifiche non disponibile.", ex);
        }
    }

    private void ShowUpdatesNotification()
    {
        if (_viewModel.IsBusy || !_viewModel.LastScanSucceeded) return;
        if (!_viewModel.Settings.NotifyWhenUpdatesAreAvailable ||
            _viewModel.AvailableCount == 0 || _notifyIcon is null)
            return;

        _notifyIcon.BalloonTipTitle = "Update Center";
        _notifyIcon.BalloonTipText = LocalizationService.IsEnglish
            ? $"{_viewModel.AvailableCount} updates are ready to review."
            : $"{_viewModel.AvailableCount} aggiornamenti disponibili da controllare.";
        _notifyIcon.BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(8000);
    }

    private void OpenSystemProtection_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("systempropertiesprotection.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Protezione sistema non aperta", "System Protection not opened"), ex.Message);
        }
    }

    private async void OpenProfilePage(string url)
    {
        if (DriverEvidenceCard.DataContext is not DriverInventoryItem row) return;
        await OpenApprovedPageAsync(url, () => ReferenceEquals(DriverEvidenceCard.DataContext,row) &&
            DriverDetailsPane.Visibility==Visibility.Visible && DriverInventoryGrid.Items.Contains(row));
    }

    private async void OpenVendorSupport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: VendorSupportItem { Tool: not null } app, Tag: string page } button)
        {
            AdvancedApplicationClick(button,app,page);
            return;
        }
        if (sender is not FrameworkElement { Tag: string target } element || !element.IsVisible) return;
        var context = element.DataContext;
        bool StillCurrent() => element.IsVisible && Equals(element.Tag,target) &&
            ReferenceEquals(element.DataContext,context) && (context switch
            {
                VendorSupportItem support => !support.IsInstalledApplication && support.Url==target &&
                    _viewModel.VendorTools.Contains(support),
                UpdateItem update => update.OfficialReleasePageUrl==target && _viewModel.Updates.Contains(update),
                MainViewModel vm => vm==_viewModel && target=="https://github.com/Illidan0S/UpdateCenter",
                _ => false
            });
        if (!StillCurrent()) return;
        if ((context is VendorSupportItem && target==DriverSupportPolicy.WindowsOptions) ||
            context is MainViewModel)
        {
            try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute=true }); }
            catch (Exception) { ShowSupportPageFailure(); }
            return;
        }
        await OpenApprovedPageAsync(target,StillCurrent);
    }

    private bool _supportPageBusy;
    private async Task OpenApprovedPageAsync(string target, Func<bool> current)
    {
        if (_supportPageBusy || !IsVisible || !current() || !DriverSupportPolicy.Allowed(target)) return;
        _supportPageBusy=true;
        try
        {
            bool verified=await DriverSupportPolicy.CheckPageAsync(target,CancellationToken.None);
            if (!IsVisible || !current()) return;
            if (!verified) { ShowSupportPageFailure(); return; }
            using var process=Process.Start(new ProcessStartInfo(target) { UseShellExecute=true });
        }
        catch (Exception) { if (IsVisible && current()) ShowSupportPageFailure(); }
        finally { _supportPageBusy=false; }
    }

    private void ShowSupportPageFailure() => DecisionDialog.Inform(this, "Update Center", LocalizationService.Text(
        "Pagina non aperta. Non è stato possibile verificare la destinazione.",
        "Page not opened. The destination could not be verified."));

    private void OpenTaskManager_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Gestione attività non aperta", "Task Manager not opened"), ex.Message);
        }
    }

    private async void CopyHardwareInfo_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var originalContent = button?.Content;
        try
        {
            if (button is not null)
            {
                button.IsEnabled = false;
                button.Content = LocalizationService.Text("Raccolta informazioni…", "Gathering info…");
            }
            _viewModel.HardwareInfo.MonitoringStatus = LocalizationService.Text("Raccolta delle informazioni hardware locali…", "Gathering local hardware information…");
            await _viewModel.EnsureQuickHardwareDataAsync();
            Clipboard.SetText(HardwareClipboardService.Build(
                _viewModel.HardwareInfo,
                _viewModel.DriverInventory,
                _viewModel.StorageDevices));
            _viewModel.HardwareInfo.MonitoringStatus = LocalizationService.Text("Riepilogo hardware copiato negli appunti.", "Hardware summary copied to clipboard.");
        }
        catch (Exception ex)
        {
            DecisionDialog.Inform(this, LocalizationService.Text("Copia non riuscita", "Copy failed"), ex.Message);
        }
        finally
        {
            if (button is not null)
            {
                button.Content = originalContent;
                button.IsEnabled = true;
            }
        }
    }

    private static CustomPopupPlacement[] PlaceHistoryDetailPopup(System.Windows.Size popupSize, System.Windows.Size targetSize, System.Windows.Point offset)
    {
        var horizontal = Math.Min(0, targetSize.Width - popupSize.Width);
        return
        [
            new CustomPopupPlacement(new System.Windows.Point(horizontal, targetSize.Height + 8), PopupPrimaryAxis.Vertical),
            new CustomPopupPlacement(new System.Windows.Point(horizontal, -popupSize.Height - 8), PopupPrimaryAxis.Vertical)
        ];
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!DecisionDialog.Ask(this, LocalizationService.Text("Cancella cronologia", "Clear history"),
            LocalizationService.Text("Cancellare le operazioni concluse? Le verifiche in sospeso e i log tecnici resteranno disponibili.",
                "Clear completed operations? Pending checks and technical logs will be kept."),
            LocalizationService.Text("Cancella operazioni concluse", "Clear completed operations"))) return;
        try { _viewModel.ClearConcludedHistory(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            LogService.Write("Cancellazione della cronologia non riuscita.", ex);
            DecisionDialog.Inform(this, LocalizationService.Text("Cronologia", "History"), LocalizationService.Text(
                "Impossibile salvare la modifica. La cronologia visibile è stata conservata.",
                "Could not save this change. The visible history was kept."));
        }
    }
}
