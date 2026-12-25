using System.Net;
using System.Net.Http;
using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static AlternativeVersionTests;

internal static class ReleaseIntegrityTests
{
    private const string Catalog = "2EC2434EF432E615EF575FB28B5F3EA530FDED41C5CAE5955443DD2CC1BDA51B";
    private const string Publisher = "ea9e14d0a37d78834c62d4513d54c37d968feca02b1ee87504fc324aaa505bc6";
    private const string Url = "https://github.com/Anjok07/ultimatevocalremovergui/releases/download/v6.0.3/UVR_v6.0.3_setup.exe";

    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        var handler = new Releases();
        using var client = new HttpClient(handler);
        var app = new ScanFixture("Example.Editor", "Editor", "1.0", "3.0", "2.0", "machine", "inno")
        {
            SameProduct = true, ReleaseClient = client, Url = Asset
        };
        var alternate = await app.Scan();
        Check(alternate.CanInstall && alternate.AvailableVersion == "2.0" &&
            alternate.WinGetBinding is { IsAlternative: true } && alternate.ResultDetails.Contains("SHA-256") &&
            app.PinReads == 1, $"Expected verified intermediate target and reason, got {alternate.AvailableVersion} {alternate.ResultDetails}");
        Check(await app.Guard().ValidateAsync(ElevatedUpdateRunner.ToPlanItem(alternate)) is null,
            "The compatible target did not pass its ordinary preflight");
        app.PinsAllow = false;
        Check(!(await app.Scan()).CanInstall, "Bypassed pin constraints");
        app.PinsAllow = true;
        handler.AllConflict = true;
        Check(!(await app.Scan()).CanInstall, "Offered an intermediate version with a second hash conflict");
        handler.AllConflict = false;
        handler.Invalid = true;
        var unknown = await app.Scan();
        Check(unknown.CanInstall && unknown.AvailableVersion == "3.0" &&
            unknown.WinGetBinding is { IsAlternative: false }, "Unrelated asset overrode the normal catalog policy");
        handler.Invalid = false;
        app.Sha = new string('B', 64);
        var fixedOffer = await app.Scan();
        Check(fixedOffer.CanInstall && fixedOffer.AvailableVersion == "3.0" && app.VersionLists == 0,
            "Corrected latest release should replace the alternative");
        Console.WriteLine("PASS other package, verified fallback, pinned and corrupt alternatives, unrelated asset, corrected offer");
        var calls = handler.Calls;
        foreach (var url in new[] { Asset("3.0") + "?redirect=yes", Asset("3.0").Replace("github.com", "github.com.evil.invalid"),
            Asset("3.0").Replace("github.com", "user@github.com"), Asset("3.0").Replace("/app/", "/../"),
            Asset("3.0").Replace("/v3.0/", "/v1.0/"), Asset("3.0").Replace("editor.exe", "%2feditor.exe") })
        {
            app.Url = _ => url;
            await app.Scan();
        }
        Check(handler.Calls == calls, "Untrusted URL caused a release API lookup");
        Console.WriteLine("PASS only exact canonical GitHub release assets trigger a metadata request");

        var uvr = new ScanFixture("Anjok07.UltimateVocalRemover", "Ultimate Vocal Remover", "6.0.2", "6.0.3",
            "6.0.2", "user", "inno") { SameProduct = true, Sha = Catalog, Url = _ => Url };
        var blocked = await uvr.Scan();
        Check(!blocked.CanInstall && !blocked.IsSelected && blocked.ResultDetails.Contains("SHA-256"),
            $"Unchanged rejected UVR installer was offered. Eligible={blocked.CanInstall}, reason={blocked.ResultDetails}");
        var originalLanguage = LocalizationService.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            {
                LocalizationService.Initialize(language);
                var en = language == "en";
                blocked.RefreshLocalizedProperties();
                alternate.RefreshLocalizedProperties();
                var expected = en ? "The published file" : "Il valore SHA-256";
                Check(blocked.Status == (en ? "Integrity check required" : "Integrità da verificare") &&
                    blocked.ResultDetails.Contains(expected), $"Changing language lost the blocked offer: {blocked.Status} {blocked.ResultDetails}");
                Check(alternate.ResultDetails.Contains(expected) &&
                    alternate.ResultDetails.StartsWith(en ? "Compatible version" : "Versione compatibile"),
                    $"Changing language lost the alternative details: {alternate.ResultDetails}");
            }
        }
        finally { LocalizationService.Initialize(originalLanguage); }
        Console.WriteLine("PASS blocked and alternative offer after switching IT/EN in place");
        uvr.Sha = Publisher;
        var corrected = await uvr.Scan();
        Check(corrected.CanInstall && corrected.AvailableVersion == "6.0.3" && corrected.WinGetBinding is not null,
            "An independently corrected catalog entry for the same version was not reconsidered");
        Console.WriteLine("PASS observed UVR refusal and same-version correction with ordinary WinGet binding");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            await WinGetReleaseIntegrity.ConflictsAsync(client, app.Id, "3.0", Asset("3.0"), app.Sha, cts.Token);
            throw new InvalidOperationException("Cancellation ignored");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        handler.Unavailable = true;
        Check(!await WinGetReleaseIntegrity.ConflictsAsync(client, app.Id, "3.0", Asset("3.0"), app.Sha, default) &&
            await WinGetReleaseIntegrity.ConflictsAsync(client, uvr.Id, "6.0.3", Url, Catalog, default),
            "A release API failure became an assertion or erased an observed conflict");
        Console.WriteLine("PASS cancellation and release service outage");

        var local = new ScanFixture("Vendor.Local", "Local Editor", "1.0", "3.0", "2.0", "machine", "inno")
            { SameProduct = true };
        var firstOffer = await local.Scan();
        var originalPlan = ElevatedUpdateRunner.ToPlanItem(firstOffer);
        Check(firstOffer.CanInstall && WinGetApplicabilityStore.RecordHashMismatch(originalPlan),
            "Could not remember the exact catalog/installation refusal");
        var revised = await local.Scan();
        Check(revised.CanInstall && revised.AvailableVersion == "2.0" && revised.ResultDetails.Contains("SHA-256"),
            "A refusal outside GitHub did not reopen the compatible route");
        var dispatched = false;
        var stale = WinGetService.Upgrade(originalPlan, true, (_, _, _) =>
        {
            dispatched = true;
            return Task.FromResult(new ProcessResult(0, "", ""));
        }, local.Guard());
        Check(!dispatched && stale.PreflightRejected && stale.StandardError.Contains("SHA-256"),
            "An older plan for a refused file reached dispatch");
        local.Sha = new string('C', 64);
        var refreshed = await local.Scan();
        Check(refreshed.AvailableVersion == "3.0" && refreshed.CanInstall &&
            await local.Guard().ValidateAsync(ElevatedUpdateRunner.ToPlanItem(refreshed)) is null,
            "A changed manifest was still blocked before dispatch");
        Console.WriteLine("PASS refusal outside GitHub, stale consent blocked, new manifest re-evaluated");


    }

    private static string Asset(string version) => $"https://github.com/example/app/releases/download/v{version}/editor.exe";

    private sealed class Releases : HttpMessageHandler
    {
        internal int Calls;
        internal bool AllConflict, Invalid, Unavailable;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Unavailable) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            var tag = request.RequestUri!.Segments.Last();
            Check(request.Method == HttpMethod.Get && tag is "v2.0" or "v3.0" &&
                request.RequestUri.AbsoluteUri == $"https://api.github.com/repos/example/app/releases/tags/{tag}", "Unexpected API request");
            var url = Asset(tag[1..]);
            var hash = new string(AllConflict || tag == "v3.0" ? 'B' : 'A', 64);
            var body = JsonSerializer.Serialize(new
            {
                tag_name = tag, draft = false, prerelease = false, html_url = $"https://github.com/example/app/releases/tag/{tag}",
                assets = new[] { new { state = "uploaded", name = "editor.exe", digest = $"sha256:{hash}",
                    browser_download_url = Invalid ? url + ".old" : url } }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent(body) });
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
