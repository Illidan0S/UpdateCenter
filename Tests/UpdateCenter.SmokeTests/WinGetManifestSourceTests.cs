using System.Net;
using System.Net.Http.Headers;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetManifestSourceTests
{
    internal static async Task ManifestRateLimitAsync()
    {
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
            handler.Replies.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent("fixture manifest") });
            var fresh = await source.ReadAsync("Other.App", "2", false, default);
            Check(fresh is ("fixture manifest", null) && handler.Paths.Count == 3 &&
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

    private static UpdateItem Row(string name) => new() { Name = name, Id = "Fixture." + name, Source = "winget",
        Kind = UpdateKind.Software, InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = "v1.30.310" };

    private sealed class Handler : HttpMessageHandler
    {
        internal Queue<HttpResponseMessage> Replies { get; } = new();
        internal List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Replies.Dequeue());
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
