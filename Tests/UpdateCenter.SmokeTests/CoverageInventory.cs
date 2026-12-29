using System.Text.Json;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

// Explicit operator mode. Only scan providers and the read-only preflight are reachable.
internal static class CoverageInventory
{
#if COVERAGE_PROBE_ONLY
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 0 && !(args.Length is 2 or 3 && args[0] == "--coverage-offers-readonly")) return 2;
        Console.WriteLine("UpdateCenter · Scansione e verifica delle copie in sola lettura. Il risultato viene salvato in _output/coverage.");
        AppPaths.InitializeRoot(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests", Guid.NewGuid().ToString("N")));
        await RunAsync(args.ElementAtOrDefault(1), args.ElementAtOrDefault(2));
        return 0;
    }
#endif
    internal static Task RunAsync(string? offersPath = null, string? catalogRoot = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await CaptureAsync(offersPath, catalogRoot); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    // ScanAsync can complete even when its software provider failed.
    internal static async Task<MainViewModel> ScanCheckedAsync(ScanServices providers)
    {
        bool softwareCompleted = false;
        var vm = new MainViewModel(providers with
        {
            Software = async (first, second, token) =>
            {
                var result = await providers.Software(first, second, token);
                softwareCompleted = true;
                return result;
            }
        });
        LocalizationService.Initialize(vm.Settings.LanguageMode);
        var started = DateTime.UtcNow;
        await vm.ScanAsync();
        if (!softwareCompleted) throw new InvalidDataException("Software inventory unavailable.");
        if (!vm.LastScanFinalized || vm.Progress != 100 || vm.Settings.LastScanUtc is null || vm.Settings.LastScanUtc < started)
            throw new InvalidOperationException("The scan did not complete.");
        return vm;
    }

    private static async Task CaptureAsync(string? offersPath, string? catalogRoot)
    {
        var production = Path.GetFullPath(AppPaths.ResolveDefaultRoot());
        if (string.Equals(production, Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The native inventory requires an isolated data root.");
        Directory.CreateDirectory(AppPaths.DataDirectory);
        foreach (var file in new[] { AppPaths.SettingsFile, AppPaths.WinGetApplicabilityFile })
        {
            var source = Path.Combine(production, Path.GetFileName(file));
            if (File.Exists(source)) File.Copy(source, file);
        }
        Environment.SetEnvironmentVariable("UPDATECENTER_SCAN_DIAGNOSTICS", "1");
        var scanOnly = Environment.GetEnvironmentVariable("UPDATECENTER_COVERAGE_SCAN_ONLY") == "1";
        if (catalogRoot is not null && !Directory.Exists(Path.Combine(catalogRoot, "manifests")))
            throw new DirectoryNotFoundException("The catalog snapshot has no manifests directory.");
        var offers = offersPath is null ? null : File.ReadAllText(offersPath);
        var frozenIds = offers is null ? null : WinGetService.ParseUpgradeTable(offers).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (frozenIds?.Count == 0) throw new InvalidDataException("The frozen offers table is empty.");
        Task<ProcessResult> ScanRead(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout) =>
            offers is not null && args.Count >= 4 && args[0] == "upgrade" && args[1] == "--accept-source-agreements"
                ? Task.FromResult(new ProcessResult(0, offers, ""))
                : ReadOnlyCommand(args, token, timeout);

        async Task<string?> ReadManifest(string id, string version, CancellationToken token)
        {
            if (catalogRoot is null) return await WinGetManifestSafetyService.ReadManifestAsync(id, version, token);
            if (!WinGetService.IsSafePackageId(id) || !WinGetService.IsExactPackageVersion(version)) return null;
            foreach (var uri in WinGetManifestSafetyService.BuildManifestUris(id, version))
            {
                var path = Path.Combine(catalogRoot, Uri.UnescapeDataString(uri.AbsolutePath.Split("/master/", 2)[1]).Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path)) return await File.ReadAllTextAsync(path, token);
            }
            return null;
        }
        async Task<WinGetManifestSafetyService.ManifestInspection> Inspect(string id, string version, CancellationToken token)
        {
            var manifest = await ReadManifest(id, version, token);
            return manifest is null ? new(WinGetUpgradeSafety.Unknown, 0, "", null) :
                new(WinGetManifestSafetyService.ParseUpgradeSafety(manifest), 0,
                    WinGetManifestSafetyService.ParseInstallerScope(manifest), manifest);
        }
        var safety = catalogRoot is null
            ? new WinGetManifestSafetyService { DeferSizeLookup = scanOnly }
            : new WinGetManifestSafetyService(Inspect, createGuard: read => WinGetScopeGuard.Native(read, ReadManifest));
        var software = new WinGetService(ScanRead, safety, resolveUniqueCopies: true);
        var providers = ScanServices.Create() with { Software = software.ScanAsync };
        var started = DateTime.UtcNow;
        var vm = await ScanCheckedAsync(providers);
        var items = vm.Updates.ToArray();
        if (frozenIds is not null && (items.Length != frozenIds.Count || !frozenIds.SetEquals(items.Select(x => x.Id))))
            throw new InvalidDataException("The resolved candidates differ from the frozen inventory.");
        var checks = new List<object>();
        var simulated = 0;
        var simulatedPortable = 0;
        var admitted = 0;
        var admittedAfterChoice = 0;
        var afterInspection = 0;
        var inspectionFile = Environment.GetEnvironmentVariable("UPDATECENTER_COVERAGE_COMPANION_MSI");
        var guard = WinGetScopeGuard.Native(ReadOnlyCommand, ReadManifest);
        foreach (var item in items)
        {
            var observation = scanOnly ? new Observation() :
                await MeasureAsync(item, vm.Settings.SilentSoftwareInstall, guard, ReadOnlyCommand);
            if (observation.PreflightAdmitted == true) admitted++;
            if (observation.SimulatedDispatch == true)
            {
                simulated++;
                if (item.WinGetBinding?.Portable is not null) simulatedPortable++;
            }
            var choices = new List<object>();
            var anyChoicePassed = false;
            foreach (var choice in item.CopyChoices)
            {
                Observation choiceResult = new();
                var reason = choice.BlockReason;
                if (!scanOnly && choice.Eligible && !item.IsCopyAutoSelected)
                {
                    var chosen = await software.SelectCopyAsync(item, choice, CancellationToken.None, vm.Settings.SilentSoftwareInstall);
                    if (chosen?.CanInstall == true && chosen.WinGetBinding?.CopySelection is not null)
                    {
                        choiceResult = await MeasureAsync(chosen, vm.Settings.SilentSoftwareInstall, guard, ReadOnlyCommand);
                        reason = choiceResult.PreflightReason ?? choiceResult.DispatchReason ?? "";
                    }
                    else reason = "Selection could not be bound to a current registration.";
                }
                anyChoicePassed |= choiceResult.PreflightAdmitted == true;
                choices.Add(new { choice.Name, choice.Scope, choice.Architecture, choice.InstalledVersion, choice.AvailableVersion,
                    choice.LocalId, choice.Eligible, choiceResult.PreflightAdmitted, choiceResult.DispatchChecksPassed,
                    choiceResult.SourceVerified, choiceResult.SimulatedDispatch, Reason = reason });
            }
            if (observation.PreflightAdmitted != true && anyChoicePassed) admittedAfterChoice++;
            Observation? inspected = null;
            if (!scanOnly && item.CanInspectInstaller && item.InspectBurnChain &&
                Environment.GetEnvironmentVariable("UPDATECENTER_COVERAGE_INSPECT_BURN") == "1")
            {
                var inspectedBundle = await software.InspectCompanionAsync(item, default, vm.Settings.SilentSoftwareInstall);
                if (inspectedBundle is { CanInstall: true, IsSelected: false, RequiresRiskConfirmation: true, WinGetBinding.BurnChain: not null })
                {
                    inspected = await MeasureAsync(inspectedBundle, vm.Settings.SilentSoftwareInstall, guard, ReadOnlyCommand);
                    if (inspected is { PreflightAdmitted: true, DispatchChecksPassed: true, SourceVerified: true, SimulatedDispatch: true })
                        afterInspection++;
                }
            }
            else if (!scanOnly && item.CanInspectInstaller && !item.InspectBurnChain && !string.IsNullOrEmpty(inspectionFile))
            {
                var raw = await ReadManifest(item.Id, item.AvailableVersion, default);
                var recipe = raw is null ? null : WinGetScopeGuard.CompanionRecipe(
                    WinGetInstallerMetadata.Parse(raw), "x64", Environment.OSVersion.Version);
                if (recipe is not null)
                {
                    // Copy only the pinned inspection bytes into the already isolated profile.
                    using var input = File.OpenRead(inspectionFile);
                    if (input.Length > 384L * 1024 * 1024 ||
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)) != recipe.Hash.ToUpperInvariant())
                        throw new InvalidDataException("Unexpected inspection file.");
                    input.Position = 0;
                    using (var outputFile = new FileStream(CompanionTarget.InspectionPath(recipe.Hash), FileMode.CreateNew))
                        input.CopyTo(outputFile);
                    var proposed = await software.InspectCompanionAsync(item, default, vm.Settings.SilentSoftwareInstall);
                    if (proposed is { CanInstall: true, IsSelected: false, RequiresRiskConfirmation: true, WinGetBinding.CompanionMsi: not null })
                    {
                        inspected = await MeasureAsync(proposed, vm.Settings.SilentSoftwareInstall, guard, ReadOnlyCommand);
                        if (inspected is { PreflightAdmitted: true, DispatchChecksPassed: true, SourceVerified: true, SimulatedDispatch: true })
                            afterInspection++;
                    }
                }
            }
            checks.Add(new { item.Id, item.Name, Kind = item.Kind.ToString(), item.Source, item.PackageOperation,
                item.InstalledVersion, item.AvailableVersion, item.Status, item.CanInstall, item.IsSelected,
                item.IsCopyAutoSelected, item.HasSharedExecutable,
                Scope = item.WinGetBinding?.Scope ?? item.WinGetVerification?.Scope,
                Architecture = item.WinGetBinding?.Architecture ?? item.WinGetVerification?.Architecture,
                InstallerType = item.WinGetBinding?.InstallerType, HasBinding = item.WinGetBinding is not null,
                HasVerificationProof = item.WinGetVerification is not null, HasUnboundIdentity = item.UnboundIdentitySha256 is not null,
                HasUnboundManifest = item.UnboundManifestSha256 is not null, item.HasUnverifiedInstallerMetadata,
                item.RequiresRiskConfirmation, ConsentGranted = (bool?)null, item.WinGetClientVersion, item.WinGetClientIssue,
                item.ResultDetails, observation.PreflightAdmitted, observation.PreflightReason, observation.DispatchChecksPassed,
                observation.DispatchReason, observation.SourceVerified, observation.SimulatedDispatch, FinalVerification = (bool?)null,
                InspectedMsi = item.WinGetBinding?.MsiMajorUpgrade, CopyChoices = choices, item.CanInspectInstaller, item.InspectBurnChain, AfterInspection = inspected });
        }
        // A skipped measurement is not a negative result, even for an empty inventory.
        int? Measured(int value) => scanOnly ? null : value;
        var report = new { StartedUtc = started, ScanOnly = scanOnly, PartialScan = vm.HasFailedSources, vm.ScanSourcesDetails,
            ManifestSnapshot = catalogRoot is null ? null : Path.GetFullPath(catalogRoot), FrozenOffersSha256 = offersPath is null ? null :
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(offersPath))), Detected = items.Length, Selectable = items.Count(x => x.CanInstall),
            Preselected = vm.SelectedCount, WinGetPreflightPassed = Measured(admitted), AdditionalPackagesAfterChoice = Measured(admittedAfterChoice),
            TotalAfterChoice = Measured(admitted + admittedAfterChoice), SimulatedDispatches = Measured(simulated),
            AdditionalAfterInspection = Measured(afterInspection), TotalWithInspection = Measured(admitted + admittedAfterChoice + afterInspection),
            SimulatedPortableDispatches = Measured(simulatedPortable), Installations = 0, vm.StatusText, vm.CurrentItemText, Items = checks };
        var directory = Path.GetFullPath("_output/coverage");
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, $"inventory-{started:yyyyMMdd-HHmmssfff}.json");
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        var summary = scanOnly ? "scan only, no preflight or dispatch checks" :
            $"WinGet preflight admitted {admitted}; simulated direct dispatches {simulated}; additional after choice {admittedAfterChoice}; " +
            $"additional after package checks {afterInspection}; total admitted {report.TotalWithInspection}";
        Console.WriteLine($"Partial scan: {report.PartialScan}; detected {report.Detected}; selectable {report.Selectable}; preselected {report.Preselected}; {summary}. {output}");
    }

    internal sealed record Observation(bool? PreflightAdmitted = null, string? PreflightReason = null,
        bool? DispatchChecksPassed = null, string? DispatchReason = null, bool? SimulatedDispatch = null,
        bool? SourceVerified = null);

    // All reads are injected. A simulation may record exactly one pinned command, never run it.
    internal static async Task<Observation> MeasureAsync(UpdateItem item, bool silent, WinGetScopeGuard guard,
        WinGetCommand read)
    {
        if (!item.CanInstall || item.Source != "winget" || item.Kind == UpdateKind.Driver) return new();
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var argv = WinGetService.BuildOperationArguments(plan, silent);
        var failure = await guard.ValidateAsync(plan, default, argv);
        if (failure is not null) return new(false, failure.StandardError);

        if (plan.PackageOperation != PackageOperations.Upgrade) return new(true);
        bool intercepted = false, sourceChecked = false, pinnedChecksStarted = false;
        Task<ProcessResult> Intercept(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            if (args.SequenceEqual(argv))
            {
                if (intercepted || !sourceChecked) throw new InvalidOperationException("Unexpected simulated dispatch.");
                intercepted = true;
                return Task.FromResult(new ProcessResult(0, "Simulated dispatch", ""));
            }
            if (args[0] is "upgrade" or "install" && args is not [_, "--help"])
                throw new InvalidOperationException("Unexpected operation in dispatch checks.");
            // A duplicate inventory stops the attempt before the pinned client check.
            if (args is ["--version"]) pinnedChecksStarted = true;
            if (args is ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"])
                sourceChecked = true;
            return read(args, ct, timeout);
        }

        var result = await WinGetService.ExecuteWithClientAsync(plan, argv, default,
            TimeSpan.FromSeconds(90), Intercept, guard);
        var dispatched = result.Success && intercepted;
        return new(true, DispatchChecksPassed: dispatched, DispatchReason: dispatched ? null : result.StandardError,
            SimulatedDispatch: pinnedChecksStarted ? dispatched : null, SourceVerified: sourceChecked ? intercepted : null);
    }

    private static Task<ProcessResult> ReadOnlyCommand(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
    {
        var allowed = args switch
        {
            ["--version"] => true,
            ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"] => true,
            ["pin", "list", "--disable-interactivity", "--nowarn"] => true,
            ["pin", "list", "--source", "winget", "--disable-interactivity", "--nowarn"] => true,
            ["show", "--id", var id, "--exact", "--source", "winget", "--versions", "--disable-interactivity", "--nowarn"]
                => WinGetService.IsSafePackageId(id),
            ["list" or "upgrade" or "install", "--help"] => true,
            ["show", "--id", var bundleId, "--exact", "--source", "winget", "--version", var bundleVersion,
                "--scope", "machine" or "user", "--architecture", "x64", "--installer-type", "burn", "--disable-interactivity", "--nowarn"]
                => WinGetService.IsSafePackageId(bundleId) && WinGetService.IsExactPackageVersion(bundleVersion),
            ["show", "--id", var msiId, "--exact", "--source", "winget", "--version", var msiVersion,
                "--architecture", "x64" or "x86", "--installer-type", "wix" or "msi", "--disable-interactivity", "--nowarn"]
                => WinGetService.IsSafePackageId(msiId) && WinGetService.IsExactPackageVersion(msiVersion),
            ["show", "--id", "ArduinoSA.IDE.stable", "--exact", "--source", "winget", "--version", var target,
                "--architecture", "x64", "--installer-type", "nullsoft", "--disable-interactivity", "--nowarn"]
                => WinGetService.IsExactPackageVersion(target),
            ["show", "--id", var id, "--exact", "--source", "winget", "--version", var version, "--scope", "machine" or "user",
                "--architecture", "x64" or "x86" or "arm64", "--installer-type", "msix" or "wix" or "msi" or "exe" or "inno" or "nullsoft" or "portable",
                "--disable-interactivity", "--nowarn"] => WinGetService.IsSafePackageId(id) && WinGetService.IsExactPackageVersion(version),
            ["list" or "upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn"] => true,
            ["upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn", "--include-unknown"] => true,
            ["list", "--id", var id, "--exact", "--source", "winget", "--details", "--disable-interactivity", "--nowarn"]
                => WinGetService.IsSafePackageId(id),
            ["list", "--id", var id, "--exact", "--source", "winget", "--scope", var scope,
                "--details", "--disable-interactivity", "--nowarn"] => scope is "user" or "machine" &&
                    (WinGetService.IsSafePackageId(id) || WinGetScopeGuard.ValidLocalId(id, scope)),
            ["list", "--name", var name, "--exact", "--source", "winget", "--details", "--disable-interactivity", "--nowarn"]
                => SafeName(name),
            ["list", "--id", var id, "--exact", "--source", "winget", "--scope", "user" or "machine", "--name",
                var name, "--details", "--disable-interactivity", "--nowarn"] => WinGetService.IsSafePackageId(id) && SafeName(name),
            ["list", "--id", var id, "--exact", "--source", "winget", "--details", "--disable-interactivity",
                "--nowarn", "--scope", "user" or "machine"] => WinGetService.IsSafePackageId(id),
            _ => false
        };
        if (!allowed) throw new InvalidOperationException("Unexpected command in the read-only inventory.");
        // A diagnostic scan must not accept new source agreements on behalf of the user.
        return WinGetService.ExecuteAsync(args.Where(x => x != "--accept-source-agreements").ToArray(), token, timeout);
    }

    private static bool SafeName(string name) => name.Length is > 0 and <= 256 && !name.StartsWith('-') &&
        !name.Any(char.IsControl) && name.Trim() == name;
}
