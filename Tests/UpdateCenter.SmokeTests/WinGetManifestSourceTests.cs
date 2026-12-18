using System.Net;
using System.Net.Http.Headers;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetManifestSourceTests
{
    internal static async Task ManifestRateLimitAsync()
    {
        await ReuseFreshBytesAndRevalidateAsync();
        await RejectUnverifiableCacheAsync();
        await CoalesceAndBoundRequestsAsync();
        await TemporaryManifestFailureRecoversAsync();
        await NativeLookupAndRateLimitAsync();
        await NewScanRevalidatesAsync();
        await NativeContradictionStopsPreflightAsync();
        await AbsentVersionIsHistoricalEvidenceOnlyAsync();
        await OnlySizeOneApplicablePayloadAsync();
        var now = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        foreach (var header in new[] { new RetryConditionHeaderValue(TimeSpan.FromMinutes(5)), new RetryConditionHeaderValue(now.AddMinutes(5)) })
        {
            var clock = now;
            var handler = new Handler();
            using var client = new HttpClient(handler);
            var source = new WinGetManifestSafetyService.ManifestSource(client, () => clock);
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = header;
            handler.Replies.Enqueue(limited);
            var first = await source.ReadAsync("Fixture.App", "1", true, default);
            Check(first.Manifest is null && first.RetryAt == now.AddMinutes(5) && handler.Paths.Count == 1,
                "HTTP 429 retried immediately or attempted the singleton manifest.");
            clock = now.AddMinutes(4);
            var second = await source.ReadAsync("Other.App", "2", false, default);
            Check(second == first && handler.Paths.Count == 1, "Preflight ignored the manifest server's shared Retry-After.");
            try
            {
                await source.ReadAsync("Fixture.App", "1", false, new CancellationToken(true));
                throw new InvalidOperationException("Manifest backoff swallowed cancellation.");
            }
            catch (OperationCanceledException) { }
            clock = first.RetryAt!.Value;
            handler.Replies.Enqueue(new(HttpStatusCode.NotFound));
            var singleton = Manifest("Other.App", "2");
            handler.Replies.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent(singleton) });
            var fresh = await source.ReadAsync("Other.App", "2", false, default);
            Check(fresh == (singleton, null) && handler.Paths.Count == 3 &&
                handler.Paths[1].EndsWith("/Other.App.installer.yaml") && handler.Paths[2].EndsWith("/Other.App.yaml"),
                "Expired backoff or a genuine installer-manifest 404 prevented reading the fresh singleton.");

            handler.Replies.Enqueue(new(HttpStatusCode.TooManyRequests));
            var fallback = await source.ReadAsync("Other.App", "2", false, default);
            Check(fallback.Manifest is null && fallback.RetryAt > clock, "Preflight reused stale metadata after HTTP 429.");
            var start = clock;
            clock = fallback.RetryAt!.Value;
            handler.Replies.Enqueue(new(HttpStatusCode.TooManyRequests));
            var next = await source.ReadAsync("Fixture.App", "1", true, default);
            Check(next.RetryAt - clock > clock - start && handler.Paths.Count == 5,
                "Repeated GitHub throttling did not back off across scan and preflight.");
        }
        var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(
            new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.Unknown, 0, "", null, now)),
            readScope: (name, _) => name == "Multiple" ? "ambiguous" : "user", architecture: "x64", isAdministrator: () => false);
        var rows = new[] { Row("Ordinary"), Row("Multiple") };
        await safety.ApplyAsync(rows, default, (_, _, _) => throw new InvalidOperationException("Unexpected WinGet I/O"));
        Check(!rows[0].CanInstall && !rows[0].IsSelected && rows[0].HasUnverifiedInstallerMetadata &&
            rows[0].ResultDetails.Contains("429"), "Rate-limited row did not show the temporary download failure.");
        Check(!rows[1].CanInstall && !rows[1].IsSelected && !rows[1].ResultDetails.Contains("429") &&
            rows[1].ResultDetails.Length > 0, "Rate-limit diagnostics obscured a stronger ambiguous-copy reason.");
    }

    private static async Task ReuseFreshBytesAndRevalidateAsync()
    {
        var clock = DateTimeOffset.UnixEpoch;
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => clock);
        var manifest = Manifest("Fixture.App", "1");
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
        response.Headers.ETag = new("\"revision-1\"");
        response.Headers.CacheControl = new() { MaxAge = TimeSpan.FromMinutes(2) };
        handler.Replies.Enqueue(response);
        handler.Replies.Enqueue(new(HttpStatusCode.NotModified));
        Check((await source.ReadAsync("Fixture.App", "1", true, default)).Manifest == manifest, "Cold source did not return the exact revision.");
        Check((await source.ReadAsync("Fixture.App", "1", true, default)).Manifest == manifest && handler.Paths.Count == 1,
            "A repeated scan downloaded a still-fresh manifest.");
        Check((await source.ReadAsync("Fixture.App", "1", false, default)).Manifest == manifest && handler.Paths.Count == 2 &&
            handler.Validators.SequenceEqual(["", "\"revision-1\""]), "Preflight did not conditionally revalidate the exact scan bytes.");
        clock = clock.AddMinutes(2);
        handler.Replies.Enqueue(new(HttpStatusCode.ServiceUnavailable));
        Check((await source.ReadAsync("Fixture.App", "1", true, default)).Manifest is null && handler.Paths.Count == 3,
            "The first expired scan served stale bytes or tried the singleton on a temporary failure.");
    }

    private static async Task RejectUnverifiableCacheAsync()
    {
        var body = Manifest("Fixture.App", "1");
        HttpResponseMessage Body(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
        foreach (var scenario in new[] { "no-store", "weak", "wrong-id", "wrong-version", "redirect", "changed-tag", "other-uri" })
        {
            var handler = new Handler();
            using var client = new HttpClient(handler);
            var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch);
            var response = Body(scenario switch { "wrong-id" => Manifest("Other.App", "1"), "wrong-version" => Manifest("Fixture.App", "2"), _ => body });
            response.Headers.ETag = new("\"one\"", scenario == "weak");
            if (scenario == "no-store") response.Headers.CacheControl = new() { NoStore = true, MaxAge = TimeSpan.FromHours(1) };
            if (scenario == "redirect") response.RequestMessage = new(HttpMethod.Get, "https://example.test/untrusted.yaml");
            handler.Replies.Enqueue(response);
            var cold = await source.ReadCurrentAsync("Fixture.App", "1", default);
            Check((cold is null) == (scenario is "wrong-id" or "wrong-version" or "redirect"), "Unexpected cold result in " + scenario);
            var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
            if (scenario == "changed-tag") notModified.Headers.ETag = new("\"two\"");
            handler.Replies.Enqueue(notModified);
            var warm = await source.ReadCurrentAsync(scenario == "other-uri" ? "Other.App" : "Fixture.App", "1", default);
            Check(warm is null && handler.Paths.Count == 2 &&
                handler.Validators[1] == (scenario == "changed-tag" ? "\"one\"" : ""), "Unverifiable 304 or cross-URI cache hit in " + scenario);
        }
    }

    private static async Task CoalesceAndBoundRequestsAsync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        using var client = new HttpClient(new AsyncHandler(async (_, token) =>
        {
            Interlocked.Increment(ref count);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(Manifest("Fixture.App", "1")) };
        }));
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch);
        using var cancel = new CancellationTokenSource();
        var first = source.ReadForScanAsync("Fixture.App", "1", cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var other = source.ReadCurrentAsync("Fixture.App", "1", default);
        cancel.Cancel();
        try { await first; throw new InvalidOperationException("Cancelled scan still received the shared manifest."); }
        catch (OperationCanceledException) { }
        release.SetResult();
        Check(await other == Manifest("Fixture.App", "1") && count == 1, "Cancellation or duplicate fetch affected another reader.");

        var requests = 0;
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var throttled = new HttpClient(new AsyncHandler(async (_, token) =>
        {
            Interlocked.Increment(ref requests);
            await block.Task.WaitAsync(token);
            return new(HttpStatusCode.TooManyRequests);
        }));
        source = new(throttled, () => DateTimeOffset.UnixEpoch);
        var burst = Enumerable.Range(0, 12).Select(i => source.ReadAsync("Fixture.App" + i, "1", true, default)).ToArray();
        Check(requests is > 0 and <= 4, "Unbounded simultaneous manifest requests.");
        var active = requests;
        block.SetResult();
        var results = await Task.WhenAll(burst);
        Check(requests == active && results.All(x => x.Manifest is null && x.RetryAt > DateTimeOffset.UnixEpoch),
            "Queued requests reached GitHub after the shared 429.");
    }

    private static async Task TemporaryManifestFailureRecoversAsync()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch);
        var row = Row("Temporary");
        var safety = new WinGetManifestSafetyService(manifestSource: source, readScope: (_, _) => "user");
        var exclusions = WinGetApplicabilityStore.ReadForScan().Count;
        handler.Replies.Enqueue(new(HttpStatusCode.BadGateway));
        await safety.ApplyAsync([row], default, (_, _, _) => throw new InvalidOperationException("Unexpected WinGet command."),
            incompatibleTarget: _ => throw new InvalidOperationException("Transient failure classified as incompatible."));
        Check(!row.CanInstall && !row.IsSelected && row.HasUnverifiedInstallerMetadata &&
            row.ResultDetails.Contains("tempor", StringComparison.OrdinalIgnoreCase) && handler.Paths.Count == 1 &&
            WinGetApplicabilityStore.ReadForScan().Count == exclusions, "Temporary manifest failure was hidden or recorded as permanent.");
        handler.Replies.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent(Manifest(row.Id, row.AvailableVersion)) });
        Check(await source.ReadCurrentAsync(row.Id, row.AvailableVersion, default) == Manifest(row.Id, row.AvailableVersion),
            "Temporary failure prevented the next successful verification.");
    }

    private static async Task NativeLookupAndRateLimitAsync()
    {
        var resident = new HashSet<string>();
        var attempts = new List<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? Read(string id, string version, out bool mayPopulate, out bool rejected, out bool absentVersion)
        {
            rejected = false;
            absentVersion = false;
            mayPopulate = id != "Fixture.Unknown";
            return resident.Contains(id) ? Manifest(id, version) + "ManifestType: merged\nManifestVersion: 1.12.0\n" : null;
        }
        async Task<ProcessResult> Populate(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            Check(args is ["show", "--id", _, "--exact", "--source", "winget", "--version", "1", "--disable-interactivity", "--nowarn"] &&
                timeout <= TimeSpan.FromSeconds(30), "Native lookup was not constrained to an exact catalog version.");
            attempts.Add(args[2]);
            await release.Task.WaitAsync(token);
            if (args[2] != "Fixture.Absent") resident.Add(args[2]);
            return new(0, Manifest("Forged.Stdout", "1"), "");
        }
        var lookup = new WinGetNativeManifestLookup(Read, Populate);
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var official = true;
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch,
            nativeManifest: lookup.ReadAsync, officialSource: _ => Task.FromResult(official));
        handler.Replies.Enqueue(new(HttpStatusCode.TooManyRequests));
        Check((await source.ReadAsync("Fixture.Unknown", "1", true, default)).RetryAt.HasValue && attempts.Count == 0,
            "Unlisted version populated the native cache.");
        var first = source.ReadForScanAsync("Fixture.One", "1", default);
        var duplicate = source.ReadCurrentAsync("Fixture.One", "1", default);
        var second = source.ReadCurrentAsync("Fixture.Two", "1", default);
        Check(attempts.SequenceEqual(["Fixture.One"]), "Parallel readers started redundant WinGet processes.");
        release.SetResult();
        var manifests = await Task.WhenAll(first, duplicate, second);
        Check(manifests[0] is not null && manifests[0] == manifests[1] &&
            WinGetInstallerMetadata.Parse(manifests[0]!)?.Id == "Fixture.One" &&
            WinGetInstallerMetadata.Parse(manifests[2]!)?.Id == "Fixture.Two" &&
            attempts.SequenceEqual(["Fixture.One", "Fixture.Two"]) && handler.Paths.Count == 1,
            "Authenticated native lookup under raw 429 did not return the same exact revision.");
        Check(await source.ReadCurrentAsync("Fixture.Absent", "1", default) is null &&
            await source.ReadCurrentAsync("Fixture.Absent", "1", default) is null && attempts.Count == 3 && handler.Paths.Count == 1,
            "WinGet stdout, a failed populate or GitHub cooldown was incorrectly reused.");
        official = false;
        Check((await source.InspectAsync("Fixture.One", "1", default)) is { Manifest: null, SourceUnverified: true } &&
            attempts.Count == 3 && handler.Paths.Count == 1, "An unverified source alias authorized native or remote bytes.");
    }

    private static async Task OnlySizeOneApplicablePayloadAsync()
    {
        var heads = new List<string>();
        var suffix = "";
        using var client = new HttpClient(new AsyncHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Head)
            {
                heads.Add(request.RequestUri!.AbsoluteUri);
                var head = new HttpResponseMessage(HttpStatusCode.OK);
                head.Content.Headers.ContentLength = 1234;
                return Task.FromResult(head);
            }
            var body = Manifest("Fixture.Size", "2.0") + "  Scope: user\n  InstallerUrl: https://fixture.test/x64\n  InstallerSha256: " +
                new string('A', 64) + "\n- Architecture: arm64\n  InstallerType: exe\n  Scope: user\n  InstallerUrl: https://fixture.test/arm64\n" + suffix;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }));
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch);
        var safety = new WinGetManifestSafetyService(manifestSource: source, readScope: (_, _) => "user", architecture: "x64",
            createGuard: cmd => new(cmd, source.ReadForScanAsync, () => "", (_, _) => "user", "x64"), isAdministrator: () => false);
        async Task<UpdateItem> Scan()
        {
            var row = Row("Size");
            await safety.ApplyAsync([row], default, (_, _, _) => throw new InvalidOperationException("Unexpected WinGet command."));
            return row;
        }
        Check((await Scan()).DownloadSizeBytes == 1234 && (await Scan()).DownloadSizeBytes == 1234 &&
            heads.SequenceEqual(["https://fixture.test/x64"]), "Repeated HEAD or HEAD for an inapplicable architecture.");
        suffix = "- Architecture: x86\n  InstallerType: exe\n  Scope: user\n  InstallerUrl: https://fixture.test/x86\n";
        Check((await Scan()).DownloadSizeBytes == 0 && heads.Count == 1, "Ambiguous payload caused a speculative HEAD.");
        Check(await source.ReadCurrentAsync("Fixture.Size", "2.0", default) is not null && heads.Count == 1, "Preflight issued an installer HEAD.");
    }

    private static async Task NewScanRevalidatesAsync()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch);
        var body = Manifest("Fixture.App", "1");
        var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        ok.Headers.CacheControl = new() { MaxAge = TimeSpan.FromMinutes(1) };
        ok.Headers.ETag = new("\"first\"");
        handler.Replies.Enqueue(ok);
        handler.Replies.Enqueue(new(HttpStatusCode.TooManyRequests));
        WinGetCommand unused = (_, _, _) => throw new InvalidOperationException("Unexpected WinGet command.");
        using (WinGetCommunitySource.Observe(unused, default))
            Check(await source.ReadForScanAsync("Fixture.App", "1", default) == body &&
                await source.ReadForScanAsync("Fixture.App", "1", default) == body && handler.Paths.Count == 1,
                "One scan repeated the same GET.");
        using (WinGetCommunitySource.Observe(unused, default))
            Check((await source.InspectAsync("Fixture.App", "1", default)) is { Manifest: null, RetryAt: not null } &&
                await source.ReadCurrentAsync("Fixture.App", "1", default) is null &&
                handler.Validators.SequenceEqual(["", "\"first\""]), "New scan authorized a cached row while preflight was rate limited.");
    }

    private static async Task NativeContradictionStopsPreflightAsync()
    {
        foreach (var corrupt in new[] { false, true })
        {
            var present = false;
            var nativeReads = 0;
            string? Read(string id, string version, out bool populate, out bool rejected, out bool absentVersion)
            {
                nativeReads++;
                populate = false;
                absentVersion = false;
                rejected = present && corrupt;
                return present && !corrupt ? Manifest(id, version) + "ManifestType: merged\nManifestVersion: 1.12.0\nUnreviewedField: true" : null;
            }
            var lookup = new WinGetNativeManifestLookup(Read, (_, _, _) => throw new InvalidOperationException("Invalid native cache populated."));
            var handler = new Handler();
            using var client = new HttpClient(handler);
            var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch, nativeManifest: lookup.ReadAsync);
            var row = Row("App");
            var raw = Manifest(row.Id, row.AvailableVersion);
            var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(raw) };
            ok.Headers.ETag = new("\"original\"");
            handler.Replies.Enqueue(ok);
            var safety = new WinGetManifestSafetyService(manifestSource: source, readScope: (_, _) => "user", architecture: "x64",
                createGuard: cmd => new(cmd, source.ReadForScanAsync, () => "S-1-5-21-1000", (_, _) => "user", "x64"), isAdministrator: () => false);
            await safety.ApplyAsync([row], default, (args, _, _) => args switch
            {
                ["--version"] => Task.FromResult(new ProcessResult(0, row.WinGetClientVersion, "")),
                ["list", "--id", "Fixture.App", ..] when args.Contains("--details") => Task.FromResult(new ProcessResult(0,
                    "App [Fixture.App]\nVersion: 1.0\nLocal Identifier: ARP\\User\\X64\\App\nInstalled Scope: user\nInstalled Architecture: x64\nInstaller Type: exe", "")),
                _ => throw new InvalidOperationException("Unexpected WinGet I/O.")
            });
            Check(row.CanInstall && row.UnboundManifestSha256 == WinGetScopeGuard.Digest(raw) &&
                row.UnboundIdentitySha256 is not null, "Raw scan did not establish consent.");
            present = true;
            WinGetCommand read = (args, _, _) => args is ["--version"] ? Task.FromResult(new ProcessResult(0, row.WinGetClientVersion, "")) :
                throw new InvalidOperationException("A contradiction reached the installer or inventory.");
            var guard = new WinGetScopeGuard(read, source.ReadCurrentAsync, () => "", (_, _) => "user", "x64");
            var result = WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(row), true, read, guard);
            Check(result.PreflightRejected && nativeReads == 2 && handler.Paths.Count == 1,
                "A native contradiction fell back to raw after the scan's consent.");
        }
    }

    private static async Task AbsentVersionIsHistoricalEvidenceOnlyAsync()
    {
        var rejected = false;
        string? Read(string id, string version, out bool mayPopulate, out bool invalid, out bool absent)
        {
            mayPopulate = false;
            invalid = rejected;
            absent = !invalid;
            return null;
        }
        var lookup = new WinGetNativeManifestLookup(Read, (_, _, _) => throw new InvalidOperationException("An absent version ran show."));
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var source = new WinGetManifestSafetyService.ManifestSource(client, () => DateTimeOffset.UnixEpoch, nativeManifest: lookup.ReadAsync);
        var safety = new WinGetManifestSafetyService(manifestSource: source);
        var row = Row("Absent");
        Check((await source.InspectAsync(row.Id, row.AvailableVersion, default)).Manifest is null &&
            await safety.ReadVersionManifestAsync(row.Id, row.AvailableVersion, default) is null &&
            await source.ReadCurrentAsync(row.Id, row.AvailableVersion, default) is null && handler.Paths.Count == 0,
            "Source-absent target queried raw during scan, copy selection or preflight.");
        var old = Manifest(row.Id, row.InstalledVersion);
        var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(old) };
        ok.Headers.CacheControl = new() { MaxAge = TimeSpan.FromMinutes(2) };
        handler.Replies.Enqueue(ok);
        Check(await safety.ReadInstalledManifestAsync(row, default) == old && handler.Paths.Count == 1,
            "A withdrawn installed version lost its historical evidence.");
        Check(await source.ReadForScanAsync(row.Id, row.InstalledVersion, default) is null && handler.Paths.Count == 1,
            "Historical cache entry authorized a target that the source does not list.");
        rejected = true;
        Check(await safety.ReadInstalledManifestAsync(row, default) is null && handler.Paths.Count == 1,
            "Historical evidence overrode corrupt signed data.");
    }

    private static string Manifest(string id, string version) =>
        $"PackageIdentifier: {id}\nPackageVersion: {version}\nInstallers:\n- Architecture: x64\n  InstallerType: exe\n  UpgradeBehavior: install\n";

    private static UpdateItem Row(string name) => new() { Name = name, Id = "Fixture." + name, Source = "winget",
        Kind = UpdateKind.Software, InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = "v1.30.310" };

    private sealed class Handler : HttpMessageHandler
    {
        internal Queue<HttpResponseMessage> Replies { get; } = new();
        internal List<string> Paths { get; } = [];
        internal List<string> Validators { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Paths.Add(request.RequestUri!.AbsolutePath);
            Validators.Add(request.Headers.IfNoneMatch.ToString());
            return Task.FromResult(Replies.Dequeue());
        }
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
