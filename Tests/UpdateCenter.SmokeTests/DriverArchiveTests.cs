using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverArchiveTests
{
    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Production root selected");
        var root = Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner = (SecurityIdentifier)root.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        var sentinel = Path.Combine(root.FullName, "untouched.txt");
        File.WriteAllText(sentinel, "unrelated");
        var valid = Zip("vendor/test.inf", "vendor/test.cat", "vendor/test.sys");
        var plan = Plan(valid);
        var small = new FakeHttp();
        small.Reply(HttpStatusCode.Found, location: "/next.zip");
        small.Reply(HttpStatusCode.OK, valid);
        using (var client = new HttpClient(small))
        {
            using var stage = DriverArchive.CreateIn(root, owner);
            var acl = new DirectoryInfo(stage.Root).GetAccessControl(AccessControlSections.Access);
            Check(acl.AreAccessRulesProtected && acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().All(rule => rule.IdentityReference.Equals(owner) ||
                    rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))),
                "Staging inherited an unrelated principal");
            var held = false;
            stage.Prepare(plan, client, (percent, _) =>
            {
                if (percent != 58) return;
                var file = Directory.GetFiles(stage.Root, "*.zip").Single();
                held = Locked(file);
            }, default);
            Check(small.Calls == 2 && held, "The verified archive was not exclusively held");
            Check(File.ReadAllText(Path.Combine(stage.Root, "test.sys")) == "fixture" &&
                Locked(Path.Combine(stage.Root, "test.sys")), "Extracted files must stay read-only");
        }
        Check(Directory.GetDirectories(root.FullName).Length == 0, "Successful staging leaked");
        Console.WriteLine("PASS D06 exclusive verified stream, official redirect, pinned extracted files and cleanup");

        // Exercise the same staged files across validation, simulated dispatch and active-INF proof.
        var zip = Zip("network/example.inf", "network/example.cat", "network/example.sys");
        var driverPlan = Plan(zip);
        driverPlan.Kind = "Driver";
        driverPlan.DriverInstallMode = DriverInstallModes.OfficialInfPackage;
        driverPlan.DriverDeviceId = DriverInfTests.Id + @"\INSTANCE";
        driverPlan.CompatibleHardwareIds = [DriverInfTests.Id];
        driverPlan.ExpectedSignerSubjects = [DriverInfTests.Signer];
        driverPlan.InstalledVersion = "1.2.3.3";
        driverPlan.AvailableVersion = "1.2.3.4";
        var adapter = new DriverInventoryItem
        {
            DeviceId = driverPlan.DriverDeviceId, DeviceClass = "Net", DeviceErrorCode = 0, IsSigned = true,
            InfName = "oem1.inf", HardwareIds = [DriverInfTests.Id], InstalledVersion = driverPlan.InstalledVersion
        };
        var fixture = new FakeHttp();
        fixture.Reply(HttpStatusCode.OK, zip);
        using (var client = new HttpClient(fixture))
        using (var stage = DriverArchive.CreateIn(root, owner))
        {
            OfficialDriverPackageService.ValidateInstalledDevice(driverPlan, [adapter]);
            stage.Prepare(driverPlan, client, null, default);
            var verifiedMembers = new List<string>();
            using var package = DriverInfPackage.OpenVerified(stage.Root, driverPlan, new Version(10, 0, 22631),
                System.Runtime.InteropServices.Architecture.X64, (catalog, member) =>
                {
                    Check(catalog == Path.Combine(stage.Root, "example.cat"), "Incorrect catalog");
                    verifiedMembers.Add(Path.GetFileName(member.Name));
                    return DriverInfTests.Signer;
                });
            Check(verifiedMembers.SequenceEqual(["example.inf", "example.sys"]), "Incomplete membership checks");
            var gate = false;
            OfficialDriverPackageService.Dispatch(package.InfPath, default, () => gate = true, (_, args, _, _) =>
            {
                Check(gate && args[1] == package.InfPath && Locked(args[1]), "Unpinned package at dispatch");
                adapter.InfName = "oem2.inf";
                adapter.InstalledVersion = driverPlan.AvailableVersion;
                return Task.FromResult(new ProcessResult(0, "", ""));
            });
            var proof = OfficialDriverPackageService.EvaluateInstalledDrivers(driverPlan, false, [adapter], package.InfSha256,
                file => file == "oem2.inf" ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package.InfPath))) : null);
            Check(proof.Verified, "Missing proof for the newly active package");
        }
        Check(Directory.GetDirectories(root.FullName).Length == 0, "Integrated staging leaked");
        Console.WriteLine("PASS D06-D20 ZIP to pinned INF, simulated trust and dispatch, active digest, cleanup");

        var wrong = Plan(valid);
        wrong.ExpectedSha256 = new string('0', 64);
        Reject(wrong, valid, x => x is InvalidDataException && x.Message.Contains("SHA-256"));
        Console.WriteLine("PASS D07 wrong digest rejected before extraction");
        var absent = Plan(valid);
        absent.ExpectedSha256 = "";
        Reject(absent, valid, x => x is InvalidDataException, calls: 0);
        foreach (var target in new[] { "https://intel.com.elsewhere.invalid/file", "http://intel.com/file",
                     "https://user@intel.com/file", "https://intel.com:9443/file", "https://intel.com/file#test" })
        {
            var other = Plan(valid);
            other.OfficialDownloadUrl = target;
            Reject(other, valid, x => x is InvalidDataException, calls: 0);
            Reject(plan, valid, x => x is InvalidDataException, redirect: target);
        }
        var cab = Plan(valid);
        cab.DriverPackageType = "cab-inf";
        Reject(cab, valid, x => x is InvalidDataException, calls: 0);
        Console.WriteLine("PASS D08 no external redirects, credentials, missing digest or unreviewed CAB");

        foreach (var path in new[] { "other/firmware.bin", "extra/other.sys.lnk", "aux/data.inf", "nested/spoof.exe.txt",
            "other/install.ps1", "other/companion.exe", "UEFI.sys", "device-firmware.sys", "firmware/foo.sys",
            "driver.inf:extra", "dir/../driver.inf", "test.CAT", "test .sys", "test.sys.", "a\\b.sys", "con.sys" })
        {
            var bytes = Zip("test.inf", "test.cat", path);
            Reject(Plan(bytes), bytes, x => x is InvalidDataException);
        }
        foreach (var other in new[] { "other/setup.cmd", "unused/device.exe", "data/readme.txt", "foo/device.msix" })
        {
            var bytes = Zip("test.inf", "test.cat", "test.sys", other);
            Reject(Plan(bytes), bytes, x => x is InvalidDataException);
        }
        var link = Zip("test.inf", "test.cat", "link.sys");
        Reject(Plan(link), link, x => x is InvalidDataException);
        Console.WriteLine("PASS D14 unsafe paths, aliases, links, firmware and companion applications rejected");

        foreach (var large in new[] { "large.inf", "large.cat" })
        {
            var bytes = Zip(large == "large.inf" ? large : "test.inf", large == "large.cat" ? large : "test.cat", "test.sys");
            Reject(Plan(bytes), bytes, x => x is InvalidDataException);
        }
        Console.WriteLine("PASS D14 per-member INF and CAT size limits");

        Reject(plan, valid, x => x is InvalidDataException, length: valid.Length + 1);
        Reject(plan, valid, x => x is InvalidDataException, length: 1024L * 1024 * 1024 + 1);
        Reject(plan, valid, x => x is IOException, disconnect: true);
        foreach (var step in new[] { 15, 58, 62 })
            Reject(plan, valid, x => x is OperationCanceledException, cancel: step);
        Check(File.ReadAllText(sentinel) == "unrelated" && Directory.GetFileSystemEntries(root.FullName).Length == 1,
            "Failed staging affected unrelated data");
        Console.WriteLine("PASS D20 short, oversized or interrupted transfers and cancellation leave no partial files");

        void Reject(PlanItem target, byte[] bytes, Func<Exception, bool> expected, int calls = 1,
            string? redirect = null, long? length = null, int? cancel = null, bool disconnect = false)
        {
            using var token = new CancellationTokenSource();
            var http = new FakeHttp();
            http.Reply(redirect is null ? HttpStatusCode.OK : HttpStatusCode.Found, bytes, redirect, length, disconnect);
            using var client = new HttpClient(http);
            var rejected = false;
            using (var stage = DriverArchive.CreateIn(root, owner))
            {
                try { stage.Prepare(target, client, (value, _) => { if (value >= cancel) token.Cancel(); }, token.Token); }
                catch (Exception ex) when (expected(ex)) { rejected = true; }
            }
            Check(rejected, "Unsafe package accepted");
            Check(http.Calls == calls, $"Unexpected HTTP request count: {http.Calls} instead of {calls}");
            Check(Directory.GetDirectories(root.FullName).Length == 0, "Partial directory left behind");
        }
    }

    private static bool Locked(string file)
    {
        try { using var other = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); return false; }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070020)) { return true; }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static PlanItem Plan(byte[] package) => new()
    {
        Vendor = "Intel", OfficialDownloadUrl = "https://downloadmirror.intel.com/fixture.zip",
        DriverPackageType = "zip-inf", ExpectedSha256 = Convert.ToHexString(SHA256.HashData(package))
    };

    private static byte[] Zip(params string[] names)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in names)
            {
                var member = zip.CreateEntry(name);
                if (name == "link.sys") member.ExternalAttributes = unchecked((int)0xa0000000);
                using var output = member.Open();
                if (name is "large.inf" or "large.cat") output.Write(new byte[(name == "large.inf" ? 1 : 16) * 1024 * 1024 + 1]);
                else if (name == "network/example.inf") output.Write(System.Text.Encoding.ASCII.GetBytes(DriverInfTests.Inf));
                else output.Write("fixture"u8);
            }
        return buffer.ToArray();
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> responses = new();
        internal int Calls;
        internal void Reply(HttpStatusCode status, byte[]? body = null, string? location = null,
            long? length = null, bool disconnect = false)
        {
            var response = new HttpResponseMessage(status);
            if (location is not null) response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            if (body is not null)
            {
                response.Content = disconnect ? new StreamContent(new Disconnect(body)) : new ByteArrayContent(body);
                response.Content.Headers.ContentLength = length ?? body.Length;
            }
            responses.Enqueue(response);
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Calls++;
            var response = responses.Dequeue();
            response.RequestMessage = message;
            return Task.FromResult(response);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var response in responses) response.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Disconnect(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Position == 0 ? base.ReadAsync(buffer[..3], token) : ValueTask.FromException<int>(new IOException("Dropped connection"));
    }
}
