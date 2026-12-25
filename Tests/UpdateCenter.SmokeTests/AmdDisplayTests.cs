using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class AmdDisplayTests
{
    private const string Id=@"PCI\VEN_1002&DEV_164E&SUBSYS_7E161462&REV_CB";
    private const string Digest="44A88145466B9C58F7EDC6A5897111C9EA756BF6A07EF262AC1CE55B1F86451D";
    private const string Msi="Micro-Star International Co., Ltd.";
    private const string Store=@"C:\QA\FileRepository";
    private const string Folder=Store+@"\u0196283.inf_amd64_3979d16563294d92";
    private const string FileName=Folder+@"\u0196283.inf";

    private static JsonElement BoardInfo(string version="1.0", string product="X670E GAMING PLUS WIFI (MS-7E16)",
        string manufacturer=Msi) => JsonSerializer.SerializeToElement(new
        { Board=new { Manufacturer=manufacturer, Product=product, Version=version } });

    private static HardwareScanResult Fixture() => new()
    {
        ComputerManufacturer=Msi, ComputerModel="MS-7E16",
        CpuName="AMD Ryzen 7 7800X3D 8-Core Processor", CpuManufacturer="AuthenticAMD",
        Drivers=[new()
        {
            DeviceName="AMD Radeon(TM) Graphics", Provider="Advanced Micro Devices, Inc.", IsSigned=true,
            DeviceId=Id+@"\QA", DeviceClass="DISPLAY", DeviceErrorCode=0, InstalledVersion="32.0.21037.1004",
            InfName="oem16.inf", HardwareIds=[Id,Id[..37],Id[..21]+"&CC_030000",Id[..21]+"&CC_0300"],
            CompatibleIds=[Id[..21]+"&REV_CB",Id[..21],@"PCI\VEN_1002&CC_030000",@"PCI\VEN_1002&CC_0300",
                @"PCI\VEN_1002",@"PCI\CC_030000&DT_1",@"PCI\CC_030000",@"PCI\CC_0300&DT_1",@"PCI\CC_0300"]
        }]
    };

    internal static void Profile()
    {
        int reads=0;
        string Read(string name) { Check(name=="oem16.inf","Wrong published INF"); reads++; return Digest; }
        AmdDisplaySnapshot? Inspect(HardwareScanResult scan, JsonElement? input=null, int build=26320,
            Architecture arch=Architecture.X64, bool client=true, Func<string,string?>? digest=null) =>
            AmdDisplayProfile.Inspect(scan,input ?? BoardInfo(),build,arch,client,digest ?? Read);
        var scan=Fixture();
        scan.Drivers.Add(new() { DeviceClass="DISPLAY", Provider="NVIDIA", DeviceId=@"PCI\VEN_10DE&DEV_2782\QA" });
        scan.Drivers.Add(new() { DeviceClass="SYSTEM", Provider="AMD", DeviceId=@"PCI\VEN_1022&DEV_1234\QA" });
        var snapshot=Inspect(scan);
        Check(snapshot is { NeedsRestart:false, InfName:"oem16.inf" } && reads==1, "Exact Radeon iGPU unavailable");
        Check(Inspect(scan,build:26200)==null && Inspect(scan,build:26321)==null &&
            Inspect(scan,arch:Architecture.Arm64)==null && Inspect(scan,client:false)==null, "Wrong OS");
        Check(Inspect(scan,BoardInfo("2.0"))==null && Inspect(scan,BoardInfo(product:"X670E"))==null &&
            Inspect(scan,BoardInfo(manufacturer:"OEM"))==null && Inspect(scan,JsonSerializer.SerializeToElement(new {}))==null &&
            Inspect(scan,JsonSerializer.SerializeToElement(new { Board=Array.Empty<string>() }))==null,"Wrong board");
        foreach (Action<HardwareScanResult> change in new Action<HardwareScanResult>[] {
            s=>s.ComputerModel="MS-XXXX", s=>s.ComputerManufacturer="OEM", s=>s.CpuName+=" X",
            s=>s.CpuManufacturer="Intel", s=>s.CpuName="AMD Ryzen 7 7700X 8-Core Processor",
            s=>s.Drivers.Add(Fixture().Drivers[0]), s=>s.Drivers.Add(new() { CompatibleIds=[Id[..21]] }),
            s=>s.Drivers.Add(new() { DeviceClass="Display", DeviceId=@"PCI\VEN_1002&DEV_744C\QA" }),
            s=>s.Drivers.Add(new() { HardwareIds=[@"PCI\VEN_1002&DEV_744C&CC_030000"] }) })
        {
            var s=Fixture();
            change(s);
            Check(Inspect(s)==null,$"Ambiguous system {change.Method.Name}");
        }
        foreach (Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[] {
            d=>d.DeviceClass="SYSTEM", d=>d.DeviceName="AMD Radeon RX 7900 XTX", d=>d.Provider="AMD",
            d=>d.IsProcessorOrChipset=true, d=>d.DeviceId=Id.Replace("REV_CB","REV_CA")+@"\QA",
            d=>d.HardwareIds=[Id[..37]], d=>d.HardwareIds=[Id[..21]], d=>d.HardwareIds=[Id.Replace("7E16","7E17")],
            d=>d.HardwareIds.Add(Id.Replace("CB","C1")),d=>d.CompatibleIds.Add(@"PCI\CC_0200"),
            d=>d.CompatibleIds.Add(@"PCI\CC_0300&DT_0"), d=>d.InstalledVersion="32.0.21045.35002",
            d=>d.Quantity=2, d=>d.IsSigned=false, d=>d.InfName=@"..\oem16.inf",d=>d.DeviceErrorCode=43,
            d=>d.DeviceErrorCode=null })
        {
            var s=Fixture();
            change(s.Drivers[0]);
            Check(Inspect(s)==null,$"Accepted altered Radeon identity {change.Method.Name}");
        }
        Check(reads==1, "Unrelated device triggered an INF read");
        Check(Inspect(scan,digest:_=>null)==null && Inspect(scan,digest:_=>new string('F',64))==null &&
            Inspect(scan,digest:_=>throw new IOException())==null, "Unverified INF or broken inventory");
        scan.Drivers[0].DeviceErrorCode=14;
        Check(Inspect(scan) is { NeedsRestart:true },"PnP 14 lost");
        var entry=new OfficialDriverCatalogEntry
        {
            Id="QA",Vendor="AMD",DeviceName="AMD Radeon(TM) Graphics",HardwareIds=[Id],Version="32.0.21045.35002",
            Architectures=["x64"],MinimumWindowsBuild=26320,PackageType="zip-inf",Sha256=new string('A',64),
            DownloadUrl="https://www.amd.com/fake.zip",ReleasePageUrl="https://www.amd.com/",
            SignerSubjects=["CN=AMD, O=AMD, C=US"]
        };
        Check(!OfficialDriverCatalogService.ValidFeedEntry(entry),"Display feed accepted");
        entry.HardwareIds=[Id[..37]];
        Check(!OfficialDriverCatalogService.ValidFeedEntry(entry),"Revisionless display feed accepted");
        Console.WriteLine("PASS Radeon desktop identity, exact board/CPU, OS, ambiguity, PnP and feed exclusion");
    }

    internal static void Binding()
    {
        int calls=0;
        bool Verify(string folder, CancellationToken token) {calls++;return folder==Folder;}
        bool CheckPath(string? path, string inf="oem16.inf",bool restart=false,Func<string,string?>? digest=null) =>
            AmdDisplayProfile.CheckBinding(new(inf,restart),Store,_=>path,digest ?? (_=>Digest),Verify,default);
        Check(CheckPath(FileName) && calls==1,"Published AMD INF not resolved");
        foreach (string? path in new[] { null, "", "u0196283.inf",FileName+".bak",FileName.Replace("u0196283","u0000000"),
            FileName.Replace("amd64","arm64"),FileName.Replace("FileRepository","FileRepository2"),
            FileName.Replace("FileRepository",@"FileRepository\.."), FileName.Replace("3979d16563294d92","123"),
            Folder+@"\more\u0196283.inf", @"\\host\share\u0196283.inf" })
            Check(!CheckPath(path),"Unexpected store path");
        Check(!CheckPath(FileName,restart:true) && !CheckPath(FileName,inf:@"..\oem16.inf") &&
            !CheckPath(FileName,digest:_=>null) && calls==1,"Missing or unsafe INF, or pending restart");
        int reads=0;
        Check(!CheckPath(FileName,digest:_=>++reads==1 ? Digest : null) && calls==2,"Replaced INF after local check");
        Console.WriteLine("PASS published-to-store mapping, traversal, missing files and changed INF");
    }

    internal static Task PanelAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        var scan=Fixture();
        scan.Radeon=new("oem16.inf",false);
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var vm=Model(scan);
            var panel=new AmdDisplayPanel { DataContext=vm };
            var links=new List<string>();
            int checks=0;
            bool allow=true;
            using var started=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            panel.Bind(vm,(s,ct)=>{
                if (Interlocked.Increment(ref checks)==3) { started.Set(); release.Wait(TimeSpan.FromSeconds(6)); }
                return allow;
            },links.Add);
            Check(panel.Visibility==Visibility.Collapsed,"Radeon shown before scan");
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Visible && checks==0 && links.Count==0 && vm.Updates.Count==0 &&
                panel.Summary.Text.Contains("32.0.21037.1004") && panel.Reference.Text.Contains("26.12.1") &&
                panel.Limits.Text.Contains("32.0.21045.35002") && panel.Limits.Text.Contains("32.0.32031.5009"),
                "No separated reference after local scan");
            Click(panel.Product);
            Click(panel.Board);
            Check(links.SequenceEqual(new[] {
                "https://www.amd.com/en/support/downloads/drivers.html/processors/ryzen/ryzen-7000-series/amd-ryzen-7-7800x3d.html",
                "https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support" }),"Unapproved target");
            Click(panel.Verify);
            await panel.Pending;
            Check(panel.Outcome.Text.Contains("Microsoft") && checks==1,"No explicit check");
            LocalizationService.Initialize("en");
            panel.Refresh();
            Check(panel.Outcome.Text.Contains("verified") && panel.Limits.Text.Contains("chipset"),"Locale lost state");
            allow=false;
            Click(panel.Verify);
            await panel.Pending;
            Check(panel.Outcome.Text.Contains("not verified"), "Incorrect success");
            allow=true;
            Click(panel.Verify);
            await Task.Run(()=>Check(started.Wait(TimeSpan.FromSeconds(4)), "Check did not start"));
            Click(panel.Verify);
            Check(!panel.Verify.IsEnabled && checks==3,"Double verification");
            scan.Radeon=null;
            await vm.ScanAsync();
            release.Set();
            await panel.Pending;
            Check(panel.Visibility==Visibility.Collapsed && panel.Outcome.Text.Length==0,"Stale result");
            scan.Radeon=new("oem16.inf",true);
            await vm.ScanAsync();
            Click(panel.Verify);
            Click(panel.Product);
            Check(panel.Summary.Text.Contains("restart") && checks==3 && links.Count==2 &&
                !vm.DriverTrial.Enabled && vm.Updates.Count==0 && !scan.Drivers[0].HasUpdate,"Pending restart or offer");
            Console.WriteLine("PASS detached WPF scan, IT/EN, explicit links and checks, stale result, restart and no offer");
        }
        finally { app.Shutdown(); }
    });

    // No read of the host inventory or Driver Store. Both support destinations are intercepted.
    internal static Task ReplayAsync(string inventory, string inputFolder) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        var input=doc.RootElement;
        string Read(string section,string name) => input.GetProperty(section).GetProperty(name).GetString()!.Trim();
        var scan=new HardwareScanResult
        {
            CpuManufacturer=Read("Cpu","Manufacturer"), CpuName=Read("Cpu","Name"),
            ComputerManufacturer=Read("Computer","Manufacturer"), ComputerModel=Read("Computer","Model")
        };
        HardwareInventoryService.AddDriver(scan.Drivers,input.GetProperty("Driver"));
        Check(scan.Drivers is [var gpu] && gpu.DeviceId==Id+@"\QA" && gpu.InfName=="oem16.inf","Unexpected inventory");
        string? ReadInf(string name) => name=="oem16.inf"
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(inputFolder,name))))
            : null;
        scan.Radeon=AmdDisplayProfile.Inspect(scan,input,input.GetProperty("Build").GetInt32(),Architecture.X64,true,ReadInf);
        Check(scan.Radeon is { NeedsRestart:false },"Captured row rejected");
        bool Verify(AmdDisplaySnapshot snapshot,CancellationToken token) =>
            AmdDisplayProfile.CheckBinding(snapshot,Store,name=>name=="oem16.inf" ? FileName : null,ReadInf,
                (folder,ct)=>folder==Folder && AmdDisplayPackage.Verify(inputFolder,ct),token);
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var output=Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"D13-layout")).FullName;
            Console.WriteLine($"D13 detached WPF renders: {output}");
            foreach (var (language,theme,width) in new[] { ("it","Chiaro",480), ("en","Scuro",1080) })
            {
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply("Grande");
                var vm=Model(scan);
                var panel=new AmdDisplayPanel { DataContext=vm };
                int links=0;
                panel.Bind(vm,Verify,_=>links++);
                await vm.ScanAsync();
                Check(panel.Visibility==Visibility.Visible && panel.Outcome.Text.Length==0,"Radeon hidden or automatic check");
                Click(panel.Verify);
                await panel.Pending;
                Check(panel.Outcome.Text.Contains("Microsoft") && vm.Updates.Count==0 && !vm.DriverTrial.Enabled && links==0,
                    "Expected a local verification without network or offer");
                panel.Details.IsExpanded=true;
                DriverSafetyLayoutTests.Layout(panel,width);
                foreach(var button in new[] { panel.Verify, panel.Product, panel.Board })
                    Check(button.ActualWidth>50 && button.TranslatePoint(new Point(),panel).X+button.ActualWidth<=width,
                        "Clipped Radeon action");
                DriverSafetyLayoutTests.Save(panel,output,$"{language}-{width}");
            }
            Console.WriteLine("PASS WPF replay with actual anonymized display row, exact published INF, package, IT/EN");
        }
        finally { app.Shutdown(); }
    });

    private static MainViewModel Model(HardwareScanResult scan)
    {
        Check(AppPaths.DataDirectory!=AppPaths.ResolveDefaultRoot() && DriverCatalogFeed.Production==null,"Isolation");
        return new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware=_=>Task.FromResult(new QuickHardwareSnapshot(scan,new StorageHealthScanResult()))
        });
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
