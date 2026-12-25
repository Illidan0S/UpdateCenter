using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Contracts;
using UpdateCenter.ViewModels;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static DialogUiFixture;
using static RunnerWaitTests;

internal static class ConfirmationLayoutTests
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
                    Console.WriteLine("Detached confirmation directory: " + Path.GetFileName(AppPaths.DataDirectory));
                    foreach (var language in new[] { "it", "en" })
                    foreach (var theme in new[] { "Chiaro", "Scuro" })
                    foreach (var size in new[] { "Media", "Grande" })
                    {
                        LocalizationService.Initialize(language);
                        ThemeService.Apply(theme);
                        TypographyService.Apply(size);
                        Verify($"{language}-{theme}-{size}");
                    }
                }
                finally { app.Shutdown(); }
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(thread.Join(TimeSpan.FromSeconds(90)), "Confirmation layout tests timed out");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static UpdateConfirmationWindow CreateSummary(int count, PreflightResult checks, bool longWarning = false)
    {
        string[] names = ["Antigravity", "Bionic", "Cursor", "Docker Desktop", "Driver Easy", "DSH Desktop",
            "GitHub CLI", "Google Chrome", "LM Studio", "Microsoft PowerToys", "Visual Studio Code", "VLC"];
        var items = Enumerable.Range(0, count).Select(i => new UpdateItem
        {
            Id = $"Fixture.App{i}", Name = i < names.Length ? names[i] : $"Contoso {i}" + (longWarning && i == count - 2 ? new string('W', 94) : ""),
            RequiresRestart = longWarning && i == count - 2,
            Kind = UpdateKind.Software, Source = "winget", InstalledVersion = "1.0", AvailableVersion = "2.0",
            WinGetBinding = new("user", $@"ARP\User\X64\Fixture{i}", "S-1-5-21-1000", "v1.29.290",
                new string('A', 64), "inno", "x64", "Safe")
        }).ToArray();
        var plan = RunnerPlanSnapshot.Create(new UpdatePlan { Items = items.Select(ElevatedUpdateRunner.ToPlanItem).ToList() }, false);
        var window = new UpdateConfirmationWindow([plan], checks, longWarning ? items.Select(item => new InstallationSummaryHint(item)).ToArray() : null);
        LocalizationService.ApplyTo(window);
        return window;
    }

    private static void Verify(string sample)
    {
        var preflight = new PreflightResult
        {
            PowerStatus = LocalizationService.Text("Alimentatore collegato", "AC power connected"),
            DiskStatus = LocalizationService.Text("92 GB liberi · peso noto 7,3 GB; 3 senza dimensione dichiarata",
                "92 GB free · 7.3 GB known size, 3 with no size specified")
        };
        var window = CreateSummary(21, preflight, longWarning: true);
        var root = (Border)window.Content;
        var grid = Find<DataGrid>(window, "ItemsGrid");
        var confirm = Find<Button>(window, "ConfirmButton");
        var cancel = Find<Button>(window, "CancelButton");
        Layout(root, 720, 600);
        var inner = Visuals<ScrollViewer>(grid).First();
        var rows = FullRows(root, grid);
        Console.WriteLine($"{sample} 720x600: {rows} full rows, grid={grid.ActualHeight}, scrollbars={ScrollCount(root)}");
        if (sample is "it-Chiaro-Media" or "it-Chiaro-Grande" or "en-Scuro-Grande") Save(root, sample + "-720");
        Check(!Visuals<ScrollViewer>(root).Any(s => s.IsAncestorOf(grid)) && ScrollCount(root) == 1 &&
            rows >= 4 && inner.ScrollableWidth == 0, "Nested scrolling or insufficient table space at 720x600");
        Check(grid.Items.Count == 21 && grid.IsReadOnly && confirm.IsEnabled && !confirm.IsDefault &&
            window.DialogResult is null && Inside(root, cancel) && Inside(root, confirm), "Changed confirmation semantics");
        Check(Visuals<TextBlock>(grid).Any(t => t.Text.Contains(LocalizationService.Text("Utente corrente", "Current user"))) &&
            Visuals<TextBlock>(grid).Any(t => t.Text.Contains(LocalizationService.Text("Requisiti amministratore", "Administrator requirements"))),
            "Scope or permission information missing");
        Check(window.Width > 720 && window.Height > 600, "Desktop window still opens at the old compact size");
        Layout(root, 1000, 780);
        int desktopRows = FullRows(root, grid);
        Check(desktopRows >= 7 && desktopRows > rows && ScrollCount(root) == 1, "Desktop did not expose more updates");
        if (sample is "it-Chiaro-Media" or "it-Chiaro-Grande" or "en-Scuro-Grande") Save(root, sample + "-desktop");
        var header = Visuals<DataGridColumnHeader>(grid).First(h => h.Column is not null);
        var top = header.TransformToAncestor(root).Transform(new Point()).Y;
        Visuals<DataGridCell>(grid).First().RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = Mouse.MouseWheelEvent });
        Layout(root, 1000, 780);
        Check(inner.VerticalOffset > 0, "Wheel did not scroll the list");
        inner.ScrollToBottom();
        Layout(root, 1000, 780);
        Check(header.TransformToAncestor(root).Transform(new Point()).Y == top &&
            grid.ItemContainerGenerator.ContainerFromIndex(20) is DataGridRow last && Inside(root, last) &&
            Visuals<TextBlock>(grid).Any(t => t.Text.Contains(LocalizationService.Text("Riavvio necessario", "Restart required")) && Inside(root, t)),
            "Lost header, warning, or final row");
        foreach (var (w, h) in new[] { (480, 320), (720, 500), (1366, 768), (1920, 1080), (720, 600) })
        {
            Layout(root, w, h);
            Check(Inside(root, confirm) && Inside(root, cancel) && Inside(root, grid) && ScrollCount(root) == 1 &&
                inner.ViewportHeight > 0 && inner.ScrollableWidth == 0, $"Lost actions or table at {w}x{h}");
        }
        Check(!window.IsVisible && PresentationSource.FromVisual(window) is null && window.DialogResult is null,
            "The fixture opened or approved a window");
        // The default request comes before the native owner/work-area clamp.
        var tall = CreateSummary(21, preflight);
        var panel = (Border)tall.Content;
        Layout(panel, (int)tall.Width, (int)tall.Height);
        int visible = FullRows(panel, Find<DataGrid>(tall, "ItemsGrid"));
        Console.WriteLine($"{sample} requested={tall.Width}x{tall.Height}, rows={visible}, scrollbars={ScrollCount(panel)}");
        if (sample == "it-Chiaro-Media") Save(panel, sample + "-opening");
        Check(tall.Height <= 1300 && Inside(panel, Find<Button>(tall, "ConfirmButton")) &&
            (sample.EndsWith("-Media") ? visible == 21 && ScrollCount(panel) == 0 : visible > desktopRows),
            "The initial window wastes available height for a large selection");
        VerifyWarnings(sample);
        VerifyRemoteRisks();
        Console.WriteLine($"PASS {sample} 21 items, {desktopRows} full rows on desktop, fixed header, checks, resize and blocked confirmation");
    }

    private static void VerifyWarnings(string sample)
    {
        var checks = Preflight(true);
        checks.Warnings.AddRange(Enumerable.Repeat("Fixture warning. " + new string('w', 60), 14));
        var window = CreateSummary(500, checks);
        Check(window.Height <= 1300, "Large list exceeds the default height cap");
        var root = (Border)window.Content;
        var grid = Find<DataGrid>(window, "ItemsGrid");
        var confirm = Find<Button>(window, "ConfirmButton");
        Layout(root, 480, 320);
        var toggle = Find<Button>(window, "ReviewToggle");
        var details = Find<ScrollViewer>(window, "ChecksViewport");
        Check(!confirm.IsEnabled && Inside(root, confirm) && Inside(root, toggle) && Inside(root, details) &&
            ScrollCount(root) == 1 && details.Focusable && !Inside(root, grid), "Long checks did not receive a dedicated viewport");
        var source = new DetachedSource { RootVisual = root };
        details.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.PageDown)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Layout(root, 480, 320);
        Check(details.VerticalOffset > 0, "PageDown did not scroll the checks");
        double offset = details.VerticalOffset;
        details.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.PageUp)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Layout(root, 480, 320);
        Check(details.VerticalOffset < offset, "PageUp did not scroll the checks");
        var bar = (ScrollBar)details.Template.FindName("PART_VerticalScrollBar", details);
        ScrollBar.ScrollToBottomCommand.Execute(null, bar);
        Layout(root, 480, 320);
        Check(details.VerticalOffset > 0 && details.VerticalOffset >= details.ScrollableHeight - 1, "Cannot reach last warning");
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout(root, 480, 320);
        Check(Inside(root, grid) && !Inside(root, details) && ScrollCount(root) == 1 && !confirm.IsEnabled,
            "Table and checks must not compete for scrolling, or authorize an update");
        Layout(root, 720, 600);
        var inner = Visuals<ScrollViewer>(grid).First();
        inner.ScrollToBottom();
        Layout(root, 720, 600);
        Check(grid.ItemContainerGenerator.ContainerFromIndex(499) is DataGridRow last && Inside(root, last) &&
            Visuals<DataGridRow>(grid).Count() < 50 && !confirm.IsEnabled, "Lost virtualization or preflight block");
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout(root, 720, 600);
        Check(Inside(root, details) && Inside(root, toggle) && !confirm.IsEnabled && window.DialogResult is null,
            "The checks are not reachable from the list");
        ScrollBar.ScrollToTopCommand.Execute(null, bar);
        Layout(root, 720, 600);
        Check(details.VerticalOffset == 0, "Checks scrollbar cannot return to top");
        if (sample == "en-Scuro-Grande") Save(root, sample + "-warnings");

        var preliminary = new UpdateConfirmationWindow(Items(12), Preflight(), true, true);
        LocalizationService.ApplyTo(preliminary);
        var preview = (Border)preliminary.Content;
        Layout(preview, 480, 320);
        var risk = Find<CheckBox>(preliminary, "RiskAcceptanceCheckBox");
        var accept = Find<Button>(preliminary, "ConfirmButton");
        var risks = Find<ScrollViewer>(preliminary, "ChecksViewport");
        risks.ScrollToBottom();
        Layout(preview, 480, 320);
        if (sample == "it-Chiaro-Grande") Save(preview, sample + "-preliminary");
        Check(Inside(preview, risk) && Inside(preview, accept) && !accept.IsEnabled && ScrollCount(preview) == 1,
            "The risk acknowledgment is hidden or bypassed");
        risk.IsChecked = true;
        Check(accept.IsEnabled && preliminary.DialogResult is null, "Acknowledgment is not a decision");
        risk.IsChecked = false;
        Check(!accept.IsEnabled && preliminary.DialogResult is null, "Cannot revoke the risk acknowledgment");
    }

    private static void VerifyRemoteRisks()
    {
        var items = Enumerable.Range(1, 21).Select(i => new RemoteUpdateSelectionItem(new RemoteUpdateItem
        {
            Id = $"Fixture.App{i}", Name = $"Example {i}", Kind = "Software", CanInstall = true,
            RequiresRiskConfirmation = i == 1
        }, Guid.NewGuid(), $"PC {i}")).ToArray();
        var window = new UpdateConfirmationWindow(items, []);
        LocalizationService.ApplyTo(window);
        var root = (Border)window.Content;
        Layout(root, 480, 320);
        var checks = Find<ScrollViewer>(window, "ChecksViewport");
        var ack = Find<CheckBox>(window, "RiskAcceptanceCheckBox");
        var exclude = Find<Button>(window, "ExcludeRiskItemsButton");
        var confirm = Find<Button>(window, "ConfirmButton");
        Check(Inside(root, checks) && Inside(root, confirm) && !confirm.IsEnabled && ScrollCount(root) == 1,
            "Remote checks or risk block inaccessible");
        checks.ScrollToVerticalOffset(ack.TransformToAncestor((FrameworkElement)checks.Content).Transform(new Point()).Y);
        Layout(root, 480, 320);
        Check(Inside(root, ack), "Cannot reach remote risk acknowledgment");
        checks.ScrollToBottom();
        Layout(root, 480, 320);
        Check(Inside(root, exclude) && !confirm.IsEnabled && !window.ExcludeRiskyItems && window.DialogResult is null,
            "Cannot reach the remote exclusion action without approving the plan");
    }

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static int ScrollCount(Border root) =>
        Visuals<ScrollViewer>(root).Count(s => s.ScrollableHeight > 0 && s.Visibility == Visibility.Visible &&
            Ancestors(s).OfType<FrameworkElement>().TakeWhile(p => p != root).All(p => p.Visibility == Visibility.Visible));

    private static int FullRows(Border root, DataGrid grid) =>
        Visuals<DataGridRow>(grid).Count(r => r.ActualHeight > 0 && Inside(root, r));

    private static bool Inside(Border root, FrameworkElement element)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        foreach (var parent in Ancestors(element).OfType<FrameworkElement>())
        {
            if (parent.Visibility != Visibility.Visible) return false;
            if (parent == root || parent is ScrollContentPresenter or DataGrid or ScrollViewer)
            {
                var b = element.TransformToAncestor(parent).TransformBounds(new Rect(element.RenderSize));
                if (b.Left < -1 || b.Top < -1 || b.Bottom > parent.ActualHeight + 1 || b.Right > parent.ActualWidth + 1) return false;
            }
            if (parent == root) return true;
        }
        return false;
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject child)
    {
        while (VisualTreeHelper.GetParent(child) is { } parent) { yield return parent; child = parent; }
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

    private static void Layout(Border root, int w, int h)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            root.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.Measure(new Size(w, h));
            root.Arrange(new Rect(0, 0, w, h));
            root.UpdateLayout();
        }
    }

    private static void Save(Border root, string name)
    {
        var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(AppPaths.DataDirectory);
        using var file = File.Create(Path.Combine(AppPaths.DataDirectory, "confirmation-" + name + ".png"));
        png.Save(file);
    }
}
