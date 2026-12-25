using System.Net;
using System.Net.Http;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class OnlineDiscoveryTests
{
    private const string Page = "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am4/b550.html";
    private const string Id = @"PCI\VEN_1022&DEV_1649&SUBSYS_12341458\PRIVATE";
    private static DriverInventoryItem Device(string id = Id) => new()
    {
        DeviceId = id, DeviceClass = "SecurityDevices", HardwareIds = [id[..id.LastIndexOf('\\')]],
        InfName = "oem8.inf", IsSigned = true, InstalledVersion = "5.9.0.0", DeviceName = "AMD PSP 11.0 Device",
        Provider = "Advanced Micro Devices Inc."
    };

    internal static async Task RunAsync()
    {
        var failures = new List<string>();
        async Task Case(string name, Func<Task> exercise)
        {
            try { await exercise(); Console.WriteLine("PASS " + name); }
            catch(Exception e) { failures.Add(name); Console.WriteLine("FAIL " + name + " " + e.Message); }
        }
        await Case("Discovery via ScanAsync, one row, candidate only, IT/EN", () =>
            InitialSelectionTests.OnDispatcherAsync(async () =>
            {
                LocalizationService.Initialize("it");
                var hw = new HardwareScanResult { Drivers = [Device()] };
                var finding = new OnlineFinding(Id, "AMD", OnlineState.Candidate,"5.10.0.0",Page,
                    "Note di rilascio", "Release notes", new(2026,1,2));
                var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
                {
                    QuickHardware = _ => Task.FromResult(new QuickHardwareSnapshot(hw,null)),
                    Drivers = (_,_) => Task.FromResult(new DriverScanResult { SourcesChecked = ["Windows Update"] }),
                    Discovery = (_,_) => Task.FromResult<IReadOnlyList<OnlineFinding>>([finding, finding])
                }, DialogUiFixture.RejectingAppService());
                await vm.ScanAsync();
                var row = vm.DriverInventory.Single();
                Check(row.Status == "Versione più recente da confermare" && row.AvailableVersion == "5.10.0.0"
                    && row.AvailableSource == "AMD" && row.SupportLinks.Count(l=>l.Url==Page)==1
                    && row.CompatibilityDetail.Contains("2026-01-02") && vm.InventoryReviewCount == 1
                    && !row.CanOpenUpdate && !row.HasUpdate && vm.Updates.Count==0 && vm.SelectedCount==0,
                    "missing candidate, duplicate or unsafe dispatch");
                vm.DriverStatusFilter = "Candidate";
                Check(vm.VisibleDriverCount == 1,"candidate filter");
                vm.DriverStatusFilter = "Attention";
                Check(vm.VisibleDriverCount == vm.InventoryReviewCount,"counter vs combined review filter");
                vm.DriverStatusFilter = "Available";
                Check(vm.VisibleDriverCount == 0,"leaked into available filter");
                LocalizationService.Initialize("en");
                Check(row.Status == "Newer version to confirm" && row.CompatibilityDetail.Contains("Release notes"),"live language");
                LocalizationService.Initialize("it");
            }));
        await Case("Partial source, conflict, older reference and bad ID cannot become offers", () =>
        {
            var a = new OnlineFinding(Id,"AMD",OnlineState.Candidate,"5.10.0.0",Page,"IT","EN");
            DriverInventoryItem Result(params OnlineFinding[] data)
            {
                var scan = new HardwareScanResult {Drivers=[Device()],Online=data};
                DriverEvidence.Apply(scan,new DriverScanResult { SourcesChecked=["Windows Update"] },null,DateTimeOffset.UtcNow);
                return scan.Drivers.Single();
            }
            Check(Result(a with {State=OnlineState.Failed,Version=""}).Status=="Non verificato","false negative on failure");
            Check(Result(a with { DeviceId="", State=OnlineState.Failed, Version="", Url="" }).Status=="Non verificato",
                "global discovery error silently lost");
            Check(Result(a with { DeviceId="elsewhere" }).Assessment==DriverAssessment.NoOffer,"cross-instance");
            foreach(var item in new[]{ Result(a,a with { Source="OEM",Version="5.20.0.0" }),
                Result(a with {Version="5.8.0.0"}), Result(a with {Url="https://www.amd.com.bad.invalid/"}) })
                Check(!item.HasUpdate && item.AvailableVersion=="—" && !item.CanOpenUpdate,"untrusted or conflicting version");
            return Task.CompletedTask;
        });
        await Case("GPU and related components use manufacturer tools, no unrelated audio", () =>
        {
            var gpu = Device(@"PCI\VEN_1002&DEV_9999&SUBSYS_12341458\B");
            gpu.DeviceClass="Display"; gpu.DeviceName="AMD Radeon Graphics";
            var sw = Device(@"SWD\DRIVERENUM\C"); sw.DeviceClass="SoftwareComponent";
            sw.HardwareIds=[@"SWC\AMDOCL-28.10"]; sw.ParentId=gpu.DeviceId;
            var wrong = Device(@"SWD\DRIVERENUM\D"); wrong.DeviceClass="SoftwareComponent";
            wrong.HardwareIds=[@"SWC\AMDOCL-28.10"]; wrong.ParentId="other";
            var realtek=Device(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16\X");
            realtek.DeviceClass="MEDIA"; realtek.Provider="Realtek";
            var scan = new HardwareScanResult {Drivers=[gpu,sw,wrong,realtek]};
            DriverEvidence.Apply(scan,new DriverScanResult {SourcesChecked=["Windows Update"]},null,DateTimeOffset.Now);
            Check(scan.Drivers.Take(2).All(d=>d.Status=="Gestito dal produttore" &&
                d.SupportLinks.Any(s=>s.Url.Contains("adrenalin")) && !d.CanOpenUpdate) &&
                scan.Drivers.Skip(2).All(d=>d.Assessment==DriverAssessment.NoOffer),"bad GPU association");
            var url = scan.Drivers.Last().SupportLinks.Single(x=>x.Url.Contains("catalog.update.microsoft.com")).Url;
            Check(!Uri.UnescapeDataString(url).Contains(@"\X") && url.Contains("SUBSYS_1462EE16"),"unique ID in public link");
            return Task.CompletedTask;
        });
        await Case("Windows audio bus provides topology only, vendor codec belongs to GPU", () =>
        {
            var display = Device(@"PCI\VEN_10DE&DEV_2222&SUBSYS_123410DE\GPU");
            display.DeviceClass="Display"; display.DeviceName="NVIDIA GeForce"; display.Provider="NVIDIA";
            var bus=Device(@"PCI\VEN_10DE&DEV_3333&SUBSYS_123410DE\BUS");
            display.ParentId=bus.ParentId="same-bridge";
            bus.DeviceClass="System"; bus.DriverService="HDAudBus"; bus.Provider="Microsoft"; bus.InfName="hdaudbus.inf";
            var codec=Device(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_2222&SUBSYS_10DE1234\OEM");
            codec.DeviceClass="MEDIA"; codec.Provider="NVIDIA Corporation"; codec.DriverService="NVHDA"; codec.ParentId=bus.DeviceId;
            var inbox=Device(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_2222&SUBSYS_10DE1234\INBOX");
            inbox.DeviceClass="MEDIA"; inbox.Provider="Microsoft"; inbox.InfName="hdaudio.inf"; inbox.ParentId=bus.DeviceId;
            var scan = new HardwareScanResult {Drivers=[display,bus,codec,inbox]};
            DriverEvidence.Apply(scan,new DriverScanResult {SourcesChecked=["Windows Update"]},null,DateTimeOffset.Now);
            Check(scan.Drivers.Where(d=>d.Assessment==DriverAssessment.Managed).Select(d=>d.DeviceId)
                .SequenceEqual([display.DeviceId,codec.DeviceId]),"Windows driver attributed to NVIDIA");
            return Task.CompletedTask;
        });
        await Case("Transport limits, request coalescing, isolation and cancellation", Transport);
        Check(failures.Count==0,"Online discovery failed: "+string.Join(", ",failures));
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal int Calls, Active, Peak;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            int running=Interlocked.Increment(ref Active);
            lock(this) Peak=Math.Max(running, Peak);
            try
            {
                if(request.RequestUri!.AbsolutePath.EndsWith("offline.html")) throw new HttpRequestException("offline");
                await Task.Delay(request.RequestUri.AbsolutePath.EndsWith("slow.html") ? 5000 : 25,token);
                var content=new StringContent("<html>fixture</html>",System.Text.Encoding.UTF8,"text/html");
                if(request.RequestUri.AbsolutePath.EndsWith("charset.html"))
                    content.Headers.ContentType!.CharSet="unknown-codex-encoding";
                return new(HttpStatusCode.OK) { Content = content };
            }
            finally { Interlocked.Decrement(ref Active); }
        }
    }

    private static async Task Transport()
    {
        var handler=new Handler();
        using var client=new HttpClient(handler);
        var fetch=new MetadataSession(client,TimeSpan.FromMilliseconds(500));
        var data=await Task.WhenAll(Enumerable.Range(0,8).Select(i=>fetch.GetAsync(i<4 ? Page : Page.Replace("b550","b"+i),default)));
        Check(data.All(s=>s.Contains("fixture")) && handler.Calls==5 && handler.Peak is >0 and <=3,"request cache or concurrency");
        async Task Reject<T>(string url,CancellationToken token=default) where T:Exception
        {
            try { await fetch.GetAsync(url,token); }
            catch(T) { return; }
            throw new InvalidOperationException("expected rejection "+typeof(T).Name);
        }
        await Reject<InvalidDataException>("http://www.amd.com/document.html");
        await Reject<InvalidDataException>("https://www.amd.com@evil.invalid/document.html");
        await Reject<InvalidDataException>("https://www.amd.com/driver.exe");
        Check(handler.Calls==5,"blocked requests reached transport");
        await Reject<HttpRequestException>(Page.Replace("b550","offline"));
        await Reject<InvalidDataException>(Page.Replace("b550","charset"));
        Check((await fetch.GetAsync(Page,default)).Contains("fixture"),"one invalid source lost independent metadata");
        await Reject<TimeoutException>(Page.Replace("b550","slow"));
        using var cancelled=new CancellationTokenSource(30);
        await Reject<OperationCanceledException>(Page.Replace("b550","other-slow"),cancelled.Token);
        await Reject<OperationCanceledException>(Page,cancelled.Token);
        Check(handler.Active==0,"transport still active");
    }
}
