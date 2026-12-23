using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static DialogUiFixture;
using static RunnerWaitTests;

internal static class ProgressLayoutTests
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
                    Console.WriteLine("Detached WPF data directory: " + Path.GetFileName(AppPaths.DataDirectory));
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
        Check(thread.Join(TimeSpan.FromSeconds(90)), "Detached layout tests timed out");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void Verify(string sample)
    {
        var defects = new List<string>();
        var items = new List<UpdateItem>();
        var names = new[] { "Antigravity", "Arduino CLI", "Comfy Desktop", "Google Chrome", "GitHub CLI" };
        for (int i = 0; i < names.Length; i++)
            items.Add(new UpdateItem { Id = $"Fixture.App{i}", Name = names[i], Kind = UpdateKind.Software,
                InstalledVersion = "1.0", AvailableVersion = "2.0", Source = "winget" });
        var vm = new MainViewModel(null!);
        using var controller = new UpdatePauseController();
        typeof(MainViewModel).GetField("_activePauseController", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, controller);
        Set(vm, "IsBusy", true);
        var confirmations = 0;
        var window = new UpdateProgressWindow(vm, items, dialog =>
        {
            confirmations++;
            Check(!dialog.IsVisible && PresentationSource.FromVisual(dialog) is null, "Confirmation acquired a native window");
            return true;
        });
        LocalizationService.ApplyTo(window);
        var root = (Border)window.Content;
        var grid = Find<DataGrid>(window, "OperationItemsGrid");
        var details = Find<Expander>(window, "OperationItemDetailsExpander");
        var phase = new UpdateRunStatus
        {
            State = "Running", Phase = "winget-installer", CurrentItemStartedUtc = DateTime.UtcNow,
            CurrentTarget = ElevatedUpdateRunner.ToPlanItem(items[1]), CurrentName = items[1].Name,
            CurrentItemId = items[1].Id, Total = 5, CurrentIndex = 1,
            Message = LocalizationService.Text("Installazione tramite WinGet…", "Installing through WinGet…"),
            BatchResults = [new ItemRunResult { Id = items[0].Id, Name = items[0].Name, Kind = "Software",
                Verified = true, Success = true, Message = LocalizationService.Text("Verificato", "Verified"),
                Diagnostics = "Fixture 1.0 → 2.0", ReportedTarget = ElevatedUpdateRunner.ToPlanItem(items[0]) }]
        };
        void Report(UpdateRunStatus status)
        {
            vm.ApplyInstallationProgress(items, status);
            // The window's Loaded subscription never runs in this detached fixture.
            Call(window, "ShowLiveProgress", status);
        }
        Report(phase);
        Layout(root, 720, 520);
        Save(root, sample + "-live");
        int rows = FullRows(root, grid);
        var inner = Visuals<ScrollViewer>(grid).First();
        Console.WriteLine($"{sample} 720x520: {rows}/5 full rows, grid={grid.ActualHeight:0}, " +
            $"first row={Row(grid, 0)?.ActualHeight:0}, outer scroll={Ancestors(grid).OfType<ScrollViewer>().Any()}");
        Check(rows == 5 && inner.ScrollableHeight == 0, "Five complete rows must fit at 720x520");
        Check(!Ancestors(grid).OfType<ScrollViewer>().Any(), "The grid is nested in an outer scroller");
        Check(Inside(root, Find<TextBlock>(window, "PercentageText")) &&
            Inside(root, Find<TextBlock>(window, "BatchProgressText")) && Inside(root, Find<TextBox>(window, "StateDetailText")) &&
            Find<TextBlock>(window, "BatchProgressText").Text == LocalizationService.Text(
                "Batch: 1 di 5 elaborati", "Batch: 1 of 5 processed") &&
            Find<ProgressBar>(window, "InstallationProgressBar").Value == 20 &&
            Find<TextBlock>(window, "PercentageText").Text == "20%" &&
            Find<TextBox>(window, "StateDetailText").Text == phase.Message, "Lost phase or batch count");
        Check(grid.Columns[0].Header.ToString() == LocalizationService.Text("Nome", "Name") &&
            grid.Columns[1].Header.ToString() == LocalizationService.Text("Stato", "Status") &&
            (grid.Columns[1].GetCellContent(grid.Items[1]) as TextBlock)?.Text ==
                LocalizationService.Text("In esecuzione", "Running"), "Incorrect live row or headers");
        // WPF directs Tab to the current cell, not to the DataGrid itself.
        var cell = Visuals<DataGridCell>(Row(grid, 0)!).First();
        Check(cell.Focusable && cell.IsTabStop && !string.IsNullOrEmpty(AutomationProperties.GetName(grid)),
            "Grid is not reachable or named");
        Check(details.Header.ToString() == LocalizationService.Text("Dettagli dell'elemento selezionato", "Selected item details"),
            "Incorrect details header");
        foreach (var (width, height) in new[] { (480, 320), (720, 520), (1366, 768), (1920, 1080), (3440, 1440) })
        {
            Layout(root, width, height);
            if (width == 480) Save(root, sample + "-compact");
            Check(FullRows(root, grid) >= (width == 480 ? 1 : 5), $"Grid clipped at {width}x{height}");
            Check(Inside(root, details) && Inside(root, Find<Button>(window, "PauseButton")) &&
                Inside(root, Find<Button>(window, "CancelRemainingButton")), $"Controls clipped at {width}x{height}");
            if (width > 720) Check(grid.ActualHeight > height - 370, "Large grid stopped growing");
        }
        Check(PresentationSource.FromVisual(window) is null && !window.IsVisible, "Unexpected native window");
        Console.WriteLine($"PASS progress {sample} compact through ultrawide");
        var hint = Find<TextBlock>(window, "PauseHintText");
        vm.ToggleUpdatePause();
        Layout(root, 720, 520);
        if (!Inside(root, hint) || hint.Foreground.ToString() != window.FindResource("TextBrush").ToString())
            defects.Add("Pending pause lacks theme foreground");
        Save(root, sample + "-pending");
        Check(controller.CheckBoundary() == PauseDecision.Paused, "Pause was not confirmed");
        Report(new() { State = "Paused", Total = 5, BatchResults = phase.BatchResults });
        Layout(root, 720, 520);
        Check(FullRows(root, grid) == 5 && Find<Button>(window, "PauseButton").Content.ToString() ==
            LocalizationService.Text("Riprendi", "Resume"), "Pause state lost");
        Save(root, sample + "-paused");
        if (hint.Visibility != Visibility.Collapsed) defects.Add("Duplicate confirmed pause caption");
        var cancel = Find<Button>(window, "CancelRemainingButton");
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(root, 720, 520);
        Check(confirmations == 1 && !Find<Button>(window, "PauseButton").IsEnabled && !cancel.IsEnabled &&
            cancel.Content.ToString() == LocalizationService.Text("Annullamento richiesto", "Cancellation requested") &&
            Inside(root, Find<TextBlock>(window, "PauseHintText")), "Cancellation no longer reachable from pause");

        Save(root, sample + "-cancelling");
        var cancelled = Result("cancelled");
        cancelled.Results[0] = Result("success").Results[0];
        cancelled.RestartRequired = true;
        window.PresentCompletion(cancelled);
        Layout(root, 720, 520);
        var summary = Find<TextBox>(window, "StateDetailText");
        var close = Find<Button>(window, "CloseButton");
        Check(FullRows(root, grid) == 5 && Inside(root, summary) && summary.Text.Contains(LocalizationService.Text("4 annullati", "4 cancelled")) &&
            summary.Text.Contains(LocalizationService.Text("1 verificato", "1 verified")) &&
            Inside(root, close) && Inside(root, Find<Button>(window, "RestartButton")) &&
            Find<Button>(window, "CancelRemainingButton").Visibility == Visibility.Collapsed &&
            Find<Button>(window, "PauseButton").Visibility == Visibility.Collapsed,
            "Completion lost the 1/5 result, restart or actions");
        Save(root, sample + "-cancelled");

        Layout(root, 480, 320);
        var summaryViewport = Find<ScrollViewer>(window, "SummaryMessages");
        if (!summaryViewport.Focusable || !summaryViewport.IsTabStop || string.IsNullOrEmpty(AutomationProperties.GetName(summaryViewport)))
            defects.Add("Compact restart notice not keyboard accessible");
        Check(summaryViewport.ScrollableHeight > 0, "Restart fixture must overflow the compact summary");
        PageDown(root, summaryViewport);
        if (summaryViewport.VerticalOffset <= 0) defects.Add("PageDown failed in compact notice");
        PageDown(root, summaryViewport);
        Save(root, sample + "-notice");
        if (!Inside(root, Find<TextBlock>(window, "CompletionNoticeText")))
            defects.Add("Restart notice needs more than a compact viewport");

        var mixed = Result("mixed");
        var excluded = mixed.Results[3];
        excluded.Name = "Contoso " + new string('W', 94);
        excluded.Message = LocalizationService.Text("Identità del pacchetto cambiata.", "Package identity changed.");
        excluded.Diagnostics = string.Join('\n', Enumerable.Repeat("Version 2.0 → 2.1 (QA)", 24));
        window.PresentCompletion(mixed);
        Layout(root, 720, 520);
        Save(root, sample + "-mixed");
        Check(FullRows(root, grid) == 5 && grid.Items.Count == 5 && Inside(root, close) &&
            Find<Button>(window, "RestartButton").Visibility == Visibility.Collapsed, "Mixed results or controls clipped");
        grid.SelectedIndex = 3;
        var toggle = Visuals<ToggleButton>(details).First();
        Check(toggle.IsTabStop && toggle.Focusable, "Details header cannot receive keyboard input");
        var keySource = new DetachedSource { RootVisual = root };
        void Toggle()
        {
            foreach (var route in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                toggle.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Space) { RoutedEvent = route });
            Layout(root, 720, 520);
            // Settle the native Fluent expander transition before measuring the viewport.
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            Layout(root, 720, 520);
        }
        Toggle();
        Save(root, sample + "-details");
        var scroll = Find<ScrollViewer>(window, "ItemDetailsScroll");
        Check(details.IsExpanded && scroll.ScrollableHeight > 0 && Inside(root, scroll) && Inside(root, close) &&
            Find<TextBox>(window, "SelectedItemName").Text == excluded.Name &&
            Find<TextBox>(window, "OperationItemResultDetails").Text == excluded.Message &&
            Find<TextBox>(window, "OperationItemDiagnostics").Text == excluded.Diagnostics &&
            Find<TextBlock>(window, "ApplicabilityReasonLabel").Visibility == Visibility.Visible,
            "Space, long names, reason or technical details unavailable");
        if (Row(grid, 3) is not { IsSelected: true } selected || !Inside(root, selected))
            defects.Add($"Selected row hidden on expansion: offset={inner.VerticalOffset}, viewport={inner.ViewportHeight}");
        var before = inner.VerticalOffset;
        scroll.ScrollToBottom();
        Layout(root, 720, 520);
        Check(scroll.VerticalOffset > 0 && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1 &&
            inner.VerticalOffset == before, "Details and table scrolled together");
        grid.SelectedIndex = 1;
        Layout(root, 720, 520);
        Check(scroll.VerticalOffset == 0 && Find<TextBlock>(window, "ApplicabilityReasonLabel").Visibility == Visibility.Collapsed &&
            Find<TextBox>(window, "SelectedItemName").Text == mixed.Results[1].Name, "Stale selection details");
        Layout(root, 480, 320);
        Save(root, sample + "-compact-details");
        Check(Inside(root, close) && Inside(root, scroll) && scroll.ViewportHeight > 18,
            $"Compact details unreachable, height={scroll.ViewportHeight}, grid={grid.ActualHeight}");
        Toggle();
        Check(!details.IsExpanded && FullRows(root, grid) == 5,
            $"Closing details did not restore the table: expanded={details.IsExpanded}, rows={FullRows(root, grid)}, grid={grid.ActualHeight}, offset={inner.VerticalOffset}");

        var stopped = Result("cancelled");
        stopped.Phase = "pause-stopped";
        window.PresentCompletion(stopped);
        Layout(root, 720, 520);
        Check(summary.Text == UpdatePauseController.StopMessage && Inside(root, summary) &&
            Find<Border>(window, "CompletionNotice").Visibility == Visibility.Collapsed, "P1 safety stop not visible");

        var failure = new UpdateProgressWindow(new MainViewModel(null!), items);
        LocalizationService.ApplyTo(failure);
        failure.PresentFailure(LocalizationService.Text("Autorizzazione negata", "Authorization denied"),
            string.Join('\n', Enumerable.Repeat("QA 1.0", 40)));
        var failedRoot = (Border)failure.Content;
        Layout(failedRoot, 480, 320);
        var messages = Find<ScrollViewer>(failure, "SummaryMessages");
        Check(messages.ScrollableHeight > 0 && Inside(failedRoot, Find<Button>(failure, "CloseButton")) &&
            FullRows(failedRoot, Find<DataGrid>(failure, "OperationItemsGrid")) >= 1 &&
            Find<Button>(failure, "RestartButton").Visibility == Visibility.Collapsed,
            "Long failure hides actions or grid");
        PageDown(failedRoot, messages);
        if (messages.VerticalOffset <= 0 || !messages.Focusable) defects.Add("Failure details not keyboard accessible");
        Check(defects.Count == 0, string.Join(" / ", defects));
        Check(!failure.IsVisible && PresentationSource.FromVisual(failure) is null, "Failure acquired a native window");
        Check(!window.IsVisible && PresentationSource.FromVisual(window) is null, "Completion acquired a native window");
        Console.WriteLine($"PASS progress {sample} pause, cancel, restart, mixed, details, Space, long failure");
        VerifyLongQueue(sample);
    }

    private static void PageDown(Border root, ScrollViewer target)
    {
        var source = new DetachedSource { RootVisual = root };
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.PageDown) { RoutedEvent = Keyboard.KeyDownEvent });
        Layout(root, 480, 320);
    }

    private static void VerifyLongQueue(string sample)
    {
        var window = new UpdateProgressWindow(new MainViewModel(null!), Items(500));
        LocalizationService.ApplyTo(window);
        var root = (Border)window.Content;
        var grid = Find<DataGrid>(window, "OperationItemsGrid");
        Layout(root, 720, 520);
        var header = Visuals<DataGridColumnHeader>(grid).First(h => h.Column is not null);
        var inner = Visuals<ScrollViewer>(grid).First();
        var footer = Find<Grid>(window, "DialogFooter");
        double Top(FrameworkElement element) => element.TransformToAncestor(root).Transform(new Point()).Y;
        var y = Top(header);
        var footerY = Top(footer);
        Check(Inside(root, header) && inner.ScrollableHeight > 0 &&
            grid.EnableRowVirtualization && VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
            "Virtualization or header missing");
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent };
        Visuals<DataGridCell>(grid).First().RaiseEvent(wheel);
        Layout(root, 720, 520);
        Check(inner.VerticalOffset > 0, "Mouse wheel did not scroll rows");
        inner.ScrollToBottom();
        Layout(root, 720, 520);
        Check(Row(grid, 499) is { } last && Inside(root, last) && Visuals<DataGridRow>(grid).Count() < 50 &&
            Top(header) == y && Top(footer) == footerY, "Last row, fixed header or footer lost");
        Layout(root, 1920, 1080);
        Check(FullRows(root, grid) > 15, "Large table still capped");
        Layout(root, 720, 520);
        Check(Top(header) == y && Top(footer) == footerY && Inside(root, footer), "Resize did not restore the viewport");
        Console.WriteLine($"PASS progress {sample} 500 rows, wheel, last row, fixed header and footer");
    }

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static DataGridRow? Row(DataGrid grid, int i) =>
        grid.ItemContainerGenerator.ContainerFromIndex(i) as DataGridRow;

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
        using var file = File.Create(Path.Combine(AppPaths.DataDirectory, "progress-" + name + ".png"));
        png.Save(file);
    }
}
