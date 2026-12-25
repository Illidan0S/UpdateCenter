using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverUpdateIntegrationTests
{
    const string Hw = @"PCI\VEN_8086&DEV_15F3&SUBSYS_00008086";
    static readonly string Inf = new('A',64);
    static readonly string Digest = new('C',64);
    static readonly DateTimeOffset Now = new(2026,12,23,11,0,0,TimeSpan.Zero);

    static OfficialDriverCatalogEntry Entry() => new()
    {
        Id = "intel.net.123", DeviceName = "Intel Ethernet", Vendor = "Intel", Version = "2.0.0.0",
        HardwareIds = [Hw], Architectures = ["x64"], MinimumWindowsBuild = 17763,
        PackageType = "exe-net-v1", SignerSubjects = ["CN=Intel Corporation, O=Intel Corporation, C=US"],
        Sha256 = Digest, ActiveInfSha256 = Inf, DownloadUrl = "https://downloadmirror.intel.com/123/IntelNet.exe",
        ReleasePageUrl = "https://www.intel.com/download/123/"
    };
    static OfficialDriverCatalog Catalog(params OfficialDriverCatalogEntry[] entries) =>
        new() { SchemaVersion = 1, CatalogVersion = "1.0.3", Entries = [..entries] };
    static DriverInventoryItem Adapter() => new()
    {
        DeviceName="Intel Ethernet", DeviceId=Hw+@"\INSTANCE", InstalledVersion="1.0.0.0", InfName="oem1.inf",
        HardwareIds=[Hw], IsSigned=true, DeviceClass="NET", DeviceErrorCode=0
    };

    static void Check(bool state, string error) { if (!state) throw new Exception(error); }
    static void Isolated() => Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
    static IReadOnlyList<UpdateItem> Offers(OfficialDriverCatalog catalog, params DriverInventoryItem[] inventory) =>
        OfficialDriverCatalogService.Evaluate(catalog, inventory, 22631, Architecture.X64, default).Updates;

    internal static void Exe()
    {
        Isolated();
        var catalog = Catalog(Entry());
        var offers = Offers(catalog, Adapter());
        Check(offers.Count == 1, "Missing eligible, reviewed network EXE");
        var offer = offers.Single();
        Check(offer.CanInstall && !offer.IsSelected && offer.IsOptional && offer.IsVendorDriver &&
            !HeadlessScanService.Map(offer).CanInstall, "Manual-only or LAN gate");
        var plan = ElevatedUpdateRunner.ToPlanItem(offer);
        Check(OfficialDriverCatalogService.IsAuthorized(catalog,plan,22631,Architecture.X64),"Plan failed exact authorization");
        Console.WriteLine("PASS D7 manual local EXE offer, exact authorization, LAN excluded");
        foreach (var language in new[]{"it","en"})
        {
            LocalizationService.Initialize(language);
            var row=UpdateCenter.InstallationSummaryRow.From(new RunnerPlanItem(plan),new UpdateCenter.InstallationSummaryHint(offer));
            Check(row.Warning.Contains("EXE") && row.Warning.Contains(language=="it" ? "amministratore" : "administrator"),
                "No EXE disclosure before local consent");
        }
        foreach(var mutate in new Action<OfficialDriverCatalogEntry>[] {
            e=>e.DownloadUrl="https://intel.com/firmware/update.exe", e=>e.DownloadUrl="https://example.net/fake.exe",
            e=>e.DownloadUrl="https://intel.com/alternate.zip",e=>e.SignerSubjects=["CN=Intel Corporation"],
            e=>e.SignerSubjects=["CN=Intel Corporation, O=Other, C=US"],e=>e.PackageType="zip-inf",
            e=>e.ActiveInfSha256=null,e=>e.ActiveInfSha256=e.Sha256,e=>e.Notes="UEFI",e=>e.Architectures=["arm64"] })
        {
            var entry=Entry(); mutate(entry);
            Check(!Offers(Catalog(entry),Adapter()).Any(),"Unsafe EXE entry accepted");
        }
        var competing = Adapter(); competing.DeviceId += "B";
        competing.HardwareIds=[@"PCI\VEN_8086&DEV_15F3&SUBSYS_00018086"];
        Check(Offers(catalog,Adapter(),competing).Count==0,"Same family can be targeted twice");
        var incoherent=Adapter(); incoherent.CompatibleIds=[@"PCI\VEN_10EC&DEV_8125"];
        Check(Offers(catalog,incoherent).Count==0,"Contradictory compatible id without subsystem");
        try { OfficialDriverPackageService.ValidateInstalledDevice(plan,[incoherent]); throw new Exception("Contradictory preflight"); }
        catch(InvalidOperationException) { }
        var specific=Entry(); specific.HardwareIds=[Hw+"&REV_01"];
        var coherent=Adapter(); coherent.HardwareIds.Add(Hw+"&REV_01"); coherent.DeviceId=Hw+@"&REV_01\INSTANCE";
        Check(Offers(Catalog(specific),coherent).Count==1,"Matching less specific ID vetoed exact PCI revision");
        coherent.CompatibleIds=[@"PCI\VEN_8086&CC_0200",@"PCI\CC_020000"];
        Check(Offers(Catalog(specific),coherent).Count==1,"Generic PCI class compatibility suppressed valid controller");
        coherent.CompatibleIds=[@"PCI\VEN_8086&DEV_15F3&REV_02"];
        Check(!Offers(Catalog(specific),coherent).Any(),"Conflicting PCI revision");
        var bad=Adapter(); bad.DeviceId=@"PCI\VEN_8086&DEV_2725\INSTANCE";
        Check(!Offers(catalog,bad).Any(),"Contradictory physical instance");
        foreach(var change in new Action<PlanItem>[] { x=>x.Source="Windows Update",x=>x.Id+="x",x=>x.Name="Other",
            x=>x.DriverPackageType="zip-inf",x=>x.ExpectedSignerSubjects.Add("CN=Untrusted"),x=>x.ExpectedSha256=Inf})
        {
            var changed=ElevatedUpdateRunner.ToPlanItem(offer); change(changed);
            Check(!OfficialDriverCatalogService.IsAuthorized(catalog,changed,22631,Architecture.X64),"Changed plan");
        }
        var replaced=Entry(); replaced.ActiveInfSha256=new string('D',64);
        Check(!OfficialDriverCatalogService.IsAuthorized(Catalog(replaced),plan,22631,Architecture.X64),"Swapped INF");
        Console.WriteLine("PASS D7 consent, unsafe profiles, changed plans and competing hardware");
        ExerciseDispatch();
    }

    static void ExerciseDispatch()
    {
        var bytes=OfficialExeStageTests.Image();
        var entry=Entry();
        entry.Sha256=Convert.ToHexString(SHA256.HashData(bytes));
        var plan=ElevatedUpdateRunner.ToPlanItem(Offers(Catalog(entry),Adapter()).Single());
        var area=Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner=(SecurityIdentifier)area.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        using var stage=OfficialExeStage.CreateIn(area,owner);
        using var client=new HttpClient(new ContentOnly(bytes));
        stage.Prepare(plan,client,null,default,_=>entry.SignerSubjects.Single());
        var launches=0;
        var gate=false;
        ProcessResult Launch(System.Diagnostics.ProcessStartInfo start)
        {
            Check(gate && start.FileName==stage.FilePath && start.WorkingDirectory==Path.GetDirectoryName(stage.FilePath) &&
                !start.UseShellExecute && start.Arguments=="" && start.ArgumentList.Count==0,"Unsafe process options");
            launches++;
            return new ProcessResult(0,"","");
        }
        var before=Adapter();
        var after=Adapter(); after.InstalledVersion="2.0.0.0";
        var evidence=OfficialDriverPackageService.EvaluateInstalledDrivers(plan,false,[after],Inf,_=>Inf);
        Check(evidence.Verified &&
            !OfficialDriverPackageService.EvaluateInstalledDrivers(plan,false,[after],Digest,_=>Digest).Verified,"Wrong INF");
        using var stop=new CancellationTokenSource();
        try { OfficialExeInstaller.Dispatch(stage,plan,stop.Token,stop.Cancel,()=>[before],()=>()=>{},Launch); throw new Exception("cancel"); }
        catch(OperationCanceledException) { }
        try { OfficialExeInstaller.Dispatch(stage,plan,default,()=>{},()=>[after],()=>()=>{},Launch); throw new Exception("device"); }
        catch(InvalidOperationException) { }
        try { OfficialExeInstaller.Dispatch(stage,plan,default,()=>{},()=>[before],()=>throw new InvalidDataException(),Launch); throw new Exception("catalog"); }
        catch(InvalidDataException) { }
        bool withdrawn=false;
        try
        {
            OfficialExeInstaller.Dispatch(stage,plan,default,()=>gate=true,()=>{withdrawn=true;return [before];},
                ()=>()=> { if (withdrawn) throw new InvalidDataException(); },Launch);
        }
        catch(InvalidDataException) { }
        Check(launches==0,"Premature dispatch or revoked during inventory");
        var completed=OfficialExeInstaller.Dispatch(stage,plan,default,()=>gate=true,()=>[before],()=>()=>{},Launch);
        Check(launches==1 && completed.Success,"Dispatch count");
        Check(OfficialExeInstaller.Complete(plan,completed,(_,_)=>evidence).Verified,"Missing verification");
        foreach(var code in new[]{1,1602,3010,1641})
        {
            var result=OfficialExeInstaller.Complete(plan,new ProcessResult(code,"",""),(pending,digest)=>
                OfficialDriverPackageService.EvaluateInstalledDrivers(plan,pending,[after],digest,_=>Inf));
            Check(!result.Verified && result.RestartRequired==(code is 3010 or 1641) &&
                  result.InstallerSucceeded==result.RestartRequired,"Bad EXE result "+code);
        }
        Console.WriteLine("PASS D7 locked PE to fake launch, cancel/identity/catalog gates, exact INF, exit codes, restart");
    }
    sealed class ContentOnly(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {RequestMessage=req,Content=new ByteArrayContent(data)});
    }
    sealed class Local(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Check(req.Method==HttpMethod.Get && req.RequestUri!.AbsoluteUri==
                "https://raw.githubusercontent.com/Illidan0S/UpdateCenter/driver-catalog/v1/catalog.signed.json","Unpinned endpoint");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage=req,Content=new ByteArrayContent(data) });
        }
    }

    static byte[] Sign(ECDsa key, long sequence, OfficialDriverCatalog catalog)
    {
        var doc = JsonSerializer.SerializeToUtf8Bytes(new {purpose="UpdateCenter.DriverCatalog.v1",sequence,
            issuedUtc=Now.AddMinutes(-1),expiresUtc=Now.AddHours(1),catalog},
            new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull});
        var proof=key.SignData(doc,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.SerializeToUtf8Bytes(new {payload=doc,signature=proof});
    }

    internal static async Task RecoveryAsync()
    {
        Isolated();
        int failures=0;
        var future=Entry(); future.Id="future"; future.MinimumWindowsBuild=26100;
        var mixed=OfficialDriverCatalogService.Evaluate(Catalog(Entry(),future),[Adapter()],22631,Architecture.X64,default);
        OfficialDriverPolicy.ResolveSources(mixed.Updates,[],[Adapter()],mixed.Warnings.Count==0);
        if(mixed.Updates is not [{CanInstall:true}]){ failures++; Console.WriteLine("FAIL unrelated Windows build blocked valid offer"); }
        var zip=Entry(); zip.PackageType="zip-inf"; zip.ActiveInfSha256=null;
        zip.DownloadUrl="https://downloadmirror.intel.com/123/network.zip";
        var zipCatalog=Catalog(zip);
        var plan=ElevatedUpdateRunner.ToPlanItem(Offers(zipCatalog,Adapter()).Single());
        Check(OfficialDriverCatalogService.IsAuthorized(zipCatalog,plan,22631,Architecture.X64),"ZIP rejected");
        plan.Source="Windows Update";
        if(OfficialDriverCatalogService.IsAuthorized(zipCatalog,plan,22631,Architecture.X64))
            { failures++; Console.WriteLine("FAIL misleading source accepted"); }
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var feed=new DriverCatalogFeed(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),()=>Now);
        using var current=new HttpClient(new Local(Sign(key,9,Catalog(Entry()))));
        await feed.RefreshAsync(current,default);
        var path=Directory.GetFiles(AppPaths.DataDirectory,"driver-catalog*.json").Single();
        var temp=JsonStorage.StagePath(path,File.ReadAllBytes(path));
        File.WriteAllText(temp,"null");
        File.Move(path,Path.ChangeExtension(temp,"bak"));
        using var older=new HttpClient(new Local(Sign(key,8,Catalog())));
        try { await feed.RefreshAsync(older,default); failures++; Console.WriteLine("FAIL rollback on interrupted cache write"); }
        catch(InvalidDataException) { Check(feed.ReadCurrent().Entries.Count==1,"Lost recovered catalog"); }
        Check(failures==0,"D6 review failures="+failures);
        Console.WriteLine("PASS D6 interrupted M2 recovery, mixed builds, source integrity");
    }

    internal static async Task ProvisionedAsync(string fixture)
    {
        Isolated();
        if (!Path.IsPathFullyQualified(fixture) || fixture[1]!=':' || new FileInfo(fixture).Length>1_048_576)
            throw new InvalidDataException();
        var feed=DriverCatalogFeed.Production ?? throw new Exception("Build without provisioned public key");
        using var client=new HttpClient(new Local(File.ReadAllBytes(fixture)));
        var catalog=await feed.RefreshAsync(client,default);
        var plan=ElevatedUpdateRunner.ToPlanItem(Offers(catalog,Adapter()).Single());
        var path=Path.Combine(AppPaths.DataDirectory,"signed-plan.json");
        var batch=new UpdatePlan {Items=[plan]};
        JsonStorage.WriteAtomic(path,batch);
        var frozen=RunnerPlanSnapshot.Read(path,true);
        var text=RunnerConsentPresentation.Describe(frozen);
        Check(text.Contains(Inf) && text.Contains(Digest) && text.Contains("EXE") && text.Contains(plan.DriverDeviceId),
            "EXE consent omitted evidence");
        await feed.ConfirmAsync(frozen.Items.Single().ToPlanItem(),client,default);
        plan.OfficialDownloadUrl="https://downloadmirror.intel.com/123/changed.exe";
        try { RunnerPlanSnapshot.Create(batch,true); throw new Exception("Authority accepted changed URL"); }
        catch(InvalidOperationException) { }
        Console.WriteLine("PASS D6/D7 ephemeral build pin and externally signed feed, persisted plan, consent text, reauthorization, changed URL rejected");
    }

    internal static async Task FeedAsync()
    {
        Isolated();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now=Now;
        var feed = new DriverCatalogFeed(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),()=>now);
        var data=Sign(key,2,Catalog(Entry()));
        using var client=new HttpClient(new Local(data));
        var active=await feed.RefreshAsync(client,default);
        Check(active.Entries.Count==1 && feed.ReadCurrent().Entries.Count==1,"Signed remote catalog not activated");
        Console.WriteLine("PASS D6 signed activation and independent reload");
        var plan=ElevatedUpdateRunner.ToPlanItem(Offers(active,Adapter()).Single());
        var recheck=await feed.ConfirmAsync(plan,client,default);
        async Task Reject(byte[] bytes)
        {
            using var invalid=new HttpClient(new Local(bytes));
            var scan=await OfficialDriverCatalogService.ScanFeedAsync(feed,invalid,[Adapter()],22631,Architecture.X64,default);
            Check(scan.Warnings.Count>0 && scan.Updates is [{CanInstall:false,IsSelected:false}],"Invalid feed replaced live cache");
            Check(feed.ReadCurrent().Entries.Count==1,"Invalid feed damaged cache");
        }
        using var other=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await Reject(Sign(other,3,Catalog()));
        await Reject(Sign(key,1,Catalog()));
        await Reject(Sign(key,2,Catalog()));
        await Reject(new byte[1_048_577]);
        var malformed=Entry(); malformed.ActiveInfSha256=null;
        await Reject(Sign(key,3,Catalog(malformed)));
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try { await feed.RefreshAsync(client,cancelled.Token); throw new Exception("Ignored cancellation"); }
        catch(OperationCanceledException) { }
        var alternate=Entry(); alternate.PackageType="ZIP-INF"; alternate.ActiveInfSha256=null;
        await Reject(Sign(key,3,Catalog(alternate)));
        var withdrawal=Sign(key,3,Catalog());
        using var newer=new HttpClient(new Local(withdrawal));
        try { await feed.ConfirmAsync(plan,newer,default); throw new Exception("Withdrawn plan authorized"); }
        catch(InvalidDataException) { }
        var empty=await feed.RefreshAsync(newer,default);
        Check(empty.Entries.Count==0 && feed.ReadCurrent().Entries.Count==0,"Withdrawal not applied");
        try { recheck(); throw new Exception("Stale gate after withdrawal"); }
        catch(InvalidDataException) { }
        now=now.AddDays(1);
        try { feed.ReadCurrent(); throw new Exception("Expired cache"); } catch(InvalidDataException) { }
        Console.WriteLine("PASS D6 rollback, wrong key, malformed EXE, offline advisory, cancellation, live withdrawal, expiry");
    }
}
