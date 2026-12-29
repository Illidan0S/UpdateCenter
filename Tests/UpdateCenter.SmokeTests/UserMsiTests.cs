using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class UserMsiTests
{
    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    internal static async Task PersonalInstallations()
    {
        await Exercise("Sample.Suite", "Sample Tools", "wix");
        await Exercise("Demo.Editor", "Demo Editor", "msi");
    }

    private static async Task Exercise(string id, string name, string kind)
    {
        const string user = "S-1-5-21-99-99-99-1001", client = WinGetScopeGuard.ReviewedClient;
        const string installed = "1.1.0", offered = "1.2.0", current = "1.1.140.0", proposed = "1.2.101.0";
        string GuidText() => Guid.NewGuid().ToString("B").ToUpperInvariant();
        string Hash(char digit) => new(digit,64);
        var before = GuidText(); var after = GuidText(); var upgrade = GuidText(); var legacy = GuidText();
        var package = GuidText(); var replacement = GuidText();
        string Link(string version) => $"https://files.example.org/{version}/signed.msi";
        string Manifest(string version, string code, string display, char sha) => $"""
            PackageIdentifier: {id}
            PackageVersion: {version}
            Scope: machine
            InstallerType: {kind}
            ProductCode: '{code}'
            AppsAndFeaturesEntries:
            - DisplayName: {name}
              DisplayVersion: {display}
              ProductCode: '{code}'
              UpgradeCode: '{upgrade}'
            UpgradeBehavior: install
            Installers:
            - Architecture: x86
              InstallerUrl: {Link(version)}
              InstallerSha256: {Hash(sha)}
            """;
        var old = Manifest(installed, before, current, 'A');
        var manifest = Manifest(offered, after, proposed, 'B');
        UserMsiDatabase Db(string product, string pack, string display) => new(
            new(product, pack, upgrade, display, "1033", "x86", "", "UPGRADE;DOWNGRADE;REMOVE_OLD",
                [new(upgrade, "0.0.0", display, null, 256, null, "UPGRADE"),
                 new(upgrade, display, null, null, 2, null, "DOWNGRADE"),
                 new(legacy, "0.0.0", null, null, 256, null, "REMOVE_OLD")]),
            name, "Example Corporation", @"Programs\Example", Hash('1'), [legacy], []);
        var source = Db(before, package, current);
        var target = new UserMsiTarget("Trusted Publisher", Db(after, replacement, proposed));
        var targetRead = target;
        var rules = target.Database.Facts.Rules;
        Check(MsiPackageReader.MatchesRemovalProperties("UPGRADE or REMOVE_OLD", rules), "Missing OR proof");
        foreach (var bad in new[] { null, "UPGRADE", "UPGRADE OR DOWNGRADE", "UPGRADE AND REMOVE_OLD",
                     "UPGRADE OR UPGRADE", "UPGRADE or REMOVE_OLD or EXTRA", "NOT UPGRADE OR REMOVE_OLD" })
            Check(!MsiPackageReader.MatchesRemovalProperties(bad, rules), "Unexpected condition");
        var done = false; var stale = false; var elevated = false; var pinned = false;
        var legacyPresent = false; var wrong = false; var otherScope = false; var orphan = "";
        string Local() => @"ARP\Machine\X86\" + (done ? after : before);
        UserMsiInstallation Copy() => new(new(done ? after : before, otherScope ? 4 : 2, otherScope ? "" : user,
            done ? proposed : current, "1033", done ? replacement : package, "x86"), "Trusted Publisher",
            Hash(done ? '3' : stale ? '4' : '2'), done ? target.Database : source);
        WinGetCommand read = (a, ct, _) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ProcessResult(0, a[0] switch
            {
                "--version" => client,
                "list" => $"{name} [{id}]\nVersion: {(done ? offered : installed)}\nLocal Identifier: {Local()}\nInstalled Scope: Machine\nInstaller Category: msi\nInstalled Architecture: X86\nOrigin Source: winget\n",
                "show" when a.Contains(kind) && a.Contains("x86") =>
                    $"Found {name} [{id}]\nVersion: {offered}\nInstaller:\n  Installer Type: {kind}\n  Installer Url: {Link(offered)}\n  Installer SHA256: {Hash(wrong && !a.Contains("--scope") ? 'A':'B')}\n",
                "pin" => pinned ? "unknown" : "There are no pins configured.",
                _ => throw new InvalidOperationException("Unexpected operation.")
            }, ""));
        };
        var guard = new WinGetScopeGuard(read, (_,v,_) => Task.FromResult<string?>(v==installed ? old : manifest),
            () => user, (_,_) => "machine", "x64", isAdministrator: () => elevated, windowsVersion: new Version(10,0,26100,0),
            readCopyEvidence: _ => null, registrationExists: key => key == Local() || key == orphan,
            matchesMsiFamily: (f,p,absent,extra) => f==upgrade && p==(done?after:before) && absent==(done?before:after) &&
                (extra=="" || extra==legacy && !legacyPresent),
            readUserMsi: (key,_,_,_) => key==Local() ? Copy() : null,
            readUserMsiTarget: (_,_) => Task.FromResult<UserMsiTarget?>(targetRead));
        var item = new UpdateItem { Id=id, Name=name, Source="winget", Kind=UpdateKind.Software,
            InstalledVersion=installed, AvailableVersion=offered, WinGetClientVersion=client };
        Task<WinGetScopeBinding?> Bind() => guard.PrepareAsync(item, manifest, default);
        var b = await Bind() ?? throw new InvalidOperationException("Valid per-user MSI rejected");
        item.WinGetBinding=b;
        item.RemovalManifestSha256=b.ManifestSha256;
        WinGetManifestSafetyService.ApplySafetyClassification(item, WinGetUpgradeSafety.RemovesPreviousVersion);
        Check(b.Scope=="user" && b.UserMsi!=null && !item.IsSelected && item.RequiresRiskConfirmation &&
            !HeadlessScanService.Map(item).CanInstall, "Missing consent or scope");
        var plan=ElevatedUpdateRunner.ToPlanItem(item);
        var snapshot=RunnerPlanSnapshot.Create(new UpdatePlan { Items=[plan], SilentSoftwareInstall=true }, false);
        var row=UpdateCenter.InstallationSummaryRow.From(snapshot.Items.Single(),new UpdateCenter.InstallationSummaryHint(item));
        Check(row.Warning.Contains(WinGetScopeGuard.UserMsiNotice) && RunnerConsentPresentation.Describe(snapshot)
            .Contains(WinGetScopeGuard.UserMsiNotice), "Missing impact in summary");
        var args=WinGetService.BuildOperationArguments(plan, true);
        Check(args.Contains("--silent") && !args.Contains("--scope") && args.Contains("--custom") &&
            args.Contains("ALLUSERS=\"\" MSIRMSHUTDOWN=2 REBOOT=ReallySuppress") && args.Contains(kind) && args.Contains("x86"),
            "Unsafe scope or switches");
        Check(await guard.ValidateAsync(plan,default,args) is null && await guard.SingleDispatchStillCurrentAsync(plan,default),
            "Approved preflight rejected");
        Check(await guard.ValidateAsync(plan,default,args.SkipLast(2).ToArray()) is not null, "Lost user constraint");
        Check(!WinGetScopeGuard.ValidBinding(b with { UserMsi=null }) &&
            !WinGetScopeGuard.ValidBinding(b with { Scope="machine" }), "Binding accepted after stripping user scope");
        elevated=true; Check(await Bind() is null, "Elevated session"); elevated=false;
        wrong=true; Check(await Bind() is null, "Unscoped hash changed"); wrong=false;
        pinned=true; Check(await Bind() is null, "Unresolved pin"); pinned=false;
        legacyPresent=true; Check(await Bind() is null, "Other family present"); legacyPresent=false;
        otherScope=true; Check(await Bind() is null, "Changed context"); otherScope=false;
        stale=true; Check(!await guard.SingleDispatchStillCurrentAsync(plan,default), "File drift"); stale=false;
        orphan=@"ARP\User\X86\"+after; Check(await Bind() is null, "Orphan target"); orphan="";
        foreach (var bad in new[] { target with { Signer="Other" },
            target with { Database=target.Database with { LayoutDigest=Hash('7') } },
            target with { Database=target.Database with { RelativeDirectory=@"Programs\Other" } },
            target with { Database=target.Database with { Facts=target.Database.Facts with { AllUsers="1" } } } })
        {
            targetRead=bad;
            Check(await Bind() is null,"Unverified replacement");
        }
        targetRead=target;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Old version accepted");
        done=true;
        Check((await guard.VerifyAsync(plan)).Verified, "Joint post-install proof rejected");
        orphan=@"ARP\Machine\X64\"+before;
        Check(!(await guard.VerifyAsync(plan)).Verified,"Old ARP in different view");
        orphan=""; otherScope=true;
        Check(!(await guard.VerifyAsync(plan)).Verified,"Machine registration accepted after update");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        try { await guard.PrepareAsync(item,manifest,cts.Token); throw new InvalidOperationException("Ignored cancellation"); }
        catch (OperationCanceledException) { }
    }
}
