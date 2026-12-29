using UpdateCenter.Models;
using UpdateCenter.Services;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

internal static class CompanionMsiTests
{
    private static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    internal static async Task LinkedPackages()
    {
        await CheckTransfers();
        await Exercise("Example.Tools", "SampleTools", "ExampleHost", "wix");
        await Exercise("Demo.Analysis", "DataViewer", "Monitor.Host", "msi");
    }

    private sealed class AssetHandler(byte[] data, string host, bool truncated) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri?.Host == "github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri($"https://{host}/asset") } });
            Check(request.RequestUri?.Host == "release-assets.githubusercontent.com", "Followed a foreign redirect.");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            if (truncated) response.Content.Headers.ContentLength = data.Length + 1;
            return Task.FromResult(response);
        }
    }

    private static async Task CheckTransfers()
    {
        const string cdn = "release-assets.githubusercontent.com";
        var uri = new Uri("https://github.com/example/package/releases/download/2.0.1/update.msi");
        var directory = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, Guid.NewGuid().ToString("N")));
        var path = Path.Combine(directory.FullName, "test.msi");
        var data = "Synthetic inspection only"u8.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(data));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        foreach (var test in new[] { "hash", "redirect", "truncated", "cancel", "success" })
        {
            using var client = new HttpClient(new AssetHandler(data, test == "redirect" ? "example.org" : cdn, test == "truncated"));
            try
            {
                await CompanionTarget.DownloadAsync(client, uri, path, test == "hash" ? new string('A',64) : digest,
                    test == "cancel" ? cts.Token : default);
                Check(test == "success" && File.ReadAllBytes(path).SequenceEqual(data), "Unexpected download result.");
                File.Delete(path);
            }
            catch (InvalidDataException) when (test is "hash" or "redirect" or "truncated") { }
            catch (OperationCanceledException) when (test == "cancel") { }
            Check(!directory.EnumerateFileSystemInfos().Any(), "Incomplete file was left behind.");
        }
    }

    private static async Task Exercise(string id, string app, string service, string type)
    {
        const string sid = "S-1-5-21-99-99-99-1001", version = "1.5.0.0", next = "2.0.1.0", release = "2.0.1";
        const string client = WinGetScopeGuard.ReviewedClient;
        string Code() => Guid.NewGuid().ToString("B").ToUpperInvariant();
        string Hash(char c) => new(c,64);
        var family = app + "_8wekyb3d8bbwe";
        var url = $"https://github.com/example/{app}/releases/download/{release}/update.msi";
        var before = Code(); var after = Code(); var upgrade = Code(); var oldPackage = Code(); var newPackage = Code();
        var manifest = $"""
            PackageIdentifier: {id}
            PackageVersion: {release}
            PackageFamilyName: {family}
            MinimumOSVersion: 10.0.19041.0
            Installers:
            - AppsAndFeaturesEntries:
              - InstallerType: msix
              Architecture: x64
              InstallerType: {type}
              ProductCode: '{after}'
              InstallerUrl: {url}
              InstallerSha256: {Hash('A')}
            - Architecture: x64
              InstallerType: msix
              ElevationRequirement: elevationRequired
              InstallerUrl: https://example.org/new.msixbundle
              InstallerSha256: {Hash('B')}
            """;
        CompanionFacts App(string v) => new(family, $"{app}_{v}_x64__8wekyb3d8bbwe", CompanionTarget.Publisher,
            v, "x64", Hash('1'), Hash('2'), Hash('3'), service, Hash('4'), app + @"\host.exe", 2);
        var msi = new MsiPackageFacts(after,newPackage,upgrade,next,"1033","x64","1","FAMILY",
            [new(upgrade,"0",null,"1033",257,null,"FAMILY")]);
        var receipt = new CompanionTarget(msi, App(next));
        var target = receipt;
        var installed = false; var stale = false; var pin = false; var wrong = false;
        string V() => installed ? next : version;
        string Local() => @"ARP\Machine\X64\" + (installed ? after : before);
        MsixPackageRegistration Reg() => new(App(V()).FullName,family,V(),"x64");
        CompanionInstallation Machine() => new(new(V(), MsiRegistration: new(installed ? after : before,4,"",V(),"1033",
            installed ? newPackage : oldPackage,"x64")), App(V()),Local());
        WinGetCommand read = (a,ct,_) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ProcessResult(0,a[0] switch
            {
                "--version" => client,
                "list" => $"{app} [{id}]\nVersion: {V()}\nLocal Identifier: MSIX\\{Reg().FullName}\nPackage Family Name: {family}\nInstaller Category: msix\nInstalled Architecture: X64\n",
                "show" when a.Contains(type) && !a.Contains("--scope") && a.Contains("x64") =>
                    $"Found {app} [{id}]\nVersion: {release}\nInstaller:\n  Installer Type: {type}\n  Installer Url: {url}\n  Installer SHA256: {Hash(wrong?'B':'A')}\n",
                "pin" => pin ? "unknown" : "There are no pins configured.",
                _ => throw new InvalidOperationException("Unexpected dispatch.")
            },""));
        };
        var guard = new WinGetScopeGuard(read,(_,_,_)=>Task.FromResult<string?>(manifest),()=>sid,(_,_)=>"","x64",
            windowsVersion:new Version(10,0,26100,0), isAdministrator:()=>false, hasSplitToken:()=>true,
            readMsixPackage:f=>f==family?Reg():null, readCompanionTarget:(_,_,_)=>Task.FromResult<CompanionTarget?>(target),
            readCompanion:(u,r,_)=>stale||u!=upgrade||r!=Reg()?null:Machine(), registrationExists:x=>x==Local(),
            matchesMsiFamily:(u,code,_,other)=>u==upgrade&&code==(installed?after:before)&&other=="");
        var item = new UpdateItem { Id=id, Name=app, Kind=UpdateKind.Software, InstalledVersion=version,
            AvailableVersion=release, Source="winget", WinGetClientVersion=client };
        Task<WinGetScopeBinding?> Bind() => guard.PrepareCompanionAsync(item,manifest,false,default);
        Check(await guard.OfferCompanionAsync(item,WinGetInstallerMetadata.Parse(manifest),default),"Missing inspection choice.");
        var binding = await Bind() ?? throw new InvalidOperationException("Matching MSI and MSIX rejected.");
        item.WinGetBinding=binding;
        item.RemovalManifestSha256=binding.ManifestSha256;
        WinGetManifestSafetyService.ApplySafetyClassification(item,WinGetUpgradeSafety.RemovesPreviousVersion);
        Check(!item.IsSelected && item.RequiresRiskConfirmation && !HeadlessScanService.Map(item).CanInstall &&
            item.ResultDetails.Contains(service),"Missing service warning, consent or LAN exclusion.");
        var plan=ElevatedUpdateRunner.ToPlanItem(item);
        var snapshot=RunnerPlanSnapshot.Create(new UpdatePlan{Items=[plan]},false);
        Check(snapshot.RequiresRiskAcknowledgement && snapshot.Items.Single().ToPlanItem().WinGetBinding==binding,"Lost pairing.");
        var summary = UpdateCenter.InstallationSummaryRow.From(snapshot.Items.Single(), new UpdateCenter.InstallationSummaryHint(item));
        Check(summary.Warning.Contains(WinGetScopeGuard.CompanionNotice(service)) &&
            RunnerConsentPresentation.Describe(snapshot).Contains(WinGetScopeGuard.CompanionNotice(service)),
            "The local and runner summaries must describe service interruption.");
        var args=WinGetService.BuildOperationArguments(plan,true);
        Check(args.Contains(type)&&args.Contains("--silent")&&!args.Contains("--scope")&&args.Contains("x64")&&
            args.Contains("ALLUSERS=1 MSIRMSHUTDOWN=2 REBOOT=ReallySuppress"),"Wrong targeting.");
        Check(await guard.ValidateAsync(plan,default,args) is null && await guard.SingleDispatchStillCurrentAsync(plan,default),"Rejected plan.");
        Check(await guard.ValidateAsync(plan,default,args.SkipLast(2).ToArray()) is not null,"Stripped custom arguments.");
        foreach(var changed in new[]{manifest.Replace("InstallerType: msix","InstallerType: exe"),
            manifest.Replace("Architecture: x64","Architecture: arm64"),manifest.Replace("InstallerUrl: https://github.com","InstallerUrl: https://unrelated.example"),
            manifest.Replace("ProductCode:", "Scope: user\n  ProductCode:"),manifest.Replace("ProductCode:", "UpgradeBehavior: uninstallPrevious\n  ProductCode:")})
            Check(await guard.PrepareCompanionAsync(item,changed,false,default) is null,"Unverified manifest accepted.");
        pin=true; Check(await Bind() is null,"Uncertain pin status."); pin=false;
        wrong=true; Check(await Bind() is null,"Catalog mismatch."); wrong=false;
        stale=true; Check(!await guard.SingleDispatchStillCurrentAsync(plan,default),"Stale service or MSIX."); stale=false;
        foreach(var altered in new[]{receipt with {Package=App(next) with {ContractSha256=Hash('5')}},
            receipt with {Msi=msi with {AllUsers="2"}},receipt with {Msi=msi with {UpgradeCode=Code()}},
            receipt with {Msi=msi with {Rules=[]}},receipt with {Package=App(next) with {Publisher="Other"}}})
        { target=altered; Check(await Bind() is null,"Invalid replacement accepted."); }
        target=receipt;
        Check(!(await guard.VerifyAsync(plan)).Verified,"Old version accepted.");
        installed=true;
        Check((await guard.VerifyAsync(plan)).Verified,"Joint postcondition failed.");
        stale=true;
        Check(!(await guard.VerifyAsync(plan)).Verified,"Missing linked registration.");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        try { await guard.PrepareCompanionAsync(item,manifest,false,cts.Token); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
    }
}
