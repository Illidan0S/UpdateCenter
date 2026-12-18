using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class MsixUpgradeTests
{
    private const string Id = "Microsoft.Outlook";
    private const string Name = "Outlook for Windows";
    private const string Family = "Microsoft.OutlookForWindows_8wekyb3d8bbwe";
    private const string Old = "1.2026.617.600";
    private const string Target = "1.2026.812.100";
    private const string Sid = "S-1-5-21-123-456-789-1001";
    private const string Client = "v1.30.310";
    private const string CatalogShow = """
        Trovato Outlook for Windows [Microsoft.Outlook]
        Versione: 1.2026.812.100
        Descrizione: Calendar
        Programma di installazione:
          Tipo di programma di installazione: msix
          URL del programma di installazione: https://res.cdn.office.net/test/Microsoft.OutlookForWindows_x64.msix
          SHA256 del programma di installazione: 6ecda66ea1d53ef127b85d92148392db0ed94fd8df0e7bda6bdf1b1c43e9f95a
        """;
    private const string Manifest = """
        PackageIdentifier: Microsoft.Outlook
        PackageVersion: 1.2026.812.100
        Installers:
        - Architecture: x64
          InstallerType: msix
          MinimumOSVersion: 10.0.19041.0
          PackageFamilyName: Microsoft.OutlookForWindows_8wekyb3d8bbwe
          InstallerUrl: https://res.cdn.office.net/test/Microsoft.OutlookForWindows_x64.msix
          InstallerSha256: 6ecda66ea1d53ef127b85d92148392db0ed94fd8df0e7bda6bdf1b1c43e9f95a
        """;
    private static readonly Version WindowsVersion = new(10, 0, 26100, 0);
    private static string Full(string version) => $"Microsoft.OutlookForWindows_{version}_x64__8wekyb3d8bbwe";
    private static WinGetScopeBinding Bound() => new("user", @"MSIX\" + Full(Old), Sid, Client,
        WinGetScopeGuard.Digest(Manifest), "msix", "x64", "Safe", RegisteredInstallerCategory: "msix");

    internal static async Task RunAsync()
    {
        await DifferentPayloadInWinGetIndexCannotDispatch();
        RegisteredOutlookPassesRequirements();
        await ExactPackageAndUserReachDispatch();
        await ServicingClientRequiresItsNativeContract();
        await UnsafeOrAmbiguousManifestsStayManual();
        await ChangedRegistrationOrManifestStopsDispatch();
        await VerificationRequiresTargetRegistration();
        Console.WriteLine("PASS MSIX requirements, exact dispatch, excluded variants, preflight drift and Windows registration verification.");
    }

    private static async Task DifferentPayloadInWinGetIndexCannotDispatch()
    {
        foreach (var changed in new[] {
                     CatalogShow.Replace("6ecda6", "aaaaaa"),
                     CatalogShow.Replace("/test/", "/other/"),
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
                     Manifest.Replace("6ecda66ea1d53ef127b85d92148392db0ed94fd8df0e7bda6bdf1b1c43e9f95a", "missing"),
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
        public MsixPackageRegistration? Registered = Package(Old);
        public List<string[]> Dispatches { get; } = [];
        public static MsixPackageRegistration Package(string version) => new(Full(version), Family, version, "x64");
        public WinGetScopeGuard Guard() => new(Execute, (_, _, _) => Task.FromResult<string?>(ManifestText),
            () => User, (_, _) => "", "x64", isAdministrator: () => Admin, windowsVersion: WindowsVersion,
            readMsixPackage: pfn => pfn == Family ? Registered : null);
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
