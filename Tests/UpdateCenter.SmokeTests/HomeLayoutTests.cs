using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static DialogUiFixture;
using static RunnerWaitTests;

internal static class HomeLayoutTests
{
    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = VisualQaSafety.CreateApplication();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    Console.WriteLine("Detached Home directory: " + Path.GetFileName(AppPaths.DataDirectory));
                    var markup = ReadHome();
                    foreach (var language in new[] { "it", "en" })
                    foreach (var theme in new[] { "Chiaro", "Scuro" })
                    foreach (var size in new[] { "Media", "Grande" })
                    {
                        LocalizationService.Initialize(language);
                        ThemeService.Apply(theme);
                        TypographyService.Apply(size);
                        Verify(markup, $"{language}-{theme}-{size}");
                    }
                }
                finally { app.Shutdown(); }
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // The eight localization/theme/scale combinations include 4K PNG rendering.
        // Bound hangs independently from the per-scenario geometry assertions.
        Check(thread.Join(TimeSpan.FromMinutes(10)), "Home layout tests timed out");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static string ReadHome()
    {
        // Use the product markup without constructing MainWindow, loading the
        // network controller, raising Loaded or installing any native actions.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MainWindow.xaml"))) dir = dir.Parent;
        var window = XDocument.Load(Path.Combine(dir!.FullName, "MainWindow.xaml")).Root!;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var ns = window.Name.Namespace;
        var frame = window.Element(ns + "Border")!;
        var host = frame.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ContentHost");
        host.Elements().Where(e => (string?)e.Attribute(x + "Name") != "HomePage").Remove();
        var actions = new Dictionary<string, string>
        {
            ["HomeScanButton"] = "Scan_Click", ["HomeCancelButton"] = "CancelScan_Click",
            ["HomeAppUpdateButton"] = "OpenAppUpdate_Click", ["HomeViewUpdatesButton"] = "OpenUpdates_Click"
        };
        foreach (var (name, handler) in actions)
            Check(host.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name).Attribute("Click")?.Value == handler,
                $"Changed Home action: {name}");
        frame.DescendantsAndSelf().Attributes("Click").Remove();
        frame.AddFirst(new XElement(ns + "Border.Resources", window.Element(ns + "Window.Resources")!.Elements()));
        return new XElement(frame.Name, window.Attributes().Where(a => a.IsNamespaceDeclaration),
            window.Attribute("UseLayoutRounding"), window.Attribute("SnapsToDevicePixels"),
            window.Attribute("TextOptions.TextFormattingMode"), frame.Attributes(), frame.Nodes()).ToString();
    }

    private static void Verify(string markup, string sample)
    {
        var root = (Border)XamlReader.Parse(markup, new ParserContext
        {
            BaseUri = new Uri("pack://application:,,,/UpdateCenter;component/MainWindow.xaml")
        });
        T Get<T>(string name) where T : class => (T)root.FindName(name);
        var page = Get<ScrollViewer>("HomePage");
        var home = Get<FrameworkElement>("HomeContent");
        MainWindow.UpdateSettingsCardTheme(home, "Settings");
        var vm = new MainViewModel(null!, RejectingAppService());
        root.DataContext = vm;
        Get<TextBlock>("VersionText").Text = "v" + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        Get<Button>("HomeNav").Tag = true;
        LocalizationService.ApplyTo(root);
        var scan = Get<Button>("HomeScanButton");
        var cancel = Get<Button>("HomeCancelButton");
        var updates = Get<Button>("HomeViewUpdatesButton");
        var notice = Get<Button>("HomeAppUpdateButton");
        var status = Get<Border>("HomeStatusCard");
        var last = Get<StackPanel>("HomeLastScanDetails");
        var scanned = Get<TextBlock>("HomeScannedCount");

        int lastWidth = -1;
        void SetShellWidth(int width)
        {
            if (width == lastWidth) return;
            lastWidth = width;
            // Mirror the current shell margins without activating its other pages.
            bool icons = width < 900;
            Get<ColumnDefinition>("SidebarColumn").Width = new GridLength(icons ? 76 : width < 1000 ? 205 : width < 1120 ? 230 : 260);
            int margin = icons ? 8 : width < 1000 ? 10 : 18;
            Get<Grid>("ContentHost").Margin = new Thickness(margin, 0, margin, margin);
            Get<FrameworkElement>("SidebarHeading").Visibility = Get<FrameworkElement>("SidebarSourceCard").Visibility =
                Get<FrameworkElement>("ToolsHeading").Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
            foreach (var nav in new[] { "HomeNav", "UpdatesNav", "SystemInfoNav", "HardwareNav", "HistoryNav", "NetworkNav", "SettingsNav" })
            {
                var button = Get<Button>(nav);
                button.Padding = icons ? new Thickness(8, 10, 8, 10) : new Thickness(10, 10, 10, 10);
                button.Tag = nav == "HomeNav";
                button.ToolTip ??= button.Content;
                button.Content = icons ? "" : button.ToolTip;
            }
        }

        void Layout(int width, int height)
        {
            SetShellWidth(width);
            for (int pass = 0; pass < 3; pass++)
            {
                root.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                if (pass > 0 && root.IsMeasureValid && root.IsArrangeValid) break;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
            }
            Check(PresentationSource.FromVisual(root) is null && page.ExtentWidth <= page.ViewportWidth + 1,
                "Unexpected native window or horizontal overflow");
        }

        MainWindow.AttachHomeLayout(page);
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        Layout(3440, 1440);
        Check(scan.IsEnabled && cancel.Visibility == Visibility.Collapsed && Get<TextBlock>("HomeAvailableCount").Text == "0",
            "Incorrect initial Home state");
        if (sample == "it-Chiaro-Media") Save(root, sample + "-empty");
        vm.Settings.LastScanUtc = new DateTime(2026, 12, 19, 10, 15, 0, DateTimeKind.Utc);
        vm.Settings.LastCompleteScanUtc = vm.Settings.LastScanUtc;
        vm.Settings.LastScanAttemptUtc = vm.Settings.LastScanUtc;
        vm.Settings.LastDriverScanUtc = vm.Settings.LastScanUtc;
        typeof(MainViewModel).GetField("_hasCurrentScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, true);
        // Reproduce the 21:9 queue with review-only items interleaved before the first actionable alternative.
        string[] software = ["Antigravity", "Bionic", "Cursor (User)", "Docker Desktop", "Driver Easy", "DSH Desktop",
            "GitHub CLI", "Google Chrome", "LM Studio", "Microsoft PowerToys", "Microsoft Visual Studio Code",
            "Mozilla Firefox", "Notepad++", "OBS Studio", "PowerShell", "Python", "ShareX", "VLC", "Windows Terminal",
            "WinMerge", "Zoom Workplace"];
        string[] optional = ["Arduino CLI", "Contoso Audio", "Contoso Desktop", "Contoso Editor", "Contoso Studio"];
        var queue = Enumerable.Range(1, 47).Select(i => new UpdateItem
        {
            Id = $"Queue.{i}", Name = i <= 21 ? software[i - 1] : i <= 42 ? $"Manual {i}" : optional[i - 43],
            Kind = UpdateKind.Software, InstalledVersion = $"1.{i}.0", AvailableVersion = $"1.{i}.2",
            Source = "winget", CanInstall = i <= 21 || i > 42, IsSelected = i <= 21,
            RequiresRiskConfirmation = i == 43, HasUnverifiedInstallerMetadata = i % 5 < 4,
            Status = i == 43 ? LocalizationService.Text("Conferma richiesta", "Confirmation required") : "Da aggiornare"
        }).ToArray();
        Call(vm, "AddUpdates", (object)queue);
        Set(vm, "ScannedCount", 227);
        Set(vm, "Progress", 100d);
        Set(vm, "StatusText", LocalizationService.Text("47 aggiornamenti disponibili", "47 updates available"));
        Set(vm, "CurrentItemText", LocalizationService.Text("Scansione completata. I risultati sono pronti per la verifica.",
            "Scan completed. The results are ready for review."));
        Call(vm, "OnPropertyChanged", "LastCompleteScanLabel");
        var selectedRows = Get<ItemsControl>("HomeSelectionPreview");
        var alternatives = Get<ItemsControl>("HomeOtherPreview");
        Layout(3434, 1385);
        if (sample is "it-Chiaro-Media" or "en-Scuro-Grande") Save(root, sample + "-queue");
        Console.WriteLine($"{sample} queue: {selectedRows.Items.Count} selected, {alternatives.Items.Count} other, scroll={page.ScrollableHeight}");
        Check(alternatives.Items.Cast<UpdateItem>().SequenceEqual(queue.Skip(42)) &&
            !queue[42].IsSelected && vm.AvailableCount == 47 && vm.SelectedCount == 21,
            "The Home queue reserves space for manual updates or loses actionable alternatives");
        Check(selectedRows.Items.Cast<UpdateItem>().SequenceEqual(queue.Take(21)) &&
            page.ScrollableHeight == 0 && Bounds(Get<Border>("HomeOtherCard")).Bottom <= Bounds(page).Bottom,
            "21 selected updates and five actionable alternatives must fit the 21:9 viewport");
        Check(Visuals<TextBlock>(alternatives).Any(t => t.Text == queue[42].PriorityLabel && t.ActualHeight > 0) &&
            Visuals<TextBlock>(selectedRows).Any(t => t.Text == "winget" && t.ActualHeight > 0),
            "Confirmation or source missing in the dense preview");
        Check(Visuals<TextBlock>(alternatives).Any(t => t.ActualHeight > 0 &&
            t.Text == (sample.StartsWith("it-") ? "Conferma richiesta" : "Confirmation required")),
            "Untranslated confirmation status on the Home");
        var available = Get<TextBlock>("HomeAvailableCount");
        bool ShowsCounts(int eligible, int total) => available.Text == eligible.ToString() &&
            Visuals<TextBlock>((Panel)available.Parent).Any(t => t.Visibility == Visibility.Visible &&
                t.ActualWidth > 0 && t.ActualHeight > 0 && t.Text == LocalizationService.Text(
                    $"Rilevati {total} · Solo verifica {total - eligible}", $"Detected {total} · Review only {total - eligible}"));
        Check(ShowsCounts(26, 47) &&
            Visuals<TextBlock>((Panel)available.Parent).Any(t => t.Text == LocalizationService.Text("Aggiornabili dall’app", "Updatable in the app")) &&
            Get<TextBlock>("HomeSelectionHeading").Text == LocalizationService.Text("Aggiornamenti selezionati · 21", "Selected updates · 21") &&
            Get<TextBlock>("HomeOtherHeading").Text == LocalizationService.Text("Altri aggiornamenti selezionabili · 5", "Other selectable updates · 5"),
            "The main Home metric and headings must count only actionable updates on ultrawide");
        Check(Visuals<TextBlock>(Get<Border>("HomeSelectionCard")).Any(t =>
            t.Text == LocalizationService.Text("Fonte", "Source") && t.ActualWidth > 0) &&
            Visuals<TextBlock>(alternatives).Any(t => t.Text == queue[42].PriorityLabel &&
                AutomationProperties.GetHelpText(t) == queue[42].PriorityDescription && t.ToolTip?.ToString() == queue[42].PriorityDescription),
            "Dense Home is missing the source heading or accessible risk explanation");
        Layout(2560, 1080);
        Check(selectedRows.Items.Count >= 12 && alternatives.Items.Count == 5 && page.ScrollableHeight == 0,
            "Shorter panoramic Home does not prioritize selected updates");
        queue[21].CanInstall = true;
        Layout(2560, 1080);
        Check(ShowsCounts(27, 47) && alternatives.Items.Count == 5 && alternatives.Items[0] == queue[21] &&
            Get<TextBlock>("HomeOtherHeading").Text.Contains(LocalizationService.Text("5 di 6", "5 of 6")),
            "A truncated list must count selectable alternatives only");
        queue[21].CanInstall = false;
        Layout(1920, 1080);
        Check(ShowsCounts(26, 47) && selectedRows.Items.Count == 5 && alternatives.Items.Count == 0 && vm.SelectedCount == 21,
            "Compact preview changed the queue");
        Layout(3440, 1440);
        foreach (var item in queue.Skip(42)) item.CanInstall = false;
        Layout(3440, 1440);
        Check(selectedRows.Items.Count == 21 && alternatives.Items.Count == 0 &&
            Get<Border>("HomeOtherCard").Visibility == Visibility.Collapsed, "Empty second table still visible");
        foreach (var item in queue.Take(21)) item.CanInstall = false;
        Layout(3440, 1440);
        Check(ShowsCounts(0, 47) && selectedRows.Items.Count == 0 && alternatives.Items.Count == 0 &&
            Bounds(last).Left > Bounds(status).Right && vm.AvailableCount == 47,
            "No eligible update should leave an empty column or remove the scan results");
        vm.Updates.Clear();
        vm.NotifyCounts();
        var items = Items(7);
        var names = new[] { "Antigravity", "Arduino CLI", "Comfy Desktop", "Google Chrome", "GitHub CLI", "Contoso Runtime", "Contoso Audio" };
        for (int i = 0; i < items.Count; i++)
            items[i] = new UpdateItem { Id = $"Fixture.Home.{i}", Name = names[i], Kind = i < 5 ? UpdateKind.Software :
                i == 5 ? UpdateKind.Runtime : UpdateKind.Driver, InstalledVersion = "1.0", AvailableVersion = "2.0",
                CanInstall = i != 6, IsSelected = i < 5, Source = "QA",
                IsImportant = i == 2, RequiresRestart = i == 3, Status = i == 6 ? "Da verificare" : "Da aggiornare" };
        Call(vm, "AddUpdates", items);
        Set(vm, "ScannedCount", 168);
        Set(vm, "Progress", 100d);
        Set(vm, "StatusText", LocalizationService.Text("7 aggiornamenti disponibili", "7 updates available"));
        Set(vm, "CurrentItemText", LocalizationService.Text("Scansione completata. I risultati sono pronti per la verifica.",
            "Scan completed. The results are ready for review."));
        Call(vm, "OnPropertyChanged", "LastCompleteScanLabel");
        Layout(3440, 1440);
        if (sample is "it-Chiaro-Media" or "en-Scuro-Grande") Save(root, sample + "-wide");
        Console.WriteLine($"{sample} 3440x1440: Home={home.ActualWidth:0}, viewport={page.ViewportWidth:0}, " +
            $"status={Bounds(status).Left:0}..{Bounds(status).Right:0}, last scan left={Bounds(last).Left:0}");
        var preview = Get<ItemsControl>("HomeSelectionPreview");
        Check(preview is not null && preview.Items.Cast<UpdateItem>().SequenceEqual(vm.SelectedItems),
            "No read-only preview matching the Home selection");
        var card = Get<Border>("HomeSelectionCard");
        var metrics = Get<TextBlock>("HomeSelectedCount");
        var hero = (Border)((StackPanel)((WrapPanel)scan.Parent).Parent).Parent;
        void VerifyWide(int width, int height)
        {
            Layout(width, height);
            Check(Math.Abs(Bounds(hero).Top - Bounds(page).Top) < 1 &&
                Math.Abs(Bounds(card).Top - Bounds(hero).Top) < 1 &&
                Bounds(card).Left > Bounds(status).Right && Bounds(last).Left < Bounds(status).Right &&
                Bounds(updates).Right <= Bounds(status).Right && Bounds(last).Top > Bounds(metrics).Bottom,
                "Panoramic Home must align controls at the top left and the table at the top right");
            Check(hero.ActualHeight <= 232 && status.ActualHeight <= 202 && status.ActualWidth < page.ViewportWidth * .4 &&
                status.ActualWidth >= 620 && page.ScrollableHeight == 0 && Bounds(card).Bottom <= Bounds(page).Bottom,
                "Oversized summary or clipped preview");
            var other = Get<ItemsControl>("HomeOtherPreview");
            Check(other != null && other.Items.Cast<UpdateItem>().SequenceEqual(new[] { items[5] }) &&
                !other.Focusable && !Visuals<Button>(other).Any() && Bounds(other).Top > Bounds(card).Bottom,
                "Missing separate read-only review of unselected updates");
            var rows = Visuals<TextBlock>(other!).ToArray();
            var runtime = rows.Single(t => t.Text == items[5].Name);
            if (height == 1440)
                Check(Visuals<TextBlock>(home).Any(t => t.Text == LocalizationService.Text(
                    "Rilevati 7 · Solo verifica 1", "Detected 7 · Review only 1") && t.ActualHeight > 0),
                    "Missing breakdown of eligible and review-only counts on the tall Home");
            var otherCard = Get<Border>("HomeOtherCard");
            var bottom = Bounds(otherCard).Bottom;
            Console.WriteLine($"{sample} {width}x{height}: first={Bounds(hero).Top:0}, last={bottom:0}, free={Bounds(page).Bottom - bottom:0}");
            var lastScanCard = (Border)Get<Grid>("HomeLastScanLayout").Parent;
            double leftFree = Bounds(page).Bottom - Bounds(lastScanCard).Bottom;
            double rightFree = Bounds(page).Bottom - bottom;
            Console.WriteLine($"{sample} space remaining: left={leftFree:0}, right={rightFree:0}, " +
                $"scan={hero.ActualHeight:0}, status={status.ActualHeight:0}, table={card.ActualHeight:0}");
            double maxFree = height == 1440 ? 205 : 70;
            Check(leftFree >= 0 && rightFree >= 0 && Math.Max(leftFree, rightFree) <= maxFree &&
                hero.ActualHeight >= 210 && status.ActualHeight >= 182,
                "Panoramic cards do not share the spare height in both columns");
            Check(Math.Abs(leftFree - rightFree) <= 14, "Column bottoms differ by more than one card gap");
            Check(Bounds(scanned).Top > Bounds(status).Bottom && Bounds(updates).Bottom < Bounds(page).Bottom &&
                Bounds(card).Bottom < Bounds(otherCard).Top && Bounds(runtime).Bottom < bottom,
                "Extra height displaced controls or table rows");
            Check(!rows.Any(t => t.Text == items[6].Name) &&
                rows.Any(t => t.Text == items[5].PriorityDescription && t.ActualHeight > 0) &&
                rows.Any(t => t.Text == items[5].Status && t.ActualHeight > 0) &&
                Bounds(otherCard).Top > Bounds(card).Bottom && bottom - Bounds(runtime).Bottom < 145 &&
                bottom >= Bounds(page).Top + page.ViewportHeight * .68 && bottom <= Bounds(page).Bottom,
                "Missing status, runtime note, or lower part of the unselected table");
            Check(Bounds(metrics).Top > Bounds(scanned).Bottom &&
                Visuals<TextBlock>(home).Any(t => t.Text == vm.SelectAllHint && t.ActualHeight > 0),
                "Selection summary and consent hint must stay in the left column");
            var lastRow = Visuals<TextBlock>(preview!).Single(t => t.Text == items[4].Name);
            Check(Bounds(card).Bottom - Bounds(lastRow).Bottom < 110, "Selection card has empty filler below the last row");
            Console.WriteLine($"{sample} {width}x{height}: top={Bounds(hero).Top - Bounds(page).Top:0}, " +
                $"summary={status.ActualWidth:0}, hero={hero.ActualHeight:0}, status={status.ActualHeight:0}, " +
                $"table={card.ActualWidth:0}, last row={Bounds(runtime).Bottom:0}, viewport end={Bounds(page).Bottom:0}");
        }
        VerifyWide(3440, 1440);
        void CheckDetails(bool visible)
        {
            Check(Get<StackPanel>("HomeTables").Visibility == (visible ? Visibility.Visible : Visibility.Collapsed),
                "Panoramic table container in wrong mode");
            var cells = Visuals<TextBlock>(card).Where(t => t.Visibility == Visibility.Visible && t.ActualWidth > 0).ToArray();
            foreach (var text in new[] { "QA", LocalizationService.Text("Priorità", "Priority"),
                LocalizationService.Text("Riavvio", "Restart"), LocalizationService.Text("Importante", "Important"),
                LocalizationService.Text("Sì", "Yes") })
                Check(cells.Any(t => t.Text == text) == visible, $"Unexpected Home detail visibility for {text}");
            if (!visible) return;
            var first = cells.Single(t => t.Text == items[0].Name);
            var source = cells.First(t => t.Text == "QA");
            Check(Bounds(source).Top >= Bounds(first).Bottom && Bounds(source).Left == Bounds(first).Left &&
                Bounds(source).Bottom <= Bounds(cells.Single(t => t.Text == items[1].Name)).Top,
                "Source not readable under the matching item");
            foreach (var (header, value) in new[] {
                (LocalizationService.Text("Priorità", "Priority"), LocalizationService.Text("Importante", "Important")),
                (LocalizationService.Text("Riavvio", "Restart"), LocalizationService.Text("Sì", "Yes")) })
            {
                var title = cells.Single(t => t.Text == header);
                var field = cells.Single(t => t.Text == value);
                Check(Math.Abs(Bounds(title).Left - Bounds(field).Left) <= 1 &&
                    AutomationProperties.GetName(field) == title.Text + " " + field.Text,
                    "New columns are misaligned or missing a localized accessible name");
            }
        }
        CheckDetails(true);
        Check(home.ActualWidth > 3000, "The ultrawide Home lost its usable width");
        Check(scanned.Text == "168" && Get<TextBlock>("HomeSelectedCount").Text == "5" &&
            Get<TextBlock>("HomeAvailableCount").Text == "6", "Incorrect summary");
        foreach (var (width, height) in new[] { (720, 500), (960, 700), (1240, 790), (1280, 720), (1366, 768),
            (1440, 900), (1600, 900), (1920, 1080), (1920, 1200), (2560, 1440), (3840, 2160), (720, 500) })
        {
            Layout(width, height);
            CheckDetails(false);
            Check(width >= 1920 ? Bounds(last).Left > Bounds(status).Right && Bounds(card).Left > Bounds(status).Right
                : Bounds(last).Top > Bounds(status).Bottom && Bounds(card).Top > Bounds(last).Bottom,
                $"Unexpected Home arrangement at {width}");
            Check(Math.Abs(Bounds(hero).Top - Bounds(page).Top) < 1 && Bounds(status).Left == Bounds(hero).Left,
                $"Standard layout no longer starts at the top at {width}");
            Check(!Bounds(updates).IntersectsWith(Bounds(last)) && Bounds(updates).Right <= Bounds(page).Right &&
                Bounds(status).Width > 480 && Get<ProgressBar>("HomeProgress").ActualWidth > 200, $"Clipped Home at {width}");
        }
        var heading = Get<TextBlock>("HomeSelectionHeading");
        var progress = Get<ProgressBar>("HomeProgress");
        Check(heading.Text == LocalizationService.Text("Aggiornamenti selezionati", "Selected updates") &&
            AutomationProperties.GetLabeledBy(preview!) == heading && !preview!.Focusable &&
            !Visuals<Button>(preview).Any(), "Preview heading or read-only semantics changed");
        Check(AutomationProperties.GetLabeledBy(progress) == Get<TextBlock>("HomeActivityLabel") &&
            scan.Content.ToString() == LocalizationService.Text("Avvia scansione", "Start scan") &&
            updates.Content.ToString() == LocalizationService.Text("Vedi aggiornamenti", "View updates"),
            "Missing progress label or localized action");
        Check(Visuals<TextBlock>(card).Select(x => x.Text).Contains(LocalizationService.Text("Disponibile", "Available")),
            "Version heading untranslated");
        // The review action is now at the top next to Scan. Verify it before
        // scrolling and keep checking that the final preview is reachable below.
        Check(updates.Visibility == Visibility.Visible && updates.IsEnabled && updates.IsTabStop &&
            Bounds(page).Contains(Bounds(updates)) && Bounds(hero).Contains(Bounds(updates)) &&
            !Bounds(updates).IntersectsWith(Bounds(scan)), $"Clipped review action in compact Home: {Bounds(updates)}.");
        Check(page.ScrollableHeight > 0 && page.Focusable, "Scroll unavailable at minimum size");
        var keySource = new DetachedSource { RootVisual = root };
        page.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.PageDown)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Layout(720, 500);
        Check(page.VerticalOffset > 0, "PageDown did not scroll Home");
        page.ScrollToBottom();
        Layout(720, 500);
        Save(root, sample + "-compact");
        Check(Bounds(card).Bottom <= Bounds(page).Bottom + 1 && Bounds(card).Bottom > Bounds(page).Top,
            $"Compact summary clipped: card end={Bounds(card).Bottom}, viewport={Bounds(page)}");
        page.ScrollToTop();
        Layout(1920, 1080);
        Save(root, sample + "-fullhd");
        Check(Bounds(status).Right < Bounds(card).Left && Bounds(card).Bottom <= Bounds(page).Bottom &&
            Bounds(scan).Top >= Bounds(page).Top && page.ScrollableHeight == 0,
            "Full HD preview overlaps status or requires scrolling");
        VerifyWide(2560, 1080);
        CheckDetails(true);
        if (sample is "it-Chiaro-Media" or "en-Scuro-Grande") Save(root, sample + "-panoramic");
        double roomyScan = hero.ActualHeight;
        double roomyTable = card.ActualHeight;
        Layout(2560, 1010);
        Check(hero.ActualHeight < roomyScan && card.ActualHeight < roomyTable && page.ScrollableHeight == 0,
            "Shorter panoramic viewport retained extra padding or introduced scrolling");
        Layout(2560, 1080);
        Check(hero.ActualHeight == roomyScan && card.ActualHeight == roomyTable, "Height-only resize drift");
        vm.Settings.PendingAppUpdateVersion = "9.9.9";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        Layout(2560, 1080);
        Check(hero.ActualHeight < roomyScan && card.ActualHeight < roomyTable && page.ScrollableHeight == 0 &&
            Bounds(notice).Bottom < Bounds(card).Top, "Release notice did not reclaim the extra padding");
        vm.Settings.PendingAppUpdateVersion = "";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        Layout(2560, 1080);
        Check(hero.ActualHeight == roomyScan && card.ActualHeight == roomyTable,
            $"Padding did not return after notice: {hero.ActualHeight}/{roomyScan}, {card.ActualHeight}/{roomyTable}");
        Console.WriteLine($"PASS {sample} adaptive padding on height-only resize and notice changes");
        Layout(2560, 1440);
        CheckDetails(false);
        Check(Bounds(card).Left > Bounds(status).Right && Bounds(hero).Top == Bounds(page).Top,
            "QHD kept the panoramic layout after a height-only resize");
        VerifyWide(2560, 1080);
        Layout(3440, 500);
        CheckDetails(false);
        Check(page.ScrollableHeight > 0 && Bounds(hero).Top == Bounds(page).Top &&
            Bounds(card).Left > Bounds(status).Right, "Short window lost the compact arrangement");
        VerifyWide(3440, 1440);
        CheckDetails(true);
        Console.WriteLine($"PASS {sample} vertical use, localized details, standard formats and height-only resize");
        foreach (var width in new[] { 1625, 1626, 1625 })
        {
            Layout(width, 1280);
            Check((Bounds(last).Left > Bounds(status).Right) == (width == 1626),
                $"Breakpoint mismatch at content width {home.ActualWidth}");
        }
        Check(ReferenceEquals(scan, Get<Button>("HomeScanButton")) && ReferenceEquals(updates, Get<Button>("HomeViewUpdatesButton")),
            "Resize recreated controls");
        Console.WriteLine($"PASS {sample} PageDown, compact footer, localized controls and threshold 1319/1320");

        vm.Settings.PendingAppUpdateVersion = "9.9.9";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        Set(vm, "IsBusy", true);
        Layout(720, 500);
        Check(!notice.IsEnabled && !scan.IsEnabled, "An unrelated operation must block notes and scan");
        Set(vm, "IsScanRunning", true);
        Set(vm, "IsProgressIndeterminate", true);
        Set(vm, "StatusText", LocalizationService.Text("Scansione in corso", "Scanning"));
        Set(vm, "CurrentItemText", "Contoso " + new string('W', 150));
        Layout(720, 500);
        Check(notice.IsEnabled && notice.Content.ToString() == LocalizationService.Text("Vedi novità", "See what’s new") &&
            !vm.CanCheckAppUpdates && cancel.IsEnabled && cancel.Visibility == Visibility.Visible &&
            progress.IsIndeterminate && progress.ActualWidth > 200 && Bounds(notice).Right <= Bounds(page).Right &&
            Bounds(cancel).Right <= Bounds(page).Right && !Bounds(scan).IntersectsWith(Bounds(cancel)),
            "Scan cancellation, progress or read-only release notes unavailable");
        var detail = Get<TextBlock>("HomeCurrentItemText");
        Check(detail.Text == vm.CurrentItemText && detail.TextWrapping == TextWrapping.Wrap &&
            detail.ActualHeight > detail.FontSize * 2 && Bounds(detail).Right <= Bounds(status).Right,
            "Diagnostic detail is clipped");
        Check(new[] { notice, scan, cancel, updates }.All(b => b.Focusable && b.IsTabStop && b.FocusVisualStyle != null),
            "Home action lacks keyboard access");
        Layout(1920, 1080);
        Check(Bounds(notice).Right > Bounds(status).Right && Bounds(notice).Bottom < Bounds(last).Top,
            "Notice does not span both columns");
        Set(vm, "IsAppUpdateCheckBusy", true);
        Layout(1920, 1080);
        Check(!notice.IsEnabled, "Duplicate notes request");
        Set(vm, "IsAppUpdateCheckBusy", false);
        Set(vm, "IsScanRunning", false);
        Set(vm, "IsProgressIndeterminate", false);
        Layout(720, 500);
        Check(!notice.IsEnabled && cancel.Visibility == Visibility.Collapsed, "Cancelling a scan is not completion");
        Set(vm, "IsBusy", false);
        Layout(720, 500);
        Check(notice.IsEnabled && scan.IsEnabled, "Home action not restored");
        Console.WriteLine($"PASS {sample} idle, busy, scan, release notes, cancellation and keyboard focusability");
        Layout(3440, 1440);
        Check(Bounds(notice).Bottom < Bounds(card).Top && Bounds(notice).Right > Bounds(status).Right &&
            Bounds(hero).Top == Bounds(card).Top, "Panoramic notice overlaps the table or summary");
        vm.Settings.PendingAppUpdateVersion = "";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        Layout(1920, 1080);
        var firstFive = preview!.ItemsSource;
        items[5].IsSelected = true;
        Layout(1920, 1080);
        Check(ReferenceEquals(preview.ItemsSource, firstFive), "Sixth selection rebuilt the same five preview rows");
        Check(preview.Items.Count == 5 && vm.SelectedCount == 6 &&
            Get<TextBlock>("HomeSelectionHeading").Text.Contains(LocalizationService.Text("5 di 6", "5 of 6")),
            "Unbounded preview or missing total");
        Layout(3440, 1440);
        var otherPreview = Get<ItemsControl>("HomeOtherPreview");
        Check(otherPreview.Items.Count == 0 && !vm.HasHomeOthers, "Selected overflow entered unselected rows");
        items[0].IsSelected = false;
        items[2].RequiresRiskConfirmation = true;
        items[6].IsSelected = true;
        Layout(3440, 1440);
        Check(preview.Items.Cast<UpdateItem>().SequenceEqual(new[] { items[1], items[3], items[4], items[5] }) &&
            otherPreview.Items.Cast<UpdateItem>().SequenceEqual(new[] { items[0], items[2] }),
            "Changed eligibility left rows in the wrong table");
        Layout(1920, 1080);
        Check(preview.Items.Cast<UpdateItem>().SequenceEqual(vm.SelectedItems) && preview.Items.Count == 4 &&
            !items[6].IsSelected && !items[2].IsSelected, "Stale, blocked or unconfirmed preview item");
        vm.SetAllSelected(false);
        Layout(3440, 1440);
        Check(otherPreview.Items.Cast<UpdateItem>().SequenceEqual(items.Take(6)) &&
            Bounds(Get<Border>("HomeOtherCard")).Top == Bounds(page).Top &&
            Get<TextBlock>("HomeOtherHeading").Text == LocalizationService.Text("Altri aggiornamenti selezionabili · 6", "Other selectable updates · 6"),
            "Unselected-only table hides available rows or leaves an empty band");
        vm.Settings.PendingAppUpdateVersion = "9.9.9";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        Layout(1920, 1080);
        Check(preview.Items.Count == 0 && Get<Border>("HomeSelectionCard").Visibility == Visibility.Collapsed,
            "Stale preview after clearing the selection");
        var longItem = new UpdateItem { Id = "Long", Kind = UpdateKind.Software, Name = "Contoso " + new string('W', 110),
            InstalledVersion = "123.456.789.012345", AvailableVersion = "234.567.890.123456", IsSelected = true };
        Call(vm, "AddUpdates", (object)new[] { longItem });
        Layout(720, 500);
        page.ScrollToBottom();
        Layout(720, 500);
        var cells = Visuals<TextBlock>(preview).ToArray();
        var label = cells.Single(x => x.Text == longItem.Name);
        var kind = cells.Single(x => x.Text == longItem.KindLabel);
        var installed = cells.Single(x => x.Text == longItem.InstalledVersion);
        var version = cells.Single(x => x.Text == longItem.AvailableVersion);
        Check(label.TextWrapping == TextWrapping.Wrap && label.DesiredSize.Height > 3 * label.FontSize &&
            new[] { installed, version }.All(x => x.TextWrapping == TextWrapping.Wrap && x.DesiredSize.Height > 2 * x.FontSize) &&
            Bounds(label).Right <= Bounds(kind).Left && Bounds(kind).Right <= Bounds(installed).Left &&
            Bounds(installed).Right <= Bounds(version).Left && Bounds(version).Right <= Bounds(card).Right &&
            Bounds(label).Bottom <= Bounds(page).Bottom, "Long name or version clipped");
        Check(AutomationProperties.GetName(installed) == LocalizationService.Text("Installata ", "Installed ") + installed.Text &&
            AutomationProperties.GetName(version) == LocalizationService.Text("Disponibile ", "Available ") + version.Text,
            "Missing localized accessible names for installed and available versions");
        Save(root, sample + "-long");
        Check(label.FontSize == (double)root.FindResource("FontSize13") && version.FontSize == label.FontSize &&
            label.Foreground.ToString() == root.FindResource("TextBrush").ToString() &&
            version.Foreground.ToString() == root.FindResource("TextBrush").ToString(),
            $"Template text ignores size or theme: {label.FontSize}, {label.Foreground}, {version.Foreground}");
        Console.WriteLine($"PASS {sample} live selection, limit, eligibility, long name and version");

        // A larger selection can use more rows, without mixing the two groups or changing the selection.
        vm.Settings.PendingAppUpdateVersion = "";
        Call(vm, "NotifyAppUpdateNoticeChanged");
        page.ScrollToTop();
        var more = Enumerable.Range(1, 13).Select(i => new UpdateItem { Id = $"Extra.{i}", Name = $"Contoso {i}",
            Kind = UpdateKind.Software, Source = "QA", IsSelected = true }).ToArray();
        Layout(3440, 1440);
        double initialPadding = card.Padding.Top;
        Call(vm, "AddUpdates", (object)more);
        Layout(3440, 1440);
        Check(card.Padding.Top < initialPadding && (page.ScrollableHeight == 0 || card.Padding.Top == 24),
            "Incoming results did not reclaim extra table padding at unchanged window size");
        var chosen = vm.SelectedItems.ToArray();
        Layout(2560, 1080);
        int shortCount = preview.Items.Count + otherPreview.Items.Count;
        Layout(3440, 1440);
        Check(preview.Items.Count + otherPreview.Items.Count > shortCount &&
            preview.Items.Cast<UpdateItem>().SequenceEqual(chosen) &&
            otherPreview.Items.Cast<UpdateItem>().SequenceEqual(items.Take(6)) &&
            heading.Text == LocalizationService.Text("Aggiornamenti selezionati · 14", "Selected updates · 14") &&
            Get<TextBlock>("HomeOtherHeading").Text == LocalizationService.Text("Altri aggiornamenti selezionabili · 6", "Other selectable updates · 6"),
            "Extra height did not reveal more real results with the correct totals");
        var nameCell = Visuals<TextBlock>(preview).Single(t => t.Text == longItem.Name);
        var row = (StackPanel)nameCell.Parent;
        Check(row.ActualHeight <= nameCell.DesiredSize.Height + 1, "Missing source added a blank line");
        double denseHeight = Bounds(Get<Border>("HomeOtherCard")).Bottom;
        Console.WriteLine($"{sample} dense: last={denseHeight:0}, scroll={page.ScrollableHeight:0}");
        var denseScroll = page.ScrollableHeight;
        Layout(3440, 1440);
        Check(Bounds(Get<Border>("HomeOtherCard")).Bottom == denseHeight && page.ScrollableHeight == denseScroll,
            "Repeated layout changed the dense preview");
        if (sample == "it-Chiaro-Media") Save(root, sample + "-many");
        page.ScrollToBottom();
        Layout(3440, 1440);
        Check(Bounds(Get<Border>("HomeOtherCard")).Bottom <= Bounds(page).Bottom + 1, "Last row unreachable");
        Check(page.ScrollableHeight == 0 || (card.Padding.Top == 24 && Get<Border>("HomeOtherCard").Padding.Top == 24),
            "Overflowing results retained extra table padding");
        page.ScrollToTop();
        Layout(1920, 1080);
        Check(preview.Items.Count == 5 && heading.Text.Contains(LocalizationService.Text("5 di 14", "5 of 14")) &&
            vm.SelectedItems.SequenceEqual(chosen), "Standard limit or selection changed after panoramic resize");
        Console.WriteLine($"PASS {sample} empty source, adaptive row count, live groups and standard limit");
        Check(!((Lazy<NetworkManagementViewModel>)typeof(MainViewModel).GetField("_network",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!).IsValueCreated, "Network activated");
        Console.WriteLine($"PASS {sample} compact to ultrawide and back");
    }

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static void Save(Border root, string name)
    {
        var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(AppPaths.DataDirectory, "home-" + name + ".png"));
        png.Save(file);
    }
}
