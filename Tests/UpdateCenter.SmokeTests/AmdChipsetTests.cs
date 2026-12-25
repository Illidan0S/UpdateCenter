using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class AmdChipsetTests
{
    private const string Msi = "Micro-Star International Co., Ltd.";
    private const string Vendor = "Advanced Micro Devices, Inc.";
    private const string Sm = @"PCI\VEN_1022&DEV_790B&SUBSYS_7E161462&REV_71";
    private const string Psp = @"PCI\VEN_1022&DEV_1649&SUBSYS_7E161462&REV_00";
    private const string SmHash = "2C37918D9BC6CBE9CE7025C11249655B52F9F035BFEB973EBA07BDF5A48EE772";
    internal static readonly JsonElement Board = JsonSerializer.SerializeToElement(new
    {
        Board = new { Manufacturer=Msi, Product="X670E GAMING PLUS WIFI (MS-7E16)", Version="1.0" }
    });

    internal static DriverInventoryItem Device(string id, string name, string version, string inf, string provider) => new()
    {
        DeviceName=name, DeviceClass=id==Psp ? "SecurityDevices" : "System", HardwareIds=[id],
        DeviceId=id+@"\QA", DeviceErrorCode=0, InstalledVersion=version, InfName=inf, IsSigned=true, Provider=provider
    };

    internal static HardwareScanResult Fixture() => new()
    {
        ComputerManufacturer=Msi, ComputerModel="MS-7E16", CpuManufacturer="AuthenticAMD",
        CpuName="AMD Ryzen 7 7800X3D 8-Core Processor",
        Drivers=[
            Device(Sm,"AMD SMBus","5.12.0.44","oem35.inf","Advanced Micro Devices, Inc"),
            Device(Psp,"AMD PSP 11.0 Device","5.44.0.0","oem120.inf","Advanced Micro Devices Inc."),
            Device(@"ACPI\AMDI0030","AMD GPIO Controller","2.2.0.137","oem74.inf","Advanced Micro Devices, Inc"),
            Device(@"ACPI\AMDI0052","AMD Provisioning Packages","8.0.0.62","oem209.inf",Vendor)
        ]
    };

    internal static HardwareScanResult AlignedFixture()
    {
        var after=Fixture();
        after.Drivers[1].InstalledVersion="5.53.0.0";
        after.Drivers[1].InfName="oem45.inf";
        after.Drivers[1].DriverService="amdpsp";
        after.Drivers[3].InstalledVersion="8.0.0.66";
        after.Drivers[3].InfName="oem58.inf";
        after.Drivers[3].DriverService="AmdPpkg";
        return after;
    }

    internal static string? Read(string inf) => inf switch
    {
        "oem35.inf"=>SmHash,
        "oem118.inf"=>"7988F04539323DCEDB6045A1D534481A16C164449741089FCDF0F1923306203D",
        "oem120.inf"=>"89298E4FA11307AAC6BEE3CAD0C3BFA64CACE67DE35875BCFCE3152B907C3C08",
        "oem74.inf"=>"E9D225F68791962D7E5DFD4ADA8C5CD07116A96A742C6451CFFD74E76739E19E",
        "oem209.inf"=>"62D57815B44A8232D14C252F29B87B5DD7B79359633412A3E57966E215E66E31",
        "oem45.inf"=>"30694ABABEEFCA3C55F7FB3188E9FCBE86B5A88C52ECC2568FAB2CE47F04CA49",
        "oem58.inf"=>"F67CB6C7580E86228C77D4E1A5C9105D1A3F7E7C36688122763B6661B80B3096",
        "oem158.inf"=>"9B96AC997682B9FCA5ED541A925CF3FF42E7EC9E52169A08EF150CF79F7C00DC",
        _=>null
    };

    internal static void Profile()
    {
        AmdChipsetSnapshot? Inspect(HardwareScanResult s,int build=26320,Architecture arch=Architecture.X64,
            bool client=true,JsonElement? board=null,Func<string,string?>? digest=null) =>
            AmdChipsetProfile.Inspect(s,board??Board,build,arch,client,digest??Read,()=>"8.05.04.516");
        var scan=Fixture();
        var result=Inspect(scan);
        Check(result is { Rows.Count:4, Bundle:"8.05.04.516" } && result.Rows.Count(x=>x.Newer)==2 &&
            result.Rows.Single(x=>x.Key=="amdpsp").Reference=="5.53.0.0" &&
            result.Rows.Single(x=>x.Key=="amdppkg").Reference=="8.0.0.66", "Missing per-component comparison");
        var after=AlignedFixture();
        Check(AmdChipsetPackage.TargetInfHash("amdpsp")==Read("oem45.inf") &&
            AmdChipsetPackage.TargetInfHash("amdppkg")==Read("oem58.inf") &&
            AmdChipsetPackage.TargetInfHash("smbusamd")==null &&
            AmdChipsetPackage.TargetInfHash(@"..\amdpsp")==null, "Unknown or crossed target pin");
        var aligned=Inspect(after);
        Check(aligned is { Rows.Count:4 } && aligned.Rows.All(x=>!x.Newer) &&
            aligned.Rows.Single(x=>x.Key=="amdpsp").Installed=="5.53.0.0" &&
            aligned.Rows.Single(x=>x.Key=="amdppkg").Installed=="8.0.0.66",
            "Post-reboot PSP/PPM must be recognized as aligned regardless of bundle label");
        Check(Inspect(after,arch:Architecture.Arm64)==null && Inspect(after,build:26319)==null,
            "Post-reboot profile ignored architecture or OS");
        foreach (var (index,key) in new[] { (1,"amdpsp"),(3,"amdppkg") })
        {
            var device=after.Drivers[index];
            var previous=scan.Drivers[index];
            var row=aligned!.Rows.Single(x=>x.Key==key);
            var store=@"C:\fixture";
            var path=Path.Combine(store,key+".inf_amd64_0123456789abcdef",key+".inf");
            bool Bound(AmdChipsetRow item,string infPath,bool trusted=true) =>
                AmdChipsetProfile.CheckBinding(item,store,_=>infPath,Read,(k,_,_)=>trusted && k==key,default);
            Check(Bound(row,path) && !Bound(row,path,false) && !Bound(row,path.Replace("amd64","arm64")) &&
                !Bound(row with { Installed=previous.InstalledVersion },path) &&
                !Bound(row with { Reference="8.11.26.148" },path), "Post-reboot binding for "+key);
            var service=device.DriverService;
            device.DriverService="OtherService";
            Check(Inspect(after)!.Rows.All(x=>x.Key!=key),"Mismatched service for "+key);
            device.DriverService=service;
            Check(Inspect(after,digest:n=>Read(n==device.InfName ? previous.InfName : n))!.Rows.All(x=>x.Key!=key)
                && Inspect(scan,digest:n=>Read(n==previous.InfName ? device.InfName : n))!.Rows.All(x=>x.Key!=key),
                "Crossed INF versions for "+key);
            var ids=device.HardwareIds;
            device.HardwareIds=[index==1 ? Psp.Replace("7E16","7E17") : @"ACPI\AMDI0053"];
            Check(Inspect(after)!.Rows.All(x=>x.Key!=key),"Mismatched post-reboot hardware for "+key);
            device.HardwareIds=ids;
        }
        Console.WriteLine("PASS pre/post PSP and PPM, active INF, service, hardware and architecture binding");
        Check(Inspect(scan,build:26321)==null && Inspect(scan,arch:Architecture.Arm64)==null &&
            Inspect(scan,client:false)==null && Inspect(scan,board:JsonSerializer.SerializeToElement(new {}))==null,
            "Unreviewed OS or board");
        var other=Fixture();
        other.CpuName="AMD Ryzen 7 7700X";
        Check(Inspect(other)==null,"Unreviewed CPU");
        other=Fixture();
        other.ComputerModel="MS-OTHER";
        Check(Inspect(other)==null,"Unreviewed model");
        other=Fixture();
        other.Drivers.RemoveRange(0,2);
        Check(Inspect(other)==null,"Board and ACPI alone qualified");
        Check(Inspect(scan,digest:_=>throw new IOException())==null &&
            Inspect(scan,digest:_=>new string('F',64))==null, "Unproven published INF");
        foreach(Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[]
        {
            d=>d.DeviceClass="Net", d=>d.DeviceClass="Display",d=>d.DeviceClass="SCSIAdapter",
            d=>d.DeviceClass="Firmware",d=>d.DeviceClass="SecurityDevices",d=>d.Provider="AMD",d=>d.IsSigned=false,
            d=>d.DeviceErrorCode=43,d=>d.DeviceErrorCode=null,d=>d.InstalledVersion="8.11.26.148",
            d=>d.DeviceId=Sm.Replace("7E16","7E17")+@"\QA",d=>d.HardwareIds=[Sm[..37]],
            d=>d.CompatibleIds.Add(Sm.Replace("71","72")),d=>d.CompatibleIds.Add(@"PCI\CC_0200"),
            d=>d.InfName=@"..\oem35.inf", d=>d.Quantity=2, d=>d.DeviceName="AMD Interface"
        })
        {
            var s=Fixture();
            change(s.Drivers[0]);
            Check(Inspect(s) is { Rows.Count:3 } partial && partial.Rows.All(x=>x.Key!="smbusamd"),
                $"Unsafe SMBus identity accepted {change.Method.Name}");
        }
        foreach(Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[]
        {
            d=>d.HardwareIds=["*AMDI0030"],d=>d.CompatibleIds=[@"ACPI\AMDI0052"],
            d=>d.HardwareIds.Add(@"ACPI\VEN_AMDI&DEV_F031"), d=>d.DeviceId=@"ACPI\AMDI0030\QA\FAKE",
            d=>d.DeviceClass="HDC",d=>d.DeviceName="AMD PSP 11.0 Device",d=>d.IsSigned=false
        })
        {
            var s=Fixture();
            change(s.Drivers[2]);
            Check(Inspect(s)!.Rows.All(x=>x.Key!="amdgpio2"),"Inconsistent ACPI receiver");
        }
        var a=Device(@"ACPI\AMDIF031","AMD GPIO Controller","3.0.5.0","oem158.inf",Vendor);
        scan.Drivers.Add(a);
        var b=Device(@"ACPI\AMDIF031","AMD GPIO Controller","3.0.5.0","oem158.inf",Vendor);
        scan.Drivers.Add(b);
        Check(Inspect(scan)!.Rows.Count==4,"Repeated instance counted twice");
        b.DeviceId+="2";
        Check(Inspect(scan)!.Rows.Single(x=>x.Key=="amdgpio3") is { Count:2, Reference:"3.0.5.0" },"PT GPIO identity");
        scan.Instances=[..scan.Drivers,new() {HardwareIds=[@"ACPI\VEN_AMDI&DEV_F031"]},new(){ CompatibleIds=[Psp[..21]] }];
        Check(Inspect(scan)!.Rows.All(x=>x.Key is not ("amdgpio3" or "amdpsp")),"Unbound veto missing");
        scan=Fixture();
        scan.Drivers[3].DeviceErrorCode=14;
        Check(Inspect(scan)!.Rows.Single(x=>x.Key=="amdppkg").NeedsRestart,"Lost restart warning");
        Check(AmdChipsetProfile.Bundle("AMD Chipset Software",Vendor,"8.05.04.516")=="8.05.04.516" &&
            AmdChipsetProfile.Bundle("AMD Software",Vendor,"8.05.04.516")==null &&
            AmdChipsetProfile.Bundle("AMD Chipset Software","Unknown","8.05.04.516")==null &&
            AmdChipsetProfile.Bundle("AMD Chipset Software",Vendor,"8.05.04.516\nX")==null,"Unsafe bundle metadata");
        foreach(var id in new[] {Sm,Psp,Sm[..37],Psp[..37]})
            Check(!OfficialDriverCatalogService.ValidFeedEntry(new()
            {
                Id="QA",Vendor="AMD",DeviceName="Chipset",HardwareIds=[id],Version="9.0.0.0",
                Architectures=["x64"],MinimumWindowsBuild=26320,PackageType="zip-inf",Sha256=new string('A',64),
                DownloadUrl="https://www.amd.com/fake.zip",ReleasePageUrl="https://www.amd.com/",
                SignerSubjects=["CN=AMD, O=AMD, C=US"]
            }),"Chipset accepted as network ZIP");
        Console.WriteLine("PASS exact X670E board, CPU, OS, PCI/ACPI identities, double GPIO, partial failures, no feed");
    }

    private static AmdChipsetRow SmRow => new("smbusamd","SMBus","5.12.0.44","5.12.0.44","oem35.inf",1,false);
    internal static void Binding()
    {
        const string store=@"C:\QA\FileRepository";
        const string dir=store+@"\smbusamd.inf_amd64_d0851497f075f9d0";
        const string file=dir+@"\smbusamd.inf";
        int calls=0;
        bool Verify(string key,string folder,CancellationToken token) {calls++;return folder==dir && key=="smbusamd";}
        bool Test(string? path,AmdChipsetRow? item=null,Func<string,string?>? read=null) =>
            AmdChipsetProfile.CheckBinding(item??SmRow,store,_=>path,read??Read,Verify,default);
        Check(Test(file) && calls==1,"Store mapping failed");
        foreach(var path in new[] { null,"",file+".bak",file.Replace("FileRepository","FileRepository2"),
            file.Replace("amd64","arm64"),file.Replace("smbusamd","amdpsp"),dir+@"\sub\smbusamd.inf", @"\\host\share\x.inf" })
            Check(!Test(path),"Unexpected store path");
        Check(!Test(file,SmRow with { NeedsRestart=true }) && !Test(file,SmRow with { InfName=@"..\oem35.inf" }) &&
            !Test(file,SmRow with { Key="amdpsp" }) && !Test(file,read:_=>null) && calls==1,"Untrusted association");
        int reads=0;
        Check(!Test(file,read:_=>++reads==1 ? SmHash : null),"Published INF changed during check");
        int resolves=0;
        Check(!AmdChipsetProfile.CheckBinding(SmRow,store,_=>++resolves==1 ? file : null,Read,Verify,default),
            "Replaced store mapping");
        Console.WriteLine("PASS published INF and package identities, traversal, missing files, mid-check changes");
    }

    // Actual files under the isolated test root. No registry, CIM, driver store or browser access.
    internal static Task ReplayAsync(string inventory,string suite,string folder) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        using var software=JsonDocument.Parse(await File.ReadAllTextAsync(suite));
        var input=doc.RootElement;
        string ReadField(string section,string name) => input.GetProperty(section).GetProperty(name).GetString()!.Trim();
        string? Value(string field) => software.RootElement.GetProperty(field).GetString();
        var scan=new HardwareScanResult
        {
            CpuManufacturer=ReadField("Cpu","Manufacturer"), CpuName=ReadField("Cpu","Name"),
            ComputerManufacturer=ReadField("Computer","Manufacturer"), ComputerModel=ReadField("Computer","Model")
        };
        foreach(var element in input.GetProperty("Drivers").EnumerateArray())
            HardwareInventoryService.AddDriver(scan.Drivers,element);
        scan.Instances=HardwareInventoryService.CollectInstances(input,scan.Drivers);
        Check(scan.Instances.Count==7 && scan.Instances.All(d=>d.DeviceId.Contains(@"\QA")), "Expected anonymized rows");
        var packages=new Dictionary<string,string>
        {
            ["oem35.inf"]="smbusamd", ["oem120.inf"]="amdpsp", ["oem158.inf"]="amdgpio3",
            ["oem74.inf"]="amdgpio2", ["oem118.inf"]="amd3dvcache", ["oem209.inf"]="amdppkg"
        };
        string? ReadInf(string name) => packages.ContainsKey(name)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(folder,name))))
            : null;
        scan.Chipset=AmdChipsetProfile.Inspect(scan,input,input.GetProperty("Build").GetInt32(),Architecture.X64,true,ReadInf,
            ()=>AmdChipsetProfile.Bundle(Value("DisplayName"),Value("Publisher"),Value("DisplayVersion")));
        Check(scan.Chipset is { Bundle:"8.05.04.516", Rows.Count:6 } && scan.Chipset.Rows.Sum(x=>x.Count)==7 &&
            scan.Chipset.Rows.Count(x=>x.Newer)==2 && scan.Chipset.Rows.Single(x=>x.Key=="amdgpio3").Count==2 &&
            scan.Chipset.Rows.Single(x=>x.Key=="amd3dvcache").Reference=="1.0.0.12", "Incomplete replay");
        const string store=@"C:\QA\FileRepository";
        string Resolve(string name) => Path.Combine(store,packages[name]+".inf_amd64_0123456789abcdef",packages[name]+".inf");
        bool Verify(AmdChipsetRow row,CancellationToken token) =>
            AmdChipsetProfile.CheckBinding(row,store,Resolve,ReadInf,
                (key,path,ct)=>path==Path.GetDirectoryName(Resolve(row.InfName)) &&
                    AmdChipsetPackage.Verify(key,Path.Combine(folder,key),ct),token);
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var output=Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"D14-layout")).FullName;
            Console.WriteLine($"D14 detached WPF renders: {output}");
            foreach (var (language,theme,width) in new[] { ("it","Chiaro",480), ("en","Scuro",1080) })
            {
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply("Grande");
                var vm=Model(scan);
                var panel=new AmdChipsetPanel { DataContext=vm };
                int links=0;
                panel.Bind(vm,Verify,_=>links++);
                await vm.ScanAsync();
                Check(panel.Visibility==Visibility.Visible && panel.Outcome.Text.Length==0 && !panel.Details.IsExpanded,
                    "Hidden, expanded or automatic verification");
                panel.Details.IsExpanded=true;
                Click(panel.Verify);
                await panel.Pending;
                Check(panel.Summary.Text.Contains(language=="it" ? "2 versioni più recenti" : "2 newer versions") &&
                    panel.Outcome.Text.Contains("6/6") && vm.Updates.Count==0 && !vm.DriverTrial.Enabled && links==0 &&
                    panel.Rows.RowDefinitions.Count==7 && panel.Rows.Children.Count==28,"Wrong result, offer or network request");
                DriverSafetyLayoutTests.Layout(panel,width);
                foreach(var element in panel.Rows.Children.OfType<FrameworkElement>().Concat([panel.Verify,panel.Source]))
                {
                    var origin=element.TranslatePoint(new Point(),panel);
                    Check(origin.X>=0 && origin.X+element.ActualWidth<=width+1 &&
                        origin.Y+element.ActualHeight<=panel.ActualHeight+1 && element.ActualWidth>40,"Clipped component or action");
                }
                DriverSafetyLayoutTests.Save(panel,output,$"{language}-{width}");
            }
            Console.WriteLine("PASS WPF replay with seven device instances, six packages, two later references and no installation");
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

    internal static Task PanelAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        var scan=Fixture();
        var psp=new AmdChipsetRow("amdpsp","PSP","5.44.0.0","5.53.0.0","oem120.inf",1,false);
        scan.Chipset=new("8.05.04.516",[SmRow,psp]);
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var vm=Model(scan);
            var panel=new AmdChipsetPanel {DataContext=vm};
            var urls=new List<string>();
            int checks=0;
            using var started=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            panel.Bind(vm,(row,ct)=>{
                if(Interlocked.Increment(ref checks)==3){ started.Set();release.Wait(TimeSpan.FromSeconds(6)); }
                if(row.Key=="amdpsp") throw new IOException("PRIVATE");
                return true;
            },urls.Add);
            Check(panel.Visibility==Visibility.Collapsed,"Panel visible before scan");
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Visible && checks==0 && urls.Count==0 && vm.Updates.Count==0 &&
                panel.Summary.Text.Contains("1 versione più recente") &&
                panel.Bundle.Text.Contains("8.05.04.516") && panel.Bundle.Text.Contains("8.11.26.148"),
                "Bundle missing or automatic action");
            panel.Details.IsExpanded=true;
            Click(panel.Source);
            Check(urls.SequenceEqual(new[]{"https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-8-11-26-148.html"}),
                "Non-official target");
            Click(panel.Verify);
            await panel.Pending;
            Check(checks==2 && panel.Outcome.Text.Contains("1/2") && !panel.Outcome.Text.Contains("PRIVATE") &&
                panel.Rows.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("Non verificat")),"Partial result not distinct");
            LocalizationService.Initialize("en");
            panel.Refresh();
            Check(panel.Outcome.Text.Contains("1/2") && panel.Limits.Text.Contains("firmware"),"Language lost state");
            Click(panel.Verify);
            await Task.Run(()=>Check(started.Wait(TimeSpan.FromSeconds(4)), "Check did not start"));
            Click(panel.Verify);
            Check(!panel.Verify.IsEnabled && checks==3,"Double verification");
            scan.Chipset=null;
            await vm.ScanAsync();
            release.Set();
            await panel.Pending;
            Check(panel.Visibility==Visibility.Collapsed && panel.Outcome.Text.Length==0,"Stale result");
            scan.Chipset=new(null,[psp with { NeedsRestart=true }]);
            await vm.ScanAsync();
            Click(panel.Verify);
            Check(panel.Summary.Text.Contains("restart") && checks==3 && !vm.DriverTrial.Enabled && vm.Updates.Count==0 &&
                !panel.Bundle.Text.Contains("8.05.04.516"),"Pending restart, old bundle or offer");
            Console.WriteLine("PASS WPF scan, explicit source, per-component results, rescan, restart, IT/EN, zero offers");
        }
        finally { app.Shutdown(); }
    });
}
