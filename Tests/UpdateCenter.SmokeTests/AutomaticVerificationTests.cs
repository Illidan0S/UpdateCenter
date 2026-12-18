using System.Reflection;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class AutomaticVerificationTests
{
    internal static async Task RunAsync()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Isolated test data required");
        UnboundPendingHistory();
        Console.WriteLine("PASS UnboundPendingHistory");
        foreach (var test in new Func<Task>[] { DetailedIdentityAndMappedVersion, EnglishOriginSourceIsRequiredAndUnique, RejectWrongEvidence,
            ReplacedAliasCannotConfirmRegistration,
            ConsentAndPreflightDrift, BoundedRegistrationRetries, DeferredStartupAndRestart, InstallerFailureIsNotRewritten,
            MicrosoftManifestReplay, RemovalUsesExistingBurnFamily, RemovalRequiresUniqueStableFamily, ScanVerificationBudget })
        {
            await test(); Console.WriteLine("PASS " + test.Method.Name);
        }
    }

    private const string EaFamily = "{ADF2591E-00D2-4FFF-9BF4-9CCDAE6BDC67}";

    private static Fixture EaRemoval()
    {
        var f = new Fixture { Id = "ElectronicArts.EADesktop", OldVersion = "13.778.0.6291", OldRaw = "13.778.0.6291",
            Version = "13.832.0.6345", Raw = "13.832.0.6345", Client = "v1.30.310",
            OldLocal = @"ARP\Machine\X86\{a36332e1-3e44-4857-8cf4-dd2e3048f2a8}",
            CurrentLocal = @"ARP\Machine\X86\{2c2007ed-70b6-49a3-87de-203e9c96070e}",
            SourceLabel = "Origin Source", TypeLabel = "Installer Category",
            Manifest = """
                PackageIdentifier: ElectronicArts.EADesktop
                PackageVersion: 13.832.0.6345
                InstallerType: burn
                Scope: machine
                UpgradeBehavior: uninstallPrevious
                ProductCode: '{2c2007ed-70b6-49a3-87de-203e9c96070e}'
                AppsAndFeaturesEntries:
                - UpgradeCode: '{ADF2591E-00D2-4FFF-9BF4-9CCDAE6BDC67}'
                Installers:
                - Architecture: x64
                  InstallerUrl: https://example.invalid/EAappInstaller.exe
                  InstallerSha256: E403AAAE8099AD8CD37DB0219A0CB964E0589306929315D9F5C5C5F24B7EB7B2
                """
        };
        f.RemovalDigest = WinGetScopeGuard.Digest(f.Manifest);
        f.UniqueFamily = (family, local) => family == EaFamily && local.Equals(f.InstallCompleted ? f.CurrentLocal : f.OldLocal, StringComparison.OrdinalIgnoreCase);
        f.Registrations = local => local.Equals(f.OldLocal, StringComparison.OrdinalIgnoreCase) ? !f.InstallCompleted ? true : f.OldExists :
            local.Equals(f.CurrentLocal, StringComparison.OrdinalIgnoreCase) && f.InstallCompleted;
        return f;
    }

    private static async Task RemovalUsesExistingBurnFamily()
    {
        var f = EaRemoval();
        var plan = await f.Prepare();
        var item = f.Item();
        var scanner = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(
                new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.RemovesPreviousVersion, 0, "machine", f.Manifest)),
            _ => f.Guard, (_, _) => "machine", "x64", () => false);
        await scanner.ApplyAsync([item], default, f.Execute);
        Check(item.CanInstall && !item.IsSelected && item.RequiresRiskConfirmation &&
            item.WinGetVerification is { RemovalUpgradeCode: EaFamily } scanProof && item.RemovalManifestSha256 == scanProof.ManifestSha256,
            "The scan did not retain a separately consented Burn upgrade with matching family and digest.");
        var frozen = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false).Items.Single().ToPlanItem();
        Check(frozen.WinGetVerification is { RemovalUpgradeCode: EaFamily } proof &&
            proof.ManifestSha256 == frozen.RemovalManifestSha256 && proof.OldLocalId == f.OldLocal && proof.TargetLocalId == f.CurrentLocal,
            "Removal did not freeze the two registrations and the manifest's Burn family.");
        string[] command = [];
        Task<ProcessResult> FakeDispatch(IReadOnlyList<string> args, CancellationToken _, TimeSpan __)
        { command = args.ToArray(); return Task.FromResult(new ProcessResult(0, "simulated", "")); }
        Check(WinGetService.Upgrade(frozen, true, FakeDispatch, f.Guard).Success && command.Length > 0 && command[0] == "upgrade",
            "Approved, unchanged Burn transition did not reach the simulated upgrade.");
        foreach (var (flag, value) in new[] { ("--id", f.Id), ("--version", f.Version), ("--source", "winget"),
                     ("--scope", "machine"), ("--architecture", "x64"), ("--installer-type", "burn") })
        {
            int index = Array.IndexOf(command, flag);
            Check(index >= 0 && index + 1 < command.Length && command[index + 1] == value, "Missing Burn execution constraint " + flag);
        }
        frozen.RemovalManifestSha256 = new string('B', 64);
        Check(WinGetService.ValidateTarget(frozen) is not null, "Divergent removal and verification digests were accepted.");
        f.InstallCompleted = true;
        Check((await f.Guard.VerifyAsync(plan)).Verified, "New version and new family registration were not verified.");
        f.OldExists = true;
        Check(!(await f.Guard.VerifyAsync(plan)).Verified, "Parallel old and new copies produced success.");
        f.OldExists = false;
        f.UniqueFamily = (_, _) => false;
        Check(!(await f.Guard.VerifyAsync(plan)).Verified, "Wrong or ambiguous installed Burn family produced success.");
    }

    private static async Task RemovalRequiresUniqueStableFamily()
    {
        foreach (var mutate in new Action<Fixture>[] {
            f => f.UniqueFamily = (_, _) => false,
            f => { int reads = 0; f.UniqueFamily = (_, _) => ++reads == 1; },
            f => { var previous = f.Registrations!; f.Registrations = id => id == f.CurrentLocal.Replace("X86", "X64") || previous(id) == true; },
            f => f.Manifest = f.Manifest.Replace("InstallerType: burn", "InstallerType: exe"),
            f => f.Manifest += "\n- Architecture: x86\n  InstallerType: exe",
            f => f.Manifest = f.Manifest.Replace(EaFamily, "not-a-guid")
        })
        {
            var f = EaRemoval(); mutate(f);
            var proof = await f.Guard.PrepareVerificationAsync(f.Item(), f.Manifest, default);
            Check(proof is null && f.Dispatches == 0, "An ambiguous or changed removal recipe produced an execution proof.");
        }
    }

    private static async Task EnglishOriginSourceIsRequiredAndUnique()
    {
        var f = new Fixture { SourceLabel = "Origin Source", TypeLabel = "Installer Category" };
        var plan = await f.Prepare();
        f.InstallCompleted = true;
        Check((await f.Guard.VerifyAsync(plan)).Verified, "English detailed origin and technology did not identify the target.");
        foreach (var invalidSource in new[] { "", "other", "winget\nSource: other", "winget\nOrigin Source: winget" })
        {
            f.Source = invalidSource;
            Check(!(await f.Guard.VerifyAsync(plan)).Verified, "Missing, conflicting or duplicate origin verified the target.");
        }
        Check(f.Dispatches == 0, "Reading installed identity dispatched an installer.");
    }

    private static void UnboundPendingHistory()
    {
        var vm = new MainViewModel(null!);
        var plan = new PlanItem { Id = "Example.Bundle", Name = "Bundle", Kind = "Software", Source = "winget",
            InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = "v1.30.300" };
        var result = new ItemRunResult { Id = plan.Id, Name = plan.Name, Kind = plan.Kind,
            InstallerSucceeded = true, VerificationStatus = UpdateVerificationStatuses.Unavailable, ReportedTarget = plan };
        typeof(MainViewModel).GetMethod("SaveRunToHistory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, [Array.Empty<UpdateItem>(), new UpdateRunStatus { Results = [result] }]);
        Check(vm.History[0].PendingVerificationPlan?.AvailableVersion == "2.0",
            "Unbound approved pending target was discarded instead of persisted for automatic verification.");
        plan.AvailableVersion = "9.0";
        Check(vm.History[0].PendingVerificationPlan?.AvailableVersion == "2.0", "Pending target was mutable.");
    }

    private static async Task DetailedIdentityAndMappedVersion()
    {
        var f = new Fixture();
        var plan = await f.Prepare();
        Check(plan.WinGetVerification?.TargetDisplayVersion == "8.4.2826.52802", "Raw version mapping lost.");
        f.InstallCompleted = true;
        var result = await f.Guard.VerifyAsync(plan);
        Check(result.Verified && result.IsDefinitive && result.Status == UpdateVerificationStatuses.Verified &&
            result.Diagnostics.Contains("raw=8.4.2826.52802") && f.Dispatches == 0,
            "Detailed source/unique copy/mapped registry evidence failed or dispatched an installer.");
        foreach (var previous in new[] { "8.4.2826.52802", "9.0.0.0" })
            Check(!WinGetScopeGuard.ValidVerificationBinding(plan.WinGetVerification! with { OldDisplayVersion = previous }),
                "Equal/lower raw target was accepted despite catalog version growth.");
    }

    private static async Task InstallerFailureIsNotRewritten()
    {
        var f = new Fixture(); var plan = await f.Prepare(); f.FailInstaller = true;
        var result = WinGetService.Upgrade(plan, true, f.Execute, f.Guard);
        Check(result.ExitCode == unchecked((int)0x8A150006) && !result.Success && f.Dispatches == 1,
            "Installer error was rewritten as success using a source/id/version-only table.");
    }

    private static async Task MicrosoftManifestReplay()
    {
        // Exact observed target manifests, with simulated pre-installation registry/command boundaries.
        foreach (var (id, old, target, arch) in new[]
        {
            ("Microsoft.DotNet.SDK.8", "8.0.424", "8.0.428", "x64"),
            ("Microsoft.VCRedist.2015+.x64", "14.51.36247.0", "14.52.37029.0", "x64"),
            ("Microsoft.VCRedist.2015+.x86", "14.51.36247.0", "14.52.37029.0", "x86")
        })
        {
            var assembly = typeof(AutomaticVerificationTests).Assembly;
            var resource = assembly.GetManifestResourceNames().Single(x => x.EndsWith(id + ".yaml", StringComparison.Ordinal));
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            var manifest = reader.ReadToEnd();
            var recipe = WinGetInstallerMetadata.Parse(manifest)!.Installers.Single(x => x.Architecture == arch);
            var f = new Fixture { Id = id, OldVersion = old, Version = target, Arch = arch, Manifest = manifest,
                OldRaw = id == "Microsoft.DotNet.SDK.8" ? "8.4.2424.0" : old,
                Raw = recipe.DisplayVersion.Length > 0 ? recipe.DisplayVersion : target,
                CurrentLocal = @"ARP\Machine\X86\" + recipe.ProductCode };
            var plan = await f.Prepare();
            Check(await f.Guard.ValidateAsync(plan) is null, "New verification proof changed valid preflight: " + id);
            f.InstallCompleted = true;
            Check((await f.Guard.VerifyAsync(plan)).Verified && f.Dispatches == 0, "Exact Microsoft manifest replay failed: " + id);
        }
    }

    private static async Task RejectWrongEvidence()
    {
        foreach (var mutate in new Action<Fixture>[]
        {
            f => f.Source = "", f => f.Source = "other", f => f.Arch = "x86", f => f.Scope = "user",
            f => f.CurrentLocal = @"ARP\Machine\X86\{33333333-3333-3333-3333-333333333333}",
            f => f.Raw = "8.4.2825.0", f => f.Version = "8.0.427", f => f.Version = "unknown",
            f => f.OldExists = true, f => f.OldExists = null, f => f.Ambiguous = true,
            f => f.Sid = "S-1-5-21-9999", f => f.Client = "v1.29.290", f => f.Client = "v1.30.301",
            f => f.ReadFailure = new InvalidOperationException("Provider unavailable"),
            f => f.ReadFailure = new TimeoutException("Read timeout")
        })
        {
            var f = new Fixture(); var plan = await f.Prepare(); f.InstallCompleted = true; mutate(f);
            var result = await f.Guard.VerifyAsync(plan);
            Check(!result.Verified && !result.IsDefinitive && result.Status == UpdateVerificationStatuses.Unavailable &&
                result.Message.Length > 0 && f.Dispatches == 0, "Wrong/ambiguous evidence produced a definitive outcome.");
        }
        var missing = WinGetService.VerifyInstallation(new PlanItem { Id = "Example.Bundle", Source = "winget", AvailableVersion = "2.0" });
        Check(!missing.Verified && missing.Message.Length > 0, "Legacy history without proof manufactured verification.");
    }

    private static async Task ConsentAndPreflightDrift()
    {
        foreach (var mutation in new Action<Fixture>[]
        {
            f => f.OldRaw = "8.4.9999.0", f => f.Source = "other", f => f.Arch = "x86",
            f => f.Manifest += "\n# changed", f => f.Client = "v1.29.290",
            f => f.Sid = "S-1-5-21-9999"
        })
        {
            var f = new Fixture(); var plan = await f.Prepare();
            var frozen = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false).Items.Single();
            var approved = frozen.ToPlanItem();
            Check(approved.WinGetVerification == plan.WinGetVerification, "Snapshot lost verification evidence.");
            plan.WinGetVerification = plan.WinGetVerification! with { Architecture = "x86" };
            Check(frozen.ToPlanItem().WinGetVerification!.Architecture == "x64", "Snapshot proof mutated.");
            mutation(f);
            var result = WinGetService.Upgrade(approved, true, f.Execute, f.Guard);
            Check(result.PreflightRejected && f.Dispatches == 0, "Evidence drift reached dispatch.");
        }
    }

    private static async Task ReplacedAliasCannotConfirmRegistration()
    {
        var f = new Fixture();
        var plan = await f.Prepare();
        f.InstallCompleted = true;
        Check((await f.Guard.VerifyAsync(plan)).Verified, "Unchanged catalog and exact registration not verified.");
        f.Export = f.Export.Replace("cdn.winget.microsoft.com", "changed.example.invalid");
        var result = await f.Guard.VerifyAsync(plan);
        Check(!result.Verified && !result.IsDefinitive && result.Status == UpdateVerificationStatuses.Unavailable &&
            f.Dispatches == 0, "A new endpoint under the same alias confirmed the installation.");
    }

    private static async Task BoundedRegistrationRetries()
    {
        var f = new Fixture(); var plan = await f.Prepare(); f.InstallCompleted = true;
        f.Raw = "8.4.2825.0";
        f.OnWait = () => f.Raw = "8.4.2826.52802";
        Check((await f.Guard.VerifyAsync(plan)).Verified && f.Waits == 1, "Delayed registration was not retried once then stopped.");
        f.Raw = "8.4.2825.0"; f.OnWait = null; f.Waits = 0;
        Check(!(await f.Guard.VerifyAsync(plan)).Verified && f.Waits == 2, "Retry budget was not bounded to three observations.");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        try { await f.Guard.VerifyAsync(plan, cancel.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Check(f.Dispatches == 0, "Verification executed an installer.");
    }

    private static async Task DeferredStartupAndRestart()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        var entry = new HistoryEntry { Name = "Bundle", Result = "Completato · da verificare", Details = "Original details",
            Diagnostics = "Original installer log", PendingVerificationPlan = plan };
        var legacy = new HistoryEntry { Name = "Legacy", Result = "Completato · da verificare" };
        f.InstallCompleted = true; f.Raw = "8.4.2825.0";
        Check(await DeferredWinGetVerification.ReconcileAsync([entry, legacy], f.Guard.VerifyAsync, default) &&
            entry.PendingVerificationPlan is not null && entry.LastVerificationMessage.Length > 0 &&
            entry.Diagnostics == "Original installer log", "Pending evidence lost or history overwritten.");
        // JSON round-trip models app closure/reboot: frozen target survives, no installer replay.
        var restored = System.Text.Json.JsonSerializer.Deserialize<HistoryEntry>(System.Text.Json.JsonSerializer.Serialize(entry))!;
        f.Raw = "8.4.2826.52802";
        Check(await DeferredWinGetVerification.ReconcileAsync([restored, legacy], f.Guard.VerifyAsync, default) &&
            restored.PendingVerificationPlan is null && restored.VerifiedLaterUtc is not null &&
            restored.Diagnostics.Contains("Original installer log") && restored.Diagnostics.Contains("Deferred verification") &&
            legacy.VerifiedLaterUtc is null && f.Dispatches == 0, "Restart reconciliation lost target/evidence or fabricated a legacy success.");
        Check(!await DeferredWinGetVerification.ReconcileAsync([restored], f.Guard.VerifyAsync, default), "Verified history was reprocessed.");
        var withoutProof = new HistoryEntry { Name = "No frozen identity", PendingVerificationPlan = new PlanItem
        {
            Id = "Example.Old", Name = "Old", Kind = "Software", Source = "winget", InstalledVersion = "1.0",
            AvailableVersion = "2.0", WinGetClientVersion = "v1.30.300"
        } };
        JsonStorage.SaveHistory([restored, legacy, withoutProof]);
        var vm = new MainViewModel(null!);
        await vm.ResumePendingVerificationAsync();
        Check(vm.History[0].VerifiedLaterUtc == restored.VerifiedLaterUtc, "Startup overwrote confirmed history.");
        var attempted = JsonStorage.LoadHistory().Single(x => x.Name == withoutProof.Name);
        Check(attempted.LastVerificationAttemptUtc is not null && attempted.PendingVerificationPlan is not null &&
            attempted.LastVerificationMessage.Length > 0 && attempted.VerifiedLaterUtc is null,
            "Startup did not attempt and persist an explicit unresolved result without scanning or installing.");
    }

    private static async Task ScanVerificationBudget()
    {
        var fixture = new Fixture();
        var original = fixture.Manifest;
        var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(
            new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.Safe, 0, "machine", fixture.Manifest)),
            _ => fixture.Guard, (_, _) => "machine", "x64", () => false);
        async Task<UpdateItem> Scan(string manifest)
        {
            fixture.Manifest = manifest;
            fixture.Details.Clear();
            var item = fixture.Item();
            await safety.ApplyAsync([item], default, fixture.Execute);
            Check(item.WinGetBinding is null && fixture.Dispatches == 0, "Unexpected binding or dispatch.");
            return item;
        }

        // A mapping alone can supply the GUID. A second eligible architecture/scope
        // match of a different type must still make the entire selection ambiguous.
        var mapped = original.Replace("  ProductCode: '{22222222-2222-2222-2222-222222222222}'\n  Apps",
            "  ProductCode: Other\n  Apps");
        var valid = await Scan(mapped);
        Check(valid.WinGetVerification?.TargetLocalId == fixture.CurrentLocal &&
              fixture.Details.SequenceEqual([true, false, true, false]), "Fresh verification reads lost.");
        var mixed = mapped + "- Architecture: x64\n  InstallerType: nullsoft\n  InstallerUrl: https://example.invalid/b.exe\n" +
            "  InstallerSha256: " + new string('B', 64) + "\n";
        Check((await Scan(mixed)).WinGetVerification is null && fixture.Details.SequenceEqual([true, false, true]),
            "A competing installer was filtered out of the uniqueness check.");
        foreach (var manifest in new[] { original.Replace("InstallerType: burn", "InstallerType: nullsoft"),
                     original.Replace("{22222222-2222-2222-2222-222222222222}", "Other") })
        {
            var item = await Scan(manifest);
            Check(item.WinGetVerification is null && fixture.Details.SequenceEqual([true]),
                $"Impossible verification should only read the original scoped identity. Got {fixture.Details.Count} queries.");
        }
    }

    private sealed class Fixture
    {
        public string OldLocal = @"ARP\Machine\X86\{11111111-1111-1111-1111-111111111111}";
        public string CurrentLocal = @"ARP\Machine\X86\{22222222-2222-2222-2222-222222222222}";
        public string Scope = "machine", Arch = "x64", Source = "winget", Sid = "S-1-5-21-1000", Client = "v1.30.300";
        public string SourceLabel = "Source", TypeLabel = "Installer Type";
        public string Export = WinGetCommunitySourceTests.Official;
        public string RemovalDigest = "";
        public Func<string, string, bool>? UniqueFamily;
        public Func<string, bool?>? Registrations;
        public string Id = "Example.Bundle", OldVersion = "8.0.424";
        public string Raw = "8.4.2826.52802", OldRaw = "8.4.2424.0", Version = "8.0.428";
        public bool InstallCompleted, Ambiguous, FailInstaller;
        public bool? OldExists = false;
        public int Dispatches, Waits;
        public readonly List<bool> Details = [];
        public Action? OnWait;
        public Exception? ReadFailure;
        public string Manifest = "PackageIdentifier: Example.Bundle\nPackageVersion: 8.0.428\nInstallerType: burn\nScope: machine\nUpgradeBehavior: install\nInstallers:\n- Architecture: x64\n  InstallerUrl: https://example.com/bundle.exe\n  InstallerSha256: " + new string('A', 64) + "\n  ProductCode: '{22222222-2222-2222-2222-222222222222}'\n  AppsAndFeaturesEntries:\n  - DisplayVersion: 8.4.2826.52802\n    ProductCode: '{22222222-2222-2222-2222-222222222222}'\n";
        public WinGetScopeGuard Guard => new(Execute, (_, _, _) => Task.FromResult<string?>(Manifest), () => Sid,
            (_, _) => "machine", "x64", isAdministrator: () => false,
            readDisplayVersion: local => local == OldLocal ? OldRaw : Raw,
            registrationExists: local => Registrations is not null ? Registrations(local) :
                !InstallCompleted ? local == OldLocal : local == OldLocal ? OldExists : true,
            hasUniqueBurnRegistration: UniqueFamily,
            waitBeforeRetry: (_, ct) => { ct.ThrowIfCancellationRequested(); Waits++; OnWait?.Invoke(); return Task.CompletedTask; });
        public Task<ProcessResult> Execute(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadFailure is not null) throw ReadFailure;
            if (args[0] == "--version") return Task.FromResult(new ProcessResult(0, Client, ""));
            if (args is ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"])
                return Task.FromResult(new ProcessResult(0, Export, ""));
            if (args[0] != "list")
            {
                Dispatches++;
                if (FailInstaller) return Task.FromResult(new ProcessResult(unchecked((int)0x8A150006), "", "Simulated installer failure"));
                throw new Exception("Unexpected dispatch in read-only fixture");
            }
            if (!args.Contains("--details"))
                return Task.FromResult(new ProcessResult(0, "Name            Id                    Version     Source\n----------------------------------------------------------\nBundle          Example.Bundle        8.0.428     winget\n", ""));
            Details.Add(args.Contains("--scope"));
            var text = $"Bundle [{Id}]\nVersion: {(InstallCompleted ? Version : OldVersion)}\nLocal Identifier: {(InstallCompleted ? CurrentLocal : OldLocal)}\nInstalled Scope: {Scope}\nInstalled Architecture: {Arch}\n{TypeLabel}: exe\n{SourceLabel}: {Source}\n";
            if (Ambiguous) text += text;
            return Task.FromResult(new ProcessResult(0, text, ""));
        }
        public UpdateItem Item() => new() { Id = Id, Name = "Bundle", Kind = UpdateKind.Software,
            Source = "winget", InstalledVersion = OldVersion, AvailableVersion = Version, WinGetClientVersion = Client,
            RemovalManifestSha256 = RemovalDigest };
        public async Task<PlanItem> Prepare()
        {
            var item = Item();
            item.WinGetVerification = await Guard.PrepareVerificationAsync(item, Manifest, default);
            Check(item.WinGetVerification is not null, "Fixture could not freeze verification target.");
            return ElevatedUpdateRunner.ToPlanItem(item);
        }
    }

    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
