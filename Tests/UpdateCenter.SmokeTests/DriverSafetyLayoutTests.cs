using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Services;
using static DialogUiFixture;
using static RunnerWaitTests;

// Render only the production controls. No App startup, HWND, input, UAC, driver store or network.
internal static class DriverSafetyLayoutTests
{
    internal static void Run()
    {
        Check(Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory), "N", out _) &&
            !string.Equals(AppPaths.DataDirectory, AppPaths.ResolveDefaultRoot(), StringComparison.OrdinalIgnoreCase),
            "Expected an isolated GUID root");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = VisualQaSafety.CreateApplication();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "D9-layout")).FullName;
                    Console.WriteLine($"D9 detached WPF renders: {folder}");
                    foreach (var theme in new[] { "Chiaro", "Scuro" })
                    foreach (var size in new[] { "Media", "Grande" })
                    foreach (var narrow in new[] { true, false })
                    {
                        ThemeService.Apply(theme);
                        TypographyService.Apply(size);
                        var it = Verify("it", theme, size, narrow, folder);
                        var en = Verify("en", theme, size, narrow, folder);
                        Check(it.Zip(en).All(x => !string.IsNullOrWhiteSpace(x.First) &&
                            !string.IsNullOrWhiteSpace(x.Second) && x.First != x.Second), "Missing IT/EN text");
                    }
                    Console.WriteLine("PASS detached driver panel and recovery selection in 16 layout combinations");
                }
                finally { app.Shutdown(); }
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(thread.Join(TimeSpan.FromSeconds(60)), "Driver safety layout test timed out");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static string[] Verify(string language, string theme, string size, bool narrow, string folder)
    {
        LocalizationService.Initialize(language);
        int width = narrow ? 480 : 1080;
        var sample = $"{language}-{theme}-{size}-{width}";
        bool save = size == "Grande" && (language == "it" && theme == "Chiaro" && narrow ||
            language == "en" && theme == "Scuro" && !narrow);
        var panel = new DriverSafetyPanel();
        var experiment = Find<Button>(panel, "ExperimentButton");
        var recovery = Find<Button>(panel, "RecoveryButton");
        var hint = Find<TextBlock>(panel, "SafetyHint");
        panel.Refresh(false);
        Layout(panel, width);
        string off = Label(experiment);
        Check(recovery.IsEnabled && experiment.IsEnabled == IntelTrialCatalog.Configured, $"{sample} inactive state blocks controls");
        Positions(panel, experiment, recovery, sample);
        Bounds(panel, hint, sample);
        if (save) Save(panel, folder, sample + "-panel-off");

        panel.Refresh(true);
        Layout(panel, width);
        string on = Label(experiment);
        Check(off != on && recovery.IsEnabled, $"{sample} opt-in state or recovery missing");
        Positions(panel, experiment, recovery, sample);
        Bounds(panel, hint, sample);
        if (save) Save(panel, folder, sample + "-panel-on");

        var backups = Enumerable.Range(1, 16).Select(i => new DriverBackupInfo(Guid.NewGuid(),
            new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc).AddMinutes(-i),
            $@"PCI\TEST\{i}", @"PCI\TEST", IntelTrialCatalog.RealtekBuild ? $"QA {i} · Realtek Gaming 2.5GbE Family Controller" : $"QA {i} · Intel Wi-Fi 6E AX210 160MHz",
            IntelTrialCatalog.RealtekBuild ? RealtekEthernetProfile.OriginalVersion : "23.170.0.8", $"oem{i}.inf",
            new string('A', 64), IntelTrialCatalog.RealtekBuild ? RealtekEthernetProfile.Version : "24.90.0.9")).ToArray();
        var window = new DriverRecoveryWindow(backups);
        var root = (FrameworkElement)window.Content;
        var list = Find<ListBox>(window, "BackupList");
        var restore = Find<Button>(window, "RestoreButton");
        var cancel = Find<Button>(window, "CancelButton");
        int w = narrow ? 520 : 740, h = narrow ? 380 : 480;
        Layout(root, w, h);
        Check(list.Items.Count == backups.Length && list.SelectedIndex < 0 && !restore.IsEnabled &&
            !restore.IsDefault && cancel.IsEnabled && cancel.IsCancel && window.DialogResult is null,
            $"{sample} default restore or inaccessible cancellation");
        Bounds(root, list, sample);
        Check(list.ActualHeight >= 52, $"{sample} backup list too small");
        Positions(root, restore, cancel, sample);
        list.SelectedIndex = 0;
        Layout(root, w, h);
        Check(restore.IsEnabled && window.DialogResult is null, $"{sample} selection must not confirm recovery");
        Positions(root, restore, cancel, sample);
        if (save) Save(root, folder, sample + "-recovery");
        list.SelectedIndex = -1;
        Layout(root, w, h);
        Check(!restore.IsEnabled && window.DialogResult is null, $"{sample} selection revocation failed");
        return [off, on, hint.Text, Label(recovery), Label(restore), Label(cancel)];
    }

    private static string Label(Button button) => button.Content is TextBlock text
        ? text.Text : button.Content?.ToString() ?? "";

    private static void Positions(FrameworkElement root, Button a, Button b, string sample)
    {
        var first = Bounds(root, a, sample);
        var second = Bounds(root, b, sample);
        var overlap = Rect.Intersect(first, second);
        Check(a.Focusable && a.IsTabStop && b.Focusable && b.IsTabStop &&
            (overlap.IsEmpty || overlap.Width <= 1 || overlap.Height <= 1), $"{sample} overlap or lost keyboard access");
    }

    private static Rect Bounds(FrameworkElement root, FrameworkElement control, string sample)
    {
        var rect = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
        Check(control.Visibility == Visibility.Visible && rect.Width > 0 && rect.Height > 0 &&
            rect.Left >= -1 && rect.Top >= -1 && rect.Right <= root.ActualWidth + 1 &&
            rect.Bottom <= root.ActualHeight + 1, $"{sample} {control.Name} outside layout {rect}");
        return rect;
    }

    internal static void Layout(FrameworkElement root, int width, int? height = null)
    {
        for (var i = 0; i < 3; i++)
        {
            root.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.Measure(new Size(width, height ?? double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, width, height ?? Math.Ceiling(root.DesiredSize.Height)));
            root.UpdateLayout();
        }
        Check(root.ActualWidth <= width + 1 && (height is null || root.ActualHeight <= height.Value + 1),
            "Control larger than the requested viewport");
    }

    internal static void Save(FrameworkElement root, string folder, string sample)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),
            (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Open(Path.Combine(folder, sample + ".png"), FileMode.CreateNew);
        png.Save(output);
    }
}
