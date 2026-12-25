using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class DriverSupportUiTests
{
    private const string Unknown = @"ROOT\QA_UNMAPPED";
    private const string Gpu = @"PCI\VEN_10DE&DEV_2786&SUBSYS_123410DE&REV_A1";
    private const string Nvidia = "https://www.nvidia.com/en-us/software/nvidia-app/";

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory),"N",out _) &&
            !string.Equals(AppPaths.DataDirectory,AppPaths.ResolveDefaultRoot(),StringComparison.OrdinalIgnoreCase),
            "Support UI requires an isolated profile");
        JsonStorage.SaveSettings(new AppSettings { ScanAtStartup=false, AutomaticScanInterval="Off",
            CheckAppUpdatesAutomatically=false, NotifyWhenUpdatesAreAvailable=false });
        var app = VisualQaSafety.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"D22-support")).FullName;
            Console.WriteLine("D22 WPF renders " + folder);
            await Verify("it","Chiaro",1240,790,folder);
            Console.WriteLine("PASS DriverSupportUiTests.Italian");
            await Verify("en","Scuro",720,500,folder);
            Console.WriteLine("PASS DriverSupportUiTests.English");
        }
        finally { app.Shutdown(); }
    });

    private static HardwareScanResult Fixture()
    {
        var scan = DriverSupportTests.NetworkFixture();
        scan.Drivers.Add(new DriverInventoryItem
        {
            DeviceId=Unknown+@"\PRIVATE", HardwareIds=[Unknown], DeviceName="Unmapped camera",
            DeviceClass="Camera", InfName="oem77.inf", Provider="Fabrikam", DeviceErrorCode=0,
            InstalledVersion="1.0.0.0", IsSigned=true
        });
        scan.Drivers.Add(new DriverInventoryItem
        {
            DeviceId=Gpu+@"\PRIVATE", HardwareIds=[Gpu], DeviceName="NVIDIA GeForce",
            DeviceClass="Display", InfName="oem78.inf", Provider="NVIDIA", DeviceErrorCode=0,
            InstalledVersion="32.0.15.7000", IsSigned=true
        });
        return scan;
    }

    private static async Task Verify(string language, string theme, int width, int height, string folder)
    {
        LocalizationService.Initialize(language);
        ThemeService.Apply(theme);
        TypographyService.Apply("Media");
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware = _=>Task.FromResult(new QuickHardwareSnapshot(Fixture(),null)),
            Hardware = _=>Task.FromResult(Fixture()),
            Drivers = (_,_)=>Task.FromResult(new DriverScanResult
                { SourcesChecked=["Windows Update"], ReviewHardwareIds=[Unknown] }),
            Discovery = (_,_)=>Task.FromResult<IReadOnlyList<OnlineFinding>>([])
        },DialogUiFixture.RejectingAppService());
        vm.Settings.LanguageMode = language;
        vm.Settings.ThemeMode = theme;
        var opened = new List<string>();
        var window = new MainWindow(null,vm)
        {
            ShowInTaskbar=false, ShowActivated=false, Width=width, Height=height, DriverPageOpener=opened.Add
        };
        foreach (var handler in VisualQaSafety.ApplicationHandlers(window,FrameworkElement.LoadedEvent))
            window.RemoveHandler(FrameworkElement.LoadedEvent,handler);
        VisualQaSafety.StopTimers(window);
        T Find<T>(string name) where T:FrameworkElement => window.FindName(name) as T ??
            throw new InvalidOperationException("Missing support UI element");
        var frame = (FrameworkElement)window.Content;
        var grid = Find<DataGrid>("DriverInventoryGrid");
        var pane = Find<FrameworkElement>("DriverDetailsPane");
        var scroll = Find<ScrollViewer>("DriverDetailsScroll");
        var guides = Find<ItemsControl>("DriverRowGuides");
        var hint = Find<TextBlock>("DriverSupportHint");
        var error = Find<TextBlock>("DriverSupportError");
        var title = Find<TextBlock>("DriverDetailsTitle");
        var close = Find<Button>("DriverDetailsClose");
        var source = new DetachedSource { RootVisual=frame };
        void Layout() => DriverSafetyLayoutTests.Layout(frame,width,height);
        void KeyDown(UIElement element,Key key)
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            element.RaiseEvent(e);
            Check(e.Handled,"Keyboard shortcut was ignored");
            Layout();
        }
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Follow(Button b)
        {
            Click(b);
            await window.DriverPagePending;
            Layout();
        }
        void Details(DriverInventoryItem item)
        {
            grid.SelectedItem=item;
            grid.ScrollIntoView(item);
            Layout();
            KeyDown(grid,Key.Enter);
            Check(pane.Visibility==Visibility.Visible && title.Text==item.DisplayName &&
                ReferenceEquals(Find<FrameworkElement>("DriverEvidenceCard").DataContext,item) &&
                Find<Button>("DriverOpenUpdate").Visibility==Visibility.Collapsed && !item.CanOpenUpdate &&
                item.MatchedOffer==null && !item.HasUpdate && error.Text.Length==0,"Wrong, installable or stale details");
        }
        void Escape()
        {
            KeyDown(close,Key.Escape);
            Check(pane.Visibility==Visibility.Collapsed && guides.Items.Count==0 && error.Text.Length==0,
                "Closing must clear previous links and status");
        }
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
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
            Click(Find<Button>("DriverScanButton"));
            for(int i=0;i<500 && vm.IsBusy;i++) await Task.Delay(20);
            Layout();
            Check(!window.IsVisible && !window.IsActive && !vm.IsBusy && vm.DriverCount==3 &&
                vm.Updates.Count==0 && opened.Count==0,"Unexpected startup, external action or scan result");

            var wifi=vm.DriverInventory.Single(x=>x.InfName=="oem56.inf");
            var unknown=vm.DriverInventory.Single(x=>x.InfName=="oem77.inf");
            var gpu=vm.DriverInventory.Single(x=>x.InfName=="oem78.inf");
            Details(wifi);
            var buttons=Buttons(guides).ToArray();
            Check(wifi.Assessment==DriverAssessment.Review && wifi.AvailableVersion=="—" &&
                hint.Text.Contains(language=="it" ? "versione non confermata" : "version unconfirmed") &&
                Find<TextBlock>("DriverEvidenceSource").Text.Contains(wifi.CheckedAt!.Value.ToLocalTime().ToString("g")) &&
                Find<TextBlock>("DriverEvidenceVersions").Text.Contains("3.4.0.1063") &&
                wifi.CompatibilityDetail.Contains("2026-07-01") && buttons.Length>=2 &&
                Equals(buttons[0].Tag,DriverSupportTests.MsiWifi),"Missing dated manual OEM route");
            var first=buttons[0];
            var point=first.TranslatePoint(default,scroll);
            Console.WriteLine($"Support viewport {scroll.ActualWidth} x {scroll.ActualHeight} offset {scroll.VerticalOffset} · first {point.X} {point.Y} size {first.ActualWidth} x {first.ActualHeight}");
            foreach(var b in buttons)
                Console.WriteLine($"Control enabled={b.IsEnabled}, focus={b.Focusable}, tab={b.IsTabStop}, style={b.FocusVisualStyle!=null}, name={AutomationProperties.GetName(b)==((VendorSupportItem)b.DataContext).ActionLabel}, help={AutomationProperties.GetHelpText(b)==((VendorSupportItem)b.DataContext).Description}");
            DriverSafetyLayoutTests.Save(frame,folder,language=="it" ? "support-it-1240x790" : "support-en-720x500");
            Check(first.ActualWidth>40 && first.ActualHeight>=30 && point.X>=-1 && point.Y>=-1 &&
                point.X+first.ActualWidth<=scroll.ActualWidth+1 && point.Y+first.ActualHeight<=scroll.ActualHeight+1 &&
                scroll.VerticalOffset<1 && buttons.All(b=>b.IsEnabled && b.Focusable && b.IsTabStop &&
                    b.FocusVisualStyle!=null && b.DataContext is VendorSupportItem item &&
                    !item.IsInstalledApplication && item.Url.StartsWith("https://",StringComparison.Ordinal) &&
                    !item.Url.Contains("PRIVATE") && !string.IsNullOrWhiteSpace(item.Description) &&
                    AutomationProperties.GetName(b)==item.ActionLabel &&
                    AutomationProperties.GetHelpText(b)==item.Description),"Clipped or inaccessible official link");
            first.SetCurrentValue(FrameworkElement.TagProperty,"https://www.msi.com.evil.example/");
            await Follow(first);
            first.SetCurrentValue(FrameworkElement.TagProperty,DriverSupportTests.Board);
            await Follow(first);
            first.SetCurrentValue(FrameworkElement.TagProperty,DriverSupportTests.MsiWifi);
            grid.SelectedItem=unknown;
            await Follow(first);
            grid.SelectedItem=wifi;
            Check(opened.Count==0,"Substituted destination or mismatched selection was accepted");

            var address = Find<TextBox>("DriverManualAddress");
            window.DriverPageTestCheck=(_,_)=>Task.FromResult(false);
            await Follow(buttons.Single(b=>Equals(b.Tag,DriverSupportTests.Board)));
            Check(opened.Count==0 && address.Visibility==Visibility.Visible && address.IsReadOnly &&
                address.Text==DriverSupportTests.Board && address.SelectedText==address.Text,
                "A blocked MSI link needs a copyable, fixed address without a browser launch");
            await Follow(first);
            Check(opened.Count==0 && address.Visibility==Visibility.Collapsed && address.Text.Length==0,
                "A failed catalog check retained another destination");
            window.DriverPageTestCheck=null;
            window.DriverPageOpener=_=>throw new IOException("PRIVATE");
            await Follow(first);
            Check(error.Visibility==Visibility.Visible && !error.Text.Contains("PRIVATE") &&
                error.Text.Contains(language=="it" ? "Pagina non aperta" : "Page not opened"),
                "Opening error was not localized or leaked exception details");
            window.DriverPageOpener=opened.Add;
            await Follow(first);
            await Follow(buttons.Single(b=>Equals(b.Tag,DriverSupportTests.Board)));
            Check(opened.SequenceEqual(new[]{DriverSupportTests.MsiWifi,DriverSupportTests.Board}) &&
                error.Text.Length==0 && vm.Updates.Count==0,"Link duplicated or confused with installation");
            Escape();

            Details(unknown);
            Check(unknown.Assessment==DriverAssessment.Review && guides.Items.Count==0 &&
                hint.Text.Contains(language=="it" ? "Nessuna pagina ufficiale" : "No verified official page"),
                "Unmapped device inherited a page or a false update");
            await Follow(first);
            Check(opened.Count==2,"A discarded row button was still active");
            Escape();

            Details(gpu);
            var display=Buttons(guides).Single();
            Check(gpu.Assessment==DriverAssessment.Managed && hint.Text.Contains("NVIDIA App") &&
                Equals(display.Tag,Nvidia),"Wrong GPU management destination");
            await Follow(display);
            Check(opened.Count==3 && opened[^1]==Nvidia,"Wrong graphics page");
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken captured = default;
            window.DriverPageTestCheck=(_,token)=>{captured=token;return gate.Task;};
            Click(display);
            var pending=window.DriverPagePending;
            Check(!pending.IsCompleted && !guides.IsEnabled,"No pending request");
            await vm.ScanAsync();
            gate.SetResult(true);
            await pending;
            Check(captured.IsCancellationRequested && guides.IsEnabled,"Stale link check not cancelled");
            Layout();
            await Follow(display);
            Check(pane.Visibility==Visibility.Collapsed && guides.Items.Count==0 &&
                opened.Count==3 && vm.Updates.Count==0,"A rescan retained a stale action");
        }
        finally
        {
            VisualQaSafety.StopTimers(window);
            window.Close();
        }
    }

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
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
