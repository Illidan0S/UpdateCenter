using System.Net;
using System.Net.Http;
using System.Text;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static RunnerWaitTests;

internal static class DriverSupportTests
{
    internal const string Board="https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support";
    internal const string Amd="https://www.amd.com/en/support/downloads/drivers.html/chipsets/am5/x670e.html";
    internal const string MsiWifi="https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=18130bb5-2ffd-4b10-b9a3-1cd04bfcabf3";
    internal const string WifiId=@"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00";
    internal static DriverInventoryItem Wifi() => new()
    {
        DeviceId=WifiId+@"\PRIVATE", HardwareIds=[WifiId,WifiId[..^7]], IsSigned=true,
        InfName="oem56.inf", Provider="MediaTek, Inc.", InstalledVersion="3.4.0.1063",
        DeviceClass="Net", DeviceName="RZ616 Wi-Fi 6E 160MHz", DeviceErrorCode=0
    };
    internal static HardwareScanResult NetworkFixture()
    {
        var scan=new HardwareScanResult
        {
            Drivers=[Wifi()], ComputerManufacturer="Micro-Star International Co., Ltd.",
            ComputerModel="MS-7E16", BoardProduct="X670E GAMING PLUS WIFI (MS-7E16)",
            BoardDevices=[new("mtkwl6ex","oem56.inf","3.4.0.1063",false)]
        };
        scan.VendorTools=HardwareInventoryService.BuildVendorTools(scan,()=>"",26320);
        return scan;
    }

    private static void AmdPlatform()
    {
        var hw=AmdBundleTests.Fixture();
        var psp=hw.Drivers.Single(x=>x.InfName=="oem120.inf");
        var pages=DriverSupportPolicy.ForRow(psp);
        Check(pages.Count>0 && pages[0].Url==Amd && pages[0].Description.Contains("confermare") &&
            pages.Any(x=>x.Url==AmdBundleGate.Notes) && pages.All(x=>!x.IsInstalledApplication),
            "First action must be the exact AMD platform page, with the notes separately");
        Check(!psp.CanOpenUpdate && !psp.HasUpdate && psp.Assessment==DriverAssessment.Candidate,"Candidate promoted");
        var current = hw.Online.First(x=>x.DeviceId==psp.DeviceId);
        hw.Online=[current with {State=OnlineState.Failed,Url=Amd,Version="",Detail="Timeout",ChipsetRelease=null}];
        DriverEvidence.Apply(hw,new DriverScanResult { SourcesChecked=["Windows Update"] },null,DateTimeOffset.UtcNow);
        var offline=hw.Drivers.Single(x=>x.InfName=="oem120.inf");
        Check(offline.Assessment==DriverAssessment.Incomplete && !offline.CanOpenUpdate &&
            DriverSupportPolicy.ForRow(offline)[0].Url==Amd && offline.CompatibilityDetail.Contains("Timeout"),"Offline route");
        hw.Online=[current, current with { Version="5.99.0.0" }];
        DriverEvidence.Apply(hw,new DriverScanResult { SourcesChecked=["Windows Update"] },null,DateTimeOffset.UtcNow);
        var conflict=hw.Drivers.Single(x=>x.InfName=="oem120.inf");
        Check(conflict.Assessment==DriverAssessment.Review && !conflict.CanOpenUpdate &&
            DriverSupportPolicy.ForRow(conflict).Count(x=>x.Url==Amd)==1,"Conflicting reports must not duplicate actions");
    }

    private static void MsiReference()
    {
        var scan=NetworkFixture();
        DriverInventoryItem Assess()
        {
            DriverEvidence.Apply(scan,new DriverScanResult { SourcesChecked=["Windows Update"] },null,DateTimeOffset.UtcNow);
            return scan.Drivers.Single();
        }
        var wifi=Assess();
        var pages=DriverSupportPolicy.ForRow(wifi);
        Check(wifi.Assessment==DriverAssessment.Review && !wifi.HasUpdate && !wifi.CanOpenUpdate &&
            wifi.AvailableVersion=="—" && wifi.MatchedOffer==null && pages[0].Url==MsiWifi &&
            pages[0].Description.Contains("versione non confermata") && pages.Any(x=>x.Url==Board) &&
            wifi.CompatibilityDetail.Contains("3.6.0.1434") && wifi.CompatibilityDetail.Contains("2026-07-01"),
            "Dated partial MSI evidence must remain manual");
        var urls=pages.Select(x=>x.Url).ToArray();
        Check(urls.Distinct().Count()==urls.Length && urls.All(x=>!x.Contains("PRIVATE")) &&
            urls.Any(x=>x.StartsWith("https://www.catalog.update.microsoft.com/Search.aspx?q=PCI",StringComparison.Ordinal)),
            "Search must use only a public hardware ID");
        scan.BoardDevices=[];
        Check(DriverSupportPolicy.ForRow(Assess()).All(x=>x.Url!=MsiWifi),"Unverified board match");
        scan=NetworkFixture();
        scan.Drivers[0].DeviceErrorCode=14;
        Check(DriverSupportPolicy.ForRow(Assess()).All(x=>x.Url!=MsiWifi),"Restart pending");
        scan=NetworkFixture();
        scan.Drivers[0].HardwareIds=[WifiId.Replace("061614C3","123417AA")];
        Check(DriverSupportPolicy.ForRow(Assess()).All(x=>x.Url!=MsiWifi),"Wrong PCI subsystem");
        scan=NetworkFixture();
        scan.Drivers[0].InstalledVersion="3.6.0.1434";
        Check(DriverSupportPolicy.ForRow(Assess()).All(x=>x.Url!=MsiWifi),"Already aligned");
        scan=NetworkFixture();
        scan.Drivers[0].DeviceClass="Bluetooth";
        scan.Drivers[0].DeviceId=@"USB\VID_0A12&PID_0001\PRIVATE";
        scan.Drivers[0].HardwareIds=[@"USB\VID_0A12&PID_0001"];
        Check(DriverSupportPolicy.ForRow(Assess()).All(x=>x.Url!=MsiWifi && x.Url!=Board),"Generic radio wrongly bound");
    }

    private static void WindowsPrecedence()
    {
        var scan=NetworkFixture();
        var offer=new UpdateItem
        {
            Id="WU.1", WindowsUpdateId=Guid.NewGuid().ToString(), WindowsUpdateRevision=1,
            Kind=UpdateKind.Driver, Source="Windows Update", DriverInstallMode=DriverInstallModes.WindowsUpdate,
            Name="Net - 88.9.6.1", AvailableVersion="24/12/2026",
            WindowsDriverHardwareId=WifiId, WindowsDriverClass="Net", CanInstall=true, IsSelected=false
        };
        DriverEvidence.Apply(scan,new DriverScanResult { Updates=[offer], SourcesChecked=["Windows Update"] },null,DateTimeOffset.UtcNow);
        var row=scan.Drivers.Single();
        Check(row.HasUpdate && ReferenceEquals(row.MatchedOffer,offer) && !offer.IsSelected &&
            row.Assessment==DriverAssessment.Available && row.AvailableVersion!="3.6.0.1434" &&
            DriverSupportPolicy.ForRow(row).All(x=>x.Url!=MsiWifi),
            "The manual reference must not compete with an exact WUA offer");
    }

    private static void Destinations()
    {
        foreach(var url in new[]{"","file:///c:/evil","ms-settings:windowsupdate","http://www.msi.com/support/download/",
            "https://www.msi.com@evil.example/support/download/","https://www.msi.com.evil.example/support/download/",
            "https://www.msi.com:444/support/download/","https://www.msi.com/../support/download/",
            "https://www.msi.com/Motherboard/SERIAL123/support",Board+"?return=https://example.com",Board+"#x",
            Board+"/payload.exe",Board+"%2fother",Board+"\\evil",Board+"\n",MsiWifi+"&tracking=bad",
            "https://download.lenovo.com/catalog/21AB_Win11.xml",
            "https://www.catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_14C3%26DEV_0616%26SUBSYS_061614C3%5CPRIVATE"})
            Check(!DriverSupportPolicy.Allowed(url),"Untrusted destination");
        Check(DriverSupportPolicy.Allowed(Amd) && DriverSupportPolicy.Allowed(Board) &&
            DriverSupportPolicy.Allowed(MsiWifi),"Missing pinned destination");
        var row=Wifi();
        row.SupportLinks.Add(new() { Url="https://example.com/" });
        Check(DriverSupportPolicy.ForRow(row).Count==0,"Unmapped external page");
        row.ConflictingIdentity=true;
        row.SupportLinks.Add(new() {Url=Board});
        Check(DriverSupportPolicy.ForRow(row).Count==0,"Conflicting identity reused");
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        internal int Calls;
        internal HttpStatusCode Code=HttpStatusCode.OK;
        internal string Media="text/html";
        internal bool Refresh,Fail,Attachment,Timeout;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            if(Timeout) throw new TaskCanceledException("Timeout");
            if(Fail) throw new HttpRequestException("PRIVATE");
            var result=new HttpResponseMessage(Code) { Content=new StringContent("page",Encoding.UTF8,Media),RequestMessage=request };
            if(Code==HttpStatusCode.Redirect) result.Headers.Location=new Uri("https://external.example/");
            if(Refresh) result.Headers.TryAddWithoutValidation("Refresh","0; url=https://external.example/");
            if(Attachment) result.Content.Headers.ContentDisposition=new("attachment");
            return Task.FromResult(result);
        }
    }

    private static async Task Redirects()
    {
        var handler=new PageHandler();
        using var client=new HttpClient(handler);
        async Task<bool> Test(string url=Board) => await DriverSupportPolicy.CheckPageAsync(url,default,client);
        Check(!await Test("https://example.org/") && handler.Calls==0,"Invalid address reached network");
        Check(await Test(),"HTML page rejected");
        handler.Code=HttpStatusCode.Redirect;
        Check(!await Test() && handler.Calls==2,"External redirect");
        handler.Code=HttpStatusCode.OK;
        handler.Refresh=true;
        Check(!await Test(),"Refresh header");
        handler.Refresh=false;
        handler.Attachment=true;
        Check(!await Test(),"Attachment");
        handler.Attachment=false;
        handler.Timeout=true;
        Check(!await Test(),"Timeout");
        handler.Timeout=false;
        handler.Media="application/octet-stream";
        Check(!await Test(),"Direct binary");
        handler.Fail=true;
        Check(!await Test(),"Network error");
    }

    internal static async Task RunAsync()
    {
        LocalizationService.Initialize("it");
        AmdPlatform();
        Console.WriteLine("PASS DriverSupportTests.AmdPlatform");
        MsiReference();
        Console.WriteLine("PASS DriverSupportTests.MsiReference");
        WindowsPrecedence();
        Console.WriteLine("PASS DriverSupportTests.WindowsPrecedence");
        Destinations();
        Console.WriteLine("PASS DriverSupportTests.Destinations");
        await Redirects();
        Console.WriteLine("PASS DriverSupportTests.Redirects");
    }

    internal static async Task LivePagesAsync()
    {
        var addresses = new[]
        {
            Board, MsiWifi, Amd, AmdBundleGate.Notes, DriverSupportPolicy.NvidiaApp,
            "https://www.amd.com/en/products/software/adrenalin.html",
            "https://www.realtek.com/Download/List?cate_id=584",
            "https://www.epson.it/it_IT/support/sc/epson-workforce-wf-2760dwf/s/s1476",
            "https://www.logitechg.com/en-us/software/ghub",
            DriverSupportPolicy.CatalogSearch(Wifi())!
        };
        var results = new bool[addresses.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0,addresses.Length),new ParallelOptions { MaxDegreeOfParallelism=2 },
            async (index,ct)=>results[index]=await DriverSupportPolicy.CheckPageAsync(addresses[index],ct));
        for(int i=0;i<results.Length;i++)
            Console.WriteLine($"{(results[i] ? "HTML" : "BLOCKED")} {addresses[i]}");
        Check(results[1] && results[2] && results[3] && results[4] && results[5] && results[9],
            "Primary MSI catalog, platform, notes, GPU or model search unavailable");
        Console.WriteLine($"PASS DriverSupportTests.LivePagesAsync · {results.Count(x=>x)}/{results.Length} HTML prechecks · no browser or executable launch");
    }
}
