using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class IntelConnectivityTests
{
    private const string Radio = @"USB\VID_8087&PID_0032";
    private const string Wired = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086";
    private const string BtKind = "exe-intel-bluetooth-v1";
    private const string LanKind = "zip-intel-ethernet-v1";
    internal static OfficialDriverCatalogEntry Bluetooth() => new()
    {
        Id="d8.radio", PackageType=BtKind, Vendor="Intel", DeviceName="Intel(R) Wireless Bluetooth(R)",
        DownloadUrl="https://downloadmirror.intel.com/932829/BT-24.90.0-64UWD-Win10-Win11.exe",
        ReleasePageUrl="https://www.intel.com/content/www/us/en/download/18649/intel-wireless-bluetooth-drivers-for-windows-10-and-windows-11.html",
        HardwareIds=[Radio+"&REV_0001"], Architectures=["x64"], MinimumWindowsBuild=19045, Version="24.90.0.3",
        SignerSubjects=["CN=Intel Corporation, O=Intel Corporation, S=California, C=US, OID.2.5.4.15=Private Organization, OID.1.3.6.1.4.1.311.60.2.1.2=California, OID.1.3.6.1.4.1.311.60.2.1.3=US, SERIALNUMBER=1636032"],
        Sha256="020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8", ActiveInfSha256="B9E7846DF5E916D82777D3CD4441004162EAA3F91A1B29208FF57EB9017CFFF4"
    };
    private static OfficialDriverCatalogEntry Ethernet() => new()
    {
        Id="d8.wired", PackageType=LanKind, Vendor="Intel", DeviceName="Intel(R) Ethernet Controller I226-V",
        DownloadUrl="https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip",
        ReleasePageUrl="https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html",
        HardwareIds=[Wired], Architectures=["x64"], MinimumWindowsBuild=22000, Version="2.1.5.12",
        SignerSubjects=["CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"],
        Sha256="A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB", ActiveInfSha256="BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C"
    };
    private static DriverInventoryItem Device(string id) => new()
    {
        DeviceId=id+(id.Contains("DEV_15F3")?"&REV_03":"")+@"\D8",
        HardwareIds=id.StartsWith("USB") ? [id,id+"&REV_0001"] : id.Contains("DEV_15F3") ? [id,id+"&REV_03"] : [id],
        DeviceClass=id.StartsWith("USB") ? "Bluetooth" : "Net",
        DeviceName="QA", InstalledVersion="1.0.0.1", DeviceErrorCode=0, IsSigned=true, InfName="oem1.inf"
    };
    private static OfficialDriverCatalog Catalog(params OfficialDriverCatalogEntry[] entries) =>
        new() { SchemaVersion=1, CatalogVersion="2.0.0", Entries=[..entries] };
    private static IReadOnlyList<UpdateItem> Offers(OfficialDriverCatalog catalog, params DriverInventoryItem[] inventory) =>
        OfficialDriverCatalogService.Evaluate(catalog, inventory, 26100, Architecture.X64, default).Updates;
    private static void Check(bool state,string message) { if (!state) throw new Exception(message); }

    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(),"Isolated data required");
        var catalog=Catalog(Bluetooth(),Ethernet());
        var offers=Offers(catalog,Device(Radio),Device(Wired));
        Check(offers.Count==2,"Expected two direct Intel offers (Bluetooth and Ethernet), got "+offers.Count);
        foreach (var offer in offers)
        {
            Check(offer.CanInstall && !offer.IsSelected && offer.IsOptional && offer.IsVendorDriver &&
                  !HeadlessScanService.Map(offer).CanInstall,"Local single selection only");
            var plan=ElevatedUpdateRunner.ToPlanItem(offer);
            Check(OfficialDriverCatalogService.IsAuthorized(catalog,plan,26100,Architecture.X64),"Plan authorization");
            OfficialDriverPackageService.ValidateInstalledDevice(plan,[Device(Radio),Device(Wired)]);
        }
        Console.WriteLine("PASS D8 explicit Intel Bluetooth and Ethernet offers, plans, own class and LAN exclusion");
        Negative(catalog);
        Archive();
        SignedAsync(catalog).GetAwaiter().GetResult();
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return; }
        throw new Exception("Unsafe operation accepted");
    }

    private static void Negative(OfficialDriverCatalog catalog)
    {
        var otherRadio=Radio.Replace("0032","0033");
        var otherWired=Wired.Replace("125C","15F3");
        var bt=Bluetooth(); bt.HardwareIds=[otherRadio+"&REV_0001"]; bt.ActiveInfSha256="D4B9CFA92AB3967EC7985F0FFD329CA338F9DFD78CC2416ECFF764342027462A";
        var eth=Ethernet(); eth.HardwareIds=[otherWired]; eth.DeviceName="Intel(R) Ethernet Controller I225-V";
        Check(Offers(Catalog(bt,eth),Device(otherRadio),Device(otherWired)).Count==2,"Second radio and I225-V");
        foreach (var e in catalog.Entries)
        {
            bool radio=e.PackageType==BtKind;
            string id=radio ? Radio : e.HardwareIds.Single();
            var plan=ElevatedUpdateRunner.ToPlanItem(Offers(catalog,Device(id)).Single());
            foreach (var language in new[]{"it","en"})
            {
                LocalizationService.Initialize(language);
                var row=UpdateCenter.InstallationSummaryRow.From(new RunnerPlanItem(plan),null);
                Check(row.Warning.Contains(radio ? (language=="it" ? "tastiera" : "keyboards") :
                    (language=="it" ? "rete" : "network")) && row.Warning.Contains("EXE")==radio,"Localized risk");
                Check(radio ? row.Warning.Contains("WPP") && row.Warning.Contains(language=="it" ? "telemetria" : "telemetry")
                    : row.Warning.Contains("e2fnmsg.dll") && row.Warning.Contains("pci.inf"), "Missing package-specific consent");
            }
            Check(OfficialDriverCatalogService.Evaluate(Catalog(e),[Device(id)],e.MinimumWindowsBuild-1,Architecture.X64,default).Updates.Count==0 &&
                OfficialDriverCatalogService.Evaluate(Catalog(e),[Device(id)],26100,Architecture.Arm64,default).Updates.Count==0,"Build or architecture");
            foreach (var mutate in new Action<OfficialDriverCatalogEntry>[] {
                x=>x.DownloadUrl+="?other", x=>x.ReleasePageUrl+="other",x=>x.SignerSubjects=["CN=Other, O=Other, C=US"],
                x=>x.ActiveInfSha256=null,x=>x.ActiveInfSha256=x.Sha256,x=>x.Architectures.Add("arm64"),
                x=>x.PackageType=radio ? "exe-net-v1" : "zip-inf",x=>x.DeviceName="changed",x=>x.MinimumWindowsBuild=17763,
                x=>x.Vendor="Realtek",x=>x.Notes="BIOS",x=>x.CompatibleIds=[id] })
            {
                var changed=radio ? Bluetooth() : Ethernet();
                mutate(changed);
                Check(!OfficialDriverCatalogService.ValidFeedEntry(changed),"Invalid signed entry accepted");
            }
            foreach (var change in new Action<DriverInventoryItem>[] {
                x=>x.DeviceClass=radio?"Net":"Bluetooth",x=>x.InfName="",x=>x.Quantity=2,x=>x.DeviceErrorCode=14,
                x=>x.IsSigned=false,x=>x.DeviceId=@"BTH\MS_BTHBRB\0", x=>x.InstalledVersion=e.Version,
                x=>{x.HardwareIds=[];x.CompatibleIds=[id];},x=>x.CompatibleIds=[id+"&MI_00"] })
            {
                var changed=Device(id); change(changed);
                Check(Offers(catalog,changed).Count==0,"Invalid device");
                Reject(()=>OfficialDriverPackageService.ValidateInstalledDevice(plan,[changed]));
            }
            var unbound=Device(radio ? otherRadio : otherWired); unbound.DeviceClass=""; unbound.IsSigned=false;
            Check(!Offers(catalog,Device(id),unbound).Any(),"Second matching function");
            Reject(()=>OfficialDriverPackageService.ValidateInstalledDevice(plan,[Device(id),unbound]));
            var driver=Device(id);
            driver.InstalledVersion=e.Version;
            bool Verified(string? digest) => OfficialDriverPackageService.EvaluateInstalledDrivers(plan,false,[driver],
                digest,_=>digest).Verified;
            Check(Verified(e.ActiveInfSha256) && !Verified(new string('F',64)) && !Verified(null),"Active INF binding");
            driver.DeviceClass=radio?"Net":"Bluetooth";
            Check(!Verified(e.ActiveInfSha256),"False success on wrong class");
            var pending=new ItemRunResult
            {
                Id=plan.Id, Name=plan.Name, Kind=plan.Kind, Outcome=UpdateOutcomes.Completed,
                Phase=radio?"official-exe-verification":"official-inf-verification", ExecutionState=ItemExecutionState.Terminal,
                InstallerSucceeded=true, Success=true, TerminalDisposition=ItemTerminalDisposition.PendingRestart,
                VerificationStatus=UpdateVerificationStatuses.PendingRestart, RestartRequired=true, ResultCode=3010, ReportedTarget=plan
            };
            Check(DeferredDriverVerification.Capture(pending)!=null,"Pending evidence lost");
            pending.Phase=radio?"official-inf-verification":"official-exe-verification";
            Check(DeferredDriverVerification.Capture(pending)==null,"Mixed phase");
            plan.Id=plan.Id[..^1]+(plan.Id[^1]=='A'?'B':'A');
            Check(!OfficialDriverCatalogService.IsAuthorized(catalog,plan,26100,Architecture.X64),"Changed offer ID");
        }
        var relabeled=Bluetooth();
        relabeled.PackageType="exe-net-v1";
        relabeled.HardwareIds=[Wired];
        relabeled.DeviceName="Network";
        relabeled.DownloadUrl+="?alias=1";
        relabeled.ReleasePageUrl="https://www.intel.com/";
        Check(!OfficialDriverCatalogService.ValidFeedEntry(relabeled),"Bluetooth relabeled as network EXE");
        var archived=Ethernet();
        archived.PackageType="zip-inf";
        archived.ActiveInfSha256=null;
        archived.DownloadUrl+="?alias=1";
        archived.ReleasePageUrl="https://www.intel.com/";
        Check(!OfficialDriverCatalogService.ValidFeedEntry(archived),"Ethernet relabeled as generic ZIP");
        foreach(var cls in new[]{"Bluetooth","Net","USB","USBDevice","USB-ID",""})
        {
            var drivers=new[]{Device(Radio),Device(Wired)};
            var offers=Offers(catalog,drivers);
            var microsoft=new UpdateItem {Id="wua",Name="QA",Kind=UpdateKind.Driver,WindowsDriverClass=cls=="USB-ID"?"USB":cls,
                WindowsDriverHardwareId=cls=="USB-ID"?Radio+"&REV_0030":""};
            OfficialDriverPolicy.ResolveSources(offers,[microsoft],drivers,true);
            Check(offers.Single(x=>x.DriverPackageType==BtKind).CanInstall==(cls=="Net") &&
                offers.Single(x=>x.DriverPackageType==LanKind).CanInstall==(cls=="Bluetooth"||cls.StartsWith("USB")),"WUA ambiguity "+cls);
        }
        Console.WriteLine("PASS D8 exact identities, class, build, WUA, second device, IT/EN risks, active INF and restart receipt");
    }

    private static void Archive()
    {
        var plan=ElevatedUpdateRunner.ToPlanItem(Offers(Catalog(Ethernet()),Device(Wired)).Single());
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            void Add(string name,string text)
            {
                using var output=zip.CreateEntry(name).Open();
                output.Write(Encoding.ASCII.GetBytes(text));
            }
            Add("pro/Winx64/W11/e2fn.inf",IntelEthernetInfTests.Fixture);
            Add("pro/Winx64/W11/e2fn.sys","test.sys"); Add("pro/Winx64/W11/e2fn.cat","test.cat");
            Add("elsewhere/e2fother.inf","different"); Add("setup.exe","never"); Add("tools/firmware.bin","never");
        }
        using var incomplete=new ZipArchive(buffer,ZipArchiveMode.Read,true);
        Reject(()=>IntelEthernetProfile.Members(incomplete,plan,default));
        Console.WriteLine("PASS D8 incomplete synthetic Ethernet ZIP rejected. Native membership is tested separately.");
    }

    private sealed class Local(byte[] data,string expected) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Check(req.RequestUri!.AbsoluteUri==expected && req.Method==HttpMethod.Get,"Unexpected endpoint");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {RequestMessage=req,Content=new ByteArrayContent(data)});
        }
    }

    internal static async Task ProvisionedAsync(string fixture)
    {
        Check(AppPaths.DataDirectory!=AppPaths.ResolveDefaultRoot() && Path.IsPathFullyQualified(fixture) &&
            fixture[1]==':' && new FileInfo(fixture).Length<=1048576,"Fixture path");
        var feed=DriverCatalogFeed.Production ?? throw new Exception("Test key not provisioned");
        using var client=new HttpClient(new Local(File.ReadAllBytes(fixture),
            "https://raw.githubusercontent.com/Illidan0S/UpdateCenter/driver-catalog/v1/catalog.signed.json"));
        var catalog=await feed.RefreshAsync(client,default);
        var offers=Offers(catalog,Device(Radio),Device(Wired),Device(@"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086"));
        Check(offers.Count==3,"Missing signed D8 offers");
        var trial = new DriverExperiment();
        trial.SetEnabled(true);
        trial.Filter(offers);
        Check(offers.All(x => !x.IsSelected && x.CanInstall == (x.DriverPackageType != BtKind)),
            "Experimental signed profiles and Bluetooth exclusion");
        foreach (var offer in offers)
        {
            var plan=ElevatedUpdateRunner.ToPlanItem(offer);
            var batch=new UpdatePlan {Items=[plan]};
            var path=Path.Combine(AppPaths.DataDirectory,plan.DriverPackageType+".json");
            JsonStorage.WriteAtomic(path,batch);
            var snapshot=RunnerPlanSnapshot.Read(path,true);
            var frozen=snapshot.Items.Single();
            var target=frozen.ToPlanItem();
            if (plan.DriverPackageType != BtKind)
            {
                offer.IsSelected = true;
                Check(trial.Allows([offer], true), "Direct selection blocked");
                DriverExperiment.RequirePlan([target], true);
                var grant = new DriverSessionGrant(frozen);
                Check(grant.Take(target) && !grant.Take(target), "Bound consent replay");
                foreach (var language in new[] { "it", "en" })
                {
                    LocalizationService.Initialize(language);
                    var row = UpdateCenter.InstallationSummaryRow.From(frozen, new UpdateCenter.InstallationSummaryHint(offer));
                    Check(row.Warning.Contains("backup", StringComparison.OrdinalIgnoreCase), "Missing backup warning");
                }
            }
            foreach (var lang in new[]{"it","en"})
            {
                LocalizationService.Initialize(lang);
                var consent=RunnerConsentPresentation.Describe(snapshot);
                Check(consent.Contains(plan.ExpectedSha256) && consent.Contains(plan.CompatibleHardwareIds.Single()) &&
                    consent.Contains(plan.OfficialDownloadUrl) && consent.Contains(plan.ExpectedSignerSubjects.Single()),"Consent evidence");
                if (plan.DriverPackageType==BtKind)
                    Check(consent.Contains(IntelConnectivity.DisconnectWarning) && consent.Contains("WPP") && consent.Contains("EXE") &&
                        consent.Contains(plan.DriverDeviceId) && consent.Contains(OfficialExeProfile.InfDigest(plan)!),"BT consent");
                if (plan.DriverPackageType==LanKind)
                    Check(consent.Contains("e2fnmsg.dll") && consent.Contains(plan.DriverDeviceId) && consent.Contains(IntelEthernetProfile.ActiveInfHash(plan)!),"Ethernet consent");
            }
            (await feed.ConfirmAsync(target,client,default))();
            Reject(()=>RunnerPlanSnapshot.Create(batch,false));
            plan.OfficialDownloadUrl+="?tamper";
            Reject(()=>RunnerPlanSnapshot.Create(batch,true));
            Console.WriteLine("PASS D8 signed local plan, IT/EN consent, admin requirement, catalog recheck and tamper gate "+target.DriverPackageType);
        }
    }

    private static async Task SignedAsync(OfficialDriverCatalog catalog)
    {
        var now=DateTimeOffset.UtcNow;
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var feed=new DriverCatalogFeed(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),()=>now);
        var payload=JsonSerializer.SerializeToUtf8Bytes(new {purpose="UpdateCenter.DriverCatalog.v1",sequence=1,
            issuedUtc=now.AddMinutes(-1),expiresUtc=now.AddHours(1),catalog},
            new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull});
        var signature=key.SignData(payload,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        using var client=new HttpClient(new Local(JsonSerializer.SerializeToUtf8Bytes(new{payload,signature}),
            "https://raw.githubusercontent.com/Illidan0S/UpdateCenter/driver-catalog/v1/catalog.signed.json"));
        var active=await feed.RefreshAsync(client,default);
        var area=Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner=(SecurityIdentifier)area.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        foreach(var offer in Offers(active,Device(Radio),Device(Wired)))
        {
            var plan=ElevatedUpdateRunner.ToPlanItem(offer);
            (await feed.ConfirmAsync(plan,client,default))();
            byte[] wrong=Encoding.ASCII.GetBytes("wrong package bytes");
            using var invalid=new HttpClient(new Local(wrong,plan.OfficialDownloadUrl));
            // The authorized plan remains unchanged even when the transport serves other bytes.
            if (plan.DriverPackageType==BtKind)
            {
                using var exe=OfficialExeStage.CreateIn(area,owner);
                Reject(()=>exe.Prepare(plan,invalid,null,default,_=>throw new Exception("Passed SHA-512")));
            }
            else
            {
                using var zip=DriverArchive.CreateIn(area,owner);
                Reject(()=>zip.Prepare(plan,invalid,null,default));
            }
        }
        Console.WriteLine("PASS D8 ephemeral signed catalog, reload, dispatch check and modified package vetoes");
    }
}
