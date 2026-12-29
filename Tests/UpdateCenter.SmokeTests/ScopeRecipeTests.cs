using System.Text.Json;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class ScopeRecipeTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001";
    internal static Task RunAsync() =>
        RunCasesAsync([ExactCopyAndContext, RegisteredExeWithMsiAlternative, WrongCopyOrScope, AmbiguousRecipe,
            TechnologyCannotChange, FrozenConsent, DriftBeforeDispatch, DowngradeAndOpaqueVersion,
            BlockedWithoutDispatch, CancelledBeforeDispatch, PostInstallContinuity, PortableDependenciesStayWithPortable,
            UnboundRemovalRequiresUnchangedConsent, AlternativeRequiresMatchingRegisteredCopy, ArduinoUserUpgrade,
            MachineInnoTests.GitMachine, MachineInnoTests.CrystalDiskMark9, VersionedNsisTests.SignedMachineReplacement,
            CompanionMsiTests.LinkedPackages, UserMsiTests.PersonalInstallations, BurnChainTests.LinkedBurnChains,
            RecheckBlockedOffer]);

    private static Task RecheckBlockedOffer() => RecheckBlockedOffer(false);

    internal static async Task RecheckBlockedOffer(bool exerciseViewModel)
    {
        var fixture = new Fixture();
        UpdateItem Blocked()
        {
            var item = fixture.Item();
            item.CanInstall = false;
            item.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
            return item;
        }
        static string Row(string name, string id, string current, string target, string source) =>
            $"{name,-28}{id,-29}{current,-16}{target,-17}{source}\n";
        var header = Row("Name", "Id", "Version", "Available", "Source") + new string('-', 102) + "\n";
        var offer = Row("Fixture", "Fixture.Tool", "1.0", "2.0", "winget");
        var more = Row("Other", "Other.Tool", "1.0", "3.0", "winget");
        var table = header + offer + more;
        var pinned = false;
        var partial = false;
        var changed = false;
        var badSource = false;
        var reads = 0;
        var inventory = header + offer + more;
        const string official = """
            {"Name":"winget","Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Arg":"https://cdn.winget.microsoft.com/cache","TrustLevel":["StoreOrigin","Trusted"]}
            """;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            reads++;
            return Task.FromResult(args switch
            {
                ["--version"] => new ProcessResult(0, changed ? "v1.30.310" : WinGetScopeGuard.ReviewedClient, ""),
                ["source", "export", ..] => new ProcessResult(0, badSource ? "{}" : official, ""),
                ["upgrade", "--disable-interactivity", "--nowarn"] => new ProcessResult(partial ? 1 : 0, table, ""),
                ["list", "--disable-interactivity", "--nowarn"] => new ProcessResult(0, inventory, ""),
                ["pin", "list", ..] => new ProcessResult(0, pinned ? "unreadable" : "There are no pins configured.", ""),
                _ => throw new Exception("Unexpected recheck command " + string.Join(" ", args))
            });
        }
        var safety = new WinGetManifestSafetyService((id, _, _) =>
        {
            Check(id == "Fixture.Tool", "Another product was inspected");
            return Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                WinGetManifestSafetyService.ParseUpgradeSafety(fixture.Manifest), 0,
                WinGetManifestSafetyService.ParseInstallerScope(fixture.Manifest), fixture.Manifest));
        }, _ => fixture.Guard(), (_, _) => "machine", "x64", () => false);
        var service = new WinGetService(Read, safety);
        var old = Blocked();
        Task<UpdateItem?> Run() => service.RecheckAsync(old, true, default);
        Check(old.CanRecheckWinGet && !JsonSerializer.Serialize(old).Contains("CanRecheckWinGet"), "Recheck eligibility or persistence");
        var current = await Run();
        Check(current is { CanInstall: true, IsSelected: false, WinGetBinding: not null, CanRecheckWinGet: false }
            && old.CanRecheckWinGet && !old.IsSelected && old.WinGetBinding is null, "Recheck did not produce an independent unselected plan");
        table = header + offer + Row("Fixture", "Fixture.Tool", "1.0", "3.0", "winget");
        Check(await Run() is null, "Conflicting target admitted");
        table = header + more;
        Check(await Run() is null, "Missing offer treated as success");
        table = header + offer;
        partial = true; Check(await Run() is null, "Partial scan admitted"); partial = false;
        changed = true; Check(await Run() is null, "Changed WinGet admitted"); changed = false;
        badSource = true; Check(await Run() is null, "Source drift admitted"); badSource = false;
        pinned = true; Check(await Run() is null, "Unverifiable pin admitted"); pinned = false;
        inventory = header + more; Check(await Run() is null, "Missing installation admitted");
        inventory = header + offer;
        old.CopyChoices = [new("Fixture", "1.0", "user", "x64", @"ARP\User\X64\Different", "Blocked")];
        Check(await Run() is null, "Unrelated installation admitted");
        old.CopyChoices = [];
        old.WinGetBinding = current!.WinGetBinding! with { LocalId = @"ARP\Machine\X64\Different" };
        Check(await Run() is null, "A new local identity silently replaced an existing binding");
        old.WinGetBinding = null;
        var count = reads;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { await service.RecheckAsync(old, true, cts.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        old.CanInstall = true;
        Check(await Run() is null && reads == count && fixture.Commands.Count == 0, "Ineligible check or installer reached");
        if (!exerciseViewModel) return;
        var vm = new UpdateCenter.ViewModels.MainViewModel(null!);
        var other = new UpdateItem { Id = "Other.Tool", Name = "Other", Kind = UpdateKind.Software,
            InstalledVersion = "1.0", AvailableVersion = "3.0", Source = "winget", IsSelected = true };
        var row = Blocked();
        vm.Updates.Add(other);
        vm.Updates.Add(row);
        var pause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ProcessResult> Slow(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            pause.TrySetResult(true);
            await Task.Delay(TimeSpan.FromSeconds(15), token);
            throw new Exception("Cancellation failed");
        }
        var wait = vm.RecheckWinGetAsync(row, new WinGetService(Slow, safety));
        await pause.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(vm.IsBusy && vm.IsInspectingInstaller && !vm.CanUpdate, "Busy check did not lock updates");
        vm.CancelInstallerInspection();
        await wait;
        Check(!vm.IsBusy && !vm.IsInspectingInstaller && row == vm.Updates[1] && other.IsSelected, "Cancelled row changed");
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ProcessResult> Hold(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            await resume.Task.WaitAsync(token);
            return await Read(args, token, timeout);
        }
        var observation = vm.RecheckWinGetAsync(row, new WinGetService(Hold, safety));
        row.WinGetClientVersion = "v1.30.310";
        resume.SetResult(true);
        await observation;
        Check(row == vm.Updates[1] && !row.CanInstall, "Expired result was applied");
        row.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
        await vm.RecheckWinGetAsync(row, service);
        Check(!vm.IsBusy && vm.Updates.Count == 2 && vm.Updates[0] == other && other.IsSelected &&
            vm.Updates[1] is { CanInstall: true, IsSelected: false } && vm.SelectedCount == 1, "Recheck lost another selection");
    }

    private static async Task ArduinoUserUpgrade()
    {
        const string id = "ArduinoSA.IDE.stable";
        const string key = "459fc68c-eb53-59f8-8957-9913bc627af3";
        const string local = @"ARP\User\X64\" + key;
        const string url = "https://github.com/arduino/arduino-ide/releases/download/2.3.11/arduino-ide_2.3.11_Windows_64bit.exe";
        string hash = new('A', 64);
        string manifest = $"""
            PackageIdentifier: {id}
            PackageVersion: 2.3.11
            UpgradeBehavior: install
            Installers:
            - Architecture: x64
              InstallerType: zip
              NestedInstallerType: portable
            - AppsAndFeaturesEntries:
              - DisplayName: Arduino IDE 2.3.10
                ProductCode: {key}
              Architecture: x64
              InstallerType: nullsoft
              ProductCode: {key}
              InstallerUrl: {url}
              InstallerSha256: {hash}
            - Architecture: x64
              InstallerType: wix
              Scope: machine
            """;
        var target = manifest;
        string? arch = "x64";
        var version = "2.3.8";
        var company = "Arduino SA";
        var item = new UpdateItem { Id = id, Name = "Arduino IDE 2.3.8", InstalledVersion = version,
            AvailableVersion = "2.3.11", Source = "winget", Kind = UpdateKind.Software, WinGetClientVersion = WinGetScopeGuard.ReviewedClient };
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ProcessResult(0, args[0] switch
            {
                "--version" => item.WinGetClientVersion,
                "list" => $"Arduino IDE {version} [{id}]\nVersion: {version}\nLocal Identifier: {local}\nInstalled Scope: user\nInstaller Type: exe\n",
                "show" when !args.Contains("--scope") => $"Found Arduino IDE [{id}]\nVersion: 2.3.11\nInstaller:\n  Installer Type: nullsoft\n  Installer Url: {url}\n  Installer SHA256: {hash}\n",
                _ => throw new InvalidOperationException("Unexpected operation")
            }, ""));
        }
        var guard = new WinGetScopeGuard(Read, (_, _, _) => Task.FromResult<string?>(target), () => Sid,
            (_, _) => "user", "x64", isAdministrator: () => false, readDisplayVersion: _ => version,
            readCopyEvidence: _ => new(version, ExecutablePath: @"C:\Apps\Arduino IDE\Arduino IDE.exe",
                ProductName: "Arduino IDE", CompanyName: company, ProductVersion: version, ExecutableSha256: new string('B', 64)),
            readCopyArchitecture: (_, _, _) => arch, arduinoRegistrationMatches: _ => true);
        Task<WinGetScopeBinding?> Bind() => guard.PrepareAsync(item, target, default);
        item.WinGetBinding = await Bind();
        Check(item.WinGetBinding is { Scope: "user", InstallerType: "nullsoft", Architecture: "x64",
            UseNullsoftScopeSwitch: true, CopyEvidence.UnspecifiedScope: true }, "Arduino user NSIS copy could not be pinned.");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(!HeadlessScanService.Map(item).CanInstall, "User NSIS must require local consent.");
        var args = WinGetService.BuildOperationArguments(plan, true);
        Check(!args.Contains("--scope") && args.Contains("/S /currentuser") && args.Contains("--override") &&
            args.Contains("nullsoft") && args.Contains("x64"), "Missing fixed user NSIS options.");
        Check(await guard.ValidateAsync(plan, default, args) is null && await guard.SingleDispatchStillCurrentAsync(plan, default),
            "The same Arduino copy should pass all pre-dispatch checks.");
        arch = "x86";
        Check(await Bind() is null && await guard.ValidateAsync(plan) is not null &&
            !await guard.SingleDispatchStillCurrentAsync(plan, default), "PE architecture changed.");
        arch = null;
        Check(await Bind() is null, "Architecture inferred from registry view.");
        arch = "x64";
        hash = new string('C', 64);
        Check(await Bind() is null && await guard.ValidateAsync(plan) is not null, "Different catalog bytes were accepted.");
        hash = new string('A', 64);
        foreach (var invalid in new[] { manifest.Replace(key, "Other"), manifest.Replace("UpgradeBehavior: install", "UpgradeBehavior: deny"),
            manifest.Replace("NestedInstallerType: portable", "NestedInstallerType: nullsoft"),
            manifest.Replace("InstallerType: wix", "InstallerType: nullsoft"),
            manifest.Replace("InstallerType: nullsoft", "InstallerType: nullsoft\n  InstallerSwitches:\n    Custom: /allusers") })
        {
            target = invalid;
            Check(invalid != manifest && await Bind() is null, "Unsafe mixed installer recipe accepted.");
        }
        target = manifest[..manifest.LastIndexOf("- Architecture:", StringComparison.Ordinal)];
        Check((await Bind())?.UseNullsoftScopeSwitch == true, "Missing MSI alternative bypassed the user constraint.");
        arch = "x86";
        Check(await Bind() is null, "Unspecified scope bypassed the executable check.");
        arch = "x64";
        target = manifest;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Original version reported as success.");
        version = item.AvailableVersion;
        Check((await guard.VerifyAsync(plan)).Verified, "Exact user copy was not confirmed.");
        company = "Wrong publisher";
        Check(!(await guard.VerifyAsync(plan)).Verified, "Replacement executable reported as success.");
    }

    internal static Task RunM3Async() =>
        RunCasesAsync([DetailsPreserveApprovedCopy, DetailsRejectConflictingBinding,
            DetailsRejectSourceDriftAfterConsent, DetailsRejectSourceDriftAtVerification,
            NoUnboundFallbackOnSourceConflict, SameVersionSwapAfterPreflight, SimpleManifestCannotEraseSourceConflict,
            UnboundCopyContinuity, NoUnboundFallbackOnVersionDrift, MissingUnboundReceipt]);

    private static async Task MissingUnboundReceipt()
    {
        var f = UnboundFixture();
        var item = await f.Scan();
        item.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(plan.UnboundManifestSha256 is not null && plan.UnboundIdentitySha256 is not null, "Missing control receipts");
        plan.UnboundIdentitySha256 = null;
        var preflight = await f.Guard().ValidateAsync(plan);
        var lastCheck = await f.Guard().SingleDispatchStillCurrentAsync(plan, default);
        Check(preflight is not null && !lastCheck, $"Missing local receipt accepted, preflightRejected={preflight is not null}, dispatchAllowed={lastCheck}");
    }

    private static Fixture UnboundFixture()
    {
        var f = new Fixture { SourceFields = "Source: winget\n" };
        f.Manifest = "PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallers:\n" +
            f.Recipe.Replace("ProductCode: Fixture", "ProductCode: NewBundle").Replace("nullsoft", "burn");
        return f;
    }

    private static async Task NoUnboundFallbackOnVersionDrift()
    {
        var f = UnboundFixture();
        f.Version = "1.1";
        var item = await f.Scan();
        Check(!item.CanInstall && !item.IsSelected && item.UnboundManifestSha256 is null,
            "The offer for 1.0 was admitted despite observing installed version 1.1");
    }

    private static async Task UnboundCopyContinuity()
    {
        var f = UnboundFixture();
        var item = await f.Scan();
        Check(item.CanInstall && item.UnboundManifestSha256 is not null && item.WinGetBinding is null &&
            item.WinGetVerification is null, $"Expected an eligible unbound upgrade. {item.ResultDetails}");
        item.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
        var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [ElevatedUpdateRunner.ToPlanItem(item)] }, false);
        var gate = new UnifiedConsentGate([snapshot]);
        Check(gate.Confirm(_ => true, () => { }, () => true), "Unbound consent failed");
        gate.Consume(0, snapshot);
        var plan = snapshot.Items.Single().ToPlanItem();
        Check(await f.Guard().ValidateAsync(plan) is null, "Stable unbound plan rejected at preflight");
        Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            if (args is ["source", "export", ..]) return Task.FromResult(new ProcessResult(0, WinGetCommunitySourceTests.Official, ""));
            if (args is ["list", "--accept-source-agreements", ..])
                return Task.FromResult(new ProcessResult(0, M3IdentityTests.Table("winget"), ""));
            return args[0] == "upgrade" ? f.Dispatch(args, ct, timeout) : f.Read(args, ct, timeout);
        }
        Task<ProcessResult> Dispatch() => WinGetService.ExecuteWithClientAsync(plan, WinGetService.BuildOperationArguments(plan, true),
            default, TimeSpan.FromSeconds(1), Run, f.Guard());
        Check((await Dispatch()).Success && f.Commands.Count == 1, "Stable unbound copy blocked");
        f.Commands.Clear();
        f.Key = "Other";
        var rejected = await f.Guard().ValidateAsync(plan) is not null;
        var lastCheck = await Dispatch();
        Check(rejected && lastCheck.PreflightRejected && f.Commands.Count == 0,
            $"Unbound copy swapped at same version, preflightRejected={rejected}, dispatches={f.Commands.Count}");
    }

    private static async Task SimpleManifestCannotEraseSourceConflict()
    {
        foreach (var conflicting in new[] { false, true })
        {
            var f = new Fixture { SourceFields = conflicting ? "Source: other\n" : "Source: winget\n" };
            f.Manifest = $"PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallers:\n{f.Recipe}\n";
            var item = await f.Scan();
            Check(conflicting ? !item.CanInstall && !item.IsSelected && item.UnboundManifestSha256 is null : item.CanInstall,
                $"Single recipe, source conflict={conflicting}, admitted={item.CanInstall}, unbound={item.UnboundManifestSha256 is not null}");
        }
    }

    private static async Task NoUnboundFallbackOnSourceConflict()
    {
        var f = new Fixture { SourceFields = "Source: other\n" };
        var item = await f.Scan();
        Check(!item.CanInstall && !item.IsSelected && item.UnboundManifestSha256 is null,
            $"Conflicting source still admitted: bound={item.WinGetBinding is not null}, unbound={item.UnboundManifestSha256 is not null}");
    }

    private static async Task SameVersionSwapAfterPreflight()
    {
        foreach (var swap in new[] { false, true })
        {
            var f = new Fixture();
            var plan = await ApproveAsync(f);
            Check(await f.Guard().ValidateAsync(plan) is null, "Preflight should succeed before the change");
            if (swap) f.Key = "Other";
            Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
            {
                if (args is ["source", "export", ..]) return Task.FromResult(new ProcessResult(0, WinGetCommunitySourceTests.Official, ""));
                if (args is ["list", "--accept-source-agreements", ..])
                    return Task.FromResult(new ProcessResult(0, M3IdentityTests.Table("winget"), ""));
                return args[0] == "upgrade" ? f.Dispatch(args, ct, timeout) : f.Read(args, ct, timeout);
            }
            var result = await WinGetService.ExecuteWithClientAsync(plan, WinGetService.BuildOperationArguments(plan, true),
                default, TimeSpan.FromSeconds(1), Run, f.Guard());
            Check(swap ? result.PreflightRejected && f.Commands.Count == 0 : result.Success && f.Commands.Count == 1,
                $"Swapped={swap}, last inventory identical, simulated dispatches={f.Commands.Count}");
        }
    }

    private static async Task RunCasesAsync(Func<Task>[] tests)
    {
        var failed = 0;
        foreach (var test in tests)
        {
            try { await test(); Console.WriteLine("PASS " + test.Method.Name); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + test.Method.Name + ": " + ex.Message); }
        }
        Console.WriteLine($"Scope recipes: {tests.Length - failed} PASS, {failed} FAIL; external boundaries simulated; installations=0");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static readonly (string Case, string Fields)[] ConflictingSources =
    [
        ("other", "Origin Source: other\n"),
        ("empty", "Origine: \n"),
        ("duplicate", "Source: winget\nSource: winget\n"),
        ("conflicting", "Origin Source: winget\nOrigine: other\n")
    ];

    private static async Task<PlanItem> ApproveAsync(Fixture f)
    {
        var plan = await f.Prepare();
        var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false);
        var gate = new UnifiedConsentGate([snapshot]);
        Check(gate.Confirm(_ => true, () => { }, () => true), "Fixture approval failed");
        gate.Consume(0, snapshot);
        return snapshot.Items[0].ToPlanItem();
    }

    private static async Task DetailsPreserveApprovedCopy()
    {
        // Older --details output can omit the source on this bound EXE recipe.
        foreach (var source in new[] { "", "Origin Source: winget\n", "Origine: WinGet\n" })
        {
            var f = new Fixture { SourceFields = source };
            var plan = await ApproveAsync(f);
            var result = WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard());
            Check(result.Success && f.Commands.Count == 1, "Expected one simulated upgrade for " + source);
            f.Version = "2.0"; f.Copy = new("2.0");
            var verification = await f.Guard().VerifyAsync(plan);
            Check(verification.Verified && verification.IsDefinitive, "Bound EXE no longer verified for " + source);
        }
    }

    private static async Task DetailsRejectConflictingBinding()
    {
        var accepted = new List<string>();
        foreach (var (name, fields) in ConflictingSources)
        {
            var f = new Fixture { SourceFields = fields };
            if (await f.Binding() is not null) accepted.Add(name);
        }
        Check(accepted.Count == 0, "Conflicting details bound at scan: " + string.Join(", ", accepted));
    }

    private static async Task DetailsRejectSourceDriftAfterConsent()
    {
        var accepted = new List<string>();
        foreach (var (name, fields) in ConflictingSources)
        {
            var f = new Fixture { SourceFields = "Source: winget\n" };
            var plan = await ApproveAsync(f);
            f.SourceFields = fields;
            var result = WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard());
            if (!result.PreflightRejected || result.Success || f.Commands.Count != 0)
                accepted.Add($"{name} (commands={f.Commands.Count})");
        }
        Check(accepted.Count == 0, "Source drift escaped preflight: " + string.Join(", ", accepted));
    }

    private static async Task DetailsRejectSourceDriftAtVerification()
    {
        var accepted = new List<string>();
        foreach (var (name, fields) in ConflictingSources)
        {
            var f = new Fixture { SourceFields = "Source: winget\n" };
            var plan = await ApproveAsync(f);
            var result = WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard());
            Check(result.Success && f.Commands.Count == 1, "Expected one simulated upgrade before " + name);
            f.Version = "2.0"; f.Copy = new("2.0"); f.SourceFields = fields;
            var verification = await f.Guard().VerifyAsync(plan);
            if (verification.Verified || verification.IsDefinitive || verification.Status != UpdateVerificationStatuses.Unavailable)
                accepted.Add($"{name} ({verification.Status})");
        }
        Check(accepted.Count == 0, "Conflicting details were conclusive: " + string.Join(", ", accepted));
    }

    private static async Task ExactCopyAndContext()
    {
        foreach (var scope in new[] { "machine", "user" })
        {
            var f = new Fixture(scope); var plan = await f.Prepare();
            Check(plan.WinGetBinding!.Scope == scope && plan.WinGetBinding.LocalId == f.Local &&
                plan.WinGetBinding.InstallerType == "nullsoft" && plan.WinGetBinding.Architecture == "x64", "Wrong recipe bound");
            var result = WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard());
            Check(result.Success && f.Commands.Count == 1, "Exact copy not dispatched in fixture");
            var args = f.Commands.Single();
            foreach (var pair in new[] { ("--id", "Fixture.Tool"), ("--source", "winget"), ("--version", "2.0"),
                ("--scope", scope), ("--installer-type", "nullsoft"), ("--architecture", "x64") })
                Check(args[Array.IndexOf(args, pair.Item1) + 1] == pair.Item2, "Dispatch constraint missing: " + pair.Item1);
            Check(!args.Contains("--override") && !args.Contains("--custom"), "Installer scope forced by custom switches");
        }
    }

    private static async Task RegisteredExeWithMsiAlternative()
    {
        const string id = "7zip.7zip", client = "v1.29.380", local = @"ARP\Machine\X64\7-Zip";
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip");
        var observedDirectory = directory;
        var version = "26.02";
        var assembly = typeof(ScopeRecipeTests).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(
            assembly.GetManifestResourceNames().Single(x => x.EndsWith("MsiMajor.7zip.yaml")))!);
        var manifest = await reader.ReadToEndAsync();
        var original = manifest;
        var exe = WinGetInstallerMetadata.Parse(manifest)!.DispatchRecipes("machine", "exe", "x64").Single();
        var hash = exe.Hash;
        string[] flags = ["--id", "--exact", "--source", "--version", "--scope", "--architecture", "--installer-type",
            "--location", "--disable-interactivity", "--nowarn", "--details", "--accept-package-agreements", "--accept-source-agreements", "--silent"];
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            var output = args switch {
                ["--version"] => client,
                [_, "--help"] => "WinGet " + client + "\n" + string.Join("\n", flags.Select(x => "  " + x + "  Option")),
                ["show", ..] => $"Trovato 7-Zip [{id}]\nVersione: 26.06\nProgramma di installazione:\n  Tipo di programma di installazione: exe\n  URL del programma di installazione: {exe.Url}\n  SHA256 del programma di installazione: {hash}",
                ["list", ..] => $"7-Zip {version} (x64) [{id}]\nVersione: {version}\nEditore: Igor Pavlov\nIdentificatore locale: {local}\nCodice prodotto: 7-zip\nCategoria programma di installazione: exe\nAmbito installazione: Machine\nArchitettura installata: X64\nPosizione installata: {observedDirectory}\\\nOrigine: winget\n",
                _ => throw new Exception("Unexpected read: " + string.Join(' ', args))
            };
            return Task.FromResult(new ProcessResult(0, output, ""));
        }
        var guard = new WinGetScopeGuard(Read, (_, _, _) => Task.FromResult<string?>(manifest), () => Sid,
            (_, _) => "machine", "x64", isAdministrator: () => false, readDisplayVersion: _ => version,
            readCopyEvidence: key => key == local ? new(version) : null,
            readMachineExeLocation: key => key == local ? (observedDirectory, version) : null);
        var item = new UpdateItem { Id = id, Name = "7-Zip 26.02 (x64)", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = version, AvailableVersion = "26.06", WinGetClientVersion = client };
        var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
            WinGetManifestSafetyService.ParseUpgradeSafety(manifest), 0, WinGetManifestSafetyService.ParseInstallerScope(manifest), manifest)),
            _ => guard, (_, _) => "machine", "x64", () => false);
        await safety.ApplyAsync([item], default, Read);
        Check(item.CanInstall && item.WinGetBinding is { InstalledType: "exe", InstallerType: "exe", Scope: "machine", Architecture: "x64" },
            "The registered EXE copy was blocked by the alternate MSI recipe.");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(!WinGetScopeGuard.ValidBinding(plan.WinGetBinding! with { ExeInstallLocation = null }) &&
            WinGetService.RequiresFixedInstallerOptions(plan.WinGetBinding), "A stripped location or interactive fallback was permitted.");
        Check(await guard.ValidateAsync(plan) is null, "The laptop EXE failed preflight.");
        var calls = 0;
        Task<ProcessResult> Dispatch(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            if (args[0] != "upgrade" || args.Contains("--help")) return Read(args, ct, timeout);
            var argv = args.ToArray();
            foreach (var (flag, value) in new[] { ("--id", id), ("--scope", "machine"), ("--architecture", "x64"),
                ("--installer-type", "exe"), ("--location", directory), ("--version", "26.06") })
                Check(argv.Count(x => x == flag) == 1 && argv[Array.IndexOf(argv, flag) + 1] == value, "Missing " + flag);
            Check(args.Contains("--silent") && !args.Contains("--override") && !args.Contains("--custom"), "EXE options changed.");
            calls++;
            return Task.FromResult(new ProcessResult(0, "", ""));
        }
        Check(WinGetService.Upgrade(plan, false,
            (args, ct, timeout) => WinGetService.ExecutePinnedAsync(plan, args, ct, timeout, Dispatch, guard), guard).Success &&
            calls == 1, "Approved EXE did not reach simulated dispatch.");
        observedDirectory += "-moved";
        Check(await guard.ValidateAsync(plan) is not null, "Directory drift passed preflight.");
        var approved = WinGetService.BuildOperationArguments(plan, silent: true);
        Check((await WinGetService.ExecutePinnedAsync(plan, approved, default, TimeSpan.FromSeconds(5), Dispatch, guard)).PreflightRejected &&
            calls == 1, "A change of directory after preflight reached dispatch.");
        observedDirectory = directory;
        version = "26.07";
        Check((await WinGetService.ExecutePinnedAsync(plan, approved, default, TimeSpan.FromSeconds(5), Dispatch, guard)).PreflightRejected &&
            calls == 1, "A newer installation in the approved directory after preflight reached dispatch.");
        version = "26.02";
        Check((await WinGetService.ExecutePinnedAsync(plan, approved.Where(a => a != "--silent").ToArray(), default,
            TimeSpan.FromSeconds(5), Dispatch, guard)).PreflightRejected && calls == 1, "A command different from the approved one was executed.");
        hash = new string('0', 64);
        Check(await guard.ValidateAsync(plan) is not null, "A different native payload was accepted.");
        hash = exe.Hash;
        foreach (var altered in new[] {
            original.Replace("  InstallerType: wix", "  InstallerType: exe"),
            original.Replace("  InstallerType: wix", "  InstallerType: zip\n  NestedInstallerType: exe"),
            original.Replace("Installers:", "InstallerSwitches :\n  Upgrade: /other\nInstallers:"),
            original.Replace("    Silent: /S", "    Silent: /other"),
            original.Replace("  ProductCode: 7-Zip", "  ProductCode: 7-Zip\n  AppsAndFeaturesEntries:\n  - InstallerType: msi"),
            original.Replace("  ProductCode: 7-Zip", "  ProductCode: AnotherProduct")
        })
        {
            manifest = altered;
            Check(await guard.PrepareAsync(item, manifest, default) is null, "An ambiguous recipe, switch or registration was accepted.");
        }
        manifest = original;
        version = "26.06";
        Check((await guard.VerifyAsync(plan)).Verified, "Target version in the same location was not verified.");
        observedDirectory += "-other";
        Check(!(await guard.VerifyAsync(plan)).Verified, "Another directory was reported as the upgraded copy.");
    }

    private static async Task UnboundRemovalRequiresUnchangedConsent()
    {
        var f = new Fixture();
        f.Manifest = "PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallers:\n" +
            f.Recipe.Replace("ProductCode: Fixture", "ProductCode: NewBundle").Replace("nullsoft", "burn");
        var ordinary = await f.Scan();
        ordinary.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
        var oldPlan = ElevatedUpdateRunner.ToPlanItem(ordinary);
        Check(ordinary.CanInstall && ordinary.WinGetBinding is null && !ordinary.RequiresRiskConfirmation &&
            await f.Guard().ValidateAsync(oldPlan) is null, "Fixture must begin with an eligible ordinary upgrade.");

        f.Manifest = f.Manifest.Replace("UpgradeBehavior: install", "UpgradeBehavior: uninstallPrevious");
        Check(WinGetService.Upgrade(oldPlan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0,
            "An ordinary plan dispatched an installer that now removes the previous version.");
        var risk = await f.Scan();
        risk.WinGetClientVersion = WinGetScopeGuard.ReviewedClient;
        Check(!risk.CanInstall && !risk.IsSelected && risk.RemovalManifestSha256.Length == 0,
            "A removal with no demonstrated bundle transition was offered.");
        var handEdited = ElevatedUpdateRunner.ToPlanItem(risk);
        handEdited.RemovalManifestSha256 = WinGetScopeGuard.Digest(f.Manifest);
        Check(WinGetService.ValidateTarget(handEdited) is not null &&
            WinGetService.Install(handEdited, true, f.Dispatch).PreflightRejected &&
            WinGetService.Upgrade(handEdited, true, f.Dispatch, f.Guard()).PreflightRejected &&
            WinGetService.RunInteractive(handEdited, f.Dispatch).PreflightRejected && f.Commands.Count == 0,
            "A manifest digest alone authorized a removal or a fresh installation.");
    }

    private static async Task PortableDependenciesStayWithPortable()
    {
        var f = new Fixture();
        var first = f.Manifest.IndexOf("- Architecture: x64\n  Scope: machine\n  InstallerType: wix", StringComparison.Ordinal);
        var zip = f.Manifest.IndexOf("- Architecture: x64\n  InstallerType: zip", StringComparison.Ordinal);
        f.Manifest = f.Manifest.Remove(first, zip - first)
            .Replace("  ElevationRequirement: elevatesSelf\n", "")
            .Replace("  NestedInstallerType: portable", "  NestedInstallerType: portable\n  Dependencies:\n    PackageDependencies:\n    - PackageIdentifier: Fixture.Runtime");
        var item = await f.Scan();
        Check(item.CanInstall && !item.IsSelected && item.HasUnverifiedInstallerMetadata &&
            item.WinGetBinding is { InstallerType: "nullsoft", DependencySnapshot: "", ElevationRequirement: "" },
            "ZIP dependencies blocked the EXE, or the unknown elevation warning was lost");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false);
        LocalizationService.Initialize("en");
        Check(RunnerConsentPresentation.Describe(snapshot).Contains("does not declare the privileges"),
            "Consent omitted the unknown elevation requirement");
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).Success &&
            f.Commands.Single().Contains("nullsoft") && !f.Commands[0].Contains("--skip-dependencies"),
            "The dependency-free EXE did not use the approved arguments");
        f.Commands.Clear();
        plan.WinGetBinding = null;
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected &&
            f.Commands.Count == 0, "Stripped EXE binding enabled legacy dispatch");
        f.Manifest = f.Manifest.Replace("Installers:", "Dependencies:\n  WindowsFeatures:\n  - FixtureFeature\nInstallers:");
        Check(!(await f.Scan()).CanInstall && f.Commands.Count == 0, "Common dependency effects were ignored");
    }

    private static async Task WrongCopyOrScope()
    {
        foreach (var change in new Action<Fixture>[] { f => f.Key = "Other", f => f.ObservedScope = "user",
            f => f.Arch = "", f => f.Arch = "arm64", f => f.Copy = null })
        { var f = new Fixture(); change(f); Check(await f.Binding() is null, "Wrong or unproven copy admitted"); }
    }

    private static async Task AmbiguousRecipe()
    {
        var f = new Fixture(); f.Manifest += "\n" + f.Recipe;
        Check(await f.Binding() is null, "Duplicate dispatch recipe accepted");
        f = new(); f.Manifest += "\n" + f.Recipe.Replace("Scope: machine", "Scope: user");
        Check(await f.Binding() is null, "Identical payload relabelled by scope accepted");
        f = new(); f.Manifest = f.Manifest.Replace("InstallerType: zip", "InstallerType: nullsoft").Replace("NestedInstallerType: portable", "Scope: machine");
        Check(await f.Binding() is null, "Unbound same-type installer could be selected");
        f = new(); f.Manifest = f.Manifest.Replace("NestedInstallerType: portable", "NestedInstallerType: nullsoft\n  Scope: machine");
        Check(await f.Binding() is null, "ZIP with matching effective installer type could be selected");
        f = new(); f.Manifest += "\n" + f.Recipe.Replace("Architecture: x64", "Architecture: neutral");
        Check(await f.Binding() is null, "Neutral recipe could be selected instead of the bound architecture");
    }

    private static async Task TechnologyCannotChange()
    {
        var portable = new Fixture("user") { Category = "portable" };
        portable.Manifest = "PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallerType: zip\n" +
            "NestedInstallerType: portable\nInstallers:\n- Architecture: x64\n  InstallerUrl: https://example.invalid/tool.zip\n";
        var scanned = await portable.Scan();
        Check(!scanned.CanInstall && !scanned.IsSelected, "An unproven portable installation was selectable");
        Check(scanned.ResultDetails.Contains("portable", StringComparison.OrdinalIgnoreCase),
            "The reason for the unproven portable registration was missing");
        foreach (var type in new[] { "msi", "msix", "", "unknown" })
        { var f = new Fixture { Category = type }; Check(await f.Binding() is null, "Unproven technology accepted"); }
        var g = new Fixture(); g.Manifest = g.Manifest.Replace("InstallerType: nullsoft", "InstallerType: wix");
        Check(await g.Binding() is null, "EXE to MSI transition accepted");
    }

    private static async Task FrozenConsent()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        RunnerPlanSnapshot Freeze() => RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false);
        var original = Freeze(); var gate = new UnifiedConsentGate([original]);
        Check(gate.Confirm(_ => true, () => { }, () => true), "Fixture consent failed");
        plan.WinGetBinding = plan.WinGetBinding! with { Scope = "user", LocalId = @"ARP\User\X64\Fixture" };
        var rejected = false; try { gate.Consume(0, Freeze()); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && original.Items[0].ToPlanItem().WinGetBinding!.Scope == "machine", "Consent target was mutable");
        plan = original.Items[0].ToPlanItem();
        var categoryGate = new UnifiedConsentGate([original]);
        Check(categoryGate.Confirm(_ => true, () => { }, () => true), "Category consent fixture failed");
        plan.WinGetBinding = plan.WinGetBinding! with { InstalledType = "" };
        rejected = false; try { categoryGate.Consume(0, Freeze()); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && original.Items[0].ToPlanItem().WinGetBinding!.InstalledType == "exe", "Category escaped consent");
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0, "Stripped category dispatched");
        plan = original.Items[0].ToPlanItem();
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var path = Path.Combine(AppPaths.DataDirectory, "scope-plan.json");
        var json = JsonSerializer.Serialize(new UpdatePlan { Items = [plan] });
        File.WriteAllText(path, json);
        Check(RunnerPlanSnapshot.Read(path, false).Items[0].ToPlanItem().WinGetBinding == plan.WinGetBinding, "Category lost on JSON roundtrip");
        File.WriteAllText(path, json.Replace("\"InstalledType\":\"exe\"", "\"InstalledType\":\"exe\",\"installedType\":\"msi\""));
        rejected = false; try { RunnerPlanSnapshot.Read(path, false); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Duplicate category accepted");
        foreach (var language in new[] { "it", "en" }) { LocalizationService.Initialize(language);
            Check(RunnerConsentPresentation.Describe(original).Contains("exe"), "Category missing from consent presentation"); }
    }

    private static async Task DriftBeforeDispatch()
    {
        foreach (var change in new Action<Fixture>[] { f => f.ObservedScope = "user", f => f.Version = "1.1",
            f => f.Key = "Other", f => f.Category = "msi", f => f.Arch = "x86", f => f.Account = Sid + "0",
            f => f.Manifest = f.Manifest.Replace(new string('A', 64), new string('D', 64)), f => f.Copy = null })
        {
            var f = new Fixture(); var plan = await f.Prepare(); change(f);
            Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0,
                "Drift dispatched");
        }
    }

    private static async Task DowngradeAndOpaqueVersion()
    {
        foreach (var version in new[] { "0.9", "1.0", "unknown", "2.0-beta" })
        { var f = new Fixture { Target = version }; f.Manifest = f.Manifest.Replace("PackageVersion: 2.0", "PackageVersion: " + version);
            Check(await f.Binding() is null, "Non-increasing/noncomparable target admitted"); }
    }

    private static async Task BlockedWithoutDispatch()
    {
        var f = new Fixture(); var plan = await f.Prepare(); plan.WinGetBinding = null;
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0, "Stripped binding dispatched");
        foreach (var type in new[] { "inno", "nullsoft", "exe" })
        {
            f = new(); f.Manifest = f.Manifest.Replace("Scope: machine", "Scope: user").Replace("InstallerType: nullsoft", "InstallerType: " + type);
            Check(await f.Binding() is null, "Opposite-scope recipe accepted");
            Check(WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(f.Item()), true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0,
                "Opposite-scope recipe dispatched");
        }
        f = new(); f.Manifest = f.Manifest.Replace("Installers:", "Dependencies:\n  PackageDependencies:\n  - PackageIdentifier: Fixture.Dependency\nInstallers:");
        Check(await f.Binding() is null, "Recovery admitted dependency effects");
        Check(WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(f.Item()), true, f.Dispatch, f.Guard()).PreflightRejected && f.Commands.Count == 0,
            "Dependency-bearing recovery dispatched");
    }

    private static async Task CancelledBeforeDispatch()
    {
        var f = new Fixture(); var plan = await f.Prepare(); using var c = new CancellationTokenSource(); c.Cancel();
        try { await f.Guard().ValidateAsync(plan, c.Token); throw new InvalidOperationException("Cancellation lost"); }
        catch (OperationCanceledException) when (c.IsCancellationRequested) { }
        Check(f.Commands.Count == 0, "Cancelled dispatch");
    }

    private static async Task PostInstallContinuity()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Old copy reported updated");
        f.Version = "2.0"; f.Copy = new("2.0");
        Check((await f.Guard().VerifyAsync(plan)).Verified, "Exact target not verified");
        foreach (var change in new Action<Fixture>[] { x => x.Category = "msi", x => x.ObservedScope = "user", x => x.Key = "Other", x => x.Copy = null })
        {
            f = new(); plan = await f.Prepare(); f.Version = "2.0"; f.Copy = new("2.0"); change(f);
            Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Changed installation promoted to verified");
        }
    }

    private static async Task AlternativeRequiresMatchingRegisteredCopy()
    {
        var f = new Fixture("user") { Arch = "" };
        f.Manifest = "PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallers:\n" + f.Recipe;
        var oldManifest = f.Manifest.Replace("PackageVersion: 2.0", "PackageVersion: 1.0");
        string? localArchitecture = "x64";
        var guard = new WinGetScopeGuard(f.Read, (_, _, _) => Task.FromResult<string?>(oldManifest),
            () => Sid, (_, _) => "user", "x64", isAdministrator: () => false,
            readCopyEvidence: _ => f.Copy, readCopyArchitecture: (_, _, _) => localArchitecture);
        Task<WinGetScopeBinding?> Prepare() => guard.PrepareAlternativeAsync(f.Item(), f.Manifest, default);

        var binding = await Prepare();
        Check(binding is { IsAlternative: true, Architecture: "x64", InstallerType: "nullsoft" },
            "The installed executable and both manifests identify the same x64 installer");
        var item = f.Item();
        item.WinGetBinding = binding;
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(await guard.AlternativeDispatchStillCurrentAsync(plan, default), "Expected the approved copy before launch");
        var dispatched = false;
        var refusal = await WinGetService.ExecutePinnedAsync(plan, ["upgrade", "--id", item.Id], default, TimeSpan.FromSeconds(1),
            (args, ct, timeout) =>
            {
                if (args[0] == "pin")
                {
                    f.Key = "DifferentRegistration";
                    return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                }
                dispatched |= args[0] == "upgrade";
                return f.Read(args, ct, timeout);
            }, guard);
        Check(refusal.PreflightRejected && !dispatched, "Swapping the sole registration after consent must prevent dispatch");
        f.Key = "Fixture";
        localArchitecture = null;
        Check(await Prepare() is null, "A catalogue architecture alone cannot identify the installed executable");
        localArchitecture = "x86";
        Check(await Prepare() is null, "A different native architecture must not be replaced");
        localArchitecture = "x64";
        oldManifest = oldManifest.Replace("ProductCode: Fixture", "ProductCode: DifferentProduct");
        Check(await Prepare() is null, "A stale installed manifest for another product cannot prove the channel");
    }

    private sealed class Fixture
    {
        internal string ObservedScope, Key = "Fixture", Arch = "x64", Category = "exe", Version = "1.0", Target = "2.0", Account = Sid;
        internal string SourceFields = "";
        internal WinGetCopyEvidence? Copy = new("1.0");
        internal string Local => $"ARP\\{(ObservedScope == "user" ? "User" : "Machine")}\\X64\\{Key}";
        internal string Recipe, Manifest;
        internal List<string[]> Commands = [];
        internal Fixture(string scope = "machine")
        {
            ObservedScope = scope;
            Recipe = $"- Architecture: x64\n  Scope: {scope}\n  InstallerType: nullsoft\n  ProductCode: Fixture\n  ElevationRequirement: elevatesSelf\n  UpgradeBehavior: install\n  InstallerUrl: https://example.invalid/tool.exe\n  InstallerSha256: {new string('A', 64)}";
            Manifest = $"PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallers:\n{Recipe}\n- Architecture: x64\n  Scope: {scope}\n  InstallerType: wix\n  ProductCode: OtherMSI\n  InstallerUrl: https://example.invalid/tool.msi\n  InstallerSha256: {new string('B', 64)}\n- Architecture: x64\n  InstallerType: zip\n  NestedInstallerType: portable\n  InstallerUrl: https://example.invalid/tool.zip\n  InstallerSha256: {new string('C', 64)}";
        }
        internal UpdateItem Item() => new() { Id = "Fixture.Tool", Name = "Fixture", Kind = UpdateKind.Software, Source = "winget", InstalledVersion = "1.0", AvailableVersion = Target };
        internal WinGetScopeGuard Guard() => new(Read, (_, _, _) => Task.FromResult<string?>(Manifest), () => Account,
            (_, _) => ObservedScope, "x64", isAdministrator: () => false, readDisplayVersion: _ => Copy?.DisplayVersion, readCopyEvidence: _ => Copy);
        internal Task<WinGetScopeBinding?> Binding() => Guard().PrepareAsync(Item(), Manifest, default);
        internal async Task<UpdateItem> Scan()
        {
            var item = Item();
            var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                WinGetManifestSafetyService.ParseUpgradeSafety(Manifest), 0, WinGetManifestSafetyService.ParseInstallerScope(Manifest), Manifest)),
                _ => Guard(), (_, _) => ObservedScope, "x64", () => false);
            await safety.ApplyAsync([item], default, Read);
            return item;
        }
        internal async Task<PlanItem> Prepare() { var item = Item(); item.WinGetBinding = await Binding(); Check(item.WinGetBinding is not null, "Exact recipe recovery unavailable"); return ElevatedUpdateRunner.ToPlanItem(item); }
        internal Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            if (args[0] == "show") return Task.FromResult(new ProcessResult(0,
                $"Found Fixture [Fixture.Tool]\nVersion: 2.0\nInstaller:\n  Installer Type: nullsoft\n  Installer Url: https://example.invalid/tool.exe\n  Installer SHA256: {new string('A', 64)}", ""));
            return ReadIdentity(args, token);
        }
        private Task<ProcessResult> ReadIdentity(IReadOnlyList<string> args, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(new ProcessResult(0, args[0] == "--version" ? WinGetScopeGuard.ReviewedClient :
            $"Fixture [Fixture.Tool]\nVersion: {Version}\nLocal Identifier: {Local}\nInstalled Scope: {ObservedScope}\nInstalled Architecture: {Arch}\nInstaller Type: {Category}\n{SourceFields}", "")); }
        internal Task<ProcessResult> Dispatch(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout) { token.ThrowIfCancellationRequested(); Commands.Add(args.ToArray()); return Task.FromResult(new ProcessResult(0, "fixture only", "")); }
    }

    internal static async Task NativeAsync(bool obsOnly = false, bool microsoftOnly = false)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        var rows = new List<object>();
        var recovered = 0;
        var cases = microsoftOnly ? new[] { ("Microsoft.VCRedist.2015+.x64", "14.52.37029.0"),
            ("Microsoft.VCRedist.2015+.x86", "14.52.37029.0"), ("Microsoft.DotNet.DesktopRuntime.8", "8.0.34") } :
            obsOnly ? new[] { ("OBSProject.OBSStudio", "33.0.0") } :
            new[] { ("Notepad++.Notepad++", "8.9.9"), ("VideoLAN.VLC", "3.0.24") };
        foreach (var (id, target) in cases)
        {
            async Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
            {
                Check(args.SequenceEqual(new[] { "--version" }) || args[0] == "list" && args.Contains(id) && args.Contains("--exact") && args.Contains("--source") && args.Contains("--details"), "Non-read-only command");
                return await WinGetService.ExecuteAsync(args, ct, timeout);
            }
            var details = await Read(["list", "--id", id, "--exact", "--source", "winget", "--details", "--disable-interactivity", "--nowarn"], default, TimeSpan.FromSeconds(45));
            var identity = WinGetScopeGuard.ParseIdentity(details.StandardOutput, id); Check(identity is not null, "Identity unavailable");
            var item = new UpdateItem { Id = id, Name = identity!.Name, Source = "winget", Kind = UpdateKind.Software, InstalledVersion = identity.Version, AvailableVersion = target };
            item.WinGetClientVersion = (await Read(["--version"], default, TimeSpan.FromSeconds(15))).StandardOutput.Trim();
            var manifest = await WinGetManifestSafetyService.ReadManifestAsync(id, target, default); Check(manifest is not null, "Manifest unavailable");
            var guard = WinGetScopeGuard.Native(Read);
            var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                WinGetManifestSafetyService.ParseUpgradeSafety(manifest!, "x64"), 0, WinGetManifestSafetyService.ParseInstallerScope(manifest!), manifest!)));
            await safety.ApplyAsync([item], default, Read);
            var refusal = await guard.ValidateAsync(ElevatedUpdateRunner.ToPlanItem(item));
            var admitted = item.CanInstall && refusal is null;
            if (admitted) recovered++;
            rows.Add(new { id, target, item.InstalledVersion, item.CanInstall, item.IsSelected, item.HasUnverifiedInstallerMetadata,
                Admitted = admitted, item.ResultDetails, item.WinGetBinding, Installations = 0 });
            Console.WriteLine($"REAL READONLY {id}: selectable={item.CanInstall}; preflight={admitted}; installations=0; {refusal?.StandardError}");
        }
        var output = microsoftOnly ? "_output/winget130-20261111" : obsOnly ? "_output/obs-recipe-20261111" : "_output/scope-coverage-20261110";
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "targeted-preflight.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        Check(recovered == cases.Length, "All targeted native preflights must be positive");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
