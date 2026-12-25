using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class VendorActionUiTests
{
    private const string Gpu = @"PCI\VEN_10DE&DEV_2786&SUBSYS_123410DE&REV_A1";
    private const string Page = DriverSupportPolicy.NvidiaApp;

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory),"N",out _) &&
            !string.Equals(AppPaths.DataDirectory,AppPaths.ResolveDefaultRoot(),StringComparison.OrdinalIgnoreCase),
            "Vendor action UI requires an isolated profile");
        JsonStorage.SaveSettings(new AppSettings { ScanAtStartup=false, AutomaticScanInterval="Off",
            CheckAppUpdatesAutomatically=false, NotifyWhenUpdatesAreAvailable=false });
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            await Verify("it","Chiaro");
            Console.WriteLine("PASS VendorActionUiTests.Italian");
            await Verify("en","Scuro");
            Console.WriteLine("PASS VendorActionUiTests.English");
        }
        finally { app.Shutdown(); }
    });

    private static HardwareScanResult Fixture(bool installed) => new()
    {
        Drivers=
        [
            new() { DeviceId=Gpu+@"\QA", HardwareIds=[Gpu], DeviceName="NVIDIA GeForce",
                DeviceClass="Display", Provider="NVIDIA", InfName="oem78.inf",
                InstalledVersion="32.0.15.7000", DeviceErrorCode=0, IsSigned=true },
            new() { DeviceId=@"ROOT\CAMERA\QA", HardwareIds=[@"ROOT\CAMERA"], DeviceName="Camera",
                DeviceClass="Camera", Provider="Fabrikam", InfName="oem77.inf",
                InstalledVersion="1.0.0.0", DeviceErrorCode=0, IsSigned=true }
        ],
        VendorTools=[new() { Name="NVIDIA App", SourceLabel="NVIDIA", ActionLabel="NVIDIA App ↗", Url=Page }],
        VerifiedApplications=installed ? new HashSet<VendorApplication> { VendorApplication.Nvidia }
                                       : new HashSet<VendorApplication>()
    };

    private static async Task Verify(string language,string theme)
    {
        const int width=1240, height=790;
        LocalizationService.Initialize(language);
        ThemeService.Apply(theme);
        TypographyService.Apply("Media");
        bool installed=true, succeed=true;
        var launched=new List<VendorApplication>();
        var opened=new List<string>();
        var vm=new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware=_=>Task.FromResult(new QuickHardwareSnapshot(Fixture(installed),null)),
            Hardware=_=>Task.FromResult(Fixture(installed)),
            Drivers=(_,_)=>Task.FromResult(new DriverScanResult { SourcesChecked=["Windows Update"] }),
            Discovery=(_,_)=>Task.FromResult<IReadOnlyList<OnlineFinding>>([])
        },DialogUiFixture.RejectingAppService());
        vm.Settings.LanguageMode=language;
        vm.Settings.ThemeMode=theme;
        var window=new MainWindow(null,vm)
        {
            Width=width, Height=height, ShowInTaskbar=false, ShowActivated=false,
            DriverPageOpener=opened.Add,
            VendorAppTestOpen=app=>{ launched.Add(app); return succeed; }
        };
        foreach (var handler in VisualQaSafety.ApplicationHandlers(window,FrameworkElement.LoadedEvent))
            window.RemoveHandler(FrameworkElement.LoadedEvent,handler);
        VisualQaSafety.StopTimers(window);
        T Find<T>(string name) where T:FrameworkElement => window.FindName(name) as T ??
            throw new InvalidOperationException("Missing vendor action UI element");
        var frame=(FrameworkElement)window.Content;
        var grid=Find<DataGrid>("DriverInventoryGrid");
        var pane=Find<FrameworkElement>("DriverDetailsPane");
        void Layout() => DriverSafetyLayoutTests.Layout(frame,width,height);
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Follow(Button b)
        {
            Click(b);
            await window.DriverPagePending;
            Layout();
        }
        void Close()
        {
            if (pane.Visibility==Visibility.Visible) Click(Find<Button>("DriverDetailsClose"));
            Layout();
        }
        async Task Scan()
        {
            Close();
            int appCount=launched.Count, webCount=opened.Count;
            Click(Find<Button>("DriverScanButton"));
            for(int i=0;i<500 && vm.IsBusy;i++) await Task.Delay(20);
            Layout();
            Check(!window.IsVisible && !window.IsActive && !vm.IsBusy && vm.DriverCount==2 &&
                vm.Updates.Count==0 && launched.Count==appCount && opened.Count==webCount,
                "Unexpected launch, installable item or failed scan");
        }
        Button ActionFor(bool advanced,bool appExpected)
        {
            var host=Find<ItemsControl>(advanced ? "DriverAdvancedGuides" : "DriverRowGuides");
            var button=Buttons(host).Single(b=>Equals(b.Tag,Page));
            string label=button.Content?.ToString() ?? "";
            string verb=appExpected ? (language=="it" ? "Apri NVIDIA App" : "Open NVIDIA App")
                                    : (language=="it" ? "Pagina ufficiale" : "Official website");
            Check(pane.Visibility==Visibility.Visible && host.ActualWidth>0 && button.IsEnabled &&
                button.IsTabStop && button.Focusable && button.ActualHeight>0 &&
                label.Contains(verb,StringComparison.OrdinalIgnoreCase) && label.Contains("NVIDIA App") &&
                !label.Contains(".exe",StringComparison.OrdinalIgnoreCase),"Wrong app or website action");
            return button;
        }
        Button Show(bool advanced,bool appExpected)
        {
            Close();
            if (advanced) Click(Find<Button>("DriverAdvancedButton"));
            else
            {
                var gpu=vm.DriverInventory.Single(x=>x.DeviceClass=="Display");
                grid.ScrollIntoView(gpu);
                Layout();
                var row=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(gpu);
                Click(Buttons(row).Single(b=>ReferenceEquals(b.DataContext,gpu)));
                Check(gpu.Assessment==DriverAssessment.Managed && !gpu.CanOpenUpdate &&
                    ReferenceEquals(Find<FrameworkElement>("DriverEvidenceCard").DataContext,gpu),
                    "GPU details must remain manufacturer managed");
            }
            Layout();
            return ActionFor(advanced,appExpected);
        }
        try
        {
            _=new WindowInteropHelper(window).EnsureHandle();
            window.Visibility=Visibility.Hidden;
            typeof(MainWindow).GetMethod("UpdateAppearanceTheme",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(window,null);
            window.Measure(new Size(width,height));
            window.Arrange(new Rect(0,0,width,height));
            typeof(MainWindow).GetMethod("ApplyResponsiveLayout",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(window,null);
            LocalizationService.ApplyTo(window);
            Click(Find<Button>("HardwareNav"));
            Layout();
            foreach (bool advanced in new[]{false,true})
            {
                await Scan();
                var button=Show(advanced,true);
                int calls=launched.Count, pages=opened.Count;
                if (!advanced)
                {
                    var current=grid.SelectedItem;
                    grid.SelectedItem=vm.DriverInventory.Single(x=>x.DeviceClass=="Camera");
                    await Follow(button);
                    grid.SelectedItem=current;
                    Check(launched.Count==calls && opened.Count==pages,"Wrong selection triggered an action");
                }
                succeed=true;
                await Follow(button);
                Check(launched.Count==calls+1 && launched[^1]==VendorApplication.Nvidia && opened.Count==pages,
                    "Successful app action also opened a website");
                succeed=false;
                await Follow(Show(advanced,true));
                Check(launched.Count==calls+2 && launched[^1]==VendorApplication.Nvidia && opened.Count==pages,
                    "Failed app action retried or opened a website automatically");
                _=ActionFor(advanced,false);
                var fallback=Show(!advanced,false);
                Check(opened.Count==pages && launched.Count==calls+2,"Changing view repeated the failed action");
                await Follow(fallback);
                Check(opened.Count==pages+1 && opened[^1]==Page && launched.Count==calls+2,
                    "Explicit website fallback used a different target or launched the app");
            }
            // First restore the app on a fresh scan. Otherwise a stale failure could mask its removal.
            await Scan();
            _=Show(false,true);
            _=Show(true,true);
            installed=false;
            await Scan();
            foreach (bool advanced in new[]{false,true}) await Follow(Show(advanced,false));
            Check(launched.Count==4 && opened.Count==4 && opened.All(url=>url==Page) && vm.Updates.Count==0,
                "A rescan without the app kept a launch action or changed the website");
        }
        finally
        {
            VisualQaSafety.StopTimers(window);
            window.Close();
        }
    }

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is Button button) yield return button;
            else foreach(var nested in Buttons(child)) yield return nested;
        }
    }
}
