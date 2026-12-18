using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetClientCompatibilityTests
{
    private const string OlderClient = "v1.29.290";
    private const string NewerClient = "v1.30.300";
    private const string ServicedClient = "v1.30.310";
    private const string UnknownClient = "v1.30.301";

    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production data root selected.");
        WinGetNativeManifestCacheTests.Run();
        WinGetMergedManifestTests.Run();
        foreach (var test in new Func<Task>[]
        {
            WinGetCommunitySourceTests.RunAsync,
            WinGetManifestSourceTests.ManifestRateLimitAsync,
            CapabilityChecksFollowDispatchedArguments,
            FreshInstallPreflightUsesOnlyInstallCapabilities,
            EnglishDetailsRetainInstalledTechnology,
            ReviewedClientsBindObservedVersion,
            ServicingPatchRequiresAdvertisedOperationContract,
            NamedSelectorRequiresUpgradeName,
            ReviewedClientRechecksPortableLocation,
            ServicingDispatchRechecksContractAndVersion,
            ServicingScanRetainsPackageReasonsAndRefreshesContract,
            InstalledCategoryDriftRefusesDispatch,
            IncompatibleCategoryCannotBind,
            InstalledCategoryDriftCannotVerifyTarget,
            MissingCategoryRespectsHistoricalClient,
            UnsupportedClientNeverDispatches,
            ReviewedClientDriftStopsDispatch,
            SnapshotFreezesClientVersion,
            UnboundManifestIsFrozen,
            FinalNativeBoundaryRejectsChangedClient,
            VerificationClientLossRemainsPending,
            IncidentEngineTests.UnreviewedClientBlocksScanAndDispatch
        })
        {
            await test();
            Console.WriteLine("PASS " + test.Method.Name);
        }
    }

    private static async Task InstalledCategoryDriftRefusesDispatch()
    {
        var fixture = new Fixture(ServicedClient);
        var item = fixture.Proposal();
        item.WinGetBinding = await fixture.Bind(item);
        Check(item.WinGetBinding is not null, "No initial binding for a traditional EXE copy.");
        var plan = Freeze(ElevatedUpdateRunner.ToPlanItem(item)).ToPlanItem();
        fixture.Category = "nullsoft";
        Check(fixture.Upgrade(plan).PreflightRejected && fixture.Dispatches == 0,
            "An installed-category change after consent reached dispatch.");
    }

    internal static string Help(string command, string version)
    {
        var options = command switch
        {
            "list" => "--id --name --source --exact --scope --details --accept-source-agreements --disable-interactivity --nowarn",
            "upgrade" => "--id --name --source --exact --version --scope --installer-type --architecture --skip-dependencies --interactive --silent --custom --accept-source-agreements --accept-package-agreements --disable-interactivity --nowarn --include-unknown",
            "install" => "--id --source --exact --version --silent --accept-source-agreements --accept-package-agreements --disable-interactivity --nowarn",
            _ => throw new InvalidOperationException(command)
        };
        return $"Windows Package Manager {version}\nUsage: winget {command} [options]\n" +
            string.Join('\n', options.Split(' ').Select(option => "  " + option + "    Description"));
    }

    private static async Task CapabilityChecksFollowDispatchedArguments()
    {
        const string version = "v1.29.380";
        foreach (var command in new[] { "upgrade", "install" })
        foreach (var extra in new[] { "", "--interactive", "--custom", "--installer-type", "--location", "--override" })
        {
            var started = 0;
            var probes = new List<string>();
            Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                if (args is ["--version"]) return Task.FromResult(new ProcessResult(0, version, ""));
                if (args is [var verb, "--help"])
                {
                    probes.Add(verb);
                    var advertised = $"Windows Package Manager {version}\n  --id Filter\n  -e,--exact Exact\n  -h,--silent Silent";
                    return Task.FromResult(new ProcessResult(verb == command ? 0 : 1, advertised, ""));
                }
                started++;
                return Task.FromResult(new ProcessResult(0, "", ""));
            }
            var args = new List<string> { command, "--id", "Fixture.Client", "--exact" };
            args.Add(extra == "--interactive" ? "--interactive" : "--silent");
            if (extra is not ("" or "--interactive")) args.AddRange([extra, "fixture-value"]);
            var result = await WinGetService.ExecutePinnedAsync(new PlanItem { WinGetClientVersion = version },
                args, default, TimeSpan.FromSeconds(1), Run);
            Check(extra.Length == 0 ? result.Success && started == 1 :
                result.PreflightRejected && result.StandardError.Contains(extra, StringComparison.Ordinal) && started == 0,
                $"The {command} operation did not enforce its own capability set: {extra}");
            Check(probes.SequenceEqual(new[] { command }), $"Unrelated capabilities probed for {command}.");
        }
    }

    private static async Task FreshInstallPreflightUsesOnlyInstallCapabilities()
    {
        const string version = "v1.30.320";
        var probes = new List<string>();
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            if (args is ["--version"]) return Task.FromResult(new ProcessResult(0, version, ""));
            if (args is ["install", "--help"])
            {
                probes.Add("install");
                return Task.FromResult(new ProcessResult(0, Help("install", version), ""));
            }
            throw new InvalidOperationException("Unexpected capability query for an installation: " + string.Join(' ', args));
        }
        const string manifest = "PackageIdentifier: Fixture.Runtime\nPackageVersion: 2.0\nInstallerType: exe\nInstallers:\n- Architecture: x64\n";
        var guard = new WinGetScopeGuard(Read, (_, _, _) => Task.FromResult<string?>(manifest),
            () => "", (_, _) => "", "x64");
        var plan = new PlanItem { Id = "Fixture.Runtime", Name = "Runtime", Source = "winget", AvailableVersion = "2.0",
            UnboundManifestSha256 = WinGetScopeGuard.Digest(manifest),
            PackageOperation = PackageOperations.Install, WinGetClientVersion = version, Kind = nameof(UpdateKind.Software) };
        Check(await guard.ValidateAsync(plan) is null && probes.SequenceEqual(new[] { "install" }),
            "A fresh runtime installation preflight depended on list or upgrade capabilities.");
        probes.Clear();
        var issue = await guard.ValidateAsync(plan, arguments: WinGetService.BuildInteractiveArguments(plan));
        Check(issue is { Success: false } && issue.StandardError.Contains("--interactive") && probes.SequenceEqual(new[] { "install" }),
            "The interactive installation passed preflight without install --interactive.");
    }

    private static async Task NamedSelectorRequiresUpgradeName()
    {
        foreach (var version in new[] { OlderClient, "v1.29.380" })
        foreach (var present in new[] { false, true })
        {
            var help = Help("upgrade", version);
            if (!present) help = help.Replace("  --name ", "  --name-other ");
            Task<ProcessResult> Probe(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout) =>
                Task.FromResult(new ProcessResult(args is ["upgrade", "--help"] ? 0 : 1, help, ""));
            Check(await WinGetClientContract.SupportsNamedUpgradeAsync(version, Probe, default) == present,
                "Exact name selector capability incorrectly classified.");
            Check((await WinGetClientContract.RejectionAsync(version,
                ["upgrade", "--id", "Fixture.Client", "--name", "--looks-like-an-option", "--exact", "--scope", "user"],
                Probe, default) is null) == present, "The exact display name was mistaken for a WinGet option.");
        }
    }

    private static async Task ReviewedClientRechecksPortableLocation()
    {
        foreach (var present in new[] { false, true })
        {
            var dispatches = 0;
            Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                if (args is ["--version"]) return Task.FromResult(new ProcessResult(0, OlderClient, ""));
                if (args is ["upgrade", "--help"]) return Task.FromResult(new ProcessResult(0,
                    Help("upgrade", OlderClient) + (present ? "\n  --location   Path" : "\n  --other   See --location"), ""));
                dispatches++;
                return Task.FromResult(new ProcessResult(0, "", ""));
            }
            var result = await WinGetService.ExecutePinnedAsync(new PlanItem { WinGetClientVersion = OlderClient },
                ["upgrade", "--id", "Fixture.Portable", "--location", @"C:\Packages\Fixture"], default, TimeSpan.FromSeconds(1), Run);
            Check(present ? result.Success && dispatches == 1 :
                result.PreflightRejected && result.StandardError.Contains("--location") && dispatches == 0,
                "Reviewed client did not prove the portable location switch before dispatch.");
        }
    }

    private static async Task ServicingPatchRequiresAdvertisedOperationContract()
    {
        foreach (var version in new[] { "v1.29.380", "v1.30.320" })
        {
            var fixture = new Fixture(version) { AdvertiseContract = true };
            var item = fixture.Proposal();
            item.WinGetBinding = await fixture.Bind(item);
            Check(item.WinGetBinding?.ClientVersion == version,
                "A servicing patch with the required operation contract failed to bind its exact version: " + version);
            var plan = Freeze(ElevatedUpdateRunner.ToPlanItem(item)).ToPlanItem();
            Check(fixture.Upgrade(plan).Success && fixture.Dispatches == 1, "A matching servicing client failed preflight.");
        }
        foreach (var version in new[] { "v1.31.1", "v1.29.380-preview", "v1.29.280", "v1.29.0380" })
        {
            var fixture = new Fixture(version) { AdvertiseContract = true };
            Check(await fixture.Bind(fixture.Proposal()) is null, "Unsupported version escaped the family boundary: " + version);
        }
    }

    private static async Task ServicingDispatchRechecksContractAndVersion()
    {
        const string version = "v1.29.380";
        foreach (var mode in new[] { "valid", "missing", "failed", "drift" })
        {
            var started = 0;
            var probed = false;
            Task<ProcessResult> Execute(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
            {
                if (args is ["--version"])
                    return Task.FromResult(new ProcessResult(0, mode == "drift" && probed ? "v1.29.390" : version, ""));
                if (args is [var command, "--help"])
                {
                    probed = true;
                    var help = Help(command, version);
                    if (mode == "missing" && command == "upgrade")
                        help = help.Replace("  --installer-type    Description", "  --installer-type-extra    See --installer-type");
                    return Task.FromResult(new ProcessResult(mode == "failed" ? 1 : 0, help, ""));
                }
                started++;
                return Task.FromResult(new ProcessResult(0, "", ""));
            }
            var result = await WinGetService.ExecutePinnedAsync(new PlanItem { WinGetClientVersion = version },
                ["upgrade", "--id", "Fixture.Client", "--installer-type", "nullsoft"], default, TimeSpan.FromSeconds(1), Execute);
            Check(mode == "valid" ? result.Success && started == 1 && probed : result.PreflightRejected && started == 0,
                "Servicing client skipped the last capability or exact-version check: " + mode);
        }
    }

    private static async Task ServicingScanRetainsPackageReasonsAndRefreshesContract()
    {
        const string version = "v1.29.380";
        const string header = "Name                    Id                              Version       Available     Source\n";
        static string Row(string name, string id) => $"{name,-24}{id,-32}{"1.0",-14}{"2.0",-14}winget\n";
        var ordinary = Row("Runtime", "Fixture.Runtime");
        var duplicate = Row("Duplicate", "Fixture.Duplicate");
        var bound = Row("Bound", "Fixture.Bound");
        var available = false;
        var installerType = true;
        var includeUnknown = true;
        var ordinaryScans = 0;
        var commands = new List<string>();
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            if (args is ["--version"]) return Task.FromResult(new ProcessResult(0, version, ""));
            if (args is [var command, "--help"])
            {
                lock (commands) commands.Add(command);
                var help = available ? Help(command, version) : "unsupported";
                if (command == "upgrade" && !installerType) help = help.Replace("  --installer-type ", "  --unused ");
                if (command == "upgrade" && !includeUnknown) help = help.Replace("  --include-unknown ", "  --unused ");
                return Task.FromResult(new ProcessResult(0, help, ""));
            }
            if (args.Contains("Fixture.Bound") && args.Contains("--details")) return Task.FromResult(new ProcessResult(0,
                "Bound [Fixture.Bound]\nVersion: 1.0\nLocal Identifier: ARP\\User\\X64\\Fixture Bound\n" +
                "Installed Scope: user\nInstalled Architecture: x64\nInstaller Category: exe\n", ""));
            if (args.Contains("Fixture.Runtime") && args.Contains("--details")) return Task.FromResult(new ProcessResult(0,
                "Runtime [Fixture.Runtime]\nVersion: 1.0\nLocal Identifier: ARP\\User\\X64\\Runtime\n" +
                "Installed Scope: user\nInstalled Architecture: x64\nInstaller Category: exe\n", ""));
            if (args.Contains("--id")) return Task.FromResult(new ProcessResult(0, "", ""));
            if (args[0] == "upgrade")
            {
                if (!includeUnknown && args.Contains("--include-unknown"))
                    return Task.FromResult(new ProcessResult(1, "", "Unsupported argument: --include-unknown"));
                if (!args.Contains("--include-unknown")) ordinaryScans++;
            }
            var rows = header + new string('-', 93) + "\n" + ordinary + duplicate + bound + (args[0] == "list" ? duplicate : "");
            return Task.FromResult(new ProcessResult(0, rows, ""));
        }
        static string Manifest(string id, string target) => $"PackageIdentifier: {id}\nPackageVersion: {target}\n" +
            // Runtime has a known registration but no scope-specific installer.
            $"InstallerType: {(id == "Fixture.Bound" ? "nullsoft" : "exe")}\n" +
            (id == "Fixture.Runtime" ? "" : "Scope: user\n") + "UpgradeBehavior: install\n" +
            "ElevationRequirement: elevationProhibited\nInstallers:\n- Architecture: x64\n" +
            "  InstallerUrl: https://example.invalid/installer.exe\n  InstallerSha256: " + new string('A', 64) + "\n";
        var safety = new WinGetManifestSafetyService((id, target, _) => Task.FromResult(
            new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.Safe, 0, "user", Manifest(id, target))),
            createGuard: read => new WinGetScopeGuard(read, (id, target, _) => Task.FromResult<string?>(Manifest(id, target)),
                () => "S-1-5-21-1000", (_, _) => "user", "x64"),
            readScope: (_, _) => "user", architecture: "x64", isAdministrator: () => false);
        var scanner = new WinGetService(Read, safety);
        var blocked = await scanner.ScanAsync(false, default);
        Check(blocked.Count == 3 && blocked.All(x => !x.CanInstall && x.WinGetClientIssue.Contains(version)) &&
            blocked.Single(x => x.Id == "Fixture.Runtime").ResultDetails.Contains(version) &&
            !blocked.Single(x => x.Id == "Fixture.Duplicate").ResultDetails.Contains(version),
            "Capability failure hid a package-specific reason or failed to report the common client issue.");
        available = true;
        commands.Clear();
        var recovered = await scanner.ScanAsync(false, default);
        Check(recovered.Single(x => x.Id == "Fixture.Runtime") is
                { CanInstall: true, WinGetBinding: null, UnboundIdentitySha256: not null } &&
            recovered.Single(x => x.Id == "Fixture.Bound") is { CanInstall: true, WinGetBinding: not null } &&
            !recovered.Single(x => x.Id == "Fixture.Duplicate").CanInstall &&
            recovered.All(x => x.WinGetClientIssue.Length == 0) && commands.Order().SequenceEqual(new[] { "list", "upgrade" }),
            "A fresh scan did not recover the servicing client, retained stale diagnostics, or repeated help reads.");
        installerType = false;
        var partial = await scanner.ScanAsync(false, default);
        var needsInstallerType = partial.Single(x => x.Id == "Fixture.Bound");
        Check(partial.Single(x => x.Id == "Fixture.Runtime").CanInstall &&
            !needsInstallerType.CanInstall && !needsInstallerType.IsSelected && needsInstallerType.ResultDetails.Contains("--installer-type"),
            "Missing --installer-type must disable only the row whose approved recipe uses it, with the reason.");
        installerType = true;
        includeUnknown = false;
        ordinaryScans = 0;
        var knownOnly = await scanner.ScanAsync(true, default);
        Check(ordinaryScans == 1 && knownOnly.Single(x => x.Id == "Fixture.Runtime").CanInstall &&
            knownOnly.Single(x => x.Id == "Fixture.Bound").CanInstall && !knownOnly.Single(x => x.Id == "Fixture.Duplicate").CanInstall,
            "Requesting unknown versions prevented ordinary upgrades on a client missing only --include-unknown.");
    }

    private static async Task IncompatibleCategoryCannotBind()
    {
        foreach (var category in new[] { "msi", "msix", "portable", "inno", "unknown" })
        {
            var fixture = new Fixture(ServicedClient) { Category = category };
            var proposal = fixture.Proposal();
            Check(await fixture.Bind(proposal) is null, "A nullsoft recipe bound an incompatible installed category: " + category);
            var result = fixture.Upgrade(Freeze(ElevatedUpdateRunner.ToPlanItem(proposal)).ToPlanItem());
            Check(result.PreflightRejected && fixture.Dispatches == 0, "An unbound nullsoft recipe dispatched for " + category);
        }
    }

    private static async Task MissingCategoryRespectsHistoricalClient()
    {
        foreach (var client in new[] { NewerClient, ServicedClient, "v1.29.380" })
        {
            var f = new Fixture(client) { AdvertiseContract = true };
            var item = f.Proposal();
            var original = await f.Bind(item);
            Check(original is not null, "Test requires a bound installation.");
            var json = System.Text.Json.JsonSerializer.SerializeToNode(original)!.AsObject();
            json.Remove("RegisteredInstallerCategory");
            item.WinGetBinding = System.Text.Json.JsonSerializer.Deserialize<WinGetScopeBinding>(json.ToJsonString());
            var result = f.Upgrade(Freeze(ElevatedUpdateRunner.ToPlanItem(item)).ToPlanItem());
            Check(client == NewerClient ? result.Success && f.Dispatches == 1 : result.PreflightRejected && f.Dispatches == 0,
                "Missing installed category violated plan compatibility or removed an observable 1.30.310 constraint.");
        }
    }

    private static async Task InstalledCategoryDriftCannotVerifyTarget()
    {
        var fixture = new Fixture(ServicedClient);
        var item = fixture.Proposal();
        item.WinGetBinding = await fixture.Bind(item);
        Check(item.WinGetBinding is not null, "No initial binding for target verification.");
        var plan = Freeze(ElevatedUpdateRunner.ToPlanItem(item)).ToPlanItem();
        fixture.LocalVersion = "2.0";
        Check((await fixture.Verify(plan)).Verified, "The same category, local identity and target version failed verification.");
        fixture.Category = "nullsoft";
        Check(!(await fixture.Verify(plan)).Verified, "A changed installed category verified the frozen installation.");
    }

    private static Task EnglishDetailsRetainInstalledTechnology()
    {
        const string details = """
            Microsoft Visual Studio Code [Microsoft.VisualStudioCode]
            Version: 1.141.0
            Local Identifier: ARP\Machine\X64\{EA457B21-F73E-494C-ACAB-524FDE069978}_is1
            Installer Category: exe
            Installed Scope: Machine
            Installed Architecture: X64
            Origin Source: winget
            """;
        var identity = WinGetScopeGuard.ParseIdentity(details, "Microsoft.VisualStudioCode");
        Check(identity is { Scope: "machine", Architecture: "x64", InstallerType: "exe" },
            "Native English installed details lost the installation technology.");
        Check(WinGetScopeGuard.ParseIdentity(details + "\nInstaller Type: msi", "Microsoft.VisualStudioCode") is null,
            "Conflicting installed technology fields were accepted.");
        return Task.CompletedTask;
    }

    private static Task VerificationClientLossRemainsPending()
    {
        foreach (var failAt in new[] { 1, 2 })
        foreach (var mode in new[] { "missing", "drift", "cancel", "timeout" })
        {
            var checks = 0;
            var queries = 0;
            Task<ProcessResult> Client(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
            {
                if (++checks == failAt)
                {
                    if (mode == "missing") throw new InvalidOperationException("Registered App Installer unavailable");
                    if (mode == "cancel") throw new OperationCanceledException();
                    if (mode == "timeout") throw new TimeoutException();
                    return Task.FromResult(new ProcessResult(0, OlderClient, ""));
                }
                return Task.FromResult(new ProcessResult(0, NewerClient, ""));
            }
            try
            {
                var result = WinGetService.VerifyInstallation(new PlanItem
                {
                    Id = "Microsoft.Test", Source = "winget", AvailableVersion = "2.0", WinGetClientVersion = NewerClient
                }, (_, _) =>
                {
                    queries++;
                    return (new ProcessResult(0, "", ""), new List<WinGetPackageRow>
                    { new("Fixture", "Microsoft.Test", "2.0", "", "winget") });
                }, maxAttempts: 1, verifyClient: Client);
                Check(mode is "missing" or "drift", "Cancellation or timeout was swallowed.");
                Check(!result.Verified && !result.IsDefinitive && result.Status == UpdateVerificationStatuses.Unavailable,
                    "Client loss/drift declared success or failure instead of pending verification.");
            }
            catch (OperationCanceledException) when (mode == "cancel") { }
            catch (TimeoutException) when (mode == "timeout") { }
            Check(queries == failAt - 1, "Client was not checked before and after installed-version evidence.");
        }
        return Task.CompletedTask;
    }

    private static async Task FinalNativeBoundaryRejectsChangedClient()
    {
        foreach (var verb in new[] { "upgrade", "install" })
        foreach (var observed in new[] { OlderClient, NewerClient, ServicedClient, UnknownClient, "v1.30.311" })
        {
            var effects = 0;
            Task<ProcessResult> Execute(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
            {
                if (args[0] == "--version") return Task.FromResult(new ProcessResult(0, observed, ""));
                effects++;
                return Task.FromResult(new ProcessResult(0, "fixture", ""));
            }
            var result = await WinGetService.ExecutePinnedAsync(new PlanItem { WinGetClientVersion = NewerClient },
                [verb], default, TimeSpan.FromSeconds(1), Execute);
            Check(observed == NewerClient ? result.Success && effects == 1 : result.PreflightRejected && effects == 0,
                "Final native boundary did not enforce the frozen client for " + verb);
        }
    }

    private static async Task ReviewedClientsBindObservedVersion()
    {
        foreach (var client in new[] { OlderClient, NewerClient, ServicedClient })
        {
            var fixture = new Fixture(client);
            var item = fixture.Proposal();
            item.WinGetBinding = await fixture.Bind(item);
            Check(item.WinGetBinding?.ClientVersion == client, $"Binding did not record the observed reviewed client {client}.");
            var plan = Freeze(ElevatedUpdateRunner.ToPlanItem(item)).ToPlanItem();
            Check(plan.WinGetClientVersion == client && fixture.Upgrade(plan).Success && fixture.Dispatches == 1,
                "Unchanged reviewed client did not reach the simulated installer boundary.");
        }
    }

    private static async Task UnsupportedClientNeverDispatches()
    {
        foreach (var client in new[] { UnknownClient, "v1.30.311", "v1.30.310-preview" })
        {
            var fixture = new Fixture(client);
            Check(await fixture.Bind(fixture.Proposal()) is null,
                "An adjacent but unreviewed client could create a binding.");
            var rejected = fixture.Upgrade(Freeze(ElevatedUpdateRunner.ToPlanItem(fixture.Proposal())).ToPlanItem());
            Check(rejected.PreflightRejected && !rejected.Success && fixture.Dispatches == 0,
                "An unreviewed client reached dispatch through an unbound plan.");
        }
    }

    private static async Task ReviewedClientDriftStopsDispatch()
    {
        foreach (var (initial, changed) in new[] { (OlderClient, NewerClient), (NewerClient, OlderClient),
            (NewerClient, ServicedClient), (ServicedClient, NewerClient) })
        foreach (var bound in new[] { false, true })
        {
            var fixture = new Fixture(initial);
            var item = fixture.Proposal();
            if (bound)
            {
                item.WinGetBinding = await fixture.Bind(item);
                Check(item.WinGetBinding is not null, "Fixture did not create a bound plan.");
            }
            var snapshot = Freeze(ElevatedUpdateRunner.ToPlanItem(item));
            Check(fixture.Upgrade(snapshot.ToPlanItem()).Success && fixture.Dispatches == 1,
                "Unchanged plan was not selectable at the simulated boundary.");
            fixture.Client = changed;
            var refused = fixture.Upgrade(snapshot.ToPlanItem());
            Check(refused.PreflightRejected && !refused.Success && fixture.Dispatches == 1,
                "A reviewed client different from the consented version reached dispatch.");
        }
    }

    private static async Task SnapshotFreezesClientVersion()
    {
        var fixture = new Fixture(OlderClient);
        var proposal = fixture.Proposal();
        proposal.WinGetBinding = await fixture.Bind(proposal);
        Check(proposal.WinGetBinding is not null, "Fixture did not create a bound plan.");
        var dto = ElevatedUpdateRunner.ToPlanItem(proposal);
        var snapshot = Freeze(dto);
        dto.WinGetClientVersion = NewerClient;
        var copy = snapshot.ToPlanItem();
        Check(copy.WinGetClientVersion == OlderClient && RunnerPlanItem.Matches(proposal, copy),
            "The frozen plan did not preserve the proposal's client version.");
        copy.WinGetClientVersion = NewerClient;
        Check(!RunnerPlanItem.Matches(proposal, copy) && snapshot.ToPlanItem().WinGetClientVersion == OlderClient &&
            snapshot.ToUpdateItem().WinGetClientVersion == OlderClient,
            "Client version is missing from plan matching or escaped the snapshot copy.");
        RejectSnapshot(dto, "Conflicting proposal and binding client versions were accepted.");
        dto.WinGetClientVersion = "v1.29.290\n";
        RejectSnapshot(dto, "A client version containing a control character was accepted.");
    }

    private static RunnerPlanItem Freeze(PlanItem item) =>
        RunnerPlanSnapshot.Create(new UpdatePlan { Items = [item] }, requireAdministrator: false).Items.Single();

    private static void RejectSnapshot(PlanItem item, string message)
    {
        try { _ = Freeze(item); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }

    private static async Task UnboundManifestIsFrozen()
    {
        var f = new Fixture(ServicedClient) { AdvertiseContract = true };
        var row = f.Proposal();
        row.UnboundManifestSha256 = WinGetScopeGuard.Digest(f.CurrentManifest);
        Check(await f.Validate(ElevatedUpdateRunner.ToPlanItem(row)) is not null, "A manifest alone authorized a different copy.");
        row.UnboundIdentitySha256 = f.LocalDigest();
        var plan = new RunnerPlanItem(ElevatedUpdateRunner.ToPlanItem(row)).ToPlanItem();
        Check(await f.Validate(plan) is null, "Unchanged unbound recipe failed preflight.");
        f.CurrentManifest = f.CurrentManifest.Replace("installer.exe", "other.exe");
        Check(await f.Validate(plan) is not null, "A changed installer URL passed the original consent.");
    }

    private sealed class Fixture(string client)
    {
        private const string Id = "Fixture.Client";
        private const string Name = "Fixture Client";
        private const string LocalId = @"ARP\User\X64\Fixture Client";
        private const string Manifest = """
            PackageIdentifier: Fixture.Client
            PackageVersion: 2.0
            Scope: user
            InstallerType: nullsoft
            UpgradeBehavior: install
            ElevationRequirement: elevationProhibited
            Installers:
            - Architecture: x64
              InstallerUrl: https://example.invalid/installer.exe
              InstallerSha256: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
            """;

        public string CurrentManifest { get; set; } = Manifest;
        public string LocalDigest() => Guard().UnboundIdentityDigest(new(Name, LocalVersion, LocalId, "user", "x64", Category));
        public Task<ProcessResult?> Validate(PlanItem plan) => Guard().ValidateAsync(plan);
        public string Client { get; set; } = client;
        public string Category { get; set; } = "exe";
        public string LocalVersion { get; set; } = "1.0";
        public int Dispatches { get; private set; }
        public bool AdvertiseContract { get; init; }

        public UpdateItem Proposal() => new()
        {
            Id = Id, Name = Name, Source = "winget", Kind = UpdateKind.Software,
            InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = Client
        };

        public Task<WinGetScopeBinding?> Bind(UpdateItem item) => Guard().PrepareAsync(item, Manifest, default);
        public ProcessResult Upgrade(PlanItem item) => WinGetService.Upgrade(item, true, Dispatch, Guard());
        public Task<UpdateVerificationResult> Verify(PlanItem item) => Guard().VerifyAsync(item);

        private WinGetScopeGuard Guard() => new(Read, (_, _, _) => Task.FromResult<string?>(CurrentManifest),
            () => "S-1-5-21-1000", (_, _) => "user", "x64", isAdministrator: () => false,
            readDisplayVersion: _ => LocalVersion);

        private Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan _)
        {
            token.ThrowIfCancellationRequested();
            if (args is [var command, "--help"])
                return Task.FromResult(AdvertiseContract ? new ProcessResult(0, Help(command, Client), "") : new ProcessResult(1, "", ""));
            return Task.FromResult(args[0] switch
            {
                "--version" => new ProcessResult(0, Client, ""),
                "list" => new ProcessResult(0, $"{Name} [{Id}]\nVersion: {LocalVersion}\nLocal Identifier: {LocalId}\nInstalled Scope: user\nInstalled Architecture: x64\nInstaller Category: {Category}\n", ""),
                _ => throw new InvalidOperationException("Unexpected command at the read-only boundary.")
            });
        }

        private Task<ProcessResult> Dispatch(IReadOnlyList<string> args, CancellationToken token, TimeSpan _)
        {
            token.ThrowIfCancellationRequested();
            Check(args[0] == "upgrade", "Unexpected simulated installation command.");
            Dispatches++;
            return Task.FromResult(new ProcessResult(0, "simulated", ""));
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
