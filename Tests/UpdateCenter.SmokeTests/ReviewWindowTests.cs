using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static partial class UnifiedConsentUiTests
{
    private static void VerifyReviewWindow(string root)
    {
        var output = Directory.CreateDirectory(Path.Combine(root, "_output", "review-window-ui")).FullName;
        var samples = new[] { ("7-Zip (x64)", "26.02", "26.06"), ("Arduino IDE", "2.3.8", "2.3.9"),
            ("Docker Desktop", "4.99.0", "4.103.0"), ("Git", "2.50.1", "2.56.1.2"),
            ("Microsoft .NET SDK 8 (x64)", "8.0.423", "8.0.428"), ("Microsoft GameInput", "4.0.306.0", "4.1.327") };
        var items = Enumerable.Range(0, 19).Select(i => new UpdateItem
        {
            Name = i < samples.Length ? samples[i].Item1 : "Example " + i, Id = "Fixture.App" + i,
            Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = i < samples.Length ? samples[i].Item2 : "1.0",
            AvailableVersion = i < samples.Length ? samples[i].Item3 : "2.0",
            WinGetBinding = new("machine", $@"ARP\Machine\X64\Example{i}", "S-1-5-21-1000", "v1.30.320",
                new string('A', 64), "inno", "x64", i == 5 ? "RemovesPreviousVersion" : "Safe")
        }).ToArray();
        var plan = Plan(items);
        foreach (var (line, flag, percent, low) in new (byte, byte, byte, bool)[]
        {
            (0, 2, 0, true), (0, 2, 23, true), (0, 1, 29, true), (0, 1, 30, false),
            (0, 1, 31, false), (0, 2, 255, false), (0, 128, 12, false), (0, 255, 12, false),
            (1, 8, 24, false), (255, 2, 24, false)
        })
            Check(new PowerReading(line, flag, percent).LowBattery == low, "Wrong battery threshold or AC state");
        foreach (var (language, theme, width, height, size) in new[] {
            ("it", "Chiaro", 920, 680, "Media"), ("en", "Scuro", 920, 680, "Media"),
            ("it", "Scuro", 720, 500, "Grande"), ("en", "Chiaro", 480, 320, "Grande") })
        {
            LocalizationService.Initialize(language);
            ThemeService.Apply(theme);
            TypographyService.Apply(size);
            PowerReading? sample = new(0, 2, 23);
            var power = new PreflightResult { PowerProbe = () => sample, DiskStatus = "100 GB" };
            PreflightService.RefreshPower(power);
            var window = new UpdateConfirmationWindow([plan], power);
            Console.WriteLine($"Requested {window.Width}x{window.Height} DIP for 19 rows");
            window.Width = width;
            window.Height = height;
            Modal(window, w =>
            {
                var grid = Find<DataGrid>(w, "ItemsGrid");
                Save(w, Path.Combine(output, $"review-{language}-{width}.png"));
                Console.WriteLine($"{language} {theme} {w.ActualWidth}x{w.ActualHeight} grid={grid.ActualHeight} rows={grid.Items.Count} battery={w.FindName("BatteryNotice") is FrameworkElement { IsVisible:true }}");
                Check(w.FindName("BatteryNotice") is FrameworkElement { IsVisible:true }, "No visible low battery alert at 23%");
                Check(Find<TextBlock>(w, "BatteryTitle").Text.Contains("23%") && Find<Border>(w, "RemovalNotice").IsVisible &&
                    Find<Button>(w, "ConfirmButton").IsEnabled, "Warnings should coexist without blocking ordinary updates");
                var viewer = VisualQaSafety.Nodes(grid).OfType<ScrollViewer>().First();
                Check(viewer.ScrollableWidth == 0 && viewer.ViewportHeight >= 42 &&
                    grid.ItemContainerGenerator.ContainerFromIndex(0) is DataGridRow { IsVisible: true },
                    $"No usable first row: {viewer.ViewportHeight} DIP, horizontal={viewer.ScrollableWidth}");
                var range = Find<TextBlock>(w, "FooterInfoText");
                if (width > 800)
                {
                    Check(range.Text.StartsWith("1–"), $"Missing initial range: {range.Text}");
                    viewer.ScrollToBottom();
                    w.UpdateLayout();
                    Check(!range.Text.StartsWith("1–") && range.Text.Contains("–19"), $"Stale range: {range.Text}");
                    viewer.ScrollToTop();
                    w.UpdateLayout();
                }
                var bottom = Find<Button>(w, "ConfirmButton");
                Check(bottom.TransformToAncestor(w).TransformBounds(new Rect(bottom.RenderSize)).Bottom <= w.ActualHeight,
                    "Action outside work area");
                var fg = Luminance((SolidColorBrush)Find<TextBlock>(w, "BatteryTitle").Foreground);
                var bg = Luminance((SolidColorBrush)Find<Border>(w, "BatteryNotice").Background);
                Check((Math.Max(fg, bg) + .05) / (Math.Min(fg, bg) + .05) >= 4.5, "Insufficient battery warning contrast");
                sample = new(1, 8, 23);
                window.RefreshPower();
                w.UpdateLayout();
                Check(!Find<Border>(w, "BatteryNotice").IsVisible && bottom.IsEnabled, "Stale unplugged warning");
                sample = new(0, 1, 30);
                window.RefreshPower();
                Check(!Find<Border>(w, "BatteryNotice").IsVisible, "30% should not trigger alert");
                sample = new(0, 1, 29);
                Click(bottom);
                w.UpdateLayout();
                Check(w.DialogResult is null && Find<Border>(w, "BatteryNotice").IsVisible && bottom.IsEnabled,
                    "Click must not authorize a newly discovered power risk");
                sample = null;
                window.RefreshPower();
                Check(!Find<Border>(w, "BatteryNotice").IsVisible, "Unknown power presented as a low reading");
                w.Close();
            });
        }
        foreach (var otherBlock in new[] { true, false })
        {
            PowerReading? sample = new(0, 2, 23);
            var checks = new PreflightResult { SensitivePowerCheck = true, PowerProbe = () => sample };
            if (otherBlock) checks.BlockingIssues.Add("Disk");
            PreflightService.RefreshPower(checks);
            var window = new UpdateConfirmationWindow([plan], checks);
            Modal(window, w =>
            {
                var confirm = Find<Button>(w, "ConfirmButton");
                Check(!confirm.IsEnabled, "Low battery did not block sensitive plans");
                foreach (var power in new PowerReading?[] { null, new(255, 255, 255), new(0, 2, 25) })
                {
                    sample = power;
                    window.RefreshPower();
                    Check(!confirm.IsEnabled, "Power block cleared without a valid recovery");
                }
                sample = new(1, 8, 23);
                window.RefreshPower();
                Check(confirm.IsEnabled == !otherBlock && !Find<Border>(w, "BatteryNotice").IsVisible,
                    "Restoring AC must clear only the power block");
                sample = new(0, 1, 26);
                window.RefreshPower();
                Check(checks.Warnings.Count == 1 && confirm.IsEnabled == !otherBlock, "Existing power advisory lost");
                sample = new(0, 2, 24);
                window.RefreshPower();
                Check(!confirm.IsEnabled && checks.Warnings.Count == 0 && w.DialogResult is null, "Did not reapply power gate");
                w.Close();
            });
        }
        Console.WriteLine("PASS 19-row review, 4 layouts, 10 power states, reconnect, late warning, sensitive and unrelated blocks. No provider invoked.");
    }
}
