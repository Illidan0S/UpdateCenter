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
        var safety = catalogRoot is null ? null : new WinGetManifestSafetyService(Inspect,
            createGuard: read => WinGetScopeGuard.Native(read, ReadManifest));
        var software = new WinGetService(ScanRead, safety);
        var providers = ScanServices.Create() with { Software = software.ScanAsync };
        var vm = new MainViewModel(providers);
        LocalizationService.Initialize(vm.Settings.LanguageMode);
        var started = DateTime.UtcNow;
        await vm.ScanAsync();
        if (vm.Progress != 100 || vm.Settings.LastScanUtc is null || vm.Settings.LastScanUtc < started)
            throw new InvalidOperationException("The scan did not complete.");
        var items = vm.Updates.ToArray();
        if (frozenIds is not null && (items.Length != frozenIds.Count || !frozenIds.SetEquals(items.Select(x => x.Id))))
            throw new InvalidDataException("The resolved candidates differ from the frozen inventory.");
        var checks = new List<object>();
        var simulated = 0;
        var admitted = 0;
        var admittedAfterChoice = 0;
        var guard = WinGetScopeGuard.Native(ReadOnlyCommand, ReadManifest);
        foreach (var item in items)
        {
            bool? passed = null;
            bool? simulatedDispatch = null;
            string? refusal = null;
            if (item.CanInstall && item.Source == "winget" && item.Kind != UpdateKind.Driver)
            {
                var plan = ElevatedUpdateRunner.ToPlanItem(item);
                var failure = await guard.ValidateAsync(plan, default, WinGetService.BuildOperationArguments(plan, vm.Settings.SilentSoftwareInstall));
                passed = failure is null;
                refusal = failure?.StandardError;
                if (passed == true && plan.PackageOperation == PackageOperations.Upgrade && plan.WinGetBinding?.CopySelection is null &&
                    !await WinGetService.HasSingleInventoryRowAsync(plan, ReadOnlyCommand, CancellationToken.None))
                {
                    passed = false;
                    refusal = "WinGet no longer reports exactly one inventory row for this package.";
                }
                if (passed == true && plan.WinGetBinding?.IsAlternative == true &&
                    !await guard.AlternativeDispatchStillCurrentAsync(plan, CancellationToken.None))
                {
                    passed = false;
                    refusal = "The alternative no longer applies to the same installed copy.";
                }
                if (passed == true && plan.WinGetBinding?.Portable is not null)
                {
                    var argv = WinGetService.BuildOperationArguments(plan, vm.Settings.SilentSoftwareInstall);
                    // Only the exact approved argv is intercepted. Every other call goes through the read-only allowlist.
                    Task<ProcessResult> Simulate(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
                    {
                        if (!args.SequenceEqual(argv)) return ReadOnlyCommand(args, ct, timeout);
                        simulatedDispatch = true;
                        return Task.FromResult(new ProcessResult(0, "Simulated native dispatch", ""));
                    }
                    var result = await WinGetService.ExecutePinnedAsync(plan, argv, CancellationToken.None,
                        TimeSpan.FromSeconds(90), Simulate, guard);
                    passed = result.Success && simulatedDispatch == true;
                    if (passed == true) simulated++;
                    else refusal = result.StandardError;
                }
                if (passed == true) admitted++;
            }
            var choices = new List<object>();
            var anyChoicePassed = false;
            foreach (var choice in item.CopyChoices)
            {
                var choicePassed = false;
                var reason = choice.BlockReason;
                if (choice.Eligible)
                {
                    var chosen = await software.SelectCopyAsync(item, choice, CancellationToken.None, vm.Settings.SilentSoftwareInstall);
                    if (chosen?.CanInstall == true && chosen.WinGetBinding?.CopySelection is not null)
                    {
                        var plan = ElevatedUpdateRunner.ToPlanItem(chosen);
                        var failure = await guard.ValidateAsync(plan, default, WinGetService.BuildOperationArguments(plan, vm.Settings.SilentSoftwareInstall));
                        choicePassed = failure is null && await guard.SelectedDispatchStillCurrentAsync(plan, CancellationToken.None);
                        reason = failure?.StandardError ?? "";
                        if (!choicePassed && reason.Length == 0) reason = "The selected installation changed before dispatch.";
                    }
                    else reason = "Selection could not be bound to a current registration.";
                }
                anyChoicePassed |= choicePassed;
                choices.Add(new { choice.Name, choice.Scope, choice.Architecture, choice.InstalledVersion, choice.AvailableVersion,
                    choice.LocalId, choice.Eligible, PreflightAdmitted = choicePassed, Reason = reason });
            }
            if (passed != true && anyChoicePassed) admittedAfterChoice++;
            checks.Add(new { item.Id, item.InstalledVersion, item.AvailableVersion, item.Status, item.CanInstall, item.IsSelected,
                item.RequiresRiskConfirmation, item.WinGetClientVersion, item.WinGetClientIssue, item.ResultDetails, PreflightAdmitted = passed,
                PreflightReason = refusal, SimulatedDispatch = simulatedDispatch, InspectedMsi = item.WinGetBinding?.MsiMajorUpgrade, CopyChoices = choices });
        }
        var report = new { StartedUtc = started, ManifestSnapshot = catalogRoot is null ? null : Path.GetFullPath(catalogRoot), FrozenOffersSha256 = offersPath is null ? null :
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(offersPath))), Detected = items.Length, Selectable = items.Count(x => x.CanInstall),
            Preselected = vm.SelectedCount, WinGetPreflightPassed = admitted, AdditionalPackagesAfterChoice = admittedAfterChoice,
            TotalAfterChoice = admitted + admittedAfterChoice, SimulatedPortableDispatches = simulated, Installations = 0, vm.StatusText, vm.CurrentItemText, Items = checks };
        var directory = Path.GetFullPath("_output/coverage");
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, $"inventory-{started:yyyyMMdd-HHmmssfff}.json");
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Detected {report.Detected}; selectable {report.Selectable}; WinGet preflight admitted {admitted}; additional after choice {admittedAfterChoice}. {output}");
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
