using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class BurnChainTests
{
    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    internal static async Task LinkedBurnChains()
    {
        foreach (var id in new[] { "Example.Runtime", "Test.Tools" }) await Exercise(id);
        var prior = Path.GetTempPath();
        var path = "";
        var result = await BurnChainPackage.RunIsolatedAsync((temp, ct) =>
        {
            path = temp;
            Check(path != prior && !Directory.EnumerateFileSystemEntries(path).Any() && Path.GetTempPath() == prior,
                "Unexpected adjacent files or process-wide temp change");
            return Task.FromResult(new ProcessResult(0, "", ""));
        }, default);
        Check(result.Success && !Directory.Exists(path), "Temporary directory not retired");
    }

    private static async Task Exercise(string id)
    {
        const string sid = "S-1-5-21-99-99-99-1001", client = WinGetScopeGuard.ReviewedClient;
        const string current = "5.2.1", next = "5.2.2";
        string GuidText() => Guid.NewGuid().ToString("B");
        string Hash(char digit) => new(digit, 64);
        var family = GuidText();
        var first = GuidText();
        var second = GuidText();
        string Display(string v) => id + " " + v;
        string Link(string v) => $"https://files.example.org/{v}/signed.exe";
        string Manifest(string version, string code, char sha)
        {
            string Variant(string scope, int all, string target, string elevation) => $"""
                - Architecture: x64
                  Scope: {scope}
                  InstallerUrl: {Link(version)}
                  InstallerSha256: {Hash(sha)}
                  ProductCode: '{code}'
                  InstallerSwitches:
                    Custom: InstallAllUsers={all} PrependPath=1
                    InstallLocation: {target}=<INSTALLPATH>
                  AppsAndFeaturesEntries:
                  - DisplayName: {Display(version)}
                    DisplayVersion: {version}.0
                    ProductCode: '{code}'
                    UpgradeCode: '{family}'
                """ + elevation;
            return $"PackageIdentifier: {id}\nPackageVersion: {version}\nInstallerType: burn\nUpgradeBehavior: install\nInstallers:\n" +
                Variant("user", 0, "DefaultJustForMeTargetDir", "") + "\n" +
                Variant("machine", 1, "DefaultAllUsersTargetDir", "\n  ElevationRequirement: elevatesSelf");
        }
        var previous = Manifest(current, first, 'A').Replace("\n  ElevationRequirement: elevatesSelf", "");
        var manifest = Manifest(next, second, 'B');
        Check(WinGetScopeGuard.DualBurnRecipe(WinGetInstallerMetadata.Parse(previous)!) is null,
            "Historical elevation omission accepted on target");
        var extra = manifest.Replace("InstallerSwitches:", "InstallerSwitches:\n    Upgrade: /other");
        Check(WinGetScopeGuard.DualBurnRecipe(WinGetInstallerMetadata.Parse(extra)!) is null, "Extra switches ignored");
        var installed = false;
        var wrongHash = false;
        var stale = false;
        var stalePath = false;
        var staleLauncher = false;
        var elevated = false;
        var split = true;
        var wrongPin = false;
        var architecture = "";
        var absent = false;
        var applications = 0;
        var inspections = 0;
        string Local() => @"ARP\User\X64\" + (installed ? second : first);
        var msiFamily = GuidText();
        BurnChain Chain(string v, string code) => new(code, family, id, Display(v), "Example", v + ".0",
            "signed.exe", @"C:\Program Files\Example", "Features", "Location", "exe|lib|path",
            [new(GuidText(), msiFamily, "Example Part", "1033")], [GuidText()], Hash('F'), family, v + ".0", "Verified");
        var old = Chain(current, first);
        var target = Chain(next, second);
        var replacement = target;
        WinGetCommand read = (a, ct, _) =>
        {
            ct.ThrowIfCancellationRequested();
            var v = installed ? next : current;
            if (a[0] == "upgrade" && !a.Contains("--help")) applications++;
            return Task.FromResult(new ProcessResult(0, a[0] switch
            {
                "--version" => client,
                "list" => $"{Display(v)} [{id}]\nVersion: {v}\nLocal Identifier: {Local()}\nInstalled Scope: User\nInstaller Category: exe\nOrigin Source: winget\n" +
                    (architecture.Length == 0 ? "" : $"Installed Architecture: {architecture}\n"),
                "show" when a.Contains("burn") && a.Contains("x64") =>
                    $"Found Example [{id}]\nVersion: {next}\nInstaller:\n  Installer Type: burn\n  Installer Url: {Link(next)}\n  Installer SHA256: {Hash(wrongHash && a.Contains("machine") ? 'A' : 'B')}\n",
                "pin" => wrongPin ? "unknown" : "There are no pins configured.",
                _ => throw new InvalidOperationException("Unexpected operation.")
            }, ""));
        };
        var guard = new WinGetScopeGuard(read, (_, v, _) => Task.FromResult<string?>(v == current ? previous : manifest),
            () => sid, (_, _) => "user", "x64", isAdministrator: () => elevated, windowsVersion: new Version(10, 0, 26100),
            readDisplayVersion: key => key == Local() ? (installed ? next : current) + ".0" : null,
            registrationExists: key => key == Local() || absent, hasSplitToken: () => split,
            readBurnPackage: (_, v, local, download, _) =>
            {
                inspections++;
                Check(local == (v == (installed ? next : current)), "Wrong cache checked");
                return Task.FromResult<BurnChain?>(v == current ? old : replacement);
            },
            readBurnInstallation: (chain, _) => chain.Product == (installed ? second : first) &&
                chain.Absent.Contains((installed ? old : target).Parts.Single().Code)
                ? new(Hash(stale ? '2' : installed ? '3' : '1'), Hash(stalePath ? '2' : '1'), Hash(staleLauncher ? '2' : '1')) : null);
        var item = new UpdateItem { Id = id, Name = Display(current), Source = "winget", Kind = UpdateKind.Software,
            InstalledVersion = current, AvailableVersion = next, WinGetClientVersion = client };
        Task<WinGetScopeBinding?> Bind() => guard.PrepareBurnChainAsync(item, manifest, true, default);
        Check(await guard.OfferBurnChainAsync(item, WinGetInstallerMetadata.Parse(manifest), default) && inspections == 0,
            "Inspection offered only, no automatic package reads");
        var b = await Bind() ?? throw new InvalidOperationException("Valid chain rejected");
        item.WinGetBinding = b;
        item.RemovalManifestSha256 = b.ManifestSha256;
        WinGetManifestSafetyService.ApplySafetyClassification(item, WinGetUpgradeSafety.RemovesPreviousVersion);
        Check(!item.IsSelected && item.RequiresRiskConfirmation && !HeadlessScanService.Map(item).CanInstall, "Missing consent");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan], SilentSoftwareInstall = true }, false);
        var row = UpdateCenter.InstallationSummaryRow.From(snapshot.Items.Single(), new UpdateCenter.InstallationSummaryHint(item));
        Check(row.Warning.Contains(WinGetScopeGuard.BurnNotice) && RunnerConsentPresentation.Describe(snapshot)
            .Contains(WinGetScopeGuard.BurnNotice), "Missing impact in summary");
        var args = WinGetService.BuildOperationArguments(plan, true);
        Check(args.Contains("--scope") && args.Contains("user") && args.Contains("--silent") &&
            args.Contains("burn") && args.Contains("x64") && args.Contains("--override") &&
            args.Contains(WinGetScopeGuard.BurnArguments) && !args.Contains("--force"), "Command constraints");
        Check(await guard.ValidateAsync(plan, default, args) is null && await guard.SingleDispatchStillCurrentAsync(plan, default),
            "Approved preflight rejected");
        Check(await guard.ValidateAsync(plan, default, args.SkipLast(2).ToArray()) is not null, "Lost machine constraint");
        Check(!WinGetScopeGuard.ValidBinding(b with { Scope = "machine" }) &&
            !WinGetScopeGuard.ValidBinding(b with { CopyEvidence = new("5.2.1") }), "Mixed binding accepted");
        wrongHash = true; Check(await Bind() is null, "Machine hash changed"); wrongHash = false;
        wrongPin = true; Check(await Bind() is null, "Pin unreadable"); wrongPin = false;
        elevated = true; Check(await Bind() is null, "Elevated session"); elevated = false;
        split = false; Check(await Bind() is null, "No split token"); split = true;
        architecture = "x86"; Check(await Bind() is null, "Wrong architecture"); architecture = "x64";
        absent = true; Check(await Bind() is null, "Target already present"); absent = false;
        foreach (var bad in new[] { target with { Layout = Hash('4') }, target with { Signer = "Other" },
            target with { Directory = "Other" }, target with { Features = "exe" }, target with { Parts = old.Parts } })
        {
            replacement = bad;
            Check(await Bind() is null, "Changed deployment contract");
        }
        replacement = target;
        stale = true; Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Stale components"); stale = false;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Old version accepted");
        installed = true; Check((await guard.VerifyAsync(plan)).Verified, "Updated chain not confirmed");
        stalePath = true; Check(!(await guard.VerifyAsync(plan)).Verified, "Changed PATH"); stalePath = false;
        staleLauncher = true; Check(!(await guard.VerifyAsync(plan)).Verified, "Changed launcher"); staleLauncher = false;
        absent = true; Check(!(await guard.VerifyAsync(plan)).Verified, "Old wrapper remains");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { await guard.PrepareBurnChainAsync(item, manifest, false, cts.Token); throw new InvalidOperationException("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        Check(applications == 0, "Installer reached");
    }
}
