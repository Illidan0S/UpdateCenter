using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static UpdateCenter.Services.RealtekEthernetProfile;

internal static class RealtekCabinetTests
{
    private static PlanItem Plan() => new()
    {
        Id = RealtekEthernetProfile.Id, Name = RealtekEthernetProfile.Name,
        Kind = nameof(UpdateKind.Driver), Vendor = Provider, Source = RealtekEthernetProfile.Source,
        DriverDeviceId = Hardware + @"\INSTANCE", CompatibleHardwareIds = [Hardware],
        PackageOperation = PackageOperations.Upgrade, InstalledVersion = OriginalVersion, AvailableVersion = RealtekEthernetProfile.Version,
        DriverPackageType = RealtekEthernetProfile.Kind, DriverInstallMode = DriverInstallModes.OfficialInfPackage,
        ExpectedSha256 = Digest, ExpectedSignerSubjects = [Signer],
        OfficialReleasePageUrl = Page, OfficialDownloadUrl = Download
    };

    private sealed class LocalResponse(byte[] data, bool redirect) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (++Calls != 1 || req.RequestUri?.AbsoluteUri != Download) throw new Exception("Unapproved URL");
            var reply = new HttpResponseMessage(redirect ? HttpStatusCode.Found : HttpStatusCode.OK)
                { RequestMessage = req, Content = new ByteArrayContent(data) };
            if (redirect) reply.Headers.Location = new Uri(Download);
            return Task.FromResult(reply);
        }
    }

    private static void Reject(Action operation, string description)
    {
        try { operation(); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return; }
        throw new Exception("Accepted " + description);
    }

    internal static void Run(string cabPath)
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Production root");
        var root = Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner = (SecurityIdentifier)root.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        if (new FileInfo(cabPath).Length != Size) throw new Exception("CAB size");
        var cab = File.ReadAllBytes(cabPath);
        var plan = Plan();
        using (var stage = DriverArchive.CreateIn(root, owner))
        using (var client = new HttpClient(new LocalResponse(cab, false)))
        {
            stage.Prepare(plan, client, null, default);
            var verified = new HashSet<string>();
            using var package = DriverInfPackage.OpenVerified(stage.Root, plan, new(10,0,26320), Architecture.X64,
                (catalog, member) =>
                {
                    var subject = DriverInfTrust.VerifiedSubject(catalog, member);
                    if (subject != Signer) throw new Exception("CAT membership failed for " + Path.GetFileName(member.Name));
                    verified.Add(Path.GetFileName(member.Name));
                    return subject;
                });
            if (!verified.SetEquals(["rt640x64.inf","rt640x64.sys"]) || package.InfSha256 != InfHash ||
                package.AffectedModels is not { Count: 12115 } models || !models.Contains(Hardware) ||
                !models.Contains(@"PCI\VEN_10EC&DEV_8125") || !models.Contains(@"PCI\VEN_10EC&DEV_8126"))
                throw new Exception("Model inventory or membership incomplete");
            Console.WriteLine($"PASS Realtek CAB {Size} bytes SHA256 {Digest}, three pinned files, Microsoft WHCP verified INF and SYS");
            Console.WriteLine($"PASS AMD64 {Hardware} {plan.AvailableVersion} active INF candidate {InfHash}, {models.Count} affected models");
            var otherNetwork = new DriverInventoryItem
            {
                DeviceClass = "Net", DeviceId = @"PCI\VEN_10EC&DEV_8126&SUBSYS_11112222&REV_01\OTHER",
                HardwareIds = [@"PCI\VEN_10EC&DEV_8126&SUBSYS_11112222&REV_01"],
                CompatibleIds = [@"PCI\VEN_10EC&DEV_8126"]
            };
            var target = new DriverInventoryItem
            {
                HardwareIds = [Hardware], DeviceId = plan.DriverDeviceId, DeviceClass = "Net", IsSigned = true,
                DeviceErrorCode = 0, Provider = RealtekEthernetProfile.Provider, InfName = "oem2.inf", InstalledVersion = OriginalVersion
            };
            if (RealtekEthernetProfile.Targets([target], models).Count != 1 ||
                RealtekEthernetProfile.Targets([target, otherNetwork], models).Count != 0)
                throw new Exception("Affected controller ambiguity");
            foreach (var name in new[] { "rt640x64.inf", "rt640x64.cat", "rt640x64.sys" })
            {
                var file = Path.Combine(stage.Root, name);
                try { using var writer = File.OpenWrite(file); throw new Exception("Exclusive writer opened " + name); }
                catch (IOException) { }
                var changed = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
                foreach (var path in Directory.GetFiles(stage.Root))
                    File.Copy(path, Path.Combine(changed.FullName, Path.GetFileName(path)));
                using (var corrupt = File.OpenWrite(Path.Combine(changed.FullName, name))) corrupt.WriteByte(0);
                Reject(() => DriverInfPackage.OpenVerified(changed.FullName, plan, new(10,0,26320), Architecture.X64,
                    (_,_) => throw new Exception("Tampered bytes reached trust check")).Dispose(), "changed " + name);
            }
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, plan, new(10,0,MinimumBuild-1), Architecture.X64,
                (_,_) => Signer).Dispose(), "wrong OS");
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, plan, new(10,0,26320), Architecture.Arm64,
                (_,_) => Signer).Dispose(), "ARM64");
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, plan, new(10,0,26320), Architecture.X64,
                (_,member) => member.Name.EndsWith(".sys") ? "Different" : Signer).Dispose(), "unverified SYS");
            var generic = Plan();
            generic.DriverPackageType = "zip-inf";
            Reject(() => DriverInfPackage.OpenVerified(stage.Root, generic, new(10,0,26320), Architecture.X64,
                (_,_) => Signer).Dispose(), "generic INF fallback");
        }

        void Invalid(byte[] data, string reason, Action<PlanItem>? mutate = null, bool redirect = false)
        {
            using var stage = DriverArchive.CreateIn(root, owner);
            var response = new LocalResponse(data, redirect);
            using var client = new HttpClient(response);
            var other = Plan();
            mutate?.Invoke(other);
            Reject(() => stage.Prepare(other, client, null, default), reason);
            if (response.Calls != (mutate == null ? 1 : 0) || Directory.GetFiles(stage.Root).Length != 0)
                throw new Exception("Unexpected request or extraction for " + reason);
        }

        Invalid(cab, "redirect", redirect:true);
        Invalid(cab, "alternate URL", p => p.OfficialDownloadUrl += "?other");
        Invalid(cab, "other subsystem", p => p.CompatibleHardwareIds = [Hardware.Replace("7E16", "7E17")]);
        Invalid(cab, "generic ZIP alias", p => p.DriverPackageType = "zip-inf");
        Invalid(cab[..^1], "truncation");
        cab[^1] ^= 1;
        Invalid(cab, "changed CAB");
        if (root.GetDirectories("UpdateCenter-driver-*").Length != 0) throw new Exception("Stage not cleaned");
        Console.WriteLine("PASS Realtek changes rejected for CAB, INF, CAT, SYS, signer, URL, redirect, OS, architecture, subsystem, additional controller and ZIP alias");
    }
}
