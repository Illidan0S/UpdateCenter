using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class BoardDeviceTests
{
    private const string Msi="Micro-Star International Co., Ltd.";
    private const string Codec=@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16&REV_1005";
    private const string Wifi=@"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00";
    private const string Bt=@"USB\VID_0A12&PID_0001&REV_5276";
    private const string Catalog="Microsoft-OneCore-Bluetooth-Package~31bf3856ad364e35~amd64~~10.0.26100.10270.cat";
    private static readonly JsonElement Board=JsonSerializer.SerializeToElement(new
    {
        Board=new { Manufacturer=Msi, Product="X670E GAMING PLUS WIFI (MS-7E16)", Version="1.0" }
    });

    private static DriverInventoryItem Device(string id, string name, string kind, string provider, string version, string inf) => new()
    {
        DeviceName=name, DeviceClass=kind, Provider=provider, DeviceId=(id==Bt ? Bt[..21] : id)+@"\QA",
        HardwareIds=[id,id[..id.LastIndexOf("&REV_",StringComparison.Ordinal)]], IsSigned=true,
        InfName=inf, InstalledVersion=version, DeviceErrorCode=0
    };

    private static HardwareScanResult Fixture() => new()
    {
        ComputerManufacturer=Msi, ComputerModel="MS-7E16", CpuManufacturer="AuthenticAMD",
        CpuName="AMD Ryzen 7 7800X3D 8-Core Processor",
        Drivers=[
            Device(Codec,"Realtek High Definition Audio","MEDIA","Realtek Semiconductor Corp.","6.0.9768.1","oem4.inf"),
            Device(Wifi,"RZ616 Wi-Fi 6E 160MHz","NET","MediaTek, Inc.","3.4.0.1063","oem56.inf"),
            Device(Bt,"Generic Bluetooth Radio","Bluetooth","Microsoft","10.0.26100.10270","bth.inf")
        ]
    };

    private static string? Read(string inf) => inf switch
    {
        "oem4.inf"=>"6A034BE85EB2283475085D45F3A1A9221A9026D973AC3F9EA622CBFD34836F93",
        "oem56.inf"=>"2234ED0E472526E04ADDD08DBA5CEE46C527555CBD5CF18033B6000693BE40F2",
        "bth.inf"=>"AF1F6A384ECDE70C6F92E9242B4F73A30413788098113E7D4593E4DD4D2A0877",
        _=>null
    };

    internal static void Profile()
    {
        IReadOnlyList<BoardDeviceRow> Inspect(HardwareScanResult s,int build=26320,Architecture arch=Architecture.X64,
            bool client=true,JsonElement? board=null,Func<string,string?>? digest=null) =>
            BoardDeviceProfile.Inspect(s,board??Board,build,arch,client,digest??Read);
        var scan=Fixture();
        scan.Drivers.AddRange([
            new() {DeviceName="AMD High Definition Audio Device",DeviceClass="MEDIA",DeviceId=@"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01\QA"},
            new() {DeviceName="NVIDIA High Definition Audio",DeviceClass="MEDIA",DeviceId=@"HDAUDIO\FUNC_01&VEN_10DE&DEV_00A5\QA"},
            new() {DeviceName="Realtek High Definition Audio",DeviceClass="MEDIA",DeviceId=@"ROOT\MEDIA\QA"},
            new() {DeviceName="Bluetooth peripheral",DeviceClass="Bluetooth",DeviceId=@"BTHENUM\QA\0"},
            new() {DeviceName="Realtek Audio Effects Component",DeviceClass="AudioProcessingObject",DeviceId=@"SWD\DRIVERENUM\QA"}]);
        Check(Inspect(scan).Select(x=>x.Key).SequenceEqual(new[]{"hdxmsi","mtkwl6ex","bth"}),"Missing independent board devices");
        Check(Inspect(scan,build:26321).Count==0 && Inspect(scan,arch:Architecture.Arm64).Count==0 &&
            Inspect(scan,client:false).Count==0 && Inspect(scan,board:JsonSerializer.SerializeToElement(new {})).Count==0,
            "Unreviewed OS/board");
        scan.Drivers.RemoveRange(0,3);
        Check(Inspect(scan).Count==0,"Display audio, virtual or paired devices selected");
        foreach(int i in Enumerable.Range(0,3))
        {
            var single=Fixture();
            single.Drivers=[single.Drivers[i]];
            Check(Inspect(single).Single().InfName==single.Drivers[0].InfName,"Inferred one component from another");
            single.Drivers[0].DeviceErrorCode=14;
            Check(Inspect(single).Single().NeedsRestart,"Missing restart veto");
            foreach(Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[] {
                d=>d.DeviceClass="System", d=>d.IsSigned=false, d=>d.Provider="Unknown",d=>d.DeviceName+=" (Other)",
                d=>d.DeviceErrorCode=43,d=>d.DeviceErrorCode=null,d=>d.InstalledVersion="9.9.9.9",d=>d.Quantity=2,
                d=>d.InfName=@"..\fake.inf", d=>d.DeviceId=@"ROOT\VIRTUAL\QA", d=>d.HardwareIds=[d.HardwareIds[1]],
                d=>d.HardwareIds.Add(d.HardwareIds[0].Replace("REV_","REV_1")),
                d=>d.CompatibleIds.Add(@"USB\VID_0E8D&PID_9999") })
            {
                var s=Fixture();
                change(s.Drivers[i]);
                Check(Inspect(s).Count==2 && Inspect(s).All(x=>x.InfName!=Fixture().Drivers[i].InfName),
                    $"Failed isolation {i} {change.Method.Name}");
            }
            var dup=Fixture();
            dup.Instances=[..dup.Drivers,new(){HardwareIds=[dup.Drivers[i].HardwareIds[1]]}];
            Check(Inspect(dup).Count==2,"Unbound duplicate ignored");
        }
        var wrong=Fixture();
        wrong.Drivers[0].CompatibleIds.Add(Codec.Replace("1462","0000"));
        wrong.Drivers[1].DeviceId=Wifi.Replace("061614C3","12345678")+@"\QA";
        wrong.Drivers[2].CompatibleIds.Add(@"USB\Class_08&SubClass_06&Prot_50");
        Check(Inspect(wrong).Count==0,"Cross-family compatibility");
        Check(Inspect(Fixture(),digest:_=>throw new IOException()).Count==0 &&
            Inspect(Fixture(),digest:_=>new string('A',64)).Count==0,"Unverified published INF");
        foreach(var id in new[]{ Wifi,Wifi[..37],Bt,Bt[..21],Codec })
            Check(!OfficialDriverCatalogService.ValidFeedEntry(new()
            {
                Id="QA",Vendor="MSI",DeviceName="Adapter",HardwareIds=[id],Version="15.0.0.0",
                Architectures=["x64"],MinimumWindowsBuild=26320,PackageType="zip-inf",Sha256=new string('A',64),
                DownloadUrl="https://www.msi.com/fake.zip",ReleasePageUrl="https://www.msi.com/",
                SignerSubjects=["CN=MSI, O=MSI, C=US"]
            }),"Board component accepted as generic ZIP");
        var radio=Inspect(Fixture()).Single(x=>x.Key=="bth");
        const string store=@"C:\QA\FileRepository";
        const string file=store+@"\bth.inf_amd64_1ddf8051cace6fb0\bth.inf";
        int calls=0;
        bool Test(string? path,BoardDeviceRow row,Func<string,string?> read) =>
            BoardDeviceProfile.CheckBinding(row,store,_=>path,read,(key,dir,_)=>{calls++;return key=="bth";},default);
        Check(Test(file,radio,Read) && !Test(file.Replace("amd64","arm64"),radio,Read) &&
            !Test(file.Replace("FileRepository","FileRepository2"),radio,Read) &&
            !Test(file,radio with { InfName="oem4.inf" },Read) && !Test(file,radio with { NeedsRestart=true },Read) &&
            calls==1,"Unsafe Driver Store resolution");
        int reads=0;
        Check(!Test(file,radio,n=>++reads==1 ? Read(n) : null),"Published INF changed");
        Console.WriteLine("PASS three independent identities, competing devices, OS/board, PnP, no generic feed, store mapping");
    }

    internal static void BluetoothFiles(string root)
    {
        Check(AppPaths.DataDirectory!=AppPaths.ResolveDefaultRoot(),"Refusing live data");
        string dir=Path.Combine(root,"bth"), cat=Path.Combine(root,"bt-cat");
        Check(WindowsRadioPackage.Verify(dir,cat,default),"Bluetooth inbox catalog membership unverified");
        string inf=File.ReadAllText(Path.Combine(dir,"bth.inf"));
        Check(inf.Contains(@"BthUsb, USB\Vid_0a12&Pid_0001") && inf.Contains("10.0.26100.10270") &&
            inf.Contains(@"%12%\BTHUSB.sys") && inf.Contains("WppRecorder_UseTimeStamp"),"Inbox references missing");
        Check(!WindowsRadioPackage.Verify(dir,dir,default) && !WindowsRadioPackage.Verify(Path.Combine(root,"hdxmsi"),cat,default),
            "Wrong package accepted");
        var altered=Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"altered")).FullName;
        var bytes=File.ReadAllBytes(Path.Combine(cat,Catalog));
        bytes[^1]^=1;
        File.WriteAllBytes(Path.Combine(altered,Catalog),bytes);
        Check(!WindowsRadioPackage.Verify(dir,altered,default),"Changed catalog accepted");
        Console.WriteLine("PASS Microsoft inbox bth.inf, BTHUSB.SYS and Windows catalog, WPP declaration, negative files");
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static MainViewModel Model(HardwareScanResult scan)
    {
        Check(AppPaths.DataDirectory!=AppPaths.ResolveDefaultRoot() && DriverCatalogFeed.Production==null,"Isolation");
        return new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware=_=>Task.FromResult(new QuickHardwareSnapshot(scan,new StorageHealthScanResult()))
        });
    }

    // The WPF path uses the anonymized inventory and original files in an isolated folder.
    // No browser, hardware, driver store, Bluetooth enquiry or network request is invoked.
    internal static Task ReplayAsync(string inventory,string root) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        var input=doc.RootElement;
        string ReadField(string section,string name) => input.GetProperty(section).GetProperty(name).GetString()!.Trim();
        var scan=new HardwareScanResult
        {
            CpuManufacturer=ReadField("Cpu","Manufacturer"), CpuName=ReadField("Cpu","Name"),
            ComputerManufacturer=ReadField("Computer","Manufacturer"), ComputerModel=ReadField("Computer","Model")
        };
        foreach(var element in input.GetProperty("Drivers").EnumerateArray())
            HardwareInventoryService.AddDriver(scan.Drivers,element);
        scan.Instances=HardwareInventoryService.CollectInstances(input,scan.Drivers);
        Check(scan.Instances.Count==3 && scan.Instances.All(d=>d.DeviceId.Contains(@"\QA")), "Expected anonymized rows");
        var packages=new Dictionary<string,string>
        {
            ["oem4.inf"]="hdxmsi", ["oem56.inf"]="mtkwl6ex", ["bth.inf"]="bth"
        };
        string? ReadInf(string name) => packages.ContainsKey(name)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root,name))))
            : null;
        scan.BoardDevices=BoardDeviceProfile.Inspect(scan,input,input.GetProperty("Build").GetInt32(),Architecture.X64,true,ReadInf);
        Check(scan.BoardDevices.Count==3,"Missing component on replay: "+string.Join(",",scan.BoardDevices.Select(r=>r.Key)));
        const string store=@"C:\QA\FileRepository";
        string Resolve(string name) => Path.Combine(store,packages[name]+".inf_amd64_0123456789abcdef",packages[name]+".inf");
        bool Verify(BoardDeviceRow row,CancellationToken token) =>
            BoardDeviceProfile.CheckBinding(row,store,Resolve,ReadInf,
                (key,path,ct)=>path==Path.GetDirectoryName(Resolve(row.InfName)) && (key=="bth"
                    ? WindowsRadioPackage.Verify(Path.Combine(root,key),Path.Combine(root,"bt-cat"),ct)
                    : BoardDevicePackage.Verify(key,Path.Combine(root,key),ct)),token);
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var output=Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory,"D15-layout")).FullName;
            Console.WriteLine($"D15 detached WPF renders: {output}");
            foreach (var (language,theme,width) in new[] { ("it","Chiaro",480), ("en","Scuro",1080) })
            {
                LocalizationService.Initialize(language);
                ThemeService.Apply(theme);
                TypographyService.Apply("Grande");
                var vm=Model(scan);
                var panel=new BoardDevicesPanel { DataContext=vm };
                int links=0;
                panel.Bind(vm,Verify,_=>links++);
                await vm.ScanAsync();
                Check(panel.Visibility==Visibility.Visible && panel.Outcome.Text.Length==0 && !panel.Details.IsExpanded,
                    "Unexpected automatic verification");
                panel.Details.IsExpanded=true;
                Click(panel.Verify);
                await panel.Pending;
                Check(panel.Outcome.Text.Contains("3/3") && vm.Updates.Count==0 && !vm.DriverTrial.Enabled && links==0 &&
                    panel.AudioText.Text.Contains("APO") && panel.RadioText.Text.Contains("WPP") &&
                    panel.WifiText.Text.Contains("3.6.0.1434"),"Wrong verification, offer or network request");
                DriverSafetyLayoutTests.Layout(panel,width);
                foreach(var element in new FrameworkElement[] { panel.Verify,panel.Source,panel.AudioText,panel.WifiText,panel.RadioText })
                {
                    var origin=element.TranslatePoint(new Point(),panel);
                    Check(origin.X>=0 && origin.X+element.ActualWidth<=width+1 &&
                        origin.Y+element.ActualHeight<=panel.ActualHeight+1 && element.ActualWidth>40,"Clipped text or action");
                }
                DriverSafetyLayoutTests.Save(panel,output,$"{language}-{width}");
            }
            Console.WriteLine("PASS WPF replay with actual files for codec, Wi-Fi and Microsoft USB driver, IT/EN, zero offers");
        }
        finally { app.Shutdown(); }
    });

    internal static Task PanelAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        var scan=Fixture();
        var audio=new BoardDeviceRow("hdxmsi","oem4.inf","6.0.9768.1",false);
        var wifi=new BoardDeviceRow("mtkwl6ex","oem56.inf","3.4.0.1063",false);
        var bt=new BoardDeviceRow("bth","bth.inf","10.0.26100.10270",false);
        scan.BoardDevices=[audio,wifi,bt];
        var app=VisualQaSafety.CreateApplication();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var vm=Model(scan);
            var panel=new BoardDevicesPanel {DataContext=vm};
            var urls=new List<string>();
            int checks=0;
            using var started=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            panel.Bind(vm,(row,ct)=>{
                if(Interlocked.Increment(ref checks)==4){ started.Set();release.Wait(TimeSpan.FromSeconds(6)); }
                if(row.Key=="mtkwl6ex") throw new IOException("PRIVATE");
                return true;
            },urls.Add);
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Visible && checks==0 && urls.Count==0 && vm.Updates.Count==0 &&
                panel.AudioText.Text.Contains("6.0.9629.1") && panel.WifiText.Text.Contains("3.6.0.1434") &&
                panel.RadioText.Text.Contains("10.0.26100.10270") && !panel.RadioText.Text.Contains("5.3"),
                "No separated references after scan");
            panel.Details.IsExpanded=true;
            Click(panel.Source);
            Check(urls.SequenceEqual(new[]{"https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support"}),"Wrong OEM page");
            Click(panel.Verify);
            await panel.Pending;
            Check(checks==3 && panel.Outcome.Text.Contains("2/3") && !panel.Outcome.Text.Contains("PRIVATE") &&
                panel.WifiText.Text.Contains("non verificati"),"Partial failure");
            LocalizationService.Initialize("en");
            panel.Refresh();
            Check(panel.Outcome.Text.Contains("2/3") && panel.AudioText.Text.Contains("APO"),"Language lost state");
            Click(panel.Verify);
            await Task.Run(()=>Check(started.Wait(TimeSpan.FromSeconds(4)), "Check did not start"));
            Click(panel.Verify);
            Check(!panel.Verify.IsEnabled && checks==4,"Double verification");
            scan.BoardDevices=[bt];
            await vm.ScanAsync();
            release.Set();
            await panel.Pending;
            Check(panel.WifiText.Visibility==Visibility.Collapsed && panel.AudioText.Visibility==Visibility.Collapsed &&
                panel.Outcome.Text.Length==0 && panel.RadioText.Visibility==Visibility.Visible,"Stale result");
            scan.BoardDevices=[wifi with {NeedsRestart=true}];
            await vm.ScanAsync();
            Click(panel.Verify);
            Check(panel.Summary.Text.Contains("restart") && checks==4 && !vm.DriverTrial.Enabled && vm.Updates.Count==0,"Restart or offer");
            scan.BoardDevices=[];
            await vm.ScanAsync();
            Check(panel.Visibility==Visibility.Collapsed,"Blank panel");
            Console.WriteLine("PASS WPF check, partial failure, explicit link, no radio/offer, language, rescan, restart");
        }
        finally { app.Shutdown(); }
    });
}
