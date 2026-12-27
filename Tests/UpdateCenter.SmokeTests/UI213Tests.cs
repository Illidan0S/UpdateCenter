using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class UI213Tests
{
    internal static Task RunAsync()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Verify(); result.SetResult(); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromMinutes(3));
    }

    private static void Verify()
    {
        JsonStorage.SaveSettings(new AppSettings { ScanAtStartup = false, AutomaticScanInterval = "Off",
            CheckAppUpdatesAutomatically = false, NotifyWhenUpdatesAreAvailable = false });
        var app = VisualQaSafety.CreateApplication();
        LocalizationService.Initialize("it");
        ThemeService.Apply("Chiaro");
        TypographyService.Apply("Media");
        var vm = new MainViewModel(null!);
        var window = new MainWindow(null, vm);
        T Find<T>(string name) where T : class => (T)window.FindName(name);
        void Call(string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
        void Action(string method, string button) => Call(method, Find<Button>(button), new RoutedEventArgs());
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        void Reach(Button action, string label)
        {
            action.BringIntoView();
            Layout();
            var bounds = action.TransformToAncestor(window).TransformBounds(new Rect(action.RenderSize));
            Check(action.IsEnabled && action.Focusable && action.IsTabStop && action.IsVisible &&
                Equals(action.Content, label) && bounds.Width > 0 && bounds.Height > 0 &&
                bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= window.ActualWidth + 1 &&
                bounds.Bottom <= window.ActualHeight + 1, $"Unreachable {label} · {action.Content} · {bounds}");
        }
        // All startup, installer, remote, hardware and write handlers stay detached.
        VisualQaSafety.Attach(window);
        try
        {
            window.ShowInTaskbar = window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -20000;
            var grid = Find<DataGrid>("UpdatesGrid");
            var risk = Item("Futuremark SystemInfo", risk: true);
            risk.Status = "Conferma richiesta";
            var appA = Item("Alpha");
            var appB = Item("Zulu");
            var add = typeof(MainViewModel).GetMethod("AddUpdates", BindingFlags.Instance | BindingFlags.NonPublic)!;
            add.Invoke(vm, [new[] { risk, appA, appB }]);
            window.Width = 1240;
            window.Height = 790;
            window.Show();
            Decision213Tests.Run(window);
            Layout();
            Call("ShowPage", Find<Grid>("UpdatesPage"), "Aggiornamenti");
            Layout();
            Capture(window, "it-three-rows");
            Check(!Find<Expander>("BlockedUpdatesExpander").IsVisible &&
                Find<TextBlock>("UpdateAvailabilityText").Text == "3 aggiornamenti disponibili",
                "The empty excluded section must be hidden in compact mode.");
            var texts = Visuals<TextBlock>(grid).Where(t => t.IsVisible && t.DataContext == risk).ToArray();
            foreach (var label in new[] { risk.Name, "5.88.1377.0 → 5.94.1571.0 · winget", risk.Status })
            {
                var cell = texts.Single(t => t.Text == label);
                var probe = new TextBlock { Text = label, FontFamily = cell.FontFamily,
                    FontWeight = cell.FontWeight, FontSize = cell.FontSize };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Check(cell.ActualWidth + 3 >= probe.DesiredSize.Width,
                    $"Compact text clipped at 1240x790: {label}, {cell.ActualWidth} < {probe.DesiredSize.Width}");
            }
            Check(texts.All(t => t.Text != "Conferma"), "The confirmation message is repeated.");
            var blocked = Item("ZZZ blocked");
            blocked.CanInstall = false;
            var vendor = new UpdateItem { Id = "Driver.QA", Name = "Zeta driver QA", Kind = UpdateKind.Driver, Source = "QA", InstalledVersion = "1.0", AvailableVersion = "2.0",
                DriverInstallMode = DriverInstallModes.OfficialInfPackage, IsSelected = false };
            add.Invoke(vm, [new[] { blocked, vendor }]);
            Layout();
            Check(grid.Items.Count == 4 && grid.Items[0] == appA && grid.Items[1] == appB &&
                grid.Items[2] == risk && grid.Items[3] == vendor, "Individual group must follow ordinary rows.");
            Check(vm.SelectedCount == 0 && !Find<Button>("InstallUpdatesButton").IsEnabled, "An empty selection should not open review.");
            Action("SelectAll_Click", "SelectUpdatesButton");
            Check(vm.SelectedItems.SequenceEqual(new[] { appA, appB }) && !risk.IsSelected && !vendor.IsSelected && !blocked.IsSelected,
                "Bulk inclusion selected a protected or blocked update.");
            Layout();
            Capture(window, "it-selection");
            var checkbox = Visuals<CheckBox>(grid).Single(x => x.DataContext == risk);
            Check(AutomationProperties.GetHelpText(checkbox) == risk.SelectionWarning && risk.SelectionWarning.Contains("reinstallare") &&
                Visuals<TextBlock>(grid).Any(x => x.Text == risk.SelectionWarning && x.IsVisible && x.ActualHeight > 0),
                "The removal warning must be visible and keyboard accessible.");
            checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Check(vm.SelectedCount == 3 && risk.IsSelected, "Individual decision was ignored.");
            vm.SearchText = "Alpha";
            Action("DeselectAll_Click", "DeselectUpdatesButton");
            Layout();
            Check(!appA.IsSelected && appB.IsSelected && risk.IsSelected && vm.HiddenSelectionCount == 2 &&
                Find<Button>("ShowHiddenButton").IsVisible, "A filter change lost invisible decisions.");
            Action("SelectAll_Click", "SelectUpdatesButton");
            Check(appA.IsSelected && risk.IsSelected && appB.IsSelected && vm.HiddenSelectionCount == 2,
                "Selecting visible standards affected other groups.");
            Action("ShowHidden_Click", "ShowHiddenButton");
            Layout();
            Check(grid.Items.Count == 4 && !vm.HasHiddenSelection && vm.SelectedCount == 3,
                "Revealing filtered choices changed the selection.");
            Action("DeselectAll_Click", "DeselectUpdatesButton");
            Check(vm.SelectedItems.SequenceEqual(new[] { risk }), "Bulk exclusion must respect the individual decision.");
            risk.CanInstall = false;
            Check(!vm.CanUpdate && !risk.IsSelected && vm.BlockedUpdatesView.Contains(risk), "Eligibility loss did not revoke selection.");
            risk.CanInstall = true;
            Check(!risk.IsSelected, "Eligibility restoration must not restore a previous risk decision.");

            foreach (var language in new[] { "it", "en" })
            foreach (var theme in new[] { "Chiaro", "Scuro" })
            foreach (var width in new[] { 720, 1240 })
            {
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply("Grande");
                Call("UpdateAppearanceTheme");
                LocalizationService.ApplyTo(window);
                vm.NotifyLanguageChanged();
                window.Width = width;
                window.Height = width == 720 ? 500 : 790;
                vm.SearchText = "";
                var advanced = Find<CheckBox>("AdvancedUpdates");
                foreach (var enabled in new[] { true, false })
                {
                    advanced.IsChecked = enabled;
                    Call("AdvancedUpdates_Click", advanced, new RoutedEventArgs());
                    Layout();
                    Check(grid.Columns[2].Visibility == (enabled ? Visibility.Visible : Visibility.Collapsed) &&
                        Find<DataGrid>("BlockedUpdatesGrid").Columns[2].Visibility == grid.Columns[2].Visibility,
                        "Advanced mode must apply to both grids.");
                }
                appB.IsSelected = risk.IsSelected = true;
                vm.SearchText = "Alpha";
                Layout();
                Check(Find<TextBlock>("SelectionSummaryText").Text.Contains(language == "it" ? "fuori filtro" : "hidden by filters"),
                    "Hidden selection count is missing or untranslated.");
                if (width == 720 && theme == "Scuro") Capture(window, language + "-filtered");
                var review = Find<Button>("InstallUpdatesButton");
                var bounds = review.TransformToAncestor(window).TransformBounds(new Rect(review.RenderSize));
                Check(review.IsEnabled && Equals(review.Content, language == "it" ? "Rivedi selezione" : "Review selection") &&
                    bounds.Right <= window.ActualWidth + 1 && bounds.Bottom <= window.ActualHeight + 1,
                    "Review action is clipped, disabled or untranslated.");
                var it = language == "it";
                Reach(Find<Button>("SnoozedUpdatesButton"), it ? "Rimandati" : "Deferred");
                Reach(Visuals<Button>(grid).Single(b => b.Name == "SnoozeUpdateButton" && b.Tag == appA), it ? "Rimanda" : "Defer");
                Action("ShowHidden_Click", "ShowHiddenButton");
                Layout();
                Check(Visuals<TextBlock>(grid).Any(t => t.Text == risk.SelectionWarning) &&
                    risk.SelectionWarning.Contains(language == "it" ? "reinstallare" : "reinstall"),
                    "The individual warning did not survive a live language change.");
                Call("ShowPage", Find<Grid>("HistoryPage"), "Cronologia");
                Layout();
                Reach(Find<Button>("HistoryChangesButton"), it ? "Cosa è cambiato" : "What changed");
                // Swap the test surfaces directly. Navigating into Hardware normally
                // starts a physical inventory timer, which must stay off in this fixture.
                Find<Grid>("HistoryPage").Visibility = Visibility.Collapsed;
                Find<ScrollViewer>("SystemInfoPage").Visibility = Visibility.Visible;
                Layout();
                var panel = Find<WindowsStatusPanel>("WindowsChecks");
                Reach((Button)panel.FindName("Check"), it ? "Controlla Windows" : "Check Windows");
                Reach((Button)panel.FindName("Open"), it ? "Apri Windows Update" : "Open Windows Update");
                Call("ShowPage", Find<Grid>("UpdatesPage"), "Aggiornamenti");
                Layout();
            }
            Console.WriteLine("PASS UI 2.1.3 · grouped selection, filters, hidden choices, warnings, advanced mode, IT/EN, small & large layouts");
        }
        finally { window.Close(); app.Shutdown(); }
    }

    private static void Capture(MainWindow window, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine("_output", "ui-213"));
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render((Visual)window.Content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(folder.FullName, name + ".png"));
        encoder.Save(output);
    }

    private static UpdateItem Item(string name, bool risk = false) => new()
    {
        Id = "Fixture." + name, Name = name, Kind = UpdateKind.Software, Source = "winget",
        InstalledVersion = risk ? "5.88.1377.0" : "1.2", AvailableVersion = risk ? "5.94.1571.0" : "2.0",
        RequiresRiskConfirmation = risk, IsSelected = false
    };

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
