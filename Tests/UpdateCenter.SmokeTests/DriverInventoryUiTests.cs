using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class DriverInventoryUiTests
{
    internal static Task RunAsync(bool live = false, bool preview = false, bool post = false,
        bool vendors = false, bool openNvidia = false) =>
        InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(!(preview && live) && (!post || live), "Conflicting D20 inventory profiles");
        Check(Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory),"N",out _) &&
            !string.Equals(AppPaths.DataDirectory,AppPaths.ResolveDefaultRoot(),StringComparison.OrdinalIgnoreCase),
            "An isolated inventory profile is required");
        JsonStorage.SaveSettings(new AppSettings { ScanAtStartup=false, AutomaticScanInterval="Off",
            CheckAppUpdatesAutomatically=false, NotifyWhenUpdatesAreAvailable=false });
        var app = VisualQaSafety.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,
            vendors ? "D24-apps" : preview ? "D23-pre" : live ? "D23-live" : "D23-layout")).FullName;
        Console.WriteLine("D24 WPF renders " + folder);
        try
        {
            await Verify("it","Chiaro",1240,790,folder,live,preview,post,vendors,openNvidia);
            if (live || preview) return;
            await Verify("en","Scuro",720,500,folder);
            await Verify("en","Chiaro",1240,790,folder);
            await Verify("it","Chiaro",3440,1440,folder);
        }
        finally { app.Shutdown(); }
    });

    private static async Task Verify(string language, string theme, int width, int height, string folder,
        bool live=false, bool preview=false, bool post=false, bool vendors=false, bool openNvidia=false)
    {
        var sample = $"drivers-{language}-{width}x{height}";
        LocalizationService.Initialize(language);
        ThemeService.Apply(theme);
        TypographyService.Apply("Media");
        HardwareScanResult? hardware = null;
        DriverScanResult? windows = null;
        MainViewModel LiveModel()
        {
            // Same production providers and button as the app. No WinGet, app
            // update, telemetry, startup, tray or install workflow in this test.
            var real = ScanServices.Create();
            return new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware = async token => new QuickHardwareSnapshot(hardware = await real.Hardware(token),null),
                Hardware = async token => hardware = await real.Hardware(token),
                Drivers = async (token,devices) => windows = await real.Drivers(token,devices),
                Catalog = real.Catalog,
                Discovery = real.Discovery
            },DialogUiFixture.RejectingAppService());
        }
        MainViewModel PreviewModel()
        {
            var before = AmdBundleTests.Fixture();
            var findings = before.Online;
            return new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware = _ => Task.FromResult(new QuickHardwareSnapshot(before,null)),
                Hardware = _ => Task.FromResult(before),
                Drivers = (_,_) => Task.FromResult(new DriverScanResult { SourcesChecked = ["Windows Update"] }),
                Discovery = (_,_) => Task.FromResult<IReadOnlyList<OnlineFinding>>(findings)
            },DialogUiFixture.RejectingAppService());
        }
        var vm = live ? LiveModel() : preview ? PreviewModel() : DriverInventoryEngineTests.Model(500);
        vm.Settings.LanguageMode = language;
        vm.Settings.ThemeMode = theme;
        var window = new MainWindow(null,vm)
        {
            ShowInTaskbar=false, ShowActivated=false, Width=width, Height=height
        };
        // Build the real shell but never show/activate it or run production startup.
        foreach (var handler in VisualQaSafety.ApplicationHandlers(window, FrameworkElement.LoadedEvent))
            window.RemoveHandler(FrameworkElement.LoadedEvent, handler);
        VisualQaSafety.StopTimers(window);
        T Find<T>(string name) where T:FrameworkElement => window.FindName(name) as T ??
            throw new InvalidOperationException(sample + " missing " + name);
        var frame = (FrameworkElement)window.Content;
        var page = Find<FrameworkElement>("HardwarePage");
        var grid = Find<DataGrid>("DriverInventoryGrid");
        var details = Find<FrameworkElement>("DriverDetailsPane");
        var query = Find<TextBox>("DriverInventorySearch");
        var category = Find<ComboBox>("DriverTypeChoice");
        var status = Find<ComboBox>("DriverStatusChoice");
        void Layout() => DriverSafetyLayoutTests.Layout(frame,width,height);
        bool Visible(FrameworkElement element)
        {
            if (element.ActualWidth<=0 || element.ActualHeight<=0) return false;
            for (DependencyObject? p=element; p!=null; p=VisualTreeHelper.GetParent(p))
            {
                if (p is UIElement e && e.Visibility!=Visibility.Visible) return false;
                if (p==frame) return true;
            }
            return false;
        }
        bool Inside(FrameworkElement element, FrameworkElement container)
        {
            if (!Visible(element)) return false;
            var point = element.TranslatePoint(default,container);
            return point.X>=-1 && point.Y>=-1 && point.X+element.ActualWidth<=container.ActualWidth+1 &&
                point.Y+element.ActualHeight<=container.ActualHeight+1;
        }
        async Task VendorDetails()
        {
            Check(hardware!=null && hardware.VerifiedApplications.Contains(VendorApplication.Nvidia),
                "Missing local NVIDIA proof");
            void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Close()
            {
                Click(Find<Button>("DriverDetailsClose"));
                query.SetCurrentValue(TextBox.TextProperty,"");
                Layout();
            }
            var scroll=Find<ScrollViewer>("DriverDetailsScroll");
            var advanced=Find<ItemsControl>("DriverAdvancedGuides");
            var expected=hardware!.VerifiedApplications;
            foreach(var tool in vm.VendorTools.Where(x=>x.Tool!=null))
                Console.WriteLine($"Advanced · {tool.Tool} · {tool.ActionLabel} · {tool.Url}");
            foreach(var row in vm.DriverInventory.Where(d=>d.DeviceName.Contains("G HUB",StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine($"G HUB inventory · {row.DeviceName} · {row.Provider} · verified family {DriverSupportPolicy.IsGHubDevice(row)}");
            foreach(var app in Enum.GetValues<VendorApplication>())
            {
                var match=vm.DriverInventory.FirstOrDefault(d=>d.VendorTool==app &&
                    (app==VendorApplication.GHub || d.DeviceClass.Equals("Display",StringComparison.OrdinalIgnoreCase)));
                if(match==null)
                {
                    Console.WriteLine($"Missing row {app}");
                    continue;
                }
                query.SetCurrentValue(TextBox.TextProperty,match.DeviceName);
                Layout();
                grid.ScrollIntoView(match);
                Layout();
                var row=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(match);
                Click(Visuals<Button>(row).Single(Visible));
                Layout();
                var primary=Visuals<Button>(Find<ItemsControl>("DriverRowGuides"))
                    .Single(b=>b.DataContext is VendorSupportItem item && item.Tool==app);
                var action=(VendorSupportItem)primary.DataContext;
                Check(Inside(primary,scroll) && action.IsInstalledApplication==expected.Contains(app) &&
                    !Visible(Find<Button>("DriverOpenUpdate")) && action.ApplicationPath.Length==0 &&
                    primary.Tag is string url && DriverSupportPolicy.ApplicationFor(url)==app &&
                    action.ActionLabel.StartsWith(expected.Contains(app) ? "Apri " : "Pagina ufficiale"),
                    "Wrong, clipped or installable app action");
                DriverSafetyLayoutTests.Save(frame,folder,sample+"-"+app);
                Console.WriteLine($"PASS VendorDetails.{app} · {match.DeviceName} · {primary.Content}");
                Close();
            }
            Click(Find<Button>("DriverAdvancedButton"));
            Layout();
            Button? target=null;
            foreach(var app in new[] { VendorApplication.GHub, VendorApplication.Adrenalin, VendorApplication.Nvidia })
            {
                var button=Visuals<Button>(advanced).FirstOrDefault(b=>b.DataContext is VendorSupportItem it && it.Tool==app);
                if (button==null) continue;
                var y=button.TranslatePoint(default,scroll).Y;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset+y-235);
                Layout();
                var item=(VendorSupportItem)button.DataContext;
                Check(Inside(button,scroll) && item.IsInstalledApplication==expected.Contains(app) &&
                    DriverSupportPolicy.ApplicationFor(item.Url)==app && Equals(button.Tag,item.Url) &&
                    Equals(button.Content,item.ActionLabel) && item.ApplicationPath.Length==0,
                    "Wrong Advanced destination");
                DriverSafetyLayoutTests.Save(frame,folder,sample+"-Advanced-"+app);
                Console.WriteLine($"PASS VendorAdvanced.{app} · {button.Content}");
                if (app==VendorApplication.Nvidia) target=button;
            }
            Check(target!=null && target.IsEnabled && Equals(target.Content,"Apri NVIDIA App") &&
                window.VendorAppTestOpen==null && window.DriverPageOpener==null,"Unverified production button");
            if(!openNvidia) return;
            // Explicit opt-in only. Launch exactly once, through the same XAML handler as the user.
            static bool HasWindow()
            {
                var path=VendorApplications.ExpectedPath(VendorApplication.Nvidia);
                using var self=System.Diagnostics.Process.GetCurrentProcess();
                var candidates=System.Diagnostics.Process.GetProcessesByName("NVIDIA App");
                try
                {
                    foreach(var p in candidates)
                    {
                        try
                        {
                            if(p.SessionId==self.SessionId && p.MainWindowHandle!=0 &&
                                string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) return true;
                        }
                        catch (Exception) { }
                    }
                    return false;
                }
                finally { foreach(var p in candidates) p.Dispose(); }
            }
            bool before=HasWindow();
            Console.WriteLine($"NVIDIA App visible window before click {before}. One explicit WPF click, production app handler.");
            Click(target!);
            await window.DriverPagePending;
            Layout();
            for(int i=0;i<100 && !HasWindow();i++) await Task.Delay(250);
            Check(HasWindow() && Equals(target!.Content,"Apri NVIDIA App"),
                "A same-session signed-path NVIDIA window was not confirmed after the click");
            Console.WriteLine("PASS VendorAdvanced.NvidiaClick · matching same-session NVIDIA App main window after click");
        }

        async Task CheckAmdDetails()
        {
            var profile = preview ? "pre-upgrade fixture" : "post-upgrade live";
            var plan = vm.ChipsetPlan;
            Console.WriteLine($"D22 {profile} · bundle {plan?.Revision ?? "—"} · targets {plan?.Targets.Count ?? 0} · CanInstall {plan?.CanInstall ?? false}");
            Check(preview ? plan is { Targets.Count: 2, CanInstall: false } &&
                vm.DriverInventory.Count(d=>d.Assessment==DriverAssessment.Candidate)==2 : plan==null,
                "Unexpected AMD bundle or candidates " + profile);
            var panel = Find<AmdChipsetPanel>("AmdChipset");
            var scroll = Find<ScrollViewer>("DriverDetailsScroll");
            status.SetCurrentValue(Selector.SelectedValueProperty,"Tutti");
            foreach (var (name,service,oldVersion,newVersion) in new[]
                { ("PSP","amdpsp","5.44.0.0","5.53.0.0"), ("PPM","amdppkg","8.0.0.62","8.0.0.66") })
            {
                var target = vm.DriverInventory.Single(d=>string.Equals(d.DriverService,service,StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"{name} | {target.DeviceName} | {target.InfName} | {target.InstalledVersion} | signed {target.IsSigned} | " +
                    $"{target.Assessment} | {target.Status} | {target.AvailableVersion} | {target.AvailableSource}");
                Check(target.InstalledVersion==(preview ? oldVersion : newVersion) && target.IsSigned &&
                    !target.IsProblem && !target.HasUpdate && !target.CanOpenUpdate && target.MatchedOffer==null &&
                    (target.Assessment==DriverAssessment.Candidate)==preview && (!preview ||
                        target.AvailableVersion==newVersion &&
                        plan!.Targets.Any(t=>t.DeviceId==target.DeviceId && t.Target==newVersion)),
                    $"Unexpected {name} offer or version in {profile}");
                query.SetCurrentValue(TextBox.TextProperty,target.InfName);
                Layout();
                grid.ScrollIntoView(target);
                Layout();
                var current = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(target);
                Visuals<Button>(current).Single(Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Check(Visible(details) && Visible(panel) && !Visible(Find<Button>("DriverOpenUpdate")) &&
                    ReferenceEquals(Find<FrameworkElement>("DriverEvidenceCard").DataContext,target) &&
                    Find<TextBlock>("DriverEvidenceMetadata").Text.Contains(target.InfName),
                    $"Missing or incorrect {name} details in {profile}");
                if (preview && name=="PSP")
                {
                    var primary=Visuals<Button>(Find<ItemsControl>("DriverRowGuides")).First(Visible);
                    Check(Equals(primary.Tag,DriverSupportTests.Amd) && Inside(primary,scroll),"Missing AMD platform page");
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-PSP-support");
                }
                panel.Details.IsExpanded = true;
                Layout();
                // Allow the native Fluent expander transition to settle before measuring the grid.
                await Task.Delay(400);
                Layout();
                if (post && name=="PSP")
                {
                    // This read-only check covers every component in the panel once.
                    Check(Visible(panel.Verify) && panel.Verify.IsEnabled,"Local verification unavailable");
                    panel.Verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await panel.Pending;
                    Layout();
                    Console.WriteLine("D23 " + panel.Outcome.Text);
                    foreach (var group in panel.Rows.Children.OfType<TextBlock>().GroupBy(Grid.GetRow))
                        Console.WriteLine(string.Join(" | ",group.OrderBy(Grid.GetColumn).Select(cell=>cell.Text)));
                    foreach (var label in new[] {"PSP","PPM Provisioning"})
                        Check(panel.Rows.Children.OfType<TextBlock>().GroupBy(Grid.GetRow)
                            .Any(g=>g.Single(x=>Grid.GetColumn(x)==0).Text==label &&
                                    g.Single(x=>Grid.GetColumn(x)==3).Text=="Verificati"),
                            "Live CAT/member verification failed for "+label);
                }
                Check(panel.FindName("ImageCheck")==null && panel.FindName("ImageOutcome")==null &&
                    Visible(panel.Verify) && Visible(panel.Source) && panel.Verify.IsEnabled && panel.Source.IsEnabled &&
                    !Visuals<TextBlock>(panel).Any(t=>t.Text.Contains("EXE",StringComparison.OrdinalIgnoreCase)),
                    "Obsolete AMD executable action or missing driver check / notes");
                Console.WriteLine($"PASS DriverInventoryUiTests.ChipsetActions {name} · {panel.Preflight.Text} · {panel.Verify.Content} · {panel.Source.Content}");
                Check(panel.Preflight.Text.Contains(preview ? "Installazione diretta disabilitata" : "già allineati") &&
                    (preview ? panel.Outcome.Text.Length==0 : panel.Outcome.Text.Length>0),
                    $"Wrong preflight or unexpected automatic verification for {name} in {profile}");
                scroll.ScrollToEnd();
                Layout();
                if (!Inside(panel.Preflight,scroll) || !Inside(panel.Rows,scroll))
                {
                    var y = panel.Preflight.TranslatePoint(default,scroll).Y;
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + y - 28);
                    Layout();
                }
                DriverSafetyLayoutTests.Save(frame,folder,sample+"-"+name+"-preflight");
                Check(Inside(panel.Preflight,scroll) && Inside(panel.Rows,scroll) && panel.Rows.ActualHeight>100,
                    $"{name} preflight clipped in {profile}");
                Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                query.SetCurrentValue(TextBox.TextProperty,"");
                Layout();
            }
            Console.WriteLine($"PASS {profile} · HardwareNav > DriverScanButton > PSP/PPM details · no AMD installation");
        }
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            // The default Visibility.Collapsed would skip layout and choose the icon-only sidebar at every width.
            window.Visibility=Visibility.Hidden;
            typeof(MainWindow).GetMethod("UpdateAppearanceTheme", BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(window,null);
            window.Measure(new Size(width,height));
            window.Arrange(new Rect(0,0,width,height));
            typeof(MainWindow).GetMethod("ApplyResponsiveLayout", BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(window,null);
            LocalizationService.ApplyTo(window);
            Find<Button>("HardwareNav").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            var scan = Find<Button>("DriverScanButton");
            Check(scan.IsEnabled && page.Visibility==Visibility.Visible, sample+" navigation/scan availability");
            scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0; i<(live ? 12000 : 500) && vm.IsBusy; i++) await Task.Delay(20);
            if (preview)
            {
                Check(!vm.IsBusy && !window.IsVisible && vm.DriverCount>0,"Missing pre-upgrade inventory");
                Layout();
                DriverSafetyLayoutTests.Save(frame,folder,sample);
                await CheckAmdDetails();
                return;
            }
            if (live)
            {
                Check(!vm.IsBusy && !window.IsVisible && vm.DriverCount>0 && hardware!=null,"Missing real inventory");
                Layout();
                DriverSafetyLayoutTests.Save(frame,folder,sample);
                Console.WriteLine($"Scan {DateTimeOffset.Now:O} · OS {Environment.OSVersion.Version} · " +
                    $"Inventory {grid.Items.Count}/{vm.DriverCount} · WUA {windows?.Updates.Count} · " +
                    $"Sources {string.Join(", ",windows?.SourcesChecked ?? [])} · Warnings {windows?.SourceWarnings.Count}");
                Console.WriteLine(vm.InventoryCoverage);
                foreach (var group in vm.DriverInventory.GroupBy(d=>d.Assessment))
                    Console.WriteLine($"{group.Key} {group.Count()}");
                Console.WriteLine($"PnP {vm.InventoryProblemCount} · installable queue {vm.Updates.Count(x=>x.CanInstall)}");
                foreach(var finding in hardware!.Online)
                    Console.WriteLine($"{finding.Source} | {finding.State} | {finding.Version} | {finding.Released:yyyy-MM-dd} | {finding.Detail} | {finding.Url}");
                foreach(var device in vm.DriverInventory.Where(d=>d.Assessment is DriverAssessment.Candidate or DriverAssessment.Managed))
                    Console.WriteLine($"{device.DeviceClass} | {device.DeviceName} | {device.InfName} | {device.InstalledVersion} | {device.AvailableVersion} | {device.Status} | {device.AvailableSource} | CanOpenUpdate={device.CanOpenUpdate}");
                Check(vm.DriverInventory.Where(d=>d.Assessment is DriverAssessment.Managed or DriverAssessment.Candidate)
                    .All(d=>!d.CanOpenUpdate && !d.HasUpdate && d.MatchedOffer==null),"Advisory promoted to installable");
                Check(vm.DriverInventory.Select(d=>d.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count()==vm.DriverCount,
                    "Real device counted twice");
                var ids=hardware.Instances.Select(d=>d.DeviceId).Concat(hardware.Problems.Select(p=>p.DeviceId))
                    .Where(x=>!string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Check(ids.SetEquals(vm.DriverInventory.Select(d=>d.DeviceId)),"Inventory projection lost real identities");
                Console.WriteLine($"PASS raw observations {hardware.Instances.Count} · unique IDs {ids.Count} · represented {vm.DriverCount}");
                if (vendors)
                {
                    await VendorDetails();
                    Console.WriteLine("PASS DriverInventoryUiTests.VendorDetails · real WPF navigation, read-only scan, no driver operation");
                    return;
                }
                status.SetCurrentValue(Selector.SelectedValueProperty,"Attention");
                Layout();
                Check(grid.Items.Count==vm.InventoryReviewCount,"Counter and attention filter disagree");
                if (post)
                {
                    var wifi=vm.DriverInventory.Single(d=>d.ProfileKey=="mtkwl6ex");
                    Check(wifi.Assessment==DriverAssessment.Review && wifi.AvailableVersion=="—" &&
                        !wifi.HasUpdate && !wifi.CanOpenUpdate && wifi.MatchedOffer==null &&
                        grid.Items.Contains(wifi) && vm.Updates.All(o=>o.WindowsDriverHardwareId!=DriverSupportTests.WifiId),
                        "Manual MSI reference must be visible only as review");
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-Attention");
                    grid.ScrollIntoView(wifi);
                    Layout();
                    var entry=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(wifi);
                    Visuals<Button>(entry).Single(Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    var primary=Visuals<Button>(Find<ItemsControl>("DriverRowGuides")).First(Visible);
                    Check(Inside(primary,Find<ScrollViewer>("DriverDetailsScroll")) &&
                        Equals(primary.Tag,DriverSupportTests.MsiWifi) && !Visible(Find<Button>("DriverOpenUpdate")),
                        "No direct support for the MSI network device");
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-RZ616-support");
                    var opened=new List<string>();
                    window.DriverPageOpener=opened.Add;
                    primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await window.DriverPagePending;
                    Check(opened.SequenceEqual(new[]{DriverSupportTests.MsiWifi}),"Unexpected support dispatch");
                    Console.WriteLine($"PASS DriverInventoryUiTests.MsiReview · {wifi.DeviceName} · {wifi.InfName} · {wifi.InstalledVersion} · {wifi.Status} · {opened[0]} · shell intercepted");
                    Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                }
                foreach(var state in new[] { "Candidate", "Managed" })
                {
                    status.SetCurrentValue(Selector.SelectedValueProperty,state);
                    Layout();
                    Check(grid.Items.Count==vm.DriverInventory.Count(d=>d.Assessment.ToString()==state),"Real filter "+state);
                    if (grid.Items.Count==0) continue;
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-"+state);
                    var target=grid.Items.Cast<DriverInventoryItem>().FirstOrDefault(d=>state=="Managed"
                        ? d.ProfileKey=="nvidia" : d.DeviceName.Contains("PSP")) ?? (DriverInventoryItem)grid.Items[0];
                    grid.ScrollIntoView(target);
                    Layout();
                    var liveRow=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(target);
                    Visuals<Button>(liveRow).Single(Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(Visible(details) && !Visible(Find<Button>("DriverOpenUpdate")) &&
                        Visuals<Button>(Find<ItemsControl>("DriverRowGuides")).Any(Visible),"Official route missing "+state);
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-"+state+"-details");
                    if (post && state=="Managed")
                    {
                        var nvidia=Find<NvidiaDisplayPanel>("NvidiaDisplay");
                        var scroll=Find<ScrollViewer>("DriverDetailsScroll");
                        var primary=Visuals<Button>(Find<ItemsControl>("DriverRowGuides")).First(Visible);
                        Check(target.ProfileKey=="nvidia" && Visible(nvidia) && Equals(primary.Tag,DriverSupportPolicy.NvidiaApp) &&
                            nvidia.Compare.IsEnabled && nvidia.FindName("Verify")==null && nvidia.FindName("FileResult")==null &&
                            Visuals<Button>(nvidia).Where(Visible).SequenceEqual(new[]{nvidia.Compare}),
                            "NVIDIA comparison or official page missing, or an extra action survived");
                        nvidia.Details.IsExpanded=true;
                        await Task.Delay(400);
                        Layout();
                        scroll.ScrollToEnd();
                        Layout();
                        Check(Inside(nvidia.Compare,scroll) && Inside(nvidia.Limits,scroll) &&
                            !Visuals<TextBlock>(nvidia).Any(t=>t.Text.Contains("EXE",StringComparison.OrdinalIgnoreCase)),
                            "NVIDIA action clipped or executable text survived");
                        DriverSafetyLayoutTests.Save(frame,folder,sample+"-NVIDIA");
                        Console.WriteLine($"PASS DriverInventoryUiTests.NvidiaActions · {target.DeviceName} · {nvidia.Compare.Content} · NVIDIA App · no EXE UI");
                    }
                    Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                }
                if (post)
                {
                    var radeon=grid.Items.Cast<DriverInventoryItem>().Single(d=>
                        d.DeviceClass.Equals("Display",StringComparison.OrdinalIgnoreCase) && d.AvailableSource=="AMD Adrenalin");
                    grid.ScrollIntoView(radeon);
                    Layout();
                    var entry=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(radeon);
                    Visuals<Button>(entry).Single(Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    var primary=Visuals<Button>(Find<ItemsControl>("DriverRowGuides")).First(Visible);
                    Check(Equals(primary.Tag,"https://www.amd.com/en/products/software/adrenalin.html") &&
                        !Visible(Find<Button>("DriverOpenUpdate")) && !Visuals<Button>(details).Where(Visible)
                            .Any(x=>x.Content?.ToString()?.Contains("EXE",StringComparison.OrdinalIgnoreCase)==true),
                        "Radeon official route lost or executable action surfaced");
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-Radeon");
                    Console.WriteLine("PASS DriverInventoryUiTests.RadeonActions · AMD Adrenalin · no EXE UI");
                    Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                }
                status.SetCurrentValue(Selector.SelectedValueProperty,"Tutti");
                foreach (var source in new[] {"Realtek PCIe","MSI"})
                {
                    var finding=hardware.Online.FirstOrDefault(x=>x.Source==source &&
                        vm.DriverInventory.Any(d=>d.DeviceId==x.DeviceId && d.DeviceClass.Equals("Net",StringComparison.OrdinalIgnoreCase)));
                    if (finding==null) continue;
                    var network=vm.DriverInventory.Single(d=>d.DeviceId==finding.DeviceId);
                    query.SetCurrentValue(TextBox.TextProperty,network.InfName);
                    Layout();
                    grid.ScrollIntoView(network);
                    Layout();
                    var networkRow=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(network);
                    Visuals<Button>(networkRow).Single(Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(Visible(details) && network.SupportLinks.Any(x=>x.Url==finding.Url)
                        && network.CompatibilityDetail.Contains(finding.Detail),"Network evidence and link");
                    DriverSafetyLayoutTests.Save(frame,folder,sample+"-"+source.Split(' ')[0]+"-details");
                    Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    query.SetCurrentValue(TextBox.TextProperty,"");
                    Layout();
                }
                if (post) await CheckAmdDetails();
                Console.WriteLine("PASS WPF HardwareNav > DriverScanButton > filters > details · real hardware, WUA, online discovery");
                return;
            }
            Check(!vm.IsBusy && vm.DriverCount==500, sample+" fixture scan did not finish");
            Layout();
            DriverSafetyLayoutTests.Save(frame,folder,sample);
            var rows = Visuals<DataGridRow>(grid).Where(Visible).ToArray();
            var headers = Visuals<DataGridColumnHeader>(grid).Where(h=>Visible(h) && h.Column!=null).ToArray();
            var complete = rows.Count(row=>Inside(row,grid) && Inside(row,frame));
            var scrollers = Visuals<ScrollViewer>(page).Where(s=>Visible(s) && s.ScrollableHeight>0 &&
                s.VerticalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible).ToArray();
            var columns = grid.Columns.Where(c=>c.Visibility==Visibility.Visible).ToArray();
            Console.WriteLine($"{sample} grid {grid.ActualWidth}x{grid.ActualHeight}, rows {complete} complete, " +
                $"{rows.Length} realized, {headers.Length} headers, {scrollers.Length} scroll surfaces, {grid.Items.Count} total");
            Check(!window.IsVisible && !window.IsActive && !Visible(details),sample+" hidden test host or overlay");
            var sidebar = ((ColumnDefinition)window.FindName("SidebarColumn")).ActualWidth;
            Check((width>=1200 ? sidebar>200 : sidebar<100), $"{sample} wrong sidebar {sidebar}, shell {window.ActualWidth}");
            Check(Inside(grid,frame) && Inside(query,frame) && Inside(category,frame) && Inside(status,frame) &&
                Inside(scan,frame) && (width<1200 || Inside(Find<FrameworkElement>("DriverSummaryPanel"),frame)),
                sample+" first viewport lost controls");
            Check(grid.Items.Count==500 && grid.EnableRowVirtualization && grid.EnableColumnVirtualization &&
                ScrollViewer.GetCanContentScroll(grid) && VirtualizingPanel.GetVirtualizationMode(grid)==VirtualizationMode.Recycling &&
                rows.Length<80 && complete>=(width>=1200 ? 5 : 1),sample+" viewport or virtualization");
            Check(grid.Columns.Count==6 && columns.Length>=3 && headers.Length>=3 &&
                headers.All(h=>Inside(h,frame)) && (width<1200 || columns.Length==6),sample+" column visibility");
            Check(scrollers.Length==1 && grid.IsAncestorOf(scrollers[0]) && scrollers[0].ScrollableWidth<1,
                sample+" nested or horizontal scrolling");
            Check(query.IsTabStop && category.IsTabStop && status.IsTabStop && grid.Focusable,
                sample+" controls excluded from keyboard navigation");
            Check(Visuals<TextBlock>(grid).Any(t=>Visible(t) && t.DataContext is DriverInventoryItem d && t.Text==d.Status),
                sample+" missing row status text");
            Check(Find<Button>("HardwareNav").Content?.ToString() != "Driver e chipset" || language=="it",
                sample+" navigation localization");

            var problemRow = rows.First(r=>r.Item is DriverInventoryItem {IsProblem:true, HasUpdate:true});
            var detailsButton=Visuals<Button>(problemRow).Single(Visible);
            var viewport=Visuals<ScrollContentPresenter>(scrollers[0]).Single(p=>p.TemplatedParent==scrollers[0]);
            var rightGap=viewport.ActualWidth-detailsButton.TranslatePoint(new Point(detailsButton.ActualWidth,0),viewport).X;
            Check(rightGap>=1 && Inside(detailsButton,viewport),$"{sample} details button clipped, right margin {rightGap:F1}");
            Console.WriteLine($"{sample} details button right margin {rightGap:F1} DIP before scrollbar");
            detailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(Visible(details) && Visible(Find<FrameworkElement>("DriverDiagnosis")) &&
                ReferenceEquals(Find<FrameworkElement>("DriverEvidenceCard").DataContext,problemRow.Item) &&
                Find<TextBlock>("DriverEvidenceMetadata").Text.Contains("oem4.inf"),
                sample+" row click lost camera PnP problem or INF");
            if(width==1240 && language=="it") DriverSafetyLayoutTests.Save(frame,folder,sample+"-camera");
            Find<Button>("DriverDetailsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(!Visible(details),sample+" close details button");

            category.SetCurrentValue(Selector.SelectedValueProperty,"Audio");
            Layout();
            Check(grid.Items.Count==3,sample+" audio category");
            query.SetCurrentValue(TextBox.TextProperty,"oem1.inf");
            Layout();
            Check(grid.Items.Count==2,sample+" filtered duplicate devices");
            status.SetCurrentValue(Selector.SelectedValueProperty,"Available");
            Layout();
            Check(grid.Items.Count==0 && Visible(Find<FrameworkElement>("DriverInventoryEmptyState")),sample+" zero results");
            query.SetCurrentValue(TextBox.TextProperty,"");
            category.SetCurrentValue(Selector.SelectedValueProperty,"Tutti");
            Layout();
            Check(grid.Items.Count==2 && vm.InventoryUpdateCount==2 && vm.InventoryReviewCount==2 &&
                vm.InventoryProblemCount==2,sample+" mixed counters or status filter");
            status.SetCurrentValue(Selector.SelectedValueProperty,"Tutti");
            Layout();
            var last = grid.Items[499];
            grid.ScrollIntoView(last);
            Layout();
            var row = grid.ItemContainerGenerator.ContainerFromItem(last) as DataGridRow;
            Check(row!=null && Inside(row,grid) && Visuals<DataGridRow>(grid).Count()<80,
                sample+" last device unavailable or unbounded containers");
            var cell = Visuals<DataGridCell>(row!).First(Visible);
            grid.SelectedItem=last;
            grid.CurrentCell=new DataGridCellInfo(last,cell.Column);
            Layout();
            var offset = scrollers[0].VerticalOffset;
            Check(KeyPress(cell,Key.Enter,frame),sample+" Enter not handled");
            Layout();
            var close = Find<Button>("DriverDetailsClose");
            if(width<=1240) DriverSafetyLayoutTests.Save(frame,folder,sample+"-details");
            Check(Visible(details) && Inside(close,frame) &&
                ReferenceEquals(Find<FrameworkElement>("DriverEvidenceCard").DataContext,last),
                sample+" Enter opened incorrect details");
            Check(KeyPress(close,Key.Escape,frame),sample+" Escape not handled");
            Layout();
            Check(!Visible(details) && grid.SelectedItem==last && grid.CurrentCell.Item==last &&
                Math.Abs(scrollers[0].VerticalOffset-offset)<1,sample+" row, current cell or scroll lost on Escape");
            Console.WriteLine("PASS "+sample+" navigation, filters, last row, routed Enter/Escape and selection");
        }
        finally
        {
            VisualQaSafety.StopTimers(window);
            window.Close();
        }
    }

    private static bool KeyPress(UIElement target, Key key, Visual frame)
    {
        var source = new DetachedSource { RootVisual=frame };
        var e = new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){ RoutedEvent=Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(e);
        return e.Handled;
    }

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T item) yield return item;
            foreach(var descendant in Visuals<T>(child)) yield return descendant;
        }
    }
}
