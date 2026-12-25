using System.Net;
using System.Net.Http;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class OfficialExeStageTests
{
    private const string Url = "https://downloadmirror.intel.com/fixture/network.exe";
    private const string Publisher = "CN=Intel Corporation, O=Intel Corporation, C=US";

    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Production root selected");
        var root = Directory.CreateDirectory(AppPaths.DataDirectory);
        var owner = (SecurityIdentifier)root.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        var bytes = Image();
        var plan = Plan(bytes);
        var sentinel = Path.Combine(root.FullName, "untouched.txt");
        File.WriteAllText(sentinel, "unrelated");
        string path;
        using (var stage = OfficialExeStage.CreateIn(root, owner))
        using (var client = Client(bytes))
        {
            Unavailable(stage);
            stage.Prepare(plan, client, null, default, stream =>
            {
                Check(Locked(stream.Name), "File writable during Authenticode verification");
                return Publisher;
            });
            path = stage.FilePath;
            Check(new DirectoryInfo(Path.GetDirectoryName(path)!).Parent!.FullName == root.FullName &&
                !path.EndsWith("network.exe", StringComparison.OrdinalIgnoreCase) &&
                path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), "Untrusted file name");
            var acl = new DirectoryInfo(Path.GetDirectoryName(path)!).GetAccessControl(AccessControlSections.Access);
            Check(acl.AreAccessRulesProtected && acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().All(rule => rule.IdentityReference.Equals(owner) ||
                    rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))),
                "Inheritable or unexpected staging ACL");
            Check(File.ReadAllBytes(path).SequenceEqual(bytes) && Locked(path), "Unpinned prepared file");
            bool repeated = false;
            try { stage.Prepare(plan, client, null, default, _ => Publisher); }
            catch (InvalidOperationException) { repeated = true; }
            Check(repeated, "Stage reused");
        }
        Check(!File.Exists(path) && !Directory.Exists(Path.GetDirectoryName(path)), "Stage leaked");
        Console.WriteLine("PASS D7 private staging, local transport, exact bytes, pinned through verification, cleanup");

        void Reject(string name, byte[]? body = null, Action<PlanItem>? mutate = null,
            Action<HttpResponseMessage>? response = null, Func<FileStream,string?>? signer = null, bool native = false)
        {
            var data = body ?? bytes;
            var proposal = Plan(data);
            mutate?.Invoke(proposal);
            using var stage = OfficialExeStage.CreateIn(root, owner);
            using var client = Client(data, response);
            try
            {
                if (native) stage.Prepare(proposal, client, null, default);
                else stage.Prepare(proposal, client, null, default, signer ?? (_ => Publisher));
            }
            catch (InvalidDataException)
            {
                Unavailable(stage);
                Console.WriteLine("PASS D7 refused " + name);
                return;
            }
            throw new Exception("Accepted " + name);
        }
        Reject("unsigned PE via native Authenticode", native:true);
        Reject("missing signer", signer:_ => null);
        Reject("partial subject", signer:_ => "CN=Intel Corporation");
        Reject("different subject with same CN", signer:_ => "CN=Intel Corporation, O=Unknown, C=US");
        Reject("weak expected signer", mutate:p => p.ExpectedSignerSubjects = ["CN=Intel Corporation"], signer:_ => "CN=Intel Corporation");
        Reject("changed package digest", mutate:p => p.ExpectedSha256 = new string('F',64),
            signer:_ => throw new Exception("Trust called before hash"));
        Reject("wrong profile", mutate:p => p.DriverPackageType = "zip-inf");
        Reject("text instead of PE", "MZ-not-a-valid-image"u8.ToArray());
        Reject("DLL", Image(dll:true));
        Reject("wrong extension", mutate:p => p.OfficialDownloadUrl = Url + ".cmd");
        Reject("foreign host", mutate:p => p.OfficialDownloadUrl = "https://intel.com.example.org/test.exe");
        Reject("insecure URL", mutate:p => p.OfficialDownloadUrl = Url.Replace("https://", "http://"));
        Reject("redirect", response:r => { r.StatusCode = HttpStatusCode.Redirect; r.Headers.Location = new Uri(Url); });
        Reject("changed final URL", response:r => r.RequestMessage = new HttpRequestMessage(HttpMethod.Get, Url + "?next=1"));
        Reject("partial response", response:r => r.StatusCode = HttpStatusCode.PartialContent);
        Reject("content encoding", response:r => r.Content.Headers.ContentEncoding.Add("gzip"));
        Reject("length discrepancy", response:r => r.Content.Headers.ContentLength = bytes.Length + 1);
        Reject("oversize body", response:r => r.Content.Headers.ContentLength = long.MaxValue);

        using (var stage = OfficialExeStage.CreateIn(root, owner))
        using (var stop = new CancellationTokenSource())
        using (var client = Client(bytes))
        {
            var cancelled = false;
            try { stage.Prepare(plan, client, null, stop.Token, _ => { stop.Cancel(); return Publisher; }); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
            Check(cancelled, "Cancellation ignored");
            Unavailable(stage);
        }
        using (var stage = OfficialExeStage.CreateIn(root, owner))
        using (var stop = new CancellationTokenSource())
        using (var client = Client(bytes, response =>
        {
            response.Content.Dispose();
            response.Content = new StreamContent(new CancellingRead(bytes, stop));
            response.Content.Headers.ContentLength = bytes.Length;
        }))
        {
            var cancelled = false;
            try
            {
                stage.Prepare(plan, client, (_, _) =>
                {
                    if (stop.IsCancellationRequested) throw new Exception("Progress after cancelled read");
                }, stop.Token, _ => throw new Exception("Trust called after cancellation"));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
            Check(cancelled, "Cancellation during streamed read ignored");
            Unavailable(stage);
            Console.WriteLine("PASS D7 cancellation at the download boundary");
        }
        Check(File.ReadAllText(sentinel) == "unrelated" && !root.EnumerateDirectories("UpdateCenter-driver-*").Any(), "Cleanup failure");
        Console.WriteLine("PASS D7 cancellation, failed verification never exposes a path, isolated cleanup");
    }

    private static void Check(bool state, string error)
    {
        if (!state) throw new Exception(error);
    }

    private static void Unavailable(OfficialExeStage stage)
    {
        try { _ = stage.FilePath; }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unverified file exposed");
    }

    private static bool Locked(string path)
    {
        try { using var other = File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite); return false; }
        catch (IOException) { return true; }
    }

    private static PlanItem Plan(byte[] data) => new()
    {
        Vendor = "Intel", DriverPackageType = "exe-net-v1", OfficialDownloadUrl = Url,
        ExpectedSha256 = Convert.ToHexString(SHA256.HashData(data)), ExpectedSignerSubjects = [Publisher]
    };

    // No managed entry point or program body. Only parse and inspect these bytes.
    internal static byte[] Image(bool dll = false)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0,metadata.GetOrAddString("Fixture"),metadata.GetOrAddGuid(Guid.Empty),default,default);
        var header = dll ? PEHeaderBuilder.CreateLibraryHeader() : PEHeaderBuilder.CreateExecutableHeader();
        var pe = new ManagedPEBuilder(header, new MetadataRootBuilder(metadata), new BlobBuilder());
        var buffer = new BlobBuilder();
        pe.Serialize(buffer);
        return buffer.ToArray();
    }

    private static HttpClient Client(byte[] data, Action<HttpResponseMessage>? configure = null) =>
        new(new LocalOnly(data, configure));

    private sealed class CancellingRead(byte[] data, CancellationTokenSource stop) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var result = base.ReadAsync(buffer[..32], token);
            stop.Cancel();
            return result;
        }
    }

    private sealed class LocalOnly(byte[] data, Action<HttpResponseMessage>? configure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = message, Content = new ByteArrayContent(data) };
            configure?.Invoke(response);
            return Task.FromResult(response);
        }
    }
}
