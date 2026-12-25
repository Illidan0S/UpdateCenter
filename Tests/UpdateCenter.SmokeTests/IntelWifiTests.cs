using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using UpdateCenter.Models;
using UpdateCenter.Services;

// An explicit, local D3 fixture. Never fetch a driver or invoke an installer.
internal static class IntelWifiTests
{
    const string Hardware = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
    const string Killer = @"PCI\VEN_8086&DEV_2725&SUBSYS_16731A56";
    const string Package = "zip-intel-wifi-24.90.0";
    const string Digest = "59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125";
    const string Signer = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    const string Version = "24.90.0.3";
    const string Page = "https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html";
    const string Url = "https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip";

    static OfficialDriverCatalogEntry Entry() => new()
    {
        Id = "fixture.intel.ax210", Vendor = "Intel", DeviceName = "Intel(R) Wi-Fi 6E AX210 160MHz", Version = Version,
        HardwareIds = [Hardware], Architectures = ["x64"], MinimumWindowsBuild = 17763,
        DownloadUrl = Url, ReleasePageUrl = Page, Sha256 = Digest, PackageType = Package, SignerSubjects = [Signer]
    };

    static DriverInventoryItem Adapter(string id = Hardware) => new()
    {
        DeviceName = "Intel(R) Wi-Fi 6E AX210 160MHz", DeviceClass = "NET",
        DeviceId = id + @"\INSTANCE", InstalledVersion = "24.80.0.2",
        HardwareIds = [id + "&REV_1A", id], CompatibleIds = [@"PCI\VEN_8086&DEV_2725"],
        InfName = "oem8.inf", IsSigned = true, DeviceErrorCode = 0
    };

    static PlanItem Plan() => new()
    {
        Id = Entry().Id, Kind = "Driver", Name = Entry().DeviceName, Vendor = "Intel", Source = IntelWifiRelease.Source,
        DriverDeviceId = Adapter().DeviceId, CompatibleHardwareIds = [Hardware],
        InstalledVersion = Adapter().InstalledVersion, AvailableVersion = Version,
        DriverPackageType = Package, DriverInstallMode = DriverInstallModes.OfficialInfPackage,
        ExpectedSha256 = Digest, ExpectedSignerSubjects = [Signer], OfficialReleasePageUrl = Page, OfficialDownloadUrl = Url
    };

    static IReadOnlyList<UpdateItem> Offers(OfficialDriverCatalogEntry entry, params DriverInventoryItem[] inventory) =>
        OfficialDriverCatalogService.Evaluate(new() { SchemaVersion = 1, CatalogVersion = "test", Entries = [entry] },
            inventory, 22631, Architecture.X64, default).Updates;

    static void Check(bool condition, string why)
    {
        if (!condition) throw new Exception(why);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        catch (InvalidDataException) { return; }
        throw new Exception("Unexpected acceptance");
    }

    internal static void Run(string archivePath)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        Check(Path.IsPathFullyQualified(archivePath) && archivePath.Length > 3 && archivePath[1] == ':' &&
            !File.GetAttributes(archivePath).HasFlag(FileAttributes.ReparsePoint), "Expected local fixture");
        using var input = File.OpenRead(archivePath);
        Check(input.Length == 64545271, "Unexpected Intel ZIP length");
        var blob = new byte[input.Length]; input.ReadExactly(blob);
        Check(Convert.ToHexString(SHA256.HashData(blob)) == Digest &&
            Convert.ToHexString(SHA512.HashData(blob)).Equals("692f884d56e77c7275d42085c93af41b62d426f2044e20612f1de762d969b7eb598cb20251306ec2018e0496b4ff59b4e0834302fa4158f8998d060f575b0dd0", StringComparison.OrdinalIgnoreCase), "Wrong D3 ZIP");
        var area = Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner = (SecurityIdentifier)area.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        var failures = new List<string>();
        void Test(string name, Action action)
        {
            try { action(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { Console.WriteLine("FAIL " + name + " " + ex.Message); failures.Add(name); }
        }
        Test("D4 reviewed profile only, local consent still required", () =>
        {
            var offer = Offers(Entry(), Adapter()).Single();
            Check(offer.CanInstall && !offer.IsSelected && offer.IsOptional && offer.IsVendorDriver &&
                !HeadlessScanService.Map(offer).CanInstall, "Consent or LAN regression");
            var item = ElevatedUpdateRunner.ToPlanItem(offer);
            Check(item.DriverPackageType == Package && item.DriverDeviceId == Adapter().DeviceId, "Lost identity");
            Reject(() => OfficialDriverPackageService.ValidatePlan(item)); // production catalog is empty
        });
        Test("D4 approval binds the reviewed source and component notice", () =>
        {
            var offer = Offers(Entry(), Adapter()).Single();
            var plan = ElevatedUpdateRunner.ToPlanItem(offer);
            var catalog = new OfficialDriverCatalog { SchemaVersion=1, CatalogVersion="test", Entries=[Entry()] };
            bool Allowed() => OfficialDriverCatalogService.IsAuthorized(catalog, plan, 22631, Architecture.X64);
            Check(Allowed(), "Exact test plan rejected");
            var snapshot = new RunnerPlanItem(plan);
            plan.Source = "Windows Update";
            Check(!Allowed(), "Changed source trusted");
            plan = snapshot.ToPlanItem();
            plan.DriverPackageType = "zip-inf";
            Check(!Allowed(), "Downgraded profile trusted");
            var prior = LocalizationService.CurrentLanguage;
            try
            {
                foreach (var language in new[] { "it", "en" })
                {
                    LocalizationService.Initialize(language);
                    var summary = UpdateCenter.InstallationSummaryRow.From(snapshot, new UpdateCenter.InstallationSummaryHint(offer));
                    Check(summary.SourceLabel.Contains("Intel") && summary.SourceLabel.Contains("24.90.0") &&
                        summary.Warning.Contains("00208086") && summary.Warning.Contains("DLL") && summary.Warning.Contains("DAT") && summary.Warning.Contains("AutoLogger")
                        && summary.Warning.Contains(language == "it" ? "disconnettersi" : "disconnect"), "Incomplete summary");
                }
            }
            finally { LocalizationService.Initialize(prior); }
        });
        Test("D4 compatible second device prevents dispatch", () =>
        {
            var other = new DriverInventoryItem { DeviceId = "UNBOUND", CompatibleIds = [Killer] };
            Reject(() => OfficialDriverPackageService.ValidateInstalledDevice(Plan(), [Adapter(),other]));
            Check(Offers(Entry(), Adapter(), other).Count == 0, "Unbound device ignored");
        });
        Test("D4 Killer or contradictory AX210 identity veto", () =>
        {
            var plan = Plan(); plan.CompatibleHardwareIds = [Killer]; plan.DriverDeviceId = Adapter(Killer).DeviceId;
            Reject(() => OfficialDriverPackageService.ValidateInstalledDevice(plan, [Adapter(Killer)]));
            var contradictory = Adapter(); contradictory.HardwareIds.Add(Killer);
            Reject(() => OfficialDriverPackageService.ValidateInstalledDevice(Plan(), [contradictory]));
        });
        Test("D4 profile cannot use unreviewed digest or generic ZIP identity", () =>
        {
            var generic = Entry(); generic.PackageType = "zip-inf";
            Check(!Offers(generic, Adapter()).Any(), "Downgrade to generic ZIP");
            var wrong = Entry(); wrong.Sha256 = new string('A',64);
            Check(!Offers(wrong, Adapter()).Any(), "Wrong package hash");
        });
        Test("D4 rejects mixed PCI identities beyond the 15 families", () =>
        {
            foreach (var conflicting in new[] { @"PCI\VEN_8086&DEV_2723&SUBSYS_00208086",
                @"PCI\VEN_10EC&DEV_8125&SUBSYS_00208086", Hardware + "&REV_X", Hardware + "&REV_1A&SUBSYS_12345678" })
            {
                var device = Adapter();
                device.HardwareIds.Add(conflicting);
                Check(!Offers(Entry(), device).Any(), "Conflicting ID accepted " + conflicting);
                Reject(() => OfficialDriverPackageService.ValidateInstalledDevice(Plan(), [device]));
            }
        });
        Test("D4 no partial signer or misleading driver title in a catalog", () =>
        {
            var partial = Entry(); partial.SignerSubjects = ["CN=Microsoft"];
            Check(Offers(partial, Adapter()).Count == 0, "Partial signing identity");
            var wrongName = Entry(); wrongName.DeviceName = "Intel AX200";
            Check(Offers(wrongName, Adapter()).Count == 0, "Misleading title");
        });
        Test("D4 blocks unsuitable builds, architecture, digest, redirect and vendor", () =>
        {
            foreach (var change in new Action<OfficialDriverCatalogEntry>[] {
                x => x.Vendor="AMD", x => x.Version="24.90.0.4", x => x.Architectures=["arm64"],
                x => x.HardwareIds=[Killer], x => x.DownloadUrl=Url+"?extra", x => x.ReleasePageUrl=Url,
                x => x.MinimumWindowsBuild=26100, x => x.SignerSubjects=[Signer, "CN=Extra"],
                x => x.HardwareIds=[Hardware,Killer], x => x.CompatibleIds=[Hardware] })
            {
                var invalid = Entry(); change(invalid);
                Check(Offers(invalid, Adapter()).Count==0, "Ineligible offer");
            }
            var other = Adapter(@"PCI\VEN_8086&DEV_272B&SUBSYS_00F08086");
            Check(!Offers(Entry(), Adapter(), other).Any(), "Another model in this INF");
            var current = Adapter(); current.InstalledVersion=Version;
            Check(!Offers(Entry(), current).Any(), "Reinstall");
            var distinct = Adapter(@"PCI\VEN_10EC&DEV_8125&SUBSYS_12345678");
            distinct.CompatibleIds = [];
            Check(Offers(Entry(), Adapter(), distinct).Count==1, "Unrelated adapter blocked");
            using var stage = DriverArchive.CreateIn(area, owner);
            using var client = new HttpClient(new LocalOnly(blob, redirect: true));
            Reject(() => stage.Prepare(Plan(), client, null, default));
        });
        Test("D4 altered bytes rejected before extraction", () =>
        {
            using var stage = DriverArchive.CreateIn(area,owner);
            var modified = (byte[])blob.Clone();
            modified[modified.Length / 2] ^= 1;
            using var client = new HttpClient(new LocalOnly(modified));
            var extracted = false;
            Reject(() => stage.Prepare(Plan(), client, (percent,_) => extracted |= percent >= 62, default));
            Check(!extracted && !Directory.EnumerateFileSystemEntries(stage.Root).Any(), "Wrote an altered ZIP");
        });
        Test("D4 second CAT refusal and cancellation release all pins", () =>
        {
            using var stage = DriverArchive.CreateIn(area, owner);
            using var client = new HttpClient(new LocalOnly(blob));
            stage.Prepare(Plan(),client,null,default);
            var count = 0;
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, Plan(), new Version(10,0,22631),
                Architecture.X64, (catalog, member) =>
                {
                    if (Path.GetFileName(member.Name).Equals("NETwtw14.sys", StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                        if (Path.GetFileName(catalog) == "netwtw08.cat") return null;
                    }
                    return Signer;
                }).Dispose());
            Check(count==2,"Skipped second catalog on shared SYS");
            using var stop = new CancellationTokenSource();
            var checks = 0;
            try
            {
                using var unused = DriverInfPackage.OpenVerified(stage.Root, Plan(), new Version(10,0,22631),
                    Architecture.X64, (_,_) => { checks++; stop.Cancel(); return Signer; }, token: stop.Token);
                throw new Exception("Verification ignored cancellation");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check(checks==1,"Kept verifying after cancellation");
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, Plan(), new Version(10,0,22631),
                Architecture.X64, (_,_) => Signer+" suffix").Dispose());
        });
        Test("D4 real Intel D3 ZIP and native offline catalog membership", () =>
        {
            using var stage = DriverArchive.CreateIn(area, owner);
            using var client = new HttpClient(new LocalOnly(blob));
            stage.Prepare(Plan(), client, null, default);
            var pairs = new HashSet<(string, string)>();
            using var package = DriverInfPackage.OpenVerified(stage.Root, Plan(), new Version(10,0,22631),
                Architecture.X64, (catalog, member) =>
                {
                    pairs.Add((Path.GetFileName(catalog).ToLowerInvariant(),Path.GetFileName(member.Name).ToLowerInvariant()));
                    return DriverInfTrust.VerifiedSubject(catalog, member);
                });
            Check(pairs.Count == 29 && pairs.Count(p=>p.Item1=="netwtw6e.cat")==16 &&
                new[]{"netwtw6e.inf","netwtw14.sys","netwfw14.dat","intelihvrouter14.dll"}.All(x=>pairs.Contains(("netwtw6e.cat",x))),
                "Not all sources signed");
            Check(Path.GetFileName(package.InfPath).Equals("netwtw6e.inf",StringComparison.OrdinalIgnoreCase),
                "Wrong INF selected");
            Console.WriteLine("PASS 29 verified links, two CATs, selected Netwtw6e.INF");
            Check(package.AffectedModels is { Count: 237 }, "Not all installable model IDs retained");
            var plan = Plan();
            OfficialDriverPackageService.ValidateInstalledDevice(plan,[Adapter()],package.AffectedModels);
            var other = new DriverInventoryItem { DeviceId = "other", HardwareIds=[Killer] };
            Reject(() => OfficialDriverPackageService.ValidateInstalledDevice(plan,[Adapter(),other],package.AffectedModels));
            var invoked = 0;
            var gate = false;
            OfficialDriverPackageService.Dispatch(package.InfPath, default, () => gate = true, (file,args,token,timeout) =>
            {
                Check(gate && file == Path.Combine(Environment.SystemDirectory, "pnputil.exe") &&
                    args.SequenceEqual(["/add-driver",package.InfPath,"/install"]), "Not exactly one authorized INF");
                invoked++;
                return Task.FromResult(new ProcessResult(0,"",""));
            });
            Check(invoked==1, "Simulated dispatch count");
            var active = Adapter(); active.InstalledVersion = Version;
            bool Verified(string hash, params DriverInventoryItem[] inventory) =>
                OfficialDriverPackageService.EvaluateInstalledDrivers(plan,false,inventory,hash,_=>hash).Verified;
            Check(Verified(package.InfSha256,active) && !Verified(package.InfSha256,active,other)
                && !Verified(new string('F',64),active), "Wrong package or ambiguous final state");
            Console.WriteLine("PASS simulated single dispatch and active INF verification, real installations=0");
        });
        Test("D8 AX211 native CAT verification and exact instance binding across four routes", () =>
        {
            foreach (var dev in new[]{"51F0","7E40","4D40","E340"})
            {
                var id=@"PCI\VEN_8086&DEV_"+dev+"&SUBSYS_00908086";
                var entry=Entry();
                entry.Id="fixture.intel.ax211."+dev;
                entry.DeviceName="Intel(R) Wi-Fi 6E AX211 160MHz";
                entry.HardwareIds=[id];
                var device=Adapter(id);
                device.DeviceName=entry.DeviceName;
                device.CompatibleIds=[id[..21]];
                var plan=ElevatedUpdateRunner.ToPlanItem(Offers(entry,device).Single());
                var catalog=new OfficialDriverCatalog {SchemaVersion=1,CatalogVersion="test",Entries=[entry]};
                bool Authorized() => OfficialDriverCatalogService.IsAuthorized(catalog,plan,22631,Architecture.X64);
                Check(Authorized(),"AX211 plan missing");
                using var stage=DriverArchive.CreateIn(area,owner);
                using var client=new HttpClient(new LocalOnly(blob));
                stage.Prepare(plan,client,null,default);
                using var pack=DriverInfPackage.OpenVerified(stage.Root,plan,new Version(10,0,22631),
                    Architecture.X64,DriverInfTrust.VerifiedSubject);
                Check(pack.InfSha256==IntelWifiProfile.ActiveInfHash && pack.AffectedModels?.Contains(id)==true,"AX211 INF");
                OfficialDriverPackageService.ValidateInstalledDevice(plan,[device],pack.AffectedModels);
                plan.DriverDeviceId=Adapter().DeviceId;
                Check(!Authorized(),"AX211 plan accepted an AX210 instance");
            }
        });
        Test("D4 Intel INF semantics", () => IntelWifiInfTests.Run(archivePath));
        Test("D4 scratch cleanup", () => Check(!area.EnumerateDirectories("UpdateCenter-driver-*").Any(), "Temporary files retained"));
        if (failures.Count!=0) throw new Exception(string.Join(", ",failures));
    }

    sealed class LocalOnly(byte[] data, bool redirect=false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Check(req.RequestUri!.AbsoluteUri == Url, "Unexpected URL");
            if (redirect)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = req };
                response.Headers.Location = new Uri("https://downloadmirror.intel.com/other.zip");
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = req, Content = new ByteArrayContent(data) });
        }
    }
}
