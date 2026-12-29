using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using UpdateCenter.Services;

internal static class LegacyPortable202Tests
{
    private const string Version = "2.0.2";
    private const string Portable = "UpdateCenter-v2.0.2-Portable.exe";
    private const string Setup = "UpdateCenter-Setup-v2.0.2.exe";
    private const string Marker = "UpdateCenter-v2.0.2-update.json";

    internal static async Task RunAsync(string source, string assets)
    {
        source = Path.GetFullPath(source);
        assets = Path.GetFullPath(assets);
        var fixture = new ReleaseFixture(assets);
        using var http = new HttpClient(fixture);
        var releases = new AppUpdateService(http);
        var candidate = Path.Combine(assets, Portable);
        using (var original = File.OpenRead(source))
        using (var incoming = File.OpenRead(candidate))
        {
            Task Verify() => ReleasePublisherVerifier.VerifyReplacementAsync(source, original, candidate, incoming, Version, releases);
            await Verify();
            Console.WriteLine("PASS OfficialLegacySourceAcceptsAuthorizedFinalPortable");
            foreach (var failure in new[] { "missing marker", "changed marker", "wrong sidecar", "wrong API digest" })
            {
                fixture.Failure = failure;
                await Reject(Verify, failure);
            }
            fixture.Failure = null;
            using var altered = new MemoryStream(File.ReadAllBytes(source));
            altered.WriteByte(0);
            await Reject(() => ReleasePublisherVerifier.VerifyReplacementAsync(source, altered, candidate, incoming, Version, releases),
                "AlteredLegacySourceRejected");
            using var changed = new MemoryStream(File.ReadAllBytes(candidate));
            changed.Position = changed.Length - 1;
            var last = changed.ReadByte();
            changed.Position--;
            changed.WriteByte((byte)(last ^ 1));
            await Reject(() => ReleasePublisherVerifier.VerifyReplacementAsync(source, original, candidate, changed, Version, releases),
                "AlteredCandidateRejected");
            await Reject(() => ReleasePublisherVerifier.VerifyReplacementAsync(source, original, candidate, incoming, "2.0.1", releases),
                "Withdrawn201Rejected");
        }

        // Use the same paths and arguments as the old client, with explicit callbacks instead of launching either package.
        AppPaths.EnsureCreated();
        var install = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "Portable with spaces")).FullName;
        var target = Path.Combine(install, Path.GetFileName(source));
        var destination = PortableUpdateName.Destination(target, Version);
        var renamed = destination != target;
        var staged = Path.Combine(AppPaths.UpdatesDirectory, Portable);
        var originalHash = Digest(source);
        var incomingHash = Digest(candidate);
        try
        {
            File.Copy(source, target);
            File.Copy(candidate, staged);
            bool shouldFail = true;
            int confirmed = 0, relaunched = 0;
            int Apply(string path, string updater, int pid, string version) =>
                AppUpdateService.ApplyPortableUpdate(path, pid, version, updater, releases,
                    (installed, backup, downloaded, selected) =>
                    {
                        if (installed != destination || backup != destination + ".update-backup" || renamed && File.Exists(target) || downloaded != staged ||
                            selected != Version || Digest(installed) != incomingHash || Digest(backup) != originalHash)
                            throw new InvalidOperationException("Wrong replacement files or startup arguments.");
                        confirmed++;
                        if (shouldFail) throw new TimeoutException("The fixture window did not confirm startup.");
                    },
                    restored =>
                    {
                        if (restored != target || Digest(restored) != originalHash) throw new InvalidOperationException();
                        relaunched++;
                    });
            // The legacy client may have exited before its candidate opens the parent handle.
            const int exitedPid = int.MaxValue;
            if (Apply(staged, staged, exitedPid, Version) == 0 || Apply(target, candidate, exitedPid, Version) == 0 ||
                Apply(target, staged, Environment.ProcessId, Version) == 0 || Apply(target, staged, exitedPid, "2.0.1") == 0 ||
                confirmed != 0 || relaunched != 0 || Digest(target) != originalHash)
                throw new InvalidOperationException("Invalid legacy update arguments changed the installation.");
            Console.WriteLine("PASS LegacyRejectsWrongStagingTargetParentAndVersion");
            fixture.Failure = "missing marker";
            if (Apply(target, staged, exitedPid, Version) == 0 || confirmed != 0 || relaunched != 1 ||
                Digest(target) != originalHash || File.Exists(target + ".update-backup") || renamed && File.Exists(destination) ||
                File.Exists(destination + ".update-backup"))
                throw new InvalidOperationException("Withdrawal after the legacy client closed stranded the verified original.");
            Console.WriteLine("PASS WithdrawnAuthorizationRetainsAndRelaunchesExactLegacySource");
            fixture.Failure = null;
            if (Apply(target, staged, exitedPid, Version) == 0 || confirmed != 1 || relaunched != 2 ||
                Digest(target) != originalHash || File.Exists(target + ".update-backup") || renamed && File.Exists(destination) ||
                File.Exists(destination + ".update-backup"))
                throw new InvalidOperationException("Failed startup did not restore and relaunch the exact original.");
            Console.WriteLine("PASS LegacyRestoresAndRelaunchesAfterUnconfirmedStartup");
            shouldFail = false;
            if (Apply(target, staged, exitedPid, Version) != 0 || confirmed != 2 || relaunched != 2 ||
                renamed && File.Exists(target) || Digest(destination) != incomingHash || File.Exists(target + ".update-backup") ||
                File.Exists(destination + ".update-backup"))
                throw new InvalidOperationException("Confirmed startup did not commit the exact candidate.");
            Console.WriteLine("PASS LegacyCommitsOnlyAfterStartupConfirmation");
        }
        finally
        {
            File.Delete(staged);
            Directory.Delete(install, recursive: true);
        }
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static async Task Reject(Func<Task> verify, string reason)
    {
        try { await verify(); }
        catch (Exception ex) when (ex is InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine("PASS reject " + reason);
            return;
        }
        throw new InvalidOperationException("Accepted " + reason);
    }

    private sealed class ReleaseFixture : HttpMessageHandler
    {
        private const string Root = "https://github.com/Illidan0S/UpdateCenter/releases/";
        private const string Download = Root + "download/v2.0.2/";
        private readonly Dictionary<string, (string Digest, long Size)> _assets = [];
        private readonly byte[] _marker;
        private readonly string _sidecar;
        internal string? Failure;

        internal ReleaseFixture(string directory)
        {
            foreach (var name in new[] { Portable, Setup, Portable + ".sha256", Setup + ".sha256", Marker })
            {
                var path = Path.Combine(directory, name);
                _assets.Add(name, (Digest(path), new FileInfo(path).Length));
            }
            _marker = File.ReadAllBytes(Path.Combine(directory, Marker));
            _sidecar = File.ReadAllText(Path.Combine(directory, Portable + ".sha256"));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpContent content = request.RequestUri?.AbsoluteUri switch
            {
                "https://api.github.com/repos/Illidan0S/UpdateCenter/releases/tags/v2.0.2" =>
                    new StringContent(JsonSerializer.Serialize(new
                    {
                        tag_name = "v2.0.2", draft = false, prerelease = false, html_url = Root + "tag/v2.0.2",
                        assets = _assets.Where(x => x.Key != Marker || Failure != "missing marker").Select(x => new
                        {
                            name = x.Key, size = x.Value.Size, state = "uploaded", browser_download_url = Download + x.Key,
                            digest = "sha256:" + (x.Key == Portable && Failure == "wrong API digest" ? new string('0', 64) : x.Value.Digest)
                        })
                    })),
                Download + Portable + ".sha256" => new StringContent(Failure == "wrong sidecar" ? _sidecar.Replace(Portable, Setup) : _sidecar),
                Download + Marker => new ByteArrayContent(Failure == "changed marker" ? new byte[_marker.Length] : _marker),
                _ => throw new InvalidOperationException("Unexpected test URL " + request.RequestUri)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
