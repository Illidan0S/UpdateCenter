using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class MsixUpgradeTests
{
    private const string Id = "Microsoft.Outlook";
    private const string Name = "Outlook for Windows";
    private const string Family = "Microsoft.OutlookForWindows_8wekyb3d8bbwe";
    private const string Old = "1.2024.1002.100";
    private const string Target = "1.2026.1201.200";
    private const string Sid = "S-1-5-21-123-456-789-1001";
    private const string Client = "v1.30.310";
    private const string CatalogShow = """
        Trovato Outlook for Windows [Microsoft.Outlook]
        Versione: 1.2026.1201.200
        Descrizione: Calendar
        Programma di installazione:
          Tipo di programma di installazione: msix
          URL del programma di installazione: https://res.cdn.office.net/nativehost/5mttl/installer/v2/1.2026.1201.200/Microsoft.OutlookForWindows_x64.msix
          SHA256 del programma di installazione: 5728ae7010c4755fd36a07efdb1bc5cab878c40c1f97cdb96d754afb8343a2eb
        """;
    private const string Manifest = """
        PackageIdentifier: Microsoft.Outlook
        PackageVersion: 1.2026.1201.200
        Capabilities:
        - internetClient
        - systemAIModels
        RestrictedCapabilities:
        - packageManagement
        - runFullTrust
        - unvirtualizedResources
        UpgradeBehavior: install
        Installers:
        - Architecture: x64
          InstallerType: msix
          MinimumOSVersion: 10.0.19041.0
          PackageFamilyName: Microsoft.OutlookForWindows_8wekyb3d8bbwe
          InstallationMetadata:
            DefaultInstallLocation: '%ProgramFiles%\WindowsApps\Microsoft.OutlookForWindows_1.2026.1201.200_x64__8wekyb3d8bbwe'
          InstallerUrl: https://res.cdn.office.net/nativehost/5mttl/installer/v2/1.2026.1201.200/Microsoft.OutlookForWindows_x64.msix
          InstallerSha256: 5728AE7010C4755FD36A07EFDB1BC5CAB878C40C1F97CDB96D754AFB8343A2EB
        """;
    private static readonly Version WindowsVersion = new(10, 0, 26100, 0);
    private static string Full(string version) => $"Microsoft.OutlookForWindows_{version}_x64__8wekyb3d8bbwe";
    private static WinGetScopeBinding Bound() => new("user", @"MSIX\" + Full(Old), Sid, Client,
        WinGetScopeGuard.Digest(Manifest), "msix", "x64", "Safe", RegisteredInstallerCategory: "msix");

    internal static async Task RunAsync()
    {
        await OutlookCapabilityContinuity();
        await DifferentPayloadInWinGetIndexCannotDispatch();
        RegisteredOutlookPassesRequirements();
        await ExactPackageAndUserReachDispatch();
        await ServicingClientRequiresItsNativeContract();
        await UnsafeOrAmbiguousManifestsStayManual();
        await ChangedRegistrationOrManifestStopsDispatch();
        await VerificationRequiresTargetRegistration();
        Console.WriteLine("PASS MSIX requirements, exact dispatch, excluded variants, preflight drift and Windows registration verification.");
    }

    private static async Task OutlookCapabilityContinuity()
    {
        var installer = Manifest[Manifest.IndexOf("- Architecture:", StringComparison.Ordinal)..];
        var merged = Manifest + "\n" + installer.Replace("x64", "x86") + "\n" + installer.Replace("x64", "arm64") +
            "\nManifestType: merged\nManifestVersion: 1.28.0\n";
        var projected = WinGetMergedManifest.ForInspection(merged, Id, Target)
            ?? throw new InvalidOperationException("The merged Outlook manifest could not be inspected.");
        var f = new Fixture { ManifestText = projected };
        var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
            WinGetManifestSafetyService.ParseUpgradeSafety(projected), 0, WinGetManifestSafetyService.ParseInstallerScope(projected), projected)),
            _ => f.Guard(), (_, _) => "", "x64", () => false);
        var item = new UpdateItem { Id = Id, Name = Name, InstalledVersion = Old, AvailableVersion = Target,
            Kind = UpdateKind.Software, Source = "winget", WinGetClientVersion = Client };
        await safety.ApplyAsync([item], default, f.Execute);
        Check(item.CanInstall && item.WinGetBinding is { InstallerType: "msix", Scope: "user", Architecture: "x64" },
            "The reviewed Outlook recipe failed the scan: " + item.ResultDetails);
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(await f.Guard().ValidateAsync(plan) is null && await f.Guard().SingleDispatchStillCurrentAsync(plan, default),
            "MSIX preflight or dispatch lost the reviewed copy.");
        foreach (var invalid in new[] {
            LocalManifest.Replace(Old, Target), LocalManifest.Replace("x64", "x86"),
            LocalManifest.Replace("Microsoft.OutlookForWindows", "Other.Mail"),
            LocalManifest.Replace("CN=Microsoft", "CN=Other"),
            LocalManifest.Replace("packageManagement", "allowElevation"),
            LocalManifest.Replace("packageManagement", "runFullTrust"),
            LocalManifest.Replace("restrictedcapabilities", "wrongnamespace"),
            LocalManifest.Replace("</Capabilities>", "<r:Capability Name=\"broadFileSystemAccess\"/></Capabilities>"),
            LocalManifest.Replace("</Package>", "<Capabilities/></Package>"),
            "<!DOCTYPE Package [<!ENTITY x 'test'>]>" + LocalManifest, "<Package", ""
        })
        {
            f.RegisteredXml = invalid;
            Check((await f.Plan()).WinGetBinding is null && await f.Guard().ValidateAsync(plan) is not null &&
                !await f.Guard().SingleDispatchStillCurrentAsync(plan, default), "Unproven local Outlook capabilities were accepted.");
        }
        f.Version = Target;
        f.Registered = Fixture.Package(Target);
        f.RegisteredXml = LocalManifest.Replace(Old, Target).Replace("packageManagement", "allowElevation");
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "A new privilege verified as the approved update.");
        f.RegisteredXml = LocalManifest.Replace(Old, Target).Replace("</Capabilities>", "<Capability Name=\"systemAIModels\"/></Capabilities>");
        Check((await f.Guard().VerifyAsync(plan)).Verified, "The registered Outlook upgrade did not verify.");

        foreach (var invalid in new[] {
            projected.Replace("packageManagement", "anotherPrivilege"), projected.Replace("packageManagement", "runFullTrust"),
            projected.Replace("- runFullTrust", "- runFullTrust\n- broadFileSystemAccess"),
            projected.Replace("systemAIModels", "documentsLibrary"),
            projected.Replace("- systemAIModels", "- systemAIModels\n# extra\n- documentsLibrary"),
            projected.Replace("%ProgramFiles%", "%TEMP%"),
            projected.Replace("  InstallationMetadata:", "  InstallationMetadata:\n    Files: []"),
            projected.Replace("arm64.msix", "x86.msix"), projected.Replace("/nativehost/", "/other/"),
            projected.Replace("res.cdn.office.net", "res.cdn.office.net.example.invalid")
        })
        {
            var changed = new Fixture { ManifestText = invalid,
                ShowOutput = CatalogShow.Replace("/nativehost/", invalid.Contains("/other/") ? "/other/" : "/nativehost/")
                    .Replace("res.cdn.office.net", invalid.Contains("example.invalid") ? "res.cdn.office.net.example.invalid" : "res.cdn.office.net") };
            Check(invalid != projected && (await changed.Plan()).WinGetBinding is null, "An unreviewed Outlook variant was bound.");
        }
        var other = WinGetInstallerMetadata.Parse(Manifest.Replace("Microsoft.Outlook", "Vendor.Mail"))!;
        var otherBinding = Bound() with { LocalId = Bound().LocalId.Replace("Microsoft.Outlook", "Vendor.Mail") };
        Check(!WinGetScopeGuard.MsixRequirementsMatch(other, otherBinding, WindowsVersion) &&
            WinGetScopeGuard.MsixRequirementsMatch(other with { Installers = [other.Installers.Single() with { RestrictedCapabilities = [] }] },
                otherBinding, WindowsVersion), "The Outlook exception affected other MSIX families.");
    }

    private const string LocalManifest = """
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
            xmlns:r="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
          <Identity Name="Microsoft.OutlookForWindows" ProcessorArchitecture="x64" Version="1.2024.1002.100"
            Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" />
          <Capabilities>
            <r:Capability Name="runFullTrust" />
            <r:Capability Name="unvirtualizedResources" />
            <r:Capability Name="packageManagement" />
            <r:Capability Name="internetClient" />
          </Capabilities>
        </Package>
        """;

    private static async Task DifferentPayloadInWinGetIndexCannotDispatch()
    {
        foreach (var changed in new[] {
                     CatalogShow.Replace("5728ae", "aaaaaa"),
                     CatalogShow.Replace("/nativehost/", "/other/"),
                     CatalogShow.Replace("Versione: " + Target, "Versione: 2.0.0.0"),
                     CatalogShow.Replace("[Microsoft.Outlook]", "[Other.Application]"),
                     CatalogShow.Replace(": msix", ": exe"),
                     CatalogShow.Replace("  URL del programma", "  URL del programma di installazione: https://other.invalid/altered.msix\n  URL del programma"),
                     CatalogShow.Replace("Programma di installazione:", "Note sulla versione:"),
                     CatalogShow + "\nProgramma di installazione:",
                     ""
                 })
        {
            var f = new Fixture();
            var plan = await f.Plan();
            Check(plan.WinGetBinding is not null, "Missing approved MSIX binding.");
            f.ShowOutput = changed;
            Check(WinGetService.Upgrade(plan, true, f.Execute, f.Guard()).PreflightRejected && f.Dispatches.Count == 0,
                "The WinGet index changed or was ambiguous but Outlook dispatched.");
            Check((await f.Plan()).WinGetBinding is null, "The scan accepted a contradictory catalog payload.");
        }
    }

    private static void RegisteredOutlookPassesRequirements()
    {
        var result = WinGetScopeGuard.AssessRequirements(WinGetInstallerMetadata.Parse(Manifest),
            Id, Target, "x64", "user", Bound(), WindowsVersion);
        Check(result.CanContinue, "A registered Outlook MSIX package was rejected before dispatch.");
    }

    private static async Task ExactPackageAndUserReachDispatch()
    {
        var f = new Fixture();
        var plan = await f.Plan();
        Check(plan.WinGetBinding == Bound(), "The scan did not bind the same MSIX package and user.");
        var localItem = new RunnerPlanItem(plan).ToUpdateItem();
        Check(!HeadlessScanService.Map(localItem).CanInstall && localItem.CanInstall,
            "The remote selection must exclude a local-user MSIX binding and preserve local eligibility.");
        var result = WinGetService.Upgrade(plan, true, f.Execute, f.Guard());
        Check(result.Success && f.Dispatches.Count == 1, "The simulated upgrade was not dispatched exactly once.");
        var args = f.Dispatches.Single();
        foreach (var (flag, value) in new[] { ("--id", Id), ("--source", "winget"), ("--version", Target),
                     ("--scope", "user"), ("--installer-type", "msix"), ("--architecture", "x64") })
        {
            var i = Array.IndexOf(args, flag);
            Check(i >= 0 && i + 1 < args.Length && args[i + 1] == value, "Missing approved WinGet constraint " + flag);
        }
        Check(args[0] == "upgrade" && args.Contains("--exact") && !args.Contains("--force"), "Unconstrained MSIX upgrade.");
        Check(WinGetService.RunInteractive(plan, f.Execute, f.Guard()).PreflightRejected && f.Dispatches.Count == 1,
            "MSIX entered an interactive fallback.");
        plan.WinGetBinding = null;
        Check(WinGetService.Upgrade(plan, true, f.Execute, f.Guard()).PreflightRejected && f.Dispatches.Count == 1,
            "Removing the package proof enabled legacy dispatch.");
    }

    private static async Task UnsafeOrAmbiguousManifestsStayManual()
    {
        const string url = "  InstallerUrl:";
        var mixed = Manifest + "\n- Architecture: x64\n  InstallerType: exe\n  Scope: user";
        Check(!WinGetScopeGuard.AssessRequirements(WinGetInstallerMetadata.Parse(mixed), Id, Target, "x64", "").CanContinue,
            "An unbound mixed catalog was reported as eligible without an MSIX or exact EXE route.");
        foreach (var invalid in new[] {
                     Manifest.Replace(Family, "Other.Mail_8wekyb3d8bbwe"),
                     Manifest.Replace("  PackageFamilyName:", "  PackageFamilyName: Other.Mail_8wekyb3d8bbwe\n  PackageFamilyName:"),
                     Manifest.Replace(url, "  RestrictedCapabilities:\n  - packagedServices\n" + url),
                     Manifest + "\nCapabilities:\n- allowElevation",
                     Manifest.Replace(url, "  Dependencies:\n    PackageDependencies:\n    - PackageIdentifier: Vendor.Extra\n" + url),
                     Manifest.Replace(url, "  ElevationRequirement: elevationRequired\n" + url),
                     Manifest.Replace("Architecture: x64", "Architecture: x86", StringComparison.Ordinal),
                     Manifest.Replace("10.0.19041.0", "10.0.30000.0"),
                     Manifest.Replace("  InstallerUrl:", "  UpgradeBehavior: uninstallPrevious\n  InstallerUrl:"),
                     Manifest.Replace("5728AE7010C4755FD36A07EFDB1BC5CAB878C40C1F97CDB96D754AFB8343A2EB", "missing"),
                     mixed,
                     Manifest + Manifest[Manifest.IndexOf("\n- Architecture:", StringComparison.Ordinal)..],
                     Manifest.Replace($"PackageVersion: {Target}", $"PackageVersion: {Old}")
                 })
        {
            Check(invalid != Manifest, "The negative MSIX fixture did not change the manifest.");
            var f = new Fixture { ManifestText = invalid };
            Check((await f.Plan()).WinGetBinding is null, "Unverified or competing manifest was accepted: " + invalid);
        }
    }

    private static async Task ServicingClientRequiresItsNativeContract()
    {
        var f = new Fixture { ClientVersion = "v1.29.380" };
        var plan = await f.Plan();
        Check(plan.WinGetBinding?.ClientVersion == "v1.29.380", "The laptop servicing client could not bind Outlook.");
        Check(WinGetService.Upgrade(plan, true, f.Execute, f.Guard()).Success && f.Dispatches.Count == 1,
            "A compatible servicing client could not dispatch the bound package.");
        f.HelpAvailable = false;
        Check(WinGetService.Upgrade(plan, true, f.Execute, f.Guard()).PreflightRejected && f.Dispatches.Count == 1,
            "The MSIX package dispatched after the client stopped advertising its required options.");
        Check((await f.Plan()).WinGetBinding is null, "MSIX was offered without a valid servicing client contract.");
    }

    private static async Task ChangedRegistrationOrManifestStopsDispatch()
    {
        foreach (var change in new Action<Fixture>[] {
                     f => f.User = "S-1-5-21-321-654-987-1001", f => f.Registered = null,
                     f => f.Registered = f.Registered! with { Architecture = "x86" },
                     f => f.Registered = f.Registered! with { FullName = Full(Target) },
                     f => f.Registered = f.Registered! with { Version = Target },
                     f => f.ManifestText += "\n# manifest replaced", f => f.Admin = true,
                     f => f.ExtraDetails = "Identificatore locale: MSIX\\" + Full(Old),
                     f => f.ScopedVersion = Target
                 })
        {
            var f = new Fixture();
            var plan = await f.Plan();
            Check(plan.WinGetBinding is not null, "Missing initial binding.");
            change(f);
            Check(WinGetService.Upgrade(plan, true, f.Execute, f.Guard()).PreflightRejected && f.Dispatches.Count == 0,
                "Evidence changed but an MSIX dispatch was allowed.");
        }
    }

    private static async Task VerificationRequiresTargetRegistration()
    {
        var f = new Fixture();
        var plan = await f.Plan();
        f.Version = Target;
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "WinGet alone was accepted as proof.");
        f.Registered = Fixture.Package(Target);
        var verified = await f.Guard().VerifyAsync(plan);
        Check(verified.Verified && verified.IsDefinitive && verified.Status == UpdateVerificationStatuses.Verified,
            "Windows and WinGet agree on the target, but verification failed.");
        f.User = "S-1-5-21-321-654-987-1001";
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "A different account verified the package.");
    }

    private sealed class Fixture
    {
        public string ManifestText = Manifest, User = Sid, Version = Old, ExtraDetails = "", ClientVersion = Client, ShowOutput = CatalogShow;
        public string? ScopedVersion;
        public bool Admin, HelpAvailable = true;
        public string? RegisteredXml;
        public MsixPackageRegistration? Registered = Package(Old);
        public List<string[]> Dispatches { get; } = [];
        public static MsixPackageRegistration Package(string version) => new(Full(version), Family, version, "x64");
        public WinGetScopeGuard Guard() => new(Execute, (_, _, _) => Task.FromResult<string?>(ManifestText),
            () => User, (_, _) => "", "x64", isAdministrator: () => Admin, windowsVersion: WindowsVersion,
            readMsixPackage: pfn =>
            {
                if (pfn != Family || Registered is not { } package) return null;
                var xml = RegisteredXml ?? LocalManifest.Replace(Old, package.Version);
                using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
                return package.MatchesOutlookManifest(input) ? package : null;
            });
        public async Task<PlanItem> Plan()
        {
            var item = new UpdateItem { Id = Id, Name = Name, InstalledVersion = Old, AvailableVersion = Target,
                Kind = UpdateKind.Software, Source = "winget", WinGetClientVersion = ClientVersion };
            item.WinGetBinding = await Guard().PrepareAsync(item, ManifestText, default);
            return ElevatedUpdateRunner.ToPlanItem(item);
        }

        public Task<ProcessResult> Execute(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            if (args is ["--version"]) return Task.FromResult(new ProcessResult(0, ClientVersion, ""));
            if (args is [var command, "--help"]) return Task.FromResult(new ProcessResult(HelpAvailable ? 0 : 1,
                WinGetClientCompatibilityTests.Help(command, ClientVersion), ""));
            if (args is ["show", "--id", Id, "--exact", "--source", "winget", "--version", Target,
                "--scope", "user", "--architecture", "x64", "--installer-type", "msix", "--disable-interactivity", "--nowarn"])
                return Task.FromResult(new ProcessResult(0, ShowOutput, ""));
            if (args[0] == "list" && args.Contains("--details") && args.Contains(Id))
            {
                var v = args.Contains("--scope") ? ScopedVersion ?? Version : Version;
                return Task.FromResult(new ProcessResult(0, $"{Name} [{Id}]\nVersione: {v}\n" +
                    $"Identificatore locale: MSIX\\{Full(v)}\nNome della famiglia di pacchetti: {Family.ToLowerInvariant()}\n" +
                    "Categoria programma di installazione: msix\nArchitettura installata: X64\n" + ExtraDetails, ""));
            }
            if (args[0] == "upgrade")
            {
                Dispatches.Add(args.ToArray());
                return Task.FromResult(new ProcessResult(0, "", ""));
            }
            throw new InvalidOperationException("Unexpected command " + string.Join(' ', args));
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
