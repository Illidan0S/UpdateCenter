using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class NvidiaDisplayTests
{
    private const string Id = @"PCI\VEN_10DE&DEV_2782&SUBSYS_16E110DE&REV_A1";
    private const string Digest = "47E7C20A00D20671B9F277BCF1B78466982FD2FE3E7EAF2DF3AB3504311924C0";
    private static DriverInventoryItem Adapter() => new()
    {
        DeviceName = "NVIDIA GeForce RTX 4070 Ti", DeviceId = Id + @"\QA", Provider = "NVIDIA",
        HardwareIds = [Id, Id[..37], @"PCI\VEN_10DE&DEV_2782&CC_030000", @"PCI\VEN_10DE&DEV_2782&CC_0300"],
        CompatibleIds = [@"PCI\VEN_10DE&DEV_2782&REV_A1", @"PCI\VEN_10DE&DEV_2782",
            @"PCI\VEN_10DE&CC_030000", @"PCI\VEN_10DE&CC_0300", @"PCI\VEN_10DE",
            @"PCI\CC_030000&DT_1", @"PCI\CC_030000", @"PCI\CC_0300&DT_1", @"PCI\CC_0300"],
        DeviceClass = "DISPLAY", DeviceErrorCode = 0, IsSigned = true,
        InstalledVersion = "32.0.16.2147", InfName = "oem42.inf"
    };

    internal static void Profile()
    {
        int reads = 0;
        string Read(string name) { Check(name == "oem42.inf", "Wrong published INF"); reads++; return Digest; }
        NvidiaDisplaySnapshot? Inspect(DriverInventoryItem[] devices, int build = 26320,
            Architecture arch = Architecture.X64, bool workstation = true, Func<string,string?>? digest = null) =>
            NvidiaDisplayProfile.Inspect(devices, build, arch, workstation, digest ?? Read);
        var gpu = Adapter();
        Check(Inspect([gpu, new() { DeviceClass="Display", Provider="AMD" },
            new() { DeviceClass="Media", Provider="NVIDIA", DeviceId=@"PCI\VEN_10DE&DEV_22BB\A" }])
            is { NeedsRestart:false } && reads == 1, "Missing exact desktop DCH reference");
        Check(Inspect([gpu, Adapter()]) == null && Inspect([gpu, new() { HardwareIds=[Id[..21]] }]) == null &&
            Inspect([gpu, new() { DeviceClass="Display", Provider="NVIDIA" }]) == null, "Ambiguous graphics inventory");
        Check(Inspect([gpu], 26100) == null && Inspect([gpu], 30000) == null &&
            Inspect([gpu], arch:Architecture.Arm64) == null && Inspect([gpu], workstation:false) == null, "Unexpected OS");
        foreach (Action<DriverInventoryItem> mutate in new Action<DriverInventoryItem>[] {
            x=>x.DeviceId=Id.Replace("16E1","ABCD")+@"\QA", x=>x.HardwareIds=[Id[..37]], x=>x.HardwareIds=[Id[..21]],
            x=>x.CompatibleIds.Add(Id.Replace("A1","A2")), x=>x.HardwareIds.Add(Id.Replace("16E1","1234")),
            x=>x.DeviceName+=" SUPER", x=>x.DeviceName+=" Laptop GPU", x=>x.DeviceClass="Net", x=>x.Provider="OEM",
            x=>x.InstalledVersion="32.0.16.2140", x=>x.InfName="nv_dispi.inf", x=>x.InfName=@"..\oem42.inf",
            x=>x.IsSigned=false, x=>x.Quantity=2, x=>x.DeviceErrorCode=null, x=>x.DeviceErrorCode=43,
            x=>x.IsProcessorOrChipset=true, x=>x.CompatibleIds.Add(@"PCI\CC_0200"),
            x=>x.CompatibleIds.Add(@"PCI\CC_0300&DT_0"), x=>x.CompatibleIds.Add(@"PCI\CC_030000&DT_1&CC_0200") })
        {
            var changed=Adapter();
            mutate(changed);
            Check(Inspect([changed]) == null, $"Accepted invalid device in {mutate.Method.Name}");
        }
        Check(reads == 1, "Unexpected INF reads for excluded hardware");
        Check(Inspect([gpu],digest:_=>null) == null && Inspect([gpu],digest:_=>new string('F',64)) == null &&
            Inspect([gpu],digest:_=>throw new IOException()) == null &&
            Inspect([gpu],digest:_=>throw new UnauthorizedAccessException()) == null, "Unknown INF trusted or scan broken");
        gpu.DeviceErrorCode=14;
        Check(Inspect([gpu]) is { NeedsRestart:true }, "Restart state missing");
        Check(!OfficialDriverPolicy.Eligible(Adapter(),Id,"32.0.16.2200"), "Display entered network policy");
        var entry=new OfficialDriverCatalogEntry
        {
            Id="QA", Vendor="NVIDIA", DeviceName=gpu.DeviceName, HardwareIds=[Id], Version="32.0.16.2200",
            Architectures=["x64"], MinimumWindowsBuild=26320, PackageType="zip-inf", Sha256=new string('A',64),
            DownloadUrl="https://www.nvidia.com/fake.zip", ReleasePageUrl="https://www.nvidia.com/",
            SignerSubjects=["CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US"]
        };
        Check(!OfficialDriverCatalogService.ValidFeedEntry(entry), "Display accepted as a network ZIP");
        entry.HardwareIds=[Id[..37]];
        Check(!OfficialDriverCatalogService.ValidFeedEntry(entry), "Revisionless display escaped the gate");
        Console.WriteLine("PASS exact DCH reference, OS, ambiguity, signed INF, PnP, no installable feed");
    }

    private static void CheckPanel(NvidiaDisplayPanel panel, bool english)
    {
        Check(panel.FindName("Verify")==null && panel.FindName("FileResult")==null,
            "The NVIDIA panel still exposes an installer check");
        var text=string.Join("\n",panel.Title.Text,panel.Summary.Text,panel.Privacy.Text,
            panel.Comparison.Text,panel.Limits.Text,panel.Details.Header,panel.Compare.Content);
        foreach (var removed in new[] { "EXE","Verifica del file","Verifica locale","File checks",
            "Check local file","Checking local file","SHA-256" })
            Check(!text.Contains(removed,StringComparison.OrdinalIgnoreCase),
                "The NVIDIA panel still advertises a local installer check");
        Check(panel.Compare.Visibility==Visibility.Visible && panel.Compare.Focusable && panel.Compare.IsTabStop &&
            Equals(panel.Compare.Content,english ? "Compare Game Ready online" : "Confronta Game Ready online") &&
            panel.Privacy.Text.Contains("NVIDIA") && panel.Privacy.Text.Contains(english ? "model" : "modello"),
            "Comparison action or model privacy disclosure missing");
    }

    // The legacy replay option checks the original file independently of the WPF panel.
    // The comparison uses the captured response only. No UI picker, live scan or driver action.
    internal static Task ReplayAsync(string recordPath, string jsonPath, string exePath) =>
        InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() && DriverCatalogFeed.Production==null,
            "Refusing production data or network feed");
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(recordPath));
        var input=doc.RootElement;
        var scan=new HardwareScanResult();
        HardwareInventoryService.AddDriver(scan.Drivers,input);
        Check(scan.Drivers is [var adapter] && adapter.DeviceId==Id+@"\QA", "Expected an anonymized device");
        scan.NvidiaDisplay=NvidiaDisplayProfile.Inspect(scan.Instances, input.GetProperty("Build").GetInt32(),
            Architecture.X64,true, name=>name==input.GetProperty("InfName").GetString() ? input.GetProperty("Digest").GetString() : null);
        Check(scan.NvidiaDisplay is { NeedsRestart:false }, "Captured desktop inventory excluded");
        var json=await File.ReadAllTextAsync(jsonPath);
        Check(await Task.Run(()=>NvidiaDisplayPackage.Verify(exePath,default)),
            "Original NVIDIA package did not pass the offline signature and hash check");
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var folder=Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"D12-layout")).FullName;
            Console.WriteLine($"D12 detached WPF renders: {folder}");
            foreach (var (language,theme,width) in new[] { ("it","Chiaro",480), ("en","Scuro",1080) })
            {
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply("Grande");
                var vm=new MainViewModel(InitialSelectionTests.Sources([]) with
                {
                    QuickHardware=_=>Task.FromResult(new QuickHardwareSnapshot(scan, new StorageHealthScanResult()))
                });
                int requests=0;
                var panel=new NvidiaDisplayPanel { DataContext=vm };
                panel.Bind(vm,token=>{ requests++; return NvidiaGameReadySourceTests.ReplayAsync(json,token); });
                await vm.ScanAsync();
                Check(panel.Visibility==Visibility.Visible && requests==0, "Hidden panel or automatic contact");
                panel.Compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await panel.Pending;
                CheckPanel(panel,language=="en");
                Check(panel.Comparison.Text.Contains("621.47") && requests==1 && vm.Updates.Count==0 && !vm.DriverTrial.Enabled,
                    "Expected the published reference without installable items");
                panel.Details.IsExpanded=true;
                DriverSafetyLayoutTests.Layout(panel,width);
                var button=panel.Compare;
                Check(button.ActualWidth>50 && button.TranslatePoint(new Point(),panel).X+button.ActualWidth<=width,
                    "Clipped NVIDIA action");
                DriverSafetyLayoutTests.Save(panel,folder,$"{language}-{width}");
            }
            Console.WriteLine("PASS NVIDIA offline comparison replay and separate package trust check");
        }
        finally { app.Shutdown(); }
    });

    internal static Task ClickAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() && DriverCatalogFeed.Production==null,
            "Refusing production data or network feed");
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var gpu=Adapter();
            NvidiaDisplaySnapshot? snapshot=new(false);
            var vm=new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware=_=>Task.FromResult(new QuickHardwareSnapshot(
                    new HardwareScanResult { Drivers=[gpu], NvidiaDisplay=snapshot }, new StorageHealthScanResult()))
            });
            int requests=0;
            Task<string> reply=Task.FromResult("621.47");
            CancellationToken lastRequest=default;
            var panel=new NvidiaDisplayPanel { DataContext=vm };
            panel.Bind(vm, token=>{ requests++; lastRequest=token; return reply; });
            async Task Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await panel.Pending;
            }
            Check(panel.Visibility==Visibility.Collapsed, "Profile visible before scan");
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Visible && panel.Compare.IsEnabled &&
                panel.Summary.Text.Contains("32.0.16.2147") && requests==0, "Scan should only show local data");
            CheckPanel(panel,false);
            await Click(panel.Compare);
            Check(requests==1 && panel.Comparison.Text.Contains("621.47") && panel.Comparison.Text.Contains("stesso"),
                "Equal Game Ready release not distinguished");
            reply=Task.FromResult("622.01");
            await Click(panel.Compare);
            Check(panel.Comparison.Text.Contains("622.01") && panel.Comparison.Text.Contains("manual"), "Newer metadata");
            CheckPanel(panel,false);
            LocalizationService.Initialize("en");
            panel.Refresh();
            CheckPanel(panel,true);
            Check(panel.Comparison.Text.Contains("622.01") && requests==2 && vm.Updates.Count==0,
                "Language refresh lost the comparison, contacted the service or created an offer");
            reply=Task.FromResult("617.14");
            await Click(panel.Compare);
            Check(panel.Comparison.Text.Contains("older"), "Older metadata considered an upgrade");
            reply=Task.FromException<string>(new IOException("PRIVATE"));
            await Click(panel.Compare);
            Check(panel.Comparison.Text.Contains("unavailable") && !panel.Comparison.Text.Contains("PRIVATE"), "Leaked error");
            var deferred=new TaskCompletionSource<string>();
            reply=deferred.Task;
            var operation=Click(panel.Compare);
            panel.Compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!panel.Compare.IsEnabled && requests==5 && !lastRequest.IsCancellationRequested,
                "Concurrent NVIDIA comparisons allowed");
            snapshot=null;
            await vm.ScanAsync();
            Check(lastRequest.IsCancellationRequested,"A rescan must cancel the previous comparison");
            deferred.SetResult("999.99");
            await operation;
            Check(panel.Visibility==Visibility.Collapsed && panel.Comparison.Text.Length==0,
                "Stale result survived device change");
            snapshot=new(true);
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Visible && !panel.Compare.IsEnabled &&
                panel.Summary.Text.Contains("restart"), "PnP pending restart not blocked");
            CheckPanel(panel,true);
            await Click(panel.Compare);
            Check(requests==5 && !vm.DriverTrial.Enabled && vm.Updates.Count==0 && !gpu.HasUpdate,
                "Unexpected request, trial, or update offer");
            Console.WriteLine("PASS NVIDIA offline UI, IT/EN, comparison only, no picker, rescan, restart and offer guards");
        }
        finally { app.Shutdown(); }
    });
}
