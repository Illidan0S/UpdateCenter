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

// Only UI state transitions. No scan providers, installer or network services.
internal static class ScanAndRiskUiTests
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
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var baseline = Environment.GetEnvironmentVariable("UPDATECENTER_VISUAL_BASELINE") == "1";
        var app = VisualQaSafety.CreateApplication();
        LocalizationService.Initialize("it");
        ThemeService.Apply("Chiaro");
        TypographyService.Apply("Media");
        var vm = new MainViewModel(null!);
        var window = new MainWindow(null, vm) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        VisualQaSafety.Attach(window);
        T Find<T>(string name) where T : class => (T)window.FindName(name);
        void Set(string name, object value) => typeof(MainViewModel).GetProperty(name)!.SetValue(vm, value);
        void Report(string key, string state)
        {
            var report = typeof(MainViewModel).GetMethod("Report", flags)!;
            var p = report.GetParameters();
            report.Invoke(vm, [Enum.Parse(p[0].ParameterType, key), Enum.Parse(p[1].ParameterType, state), ""]);
        }
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        void Show(string page)
        {
            typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window,
                [window.FindName(page), page == "HomePage" ? "Home" : "Aggiornamenti"]);
            typeof(MainWindow).GetMethod("ApplyResponsiveLayout", flags)!.Invoke(window, null);
            Layout();
        }
        void Capture(string name)
        {
            var folder = Directory.CreateDirectory(Path.Combine("_output", "scan-risk-ui"));
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render((Visual)window.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder.FullName, name + ".png"));
            encoder.Save(file);
        }
        try
        {
            window.Width = 1366; window.Height = 768;
            window.Show();
            var grid = Find<DataGrid>("UpdatesGrid");
            var risks = new[] { "Arcade Tools", "Northwind Input", "Studio Community Edition 2025.2.5", "Workbench Launcher" }
                .Select((name, i) => new UpdateItem { Name = name, Id = $"Fixture.Tool{i}", Kind = UpdateKind.Software,
                    Source = "winget", InstalledVersion = "5.88.1377.0", AvailableVersion = "5.94.1571.0",
                    RequiresRiskConfirmation = true, IsSelected = false, Status = "Conferma richiesta",
                    ResultDetails = LocalizationService.InstallerRemovalRiskMessage }).ToArray();
            foreach (var (language, theme, width, height) in new[] {
                ("it", "Chiaro", 1366, 768), ("en", "Scuro", 1366, 768),
                ("it", "Scuro", 720, 500), ("en", "Chiaro", 720, 500) })
            {
                var name = $"{language}-{theme}-{width}";
                vm.Updates.Clear();
                vm.SearchText = "";
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply(width < 900 ? "Grande" : "Media");
                typeof(MainWindow).GetMethod("UpdateAppearanceTheme", flags)!.Invoke(window, null);
                LocalizationService.ApplyTo(window);
                vm.NotifyLanguageChanged();
                window.Width = width; window.Height = height;
                Set("IsBusy", true); Set("IsScanRunning", true); Set("IsProgressIndeterminate", true);
                Set("StatusText", LocalizationService.Text("Scansione in corso", "Scan in progress"));
                Set("CurrentItemText", LocalizationService.Text("Ricerca degli aggiornamenti software…", "Searching for software updates…"));
                foreach (var key in new[] { "Hardware", "Catalog", "Manufacturer" }) Report(key, "Complete");
                Report("Runtime", "Waiting"); Report("Storage", "Waiting");
                Report("Software", "Running"); Report("Windows", "Running");
                Show("HomePage");
                Capture($"home-{name}");
                var summary = Find<TextBlock>("HomeScanProgressSummary");
                var bar = Find<ProgressBar>("HomeProgress");
                Console.WriteLine($"{name} Home scan summary: {summary?.Text ?? "(absent)"}, bar width {bar.ActualWidth:F0} DIP");
                if (!baseline)
                {
                    Check(summary is { IsVisible: true, TextWrapping: TextWrapping.Wrap, ActualHeight: > 0 } &&
                        summary.Text == vm.ScanSourcesSummary && summary.Text.Contains("3/7") && summary.Text.Contains("Windows Update") &&
                        AutomationProperties.GetLiveSetting(summary) == AutomationLiveSetting.Polite &&
                        bar.IsVisible && bar.IsIndeterminate && Find<Button>("HomeCancelButton").IsVisible, "Missing Home scan activity.");
                    Check(Descendants<TextBlock>(Find<ScrollViewer>("HomePage")).Count(t =>
                        t.IsVisible && t.Text == vm.ScanSourcesSummary) == 1, "Duplicate activity in Last completed scan.");
                    Report("Windows", "Complete"); Report("Runtime", "Incomplete"); Layout();
                    Check(summary!.Text == vm.ScanSourcesSummary && summary.Text.Contains("4/7") &&
                        summary.Text.Contains("Runtime") && !summary.Text.Contains("Windows Update"), "Stale progress or source.");
                    Report("Runtime", "Waiting"); Report("Software", "Interrupted"); Layout();
                    Check(summary.Text == vm.ScanSourcesSummary, "Interruption not reflected.");
                }
                Set("IsProgressIndeterminate", false); Set("IsScanRunning", false); Set("IsBusy", false);
                Set("ShowUpdatesActivity", false); Layout();
                if (!baseline) Check(!summary!.IsVisible && Find<TextBlock>("HomeCurrentItemText").IsVisible, "Stale scan on Home.");
                foreach (var risk in risks)
                {
                    risk.Status = LocalizationService.Text("Conferma richiesta", "Confirmation required");
                    risk.IsSelected = true;
                    risk.RefreshLocalizedProperties();
                }
                typeof(MainViewModel).GetMethod("AddUpdates", flags)!.Invoke(vm, [risks]);
                Show("UpdatesPage");
                Capture($"risk-{name}");
                var warnings = Descendants<TextBlock>(grid).Where(t => t.IsVisible && t.Text == risks[0].SelectionWarning).ToArray();
                var scroll = Descendants<ScrollViewer>(grid).First();
                var cells = Descendants<CheckBox>(grid).Where(c => c.IsVisible && c.DataContext is UpdateItem).ToArray();
                Console.WriteLine($"{name} warnings {warnings.Length}, horizontal scroll {scroll.ScrollableWidth:F0} DIP, " +
                    $"rows {string.Join(", ", Descendants<DataGridRow>(grid).Where(r => r.IsVisible).Select(r => r.ActualHeight.ToString("F0")))} DIP");
                if (baseline) continue;
                Check(warnings.Length == 1 && warnings[0].ActualHeight > 0 && warnings[0].TextWrapping == TextWrapping.Wrap,
                    "Removal warning missing, duplicated or clipped.");
                Check(scroll.ScrollableWidth <= 1, "Risk section caused horizontal scrolling in compact view.");
                Check(cells.Length > 0 && cells.All(c => c.IsEnabled && c.Focusable && c.IsTabStop &&
                    AutomationProperties.GetHelpText(c) == risks[0].SelectionWarning), "Risk controls lost accessible warning.");
                var details = Descendants<Button>(grid).First(b => b.IsVisible && b.Name == "UpdateStatusButton");
                var inspected = (UpdateItem)details.DataContext;
                var texts = Descendants<TextBlock>(details).Where(t => t.IsVisible).ToArray();
                Check(details.Focusable && details.IsTabStop && AutomationProperties.GetHelpText(details) == inspected.ResultDetails &&
                    texts.Any(t => t.Text == inspected.Status && t.TextTrimming == TextTrimming.None) &&
                    texts.Any(t => t.Text == LocalizationService.Text("Possibile rimozione", "May uninstall first")),
                    "Per-app reason unavailable, short risk text missing or status clipped.");
                if (width < 900)
                {
                    details.BringIntoView();
                    Layout();
                    Capture($"risk-detail-{name}");
                }
                inspected.Status = "Errore";
                inspected.ResultDetails = "QA failure";
                Layout();
                Check(Descendants<TextBlock>(details).Any(t => t.IsVisible && t.Text == "QA failure"),
                    "A generic risk summary replaced the actual failure.");
                inspected.Status = LocalizationService.Text("Conferma richiesta", "Confirmation required");
                inspected.ResultDetails = LocalizationService.InstallerRemovalRiskMessage;
                Layout();
                cells[0].SetCurrentValue(ToggleButton.IsCheckedProperty, false); Layout();
                Check(!((UpdateItem)cells[0].DataContext).IsSelected && risks.Count(r => r.IsSelected) == 3,
                    "A single checkbox changed other choices.");
                vm.SearchText = "Arcade"; Layout();
                Check(grid.Items.Count == 1 && Descendants<TextBlock>(grid).Count(t => t.IsVisible &&
                    t.Text == risks[0].SelectionWarning) == 1, "Warning lost after filtering.");
                vm.SearchText = ""; Layout();
                if (width > 900)
                {
                    var vendor = new UpdateItem { Id = "Driver.QA", Name = "Zeta driver", Kind = UpdateKind.Driver,
                        DriverInstallMode = DriverInstallModes.OfficialInfPackage, Source = "QA", IsSelected = false };
                    typeof(MainViewModel).GetMethod("AddUpdates", flags)!.Invoke(vm, [new[] { vendor }]);
                    Layout();
                    Check(Descendants<TextBlock>(grid).Any(t => t.IsVisible && t.Text == vendor.SelectionWarning) &&
                        Descendants<TextBlock>(grid).Count(t => t.IsVisible && t.Text == risks[0].SelectionWarning) == 1,
                        "A different warning was lost or misattributed.");
                    vm.SearchText = "Zeta"; Layout();
                    Check(!Descendants<TextBlock>(grid).Any(t => t.IsVisible && t.Text == risks[0].SelectionWarning),
                        "Driver-only group retains software warning.");
                    vm.SearchText = "";
                }
            }
            Console.WriteLine(baseline ? "Baseline captures only." :
                "PASS Home scan activity, transitions and per-group risk warnings, IT/EN. No providers invoked.");
        }
        finally { window.Close(); app.Shutdown(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T result) yield return result;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }
}
