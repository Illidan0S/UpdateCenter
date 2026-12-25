using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using UpdateCenter.Models;
using UpdateCenter.Services;

// Explicit Intel 31.3 input. Never launch, load or install any of its programs.
internal static class IntelWiredRealTests
{
    private const string Digest = "A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB";
    private const string Inf = "BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C";
    private const string Signer = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const string Wired225 = @"PCI\VEN_8086&DEV_15F3&SUBSYS_00008086";
    private const string Wired226 = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086";

    private static void Check(bool state, string error)
    {
        if (!state) throw new Exception(error);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return; }
        throw new Exception("Unsafe Ethernet package accepted");
    }

    private static OfficialDriverCatalogEntry Entry(string id) => new()
    {
        Id = "fixture.intel." + id[17..21], Vendor = "Intel",
        DeviceName = id == Wired225 ? "Intel(R) Ethernet Controller I225-V" : "Intel(R) Ethernet Controller I226-V",
        Version = "2.1.5.12", HardwareIds = [id], Architectures = ["x64"], MinimumWindowsBuild = 22000,
        DownloadUrl = IntelEthernetProfile.Download, ReleasePageUrl = IntelEthernetProfile.Page,
        Sha256 = Digest, ActiveInfSha256 = Inf, PackageType = IntelConnectivity.Ethernet, SignerSubjects = [Signer]
    };

    private static DriverInventoryItem Adapter(string id, string rev) => new()
    {
        DeviceName = "QA", DeviceClass = "NET", DeviceId = id + "&REV_" + rev + @"\INSTANCE",
        InstalledVersion = "2.1.5.7", HardwareIds = [id + "&REV_" + rev, id], CompatibleIds = [id[..21] + "&REV_" + rev,id[..21]],
        InfName = "oem8.inf", IsSigned = true, DeviceErrorCode = 0
    };

    private static IReadOnlyList<UpdateItem> Offers(string id, params DriverInventoryItem[] inventory) =>
        OfficialDriverCatalogService.Evaluate(new() { SchemaVersion = 1, CatalogVersion = "test", Entries = [Entry(id)] },
            inventory, 26100, Architecture.X64, default).Updates;

    internal static void Run(string archivePath)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        Check(Path.IsPathFullyQualified(archivePath) && archivePath.Length > 3 && archivePath[1] == ':' &&
            !File.GetAttributes(archivePath).HasFlag(FileAttributes.ReparsePoint), "Expected local fixture");
        using var input = File.OpenRead(archivePath);
        Check(input.Length == 40693420, "Unexpected Intel ZIP size");
        var blob = new byte[input.Length];
        input.ReadExactly(blob);
        Check(Convert.ToHexString(SHA256.HashData(blob)) == Digest &&
            Convert.ToHexString(SHA512.HashData(blob)) == IntelEthernetProfile.Sha512, "Wrong Ethernet ZIP");
        Console.WriteLine("PASS Ethernet 31.3 ZIP length and independent SHA-256 / SHA-512");
        var area = Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner = (SecurityIdentifier)area.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        foreach (var (id,rev) in new[] { (Wired226,"04"), (Wired225,"01"), (Wired225,"02"), (Wired225,"03") })
        {
            var device = Adapter(id,rev);
            var offer = Offers(id,device).Single();
            Check(offer.CanInstall && !offer.IsSelected && !HeadlessScanService.Map(offer).CanInstall,"Selection or LAN");
            var plan = ElevatedUpdateRunner.ToPlanItem(offer);
            using var stage = DriverArchive.CreateIn(area,owner);
            using var client = new HttpClient(new LocalOnly(blob));
            stage.Prepare(plan,client,null,default);
            var names = Directory.GetFiles(stage.Root).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            Check(names.SetEquals(["e2fn.inf","e2fn.sys","e2fnmsg.dll","e2fn.cat"]), "Incomplete Intel 31.3 payload: missing mandatory e2fnmsg.dll");
            var checkedFiles = new HashSet<string>();
            using var package = DriverInfPackage.OpenVerified(stage.Root,plan,new Version(10,0,26100),Architecture.X64,
                (catalog,member) =>
                {
                    Check(Path.GetFileName(catalog) == "e2fn.cat", "Wrong CAT");
                    checkedFiles.Add(Path.GetFileName(member.Name));
                    return DriverInfTrust.VerifiedSubject(catalog,member);
                });
            Check(checkedFiles.SetEquals(["e2fn.inf","e2fn.sys","e2fnmsg.dll"]) && package.InfSha256 == Inf &&
                package.AffectedModels is { Count:22 } && Path.GetFileName(package.InfPath) == "e2fn.inf","Incomplete verified set");
            if (id == Wired226)
            {
                Reject(() => DriverInfPackage.OpenVerified(stage.Root,plan,new Version(10,0,26100),Architecture.X64,
                    (_,member) => Path.GetFileName(member.Name)=="e2fnmsg.dll" ? null : Signer).Dispose());
                Console.WriteLine("PASS unsigned Ethernet message DLL veto on pinned files");
            }
            OfficialDriverPackageService.ValidateInstalledDevice(plan,[device],package.AffectedModels);
            var second = Adapter(@"PCI\VEN_8086&DEV_5502&SUBSYS_00008086","02");
            second.IsSigned = false;
            Check(!Offers(id,device,second).Any(),"Competing unbound device");
            Reject(()=>OfficialDriverPackageService.ValidateInstalledDevice(plan,[device,second],package.AffectedModels));
            device.InstalledVersion = "2.1.5.12";
            bool Active(string hash) => OfficialDriverPackageService.EvaluateInstalledDrivers(plan,false,[device],Inf,_=>hash).Verified;
            Check(Active(Inf) && !Active(new string('F',64)), "Simulated active driver");
            Console.WriteLine($"PASS Ethernet DEV_{id[17..21]} REV_{rev} real W11 INF, three native CAT members, 22 models, simulated inventory");
        }
        Check(!Offers(Wired225,Adapter(Wired225,"04")).Any(),"Unexpected I225 revision");
        var missing = Adapter(Wired225,"03"); missing.HardwareIds = [Wired225];
        Check(!Offers(Wired225,missing).Any(),"Missing revision in hardware list");
        var conflict = Adapter(Wired225,"02"); conflict.HardwareIds.Add(Wired225+"&REV_03");
        Check(!Offers(Wired225,conflict).Any(),"Conflicting revisions");
        Check(!area.EnumerateDirectories("UpdateCenter-driver-*").Any(), "Stage retained");
        Console.WriteLine("PASS Ethernet revision and cleanup gates, real installations=0");
    }

    private sealed class LocalOnly(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Check(req.Method == HttpMethod.Get && req.RequestUri?.AbsoluteUri == IntelEthernetProfile.Download &&
                req.Headers.Referrer?.AbsoluteUri == IntelEthernetProfile.Page,"Unexpected request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = req, Content = new ByteArrayContent(data) });
        }
    }
}
