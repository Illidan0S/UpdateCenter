using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class PublicUpdateCheck
{
#if PUBLIC213
    private const string PublicAssemblyHash = "372A2876285ED1F5F1DF8D9971F9DD462883C26E0B7AEF96936AD12B52E20B3D";
    private static readonly SemanticVersion Previous = new(2, 1, 3);
    internal const string Source = "Public213";
#elif PUBLIC212
    private const string PublicAssemblyHash = "8C1FEAE17E0C3BE038B279D6154A39493A9CD6CB3A40463F56A21374BB7201E6";
    private static readonly SemanticVersion Previous = new(2, 1, 2);
    internal const string Source = "Public212";
#elif PUBLIC211
    private const string PublicAssemblyHash = "66A55BD8A34E53967E4586BA43E371A6DBE87D11E2AB97293527B266444D0916";
    private static readonly SemanticVersion Previous = new(2, 1, 1);
    internal const string Source = "Public211";
#elif PUBLIC210
    private const string PublicAssemblyHash = "25A2CDE575AD9226D3A3C2E208F5172AAF87454F8FAE31D9650FAEE787C38F24";
    private static readonly SemanticVersion Previous = new(2, 1, 0);
    internal const string Source = "Public210";
#elif PUBLIC202
    private const string PublicAssemblyHash = "2041D3C6A535B5296CD4AEC49A2313EBD19A9023B1CA1D01696A9BC2E9C15041";
    private static readonly SemanticVersion Previous = new(2, 0, 2);
    internal const string Source = "Public202";
#else
    private const string PublicAssemblyHash = "691F5FEB84D78EA9A4E1EBC42FEDE8C0391012B910AAF74697354B0CA3991CA9";
    private static readonly SemanticVersion Previous = new(2, 0, 0);
    internal const string Source = "Public200";
#endif

#if TARGET214
    private static readonly SemanticVersion Candidate = new(2, 1, 4);
#elif TARGET213
    private static readonly SemanticVersion Candidate = new(2, 1, 3);
#elif TARGET212
    private static readonly SemanticVersion Candidate = new(2, 1, 2);
#elif TARGET211
    private static readonly SemanticVersion Candidate = new(2, 1, 1);
#elif PUBLIC202
    private static readonly SemanticVersion Candidate = new(2, 1, 0);
#else
    private static readonly SemanticVersion Candidate = new(2, 0, 2);
#endif

    private static async Task Main(string[] args)
    {
        var profileOnly = args is [_, _, "--profile-only"];
        var offlinePair = args is [_, _, "--offline-fixture"];
        if (offlinePair && Candidate != new SemanticVersion(2, 1, 3) && Candidate != new SemanticVersion(2, 1, 4))
            throw new InvalidOperationException("Unexpected PE fixture version.");
        if (profileOnly && Candidate != new SemanticVersion(2, 1, 1) && Candidate != new SemanticVersion(2, 1, 2)
            && Candidate != new SemanticVersion(2, 1, 3) && Candidate != new SemanticVersion(2, 1, 4))
            throw new InvalidOperationException("Unsupported synthetic migration target.");
        var targetSuffix = Candidate.ToString().Replace(".", "");
        if (args.Length != 3) throw new ArgumentException("Expected public directory, candidate directory and new receipt path.");
        string? portableReceipt = null;
        string? setupReceipt = null;
        var root = Path.Combine(Path.GetTempPath(), "UpdateCenter.PublicTransaction." + Guid.NewGuid().ToString("N"));
        AppPaths.InitializeRoot(root);
        Require(AppPaths.DataDirectory == root && !Directory.Exists(root) &&
            !root.Equals(AppPaths.ResolveDefaultRoot(), StringComparison.OrdinalIgnoreCase), "Fresh isolated profile required");
        var assembly = typeof(AppUpdateService).Assembly;
        Require(Hash(assembly.Location) == PublicAssemblyHash && assembly.GetName().Version == Version.Parse(Previous + ".0") &&
            AppUpdateService.GetInstalledVersion() == Previous && ReleasePublisherVerifier.UnsignedSourceVersion == Previous, "Loaded assembly must match the pinned public bundle");
        Console.WriteLine($"PASS LoadedShipped{Source}Assembly {assembly.ManifestModule.ModuleVersionId} {Hash(assembly.Location)}");
        AppPaths.EnsureCreated();
        try
        {
            var feed = new LocalReleaseFeed(args[0], args[1]);
            if (offlinePair) Console.WriteLine($"Offline fixture only. Portable {feed.Asset(Candidate, false).Sha256} and non-installable Setup.");
            else if (!profileOnly) Console.WriteLine($"Candidate Portable {feed.Asset(Candidate, false).Sha256} Setup {feed.Asset(Candidate, true).Sha256}");
            using var http = new HttpClient(feed);
            var service = new AppUpdateService(http);
            var current = feed.Asset(Previous, false).Path;
#if PROFILE
            var profile = MigrationProfile.Create();
#endif
            foreach (var setup in new[] { false, true })
            {
                var kind = setup ? "Setup" : "Portable";
                feed.Withdrawn = true;
                Require(await service.CheckForUpdateAsync(Previous, setup, default) is null, "Withdrawn 2.0.1 offered");
                await Reject(() => service.DownloadAndStartUpdateAsync(LocalReleaseFeed.WithdrawnOffer(setup), null, default));
                Console.WriteLine($"PASS {Source}IgnoresWithdrawn201{kind}");
                feed.Withdrawn = false;
                var asset = feed.Asset(Candidate, setup);
                var name = LocalReleaseFeed.AssetName(Candidate, setup);
                var offer = await service.CheckForUpdateAsync(Previous, setup, default);
                Require(offer is not null && offer.AvailableVersion == Candidate && offer.InstalledVersion == Previous &&
                    offer.IsInstallerPackage == setup && offer.AssetName == name &&
                    offer.ApiSha256 == asset.Sha256 && offer.DownloadSize == asset.Length,
                    "Latest did not select the intended RC package");
                if (profileOnly)
                {
                    Console.WriteLine($"PASS {Source}DetectsSynthetic{targetSuffix}{kind}");
                    using var fixture = File.OpenRead(asset.Path);
                    Task<bool> CheckMarker() => service.CheckUnsignedAuthorizationAsync(Candidate.ToString(), setup, fixture, default);
                    feed.HideMarker = true;
                    Require(!await CheckMarker(), "Missing marker accepted");
                    feed.HideMarker = false;
                    feed.CorruptMarker = true;
                    await Reject(CheckMarker);
                    feed.CorruptMarker = false;
                    Require(await CheckMarker(), "Shipped reader rejected the synthetic marker");
                    Console.WriteLine($"PASS {Source}ChecksSynthetic{targetSuffix}Marker{kind}");
                    if (setup)
                    {
                        VerifySetupHandoff(Path.Combine(AppPaths.UpdatesDirectory, name));
                        Console.WriteLine($"PASS {Source}PreparesSynthetic{targetSuffix}SetupCommand");
                    }
                    continue;
                }
                var staged = Path.Combine(AppPaths.UpdatesDirectory, name);
                Console.WriteLine($"PASS {Source}DetectsRc{targetSuffix}{kind}");
                feed.WrongSidecar = true;
                // The public download entry point must reject before requesting an EXE.
                // The transport only serves metadata, checksums and the marker.
                await Reject(() => service.DownloadAndStartUpdateAsync(offer!, null, default));
                File.Copy(asset.Path, staged);
                using var bytes = File.OpenRead(staged);
                using (var image = new PEReader(bytes, PEStreamOptions.LeaveOpen))
                    Require(image.PEHeaders.IsExe && !image.PEHeaders.IsDll, "Expected a packaged Windows executable");
                Task<bool> Verify() => ReleasePublisherVerifier.VerifyDownloadAsync(current, staged, bytes, offer!, service, default);
                await Reject(Verify);
                feed.WrongSidecar = false;
                Console.WriteLine($"PASS {Source}RejectsWrongRcSidecar{kind}");
                feed.CorruptMarker = true;
                await Reject(Verify);
                feed.CorruptMarker = false;
                Console.WriteLine($"PASS {Source}RejectsCorruptRcMarker{kind}");
                feed.HideMarker = true;
                await Reject(Verify);
                feed.HideMarker = false;
                Console.WriteLine($"PASS {Source}RequiresMarkerForUnsignedRc{kind}");
                Require(await Verify(), "Unsigned package authorization failed");
                Console.WriteLine(offlinePair ? $"PASS {Source}ChecksOfflineFixture{targetSuffix}{kind}" : $"PASS {Source}VerifiesRealRcBytesAndMarker{kind}");
                if (setup)
                {
                    var request = VerifySetupHandoff(staged);
                    Console.WriteLine($"PASS {Source}PreparesAuthorizedSetupHandoffWithoutLaunch");
                    setupReceipt = $"Setup {asset.Sha256} {Path.GetFileName(request.FileName)} {request.Verb} {string.Join(" ", request.ArgumentList)}";
                }
                else
                {
                    await VerifyPortableTransaction(feed, service);
                    portableReceipt = $"Portable {asset.Sha256}";
                }
#if PROFILE
                profile.Check(kind);
#endif
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        if (profileOnly) return; // A synthetic offer must never issue a release receipt.
        if (portableReceipt is null || setupReceipt is null)
            throw new InvalidOperationException("Missing a completed package check.");
        if (offlinePair)
        {
            Console.WriteLine($"PASS {Source}OfflineFixture{targetSuffix}NoReleaseReceipt");
            return;
        }
        using var receipt = new StreamWriter(new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None));
        receipt.WriteLine(portableReceipt);
        receipt.WriteLine(setupReceipt);
    }

    private static ProcessStartInfo VerifySetupHandoff(string verifiedSetup)
    {
        // This shipped method returns the exact request normally passed to Process.Start.
        var factory = typeof(AppUpdateService).GetMethod("CreateSetupSelfUpdateStartInfo",
            BindingFlags.Static | BindingFlags.NonPublic, [typeof(string)])!;
        var request = (ProcessStartInfo)factory.Invoke(null, [verifiedSetup])!;
        Require(request.FileName == verifiedSetup && request.WorkingDirectory == AppPaths.UpdatesDirectory &&
            request.UseShellExecute && request.Verb == "runas" && request.ArgumentList.SequenceEqual(
                new[] { "/VERYSILENT", "/NORESTART", "/CLOSEAPPLICATIONS", "/SUPPRESSMSGBOXES", "/SELFUPDATE" }),
            "Setup handoff differs from expected version, package or switches");
        return request;
    }

    private static async Task VerifyPortableTransaction(LocalReleaseFeed feed, AppUpdateService service)
    {
        var previous = feed.Asset(Previous, false);
        var next = feed.Asset(Candidate, false);
        var session = Guid.NewGuid();
        var live = Path.Combine(Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "installed")).FullName, "UpdateCenter.exe");
        var backup = live + ".update-backup";
        var download = Path.Combine(AppPaths.UpdatesDirectory, Path.GetFileName(next.Path));
        File.Copy(previous.Path, live);
        File.Copy(previous.Path, PortableSourceUpdate.HelperPath(session));
        int handoffs = 0, confirmations = 0, restarts = 0;
        bool simulateFailure = true;
        Task Apply() => PortableSourceUpdate.VerifyAndApplyAsync(live, Candidate, session, service,
            () => { handoffs++; return Task.CompletedTask; },
            (destination, saved, staged, selected) =>
            {
                Require(destination == live && saved == backup && staged == download && selected == Candidate.ToString() &&
                    Hash(destination) == next.Sha256 && Hash(saved) == previous.Sha256,
                    "Wrong files or version at simulated window acknowledgement");
                confirmations++;
                if (simulateFailure) throw new TimeoutException("Simulated startup timeout");
            }, default, restored =>
            {
                Require(restored == live && Hash(restored) == previous.Sha256, "Original not restored for relaunch");
                restarts++;
            });
        feed.HideMarker = true;
        await Reject(Apply);
        Require(handoffs == 0 && confirmations == 0 && restarts == 0 && !File.Exists(backup) && Hash(live) == previous.Sha256,
            "A withdrawn authorization must preserve the original");
        feed.HideMarker = false;
        Console.WriteLine($"PASS {Source}RechecksRcMarkerBeforePortableCommit");
        try { await Apply(); throw new InvalidOperationException("Unconfirmed startup accepted"); }
        catch (TimeoutException) { }
        Require(handoffs == 1 && confirmations == 1 && restarts == 1 && !File.Exists(backup) && Hash(live) == previous.Sha256,
            "Failed startup did not roll back verified test copy");
        Console.WriteLine($"PASS {Source}RollsBackRcPortableOnStartupTimeout");
        simulateFailure = false;
        await Apply();
        Require(handoffs == 2 && confirmations == 2 && restarts == 1 && !File.Exists(backup) && Hash(live) == next.Sha256,
            "Confirmed RC did not commit to temporary test copy");
        Console.WriteLine($"PASS {Source}CommitsRcPortableAfterSimulatedAcknowledgement");
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidDataException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Expected rejected package");
    }

    internal static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal sealed record LocalAsset(string Path, string Sha256)
    {
        internal long Length => new FileInfo(Path).Length;
    }

    private sealed class LocalReleaseFeed : HttpMessageHandler
    {
        private const string Releases = "https://github.com/Illidan0S/UpdateCenter/releases/";
        private const string Api = "https://api.github.com/repos/Illidan0S/UpdateCenter/releases/";
        private static readonly string Marker = $"UpdateCenter-v{Candidate}-update.json";
        private readonly Dictionary<SemanticVersion, Dictionary<string, LocalAsset>> _assets = [];
        internal bool Withdrawn, WrongSidecar, HideMarker, CorruptMarker;

        internal LocalReleaseFeed(string published, string candidate)
        {
            ReadAssets(Previous, published, includeMarker: Previous != new SemanticVersion(2, 0, 0));
            ReadAssets(Candidate, candidate, includeMarker: true);
        }

        private void ReadAssets(SemanticVersion version, string directory, bool includeMarker)
        {
            var names = new[] { AssetName(version, false), AssetName(version, true) };
            var all = names.Concat(names.Select(name => name + ".sha256"));
            if (includeMarker) all = all.Append($"UpdateCenter-v{version}-update.json");
            _assets.Add(version, all.ToDictionary(name => name, name =>
            {
                var path = Path.Combine(directory, name);
                return new LocalAsset(path, Hash(path));
            }));
        }

        internal static string AssetName(SemanticVersion v, bool setup) =>
            setup ? $"UpdateCenter-Setup-v{v}.exe" : $"UpdateCenter-v{v}-Portable.exe";

        internal LocalAsset Asset(SemanticVersion version, bool setup) => _assets[version][AssetName(version, setup)];

        internal static AppUpdateInfo WithdrawnOffer(bool setup)
        {
            var version = new SemanticVersion(2, 0, 1);
            var name = AssetName(version, setup);
            var uri = Releases + "download/v2.0.1/" + name;
            return new AppUpdateInfo
            {
                InstalledVersion = Previous, AvailableVersion = version, IsInstallerPackage = setup,
                AssetName = name, DownloadUri = new(uri), Sha256Uri = new(uri + ".sha256"),
                ReleasePageUri = new(Releases + "tag/v2.0.1"), DownloadSize = 1, ReleaseNotes = ""
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var url = request.RequestUri!.AbsoluteUri;
            foreach (var (version, files) in _assets)
            {
                var latest = url == Api + "latest" && version == Candidate;
                var tag = latest && Withdrawn ? "v2.0.1" : "v" + version;
                var prefix = Releases + "download/" + tag + "/";
                if (latest || url == Api + "tags/" + tag)
                {
                    var assets = files.Where(item => !HideMarker || item.Key != Marker).Select(item =>
                    {
                        var name = latest && Withdrawn ? item.Key.Replace("v" + Candidate, tag, StringComparison.Ordinal) : item.Key;
                        return new { name, state = "uploaded", digest = "sha256:" + item.Value.Sha256,
                            size = item.Value.Length, browser_download_url = prefix + name };
                    });
                    var metadata = JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft = false, prerelease = false,
                        html_url = Releases + "tag/" + tag, assets });
                    return Response(metadata);
                }
                if (!url.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var name = url[prefix.Length..];
                if (name != Marker && !name.EndsWith(".sha256", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unexpected asset request " + url);
                var bytes = File.ReadAllBytes(files[name].Path);
                if (version == Candidate && (CorruptMarker && name == Marker || WrongSidecar && name.EndsWith(".sha256")))
                    bytes[0] ^= 1;
                return Response(bytes);
            }
            throw new InvalidOperationException("Unexpected network request " + url);
        }

        private static Task<HttpResponseMessage> Response(byte[] bytes) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
