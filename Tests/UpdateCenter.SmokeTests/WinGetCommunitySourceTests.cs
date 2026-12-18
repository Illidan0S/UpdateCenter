using UpdateCenter.Services;

internal static class WinGetCommunitySourceTests
{
    internal const string Official = """
            {"Arg":"https://cdn.winget.microsoft.com/cache","Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Name":"winget","TrustLevel":["Trusted","StoreOrigin"],"Type":"Microsoft.PreIndexed.Package"}
            """;

    internal static async Task RunAsync()
    {
        const string official = Official;
        var current = official;
        int count = 0;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            if (!args.SequenceEqual(new[] { "source", "export", "--name", "winget", "--disable-interactivity", "--nowarn" }))
                throw new InvalidOperationException("Unexpected source query.");
            Interlocked.Increment(ref count);
            return Task.FromResult(new ProcessResult(0, current, ""));
        }

        using (WinGetCommunitySource.Observe(Read, default))
        {
            var checks = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => WinGetCommunitySource.IsCurrentAsync(default)));
            if (count != 1 || checks.Contains(false)) throw new InvalidOperationException("Expected one verified source for the scan.");
        }
        foreach (var invalid in new[] { official.Replace("cdn.winget.microsoft.com","example.invalid"), official.Replace("StoreOrigin","Unknown"),
            official.Replace("Microsoft.PreIndexed.Package", "Microsoft.Rest"), official.Replace("Microsoft.Winget.Source", "Contoso.Source"),
            official.Replace("\"Name\":", "\"Name\":\"evil\",\"Name\":"), official + official, "{}", "[]" })
        {
            current = invalid;
            using var scope = WinGetCommunitySource.Observe(Read, default);
            if (await WinGetCommunitySource.IsCurrentAsync(default)) throw new InvalidOperationException("Unverified or ambiguous WinGet source admitted.");
        }
        current = official;
        using (WinGetCommunitySource.Observe(Read, default))
        {
            if (!await WinGetCommunitySource.IsCurrentAsync(default)) throw new InvalidOperationException("Source preflight failed.");
            current = official.Replace("Microsoft.PreIndexed.Package", "Microsoft.Rest");
            if (!(await WinGetCommunitySource.DispatchAsync(Read, ["upgrade", "--id", "Fixture.Example"], default, TimeSpan.Zero)).PreflightRejected)
                throw new InvalidOperationException("Changed source dispatched after a successful preflight.");
        }
        var raw = "original reviewed manifest";
        var plan = new UpdateCenter.Models.PlanItem { Id = "Fixture.App", AvailableVersion = "2.0",
            WinGetVerification = new("", "", "user", "x64", "", WinGetScopeGuard.Digest(raw), "", "") };
        var reads = 0;
        Task<string?> Probe(string id, string v, CancellationToken ct) { reads++; return Task.FromResult<string?>(raw); }
        var historical = await DeferredWinGetVerification.ReadApprovedAsync(plan, plan.Id, "2.0", default,
            (_, _, _) => Task.FromResult<string?>("merged form"), Probe);
        if (historical != raw || reads != 1) throw new InvalidOperationException("Lost a historical verification receipt.");
        raw = "changed signed installer";
        if (await DeferredWinGetVerification.ReadApprovedAsync(plan, plan.Id, "2.0", default, Probe, Probe) is not null)
            throw new InvalidOperationException("Reconciled a different historical manifest.");
        if (count != 11) throw new InvalidOperationException("The next preflight did not refresh the source.");
    }
}
