using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using UpdateCenter.Services;
using UpdateCenter.Models;

// Local developer fixtures only. No shell, device query, installer or network provider.
internal static class IntelBluetoothRealTests
{
    private sealed record Radio(string Pid, string Inf, string Cat, string Sys, string InfHash, string CatHash, string SysHash);
    private static readonly Radio[] Radios =
    [
        new("0032","fil3258EF467782AF3EC07BA568612B826E","fil2CD4B5C1935F85AAAF5505488E453230","fil6A4E6C1EE7089F1B7123531C87A042C6",
            "B9E7846DF5E916D82777D3CD4441004162EAA3F91A1B29208FF57EB9017CFFF4","5173A1ABEA433E41930919E19F6BFABFD8E07D606D4C9934F39E0EB873A3D5A0",
            "12EC74A954466687F5F591EE1D6ABA8B72CC26428EA322BE9E561B1C351354B4"),
        new("0033","fil37491C6B2D61357904E0B478BBE7E270","fil57844EE1EFB33209C46E14F972731C89","filB5DDF12BCB5C616CCC5C86F7D0CB02DD",
            "D4B9CFA92AB3967EC7985F0FFD329CA338F9DFD78CC2416ECFF764342027462A","D2F171595F9C2171E6B0285F315635A30F377004BA5D532548F2344652F7B01D",
            "0698907F2B8999BE3BBCF069989F64F27A5AC3C3E0EABCACC409414F8F8DE513")
    ];

    private static void Check(bool state,string message) { if (!state) throw new Exception(message); }

    private static byte[] Read(string path,int lengthLimit,string hash)
    {
        Check(Path.IsPathFullyQualified(path) && path[1]==':' && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),"Local input only");
        using var input=File.OpenRead(path);
        Check(input.Length>0 && input.Length<=lengthLimit,"Input size");
        var data=new byte[input.Length];input.ReadExactly(data);
        Check(Convert.ToHexString(SHA256.HashData(data))==hash,"Wrong member "+Path.GetFileName(path));
        return data;
    }

    private sealed class Local(byte[] data):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Check(req.Method==HttpMethod.Get && req.RequestUri?.AbsoluteUri==IntelBluetoothProfile.Download &&
                req.Headers.Referrer?.AbsoluteUri==IntelBluetoothProfile.Page,"Unapproved BT request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {RequestMessage=req,Content=new ByteArrayContent(data)});
        }
    }

    internal static void Run(string exe,string files)
    {
        Check(AppPaths.DataDirectory!=AppPaths.ResolveDefaultRoot(),"Isolation");
        var dir=Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner=(SecurityIdentifier)dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        var bytes=Read(exe,72017120,"020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8");
        Check(bytes.Length==72017120 && Convert.ToHexString(SHA512.HashData(bytes))==IntelBluetoothProfile.Sha512,"Wrong EXE");
        using (var stream=File.OpenRead(exe))
        {
            OfficialExeTrust.ValidateImage(stream);
            stream.Position=0;
            Check(OfficialExeTrust.VerifiedSubject(stream)==IntelConnectivityTests.Bluetooth().SignerSubjects.Single(),"Authenticode");
        }
        Console.WriteLine("PASS Intel Bluetooth 24.90.0 EXE length, SHA-256, SHA-512, PE and offline native Authenticode");
        foreach (var model in Radios)
        {
            var id=@"USB\VID_8087&PID_"+model.Pid;
            var entry=IntelConnectivityTests.Bluetooth();
            entry.HardwareIds=[id+"&REV_0001"];
            entry.ActiveInfSha256=model.InfHash;
            using (var area=DriverArchive.CreateIn(dir,owner))
            {
                string Member(string ext,string key,string hash)
                {
                    var path=Path.Combine(area.Root,"ibtusb."+ext);
                    using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    file.Write(Read(Path.Combine(files,key),9*1024*1024,hash));
                    return path;
                }
                var inf=Member("inf",model.Inf,model.InfHash);
                var cat=Member("cat",model.Cat,model.CatHash);
                var sys=Member("sys",model.Sys,model.SysHash);
                try
                {
                    using var catalog=File.OpenRead(cat);
                    foreach(var path in new[]{inf,sys})
                    {
                        using var member=File.OpenRead(path);
                        var signer=DriverInfTrust.VerifiedSubject(cat,member);
                        Check(signer=="CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                            "CAT trust mismatch "+model.Pid+" "+Path.GetFileName(path));
                    }
                    var text=File.ReadAllText(inf,Encoding.Unicode);
                    var targets=Regex.Matches(text,@"(?im)^\s*%iBT_USB%\s*=\s*ibtusb,\s*([^\s;]+)")
                        .Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    Check(targets.Contains(id+"&REV_0000") && targets.Contains(id+"&REV_0001") &&
                        targets.Count(x=>x.StartsWith(id,StringComparison.OrdinalIgnoreCase))==2 &&
                        Regex.IsMatch(text,@"(?im)^Class\s*=\s*Bluetooth\s*$") &&
                        Regex.IsMatch(text,@"(?im)^DriverVer\s*=\s*10/28/2026,24\.90\.0\.3\s*$") &&
                        Regex.IsMatch(text,@"(?im)^CatalogFile\s*=\s*ibtusb\.cat\s*$") &&
                        text.Contains("[Device.NTamd64.10.0...16299]",StringComparison.OrdinalIgnoreCase) &&
                        text.Contains("BthMsftHciExtensionsTelemetryOptIn.HW",StringComparison.OrdinalIgnoreCase) &&
                        text.Contains("WPP",StringComparison.OrdinalIgnoreCase),"Wrong INF targets or undisclosed component");
                    Console.WriteLine($"PASS PID {model.Pid} x64 real INF revisions 0000 / 0001, native CAT over INF and SYS");
                }
                finally { File.Delete(inf); File.Delete(cat); File.Delete(sys); }
            }

            var catalogData=new OfficialDriverCatalog{SchemaVersion=1,CatalogVersion="1",Entries=[entry]};
            DriverInventoryItem Device(string rev) => new()
            {
                DeviceId=id+@"\D8",HardwareIds=rev.Length==0?[id]:[id+"&REV_"+rev,id],DeviceClass="Bluetooth",
                IsSigned=true,DeviceErrorCode=0,InfName="oem1.inf",InstalledVersion="24.80.0.2"
            };
            IReadOnlyList<UpdateItem> Offers(params DriverInventoryItem[] inventory) =>
                OfficialDriverCatalogService.Evaluate(catalogData,inventory,26100,Architecture.X64,default).Updates;
            var device=Device("0001");
            var plan=ElevatedUpdateRunner.ToPlanItem(Offers(device).Single());
            Check(OfficialDriverCatalogService.IsAuthorized(catalogData,plan,26100,Architecture.X64),"Authorization");
            using (var client=new HttpClient(new Local(bytes)))
            using (var stage=OfficialExeStage.CreateIn(dir,owner))
            {
                stage.Prepare(plan,client,null,default);
                Check(stage.Matches(plan),"Real BT EXE not pinned");
                OfficialDriverPackageService.ValidateInstalledDevice(plan,[device]);
                Console.WriteLine($"PASS PID {model.Pid} private EXE stage and synthetic inventory, no launch");
            }
            Check(!Offers(Device("0000")).Any() && !Offers(Device("0002")).Any() && !Offers(Device("")).Any(),
                "Unsupported Bluetooth revision offered despite real Intel INF");
            entry.HardwareIds=[id+"&REV_0000"];
            Check(Offers(Device("0000")).Count==1 && !Offers(Device("0001")).Any(),"Wrong revision binding");
            entry.HardwareIds=[id];
            Check(!OfficialDriverCatalogService.ValidFeedEntry(entry),"Bare PID accepted");
            entry.HardwareIds=[id+"&REV_0001"];
            var conflicting=Device("0001"); conflicting.CompatibleIds=[id+"&REV_0000"];
            Check(!Offers(conflicting).Any(),"Contradictory revision");
            var uncertain=Device(""); uncertain.CompatibleIds=[id+"&REV_0000"];
            Check(!Offers(uncertain).Any(),"Compatible ID alone offered");
            foreach(var pci in new[]{"4D76","6E74","A876","E376","E476"})
            {
                var other=new DriverInventoryItem {DeviceId="other",CompatibleIds=[@"PCI\VEN_8086&DEV_"+pci]};
                Check(!Offers(device,other).Any(),"Second PCI Bluetooth recipient");
            }
            foreach (var change in new Action<OfficialDriverCatalogEntry>[] {
                x=>x.ActiveInfSha256=Radios.Single(r=>r.Pid!=model.Pid).InfHash,x=>x.Sha256=new string('E',64),
                x=>x.SignerSubjects=["CN=Other, O=Intel Corporation, C=US"] })
            {
                var wrong=IntelConnectivityTests.Bluetooth();
                wrong.HardwareIds=[id+"&REV_0001"];wrong.ActiveInfSha256=model.InfHash;
                change(wrong);
                Check(!OfficialDriverCatalogService.ValidFeedEntry(wrong),"Swapped Bluetooth package or final INF");
            }
        }
        Console.WriteLine("INFO Both Intel INFs reference Windows Bluetooth telemetry opt-in and WPP. No installer executed.");
        Check(!dir.EnumerateDirectories("UpdateCenter-driver-*").Any(),"BT scratch retained");
        Console.WriteLine("PASS Bluetooth revision, second recipient, substituted INF, signer and digest vetoes, real installations=0");
    }
}
