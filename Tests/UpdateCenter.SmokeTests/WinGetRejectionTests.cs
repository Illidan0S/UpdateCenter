using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class WinGetRejectionTests
{
    private const int NoInstaller = unchecked((int)0x8A150010);
    private const int WrongHash = unchecked((int)0x8A150011);

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        Console.WriteLine("Isolated WinGet rejection directory: " + Path.GetFileName(AppPaths.DataDirectory));
        foreach (var language in new[] { "it", "en" })
        foreach (var code in new[] { WrongHash, NoInstaller })
        {
            LocalizationService.Initialize(language);
            await RejectionAsync(code, language);
            Console.WriteLine($"PASS {language} 0x{code:X8}: failed before installation, no retry, localized history and copy isolation");
        }
        Check(WinGetService.ClassifyFailureReason(new(1, "Installer hash mismatch", ""), false) == "" &&
            WinGetService.ClassifyFailureReason(new(unchecked((int)0x80070020), "", ""), false) == "FilesInUse",
            "A translated substring or a real file lock became an installer rejection");
        var ordinary = ElevatedUpdateRunner.EvaluateInteractiveResultForTest(new PlanItem { Kind = "Software" },
            new(1, "ordinary installer failure", ""), _ => Verified());
        Check(ordinary.Verified && ordinary.Success, "Ordinary failures lost independent verification");
        Console.WriteLine("PASS ordinary exit, free text and file lock classification");
    });

    private static UpdateVerificationResult Verified() => new()
    {
        Status = UpdateVerificationStatuses.Verified, IsDefinitive = true, Verified = true
    };

    private static async Task RejectionAsync(int code, string language)
    {
        var hash = code == WrongHash;
        var id = hash ? "Fixture.Audio" : "Fixture.Archive";
        var binding = new WinGetScopeBinding("user", $@"ARP\User\X64\{id}", "S-1-5-21-1000",
            "v1.30.320", new string('A', 64), "inno", "x64", "Safe");
        UpdateItem Offer(WinGetScopeBinding? copy) => new()
        {
            Name = id, Id = id, Kind = UpdateKind.Software, Source = "winget", InstalledVersion = "1.0",
            AvailableVersion = "2.0", WinGetClientVersion = "v1.30.320", WinGetBinding = copy, IsSelected = true
        };
        var item = Offer(binding);
        // Localized or misleading output cannot override either HRESULT, even if a concurrent
        // change to the inventory would have made generic verification succeed.
        const string misleading = "No installed package found matching input criteria. 0x80070020. Restart required.";
        var process = new ProcessResult(code, language == "it" ? misleading : "", language == "en" ? misleading : "");
        int verificationCalls = 0;
        var result = ElevatedUpdateRunner.EvaluateInteractiveResultForTest(ElevatedUpdateRunner.ToPlanItem(item),
            process, _ => { verificationCalls++; return Verified(); });
        var state = new ItemExecutionStateMachine();
        state.BeginInitialAttempt();
        state.Complete(result);
        Check(verificationCalls == 0 && !result.Success && !result.InstallerSucceeded && !result.Verified &&
            result.VerificationStatus == UpdateVerificationStatuses.NotRun && !result.RestartRequired &&
            result.TerminalDisposition == ItemTerminalDisposition.Failed && result.Outcome == UpdateOutcomes.Failed,
            $"0x{code:X8} turned into an install or reached verification");
        Check(result.FailureReason == (hash ? "InstallerHashMismatch" : "NoApplicableInstaller") &&
            result.ResultCode == code && result.Diagnostics.Contains(misleading) &&
            result.Diagnostics.Contains($"0x{code:X8}") && !WinGetService.IsFileInUseFailure(process),
            "Rejection lost its cause or looked like a file lock");
        var untouched = await WinGetSingleRetryPolicy.ExecuteAsync(item, result,
            () => throw new Exception("Recovery after native rejection"), () => throw new Exception("Retry after native rejection"),
            interactiveFallback: () => throw new Exception("Unexpected interactive fallback"));
        Check(ReferenceEquals(untouched, result), "Recovery replaced the failure");
        var suppressed = WinGetApplicabilityStore.ReadForScan();
        Check(WinGetApplicabilityStore.IsSuppressed(suppressed, item) == hash &&
            !WinGetApplicabilityStore.IsSuppressed(suppressed, Offer(binding with { ManifestSha256 = new string('B', 64) })) &&
            !WinGetApplicabilityStore.IsSuppressed(suppressed, Offer(binding with { LocalId = @"ARP\User\X64\Other" })),
            "Wrong refusal lifetime, manifest or copy");

        if (hash)
        {
            void CheckNotRemembered(PlanItem proposal)
            {
                var outcome = ElevatedUpdateRunner.EvaluateInteractiveResultForTest(proposal, process,
                    _ => throw new Exception("Verification after hash rejection"));
                Check(outcome.FailureReason == "InstallerHashMismatch" && !outcome.Success &&
                    WinGetApplicabilityStore.ReadForScan().Count == suppressed.Count,
                    "Refusal persisted without evidence of this copy and catalog manifest");
            }
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(null)));
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(binding with { ManifestSha256 = "" })));
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(binding with { ManifestSha256 = new string('Z', 64) })));
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(binding with { LocalId = "" })));
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(binding with { ClientVersion = "" })));
            CheckNotRemembered(ElevatedUpdateRunner.ToPlanItem(Offer(binding with { AccountSid = "" })));
            var otherSource = ElevatedUpdateRunner.ToPlanItem(item);
            otherSource.Source = "other-source";
            CheckNotRemembered(otherSource);
            var fresh = ElevatedUpdateRunner.ToPlanItem(Offer(binding with { LocalId = @"ARP\User\X64\Fresh" }));
            fresh.PackageOperation = PackageOperations.Install;
            CheckNotRemembered(fresh);
            var unbound = Offer(null);
            unbound.UnboundIdentitySha256 = new string('C', 64);
            unbound.UnboundManifestSha256 = new string('D', 64);
            Check(WinGetApplicabilityStore.RecordHashMismatch(ElevatedUpdateRunner.ToPlanItem(unbound)) &&
                WinGetApplicabilityStore.IsHashRefusal(WinGetApplicabilityStore.ReadForScan(), unbound),
                "Refusal for a proven identity and manifest was lost");
            unbound.UnboundIdentitySha256 = new string('E', 64);
            Check(!WinGetApplicabilityStore.IsSuppressed(WinGetApplicabilityStore.ReadForScan(), unbound),
                "An unbound refusal crossed installation identities");
            var proof = Offer(null);
            proof.WinGetVerification = new WinGetVerificationBinding(binding.LocalId, @"ARP\User\X64\New",
                binding.Scope, binding.Architecture, binding.AccountSid, binding.ManifestSha256, "1.0", "2.0");
            Check(WinGetApplicabilityStore.RecordHashMismatch(ElevatedUpdateRunner.ToPlanItem(proof)) &&
                WinGetApplicabilityStore.IsHashRefusal(WinGetApplicabilityStore.ReadForScan(), proof),
                "Refusal on a verification-only binding was lost");
            proof.WinGetClientVersion = "v1.30.310";
            Check(!WinGetApplicabilityStore.IsSuppressed(WinGetApplicabilityStore.ReadForScan(), proof),
                "A verification-only refusal crossed client versions");
        }

        var calls = 0;
        var rejected = WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(Offer(null)), true,
            (args, _, _) => { calls++; return Task.FromResult(process); });
        Check(calls == 1 && rejected.ExitCode == code && !rejected.PreflightRejected,
            "Legacy reconciliation replaced a refusal");

        var vm = new MainViewModel(InitialSelectionTests.Sources([]));
        vm.Updates.Add(item);
        vm.ApplyRunResults([item], [result], isFinal: true);
        var label = language == "it" ? "Non riuscito" : "Failed";
        Check(item.Status == label && !item.CanInstall && !item.CanRetry && !item.IsSelected && vm.Updates.Contains(item),
            "The failed offer is still actionable");
        var status = new UpdateRunStatus { State = "Completed", Results = [result] };
        JsonStorage.SaveHistory([]);
        DialogUiFixture.Call(vm, "SaveRunToHistory", new[] { item }, status);
        var saved = JsonStorage.LoadHistory().Single();
        string reason(bool italian) => hash ? (italian ? "hash SHA-256 diverso" : "SHA-256 hash differs")
            : italian ? "installer compatibile" : "compatible installer";
        Check(saved.DisplayResult == label && saved.PendingVerificationPlan is null &&
            saved.DisplayDetails.Contains(reason(language == "it")) && item.ResultDetails.Contains(reason(language == "it")) &&
            !item.ResultDetails.Contains(misleading) && !item.ResultDetails.Contains("lingua") && !item.ResultDetails.Contains("language"),
            $"Unclear or speculative status: {item.ResultDetails} / {saved.DisplayDetails}");
        LocalizationService.Initialize(language == "it" ? "en" : "it");
        Check(saved.DisplayDetails.Contains(reason(language != "it")) && saved.Diagnostics == result.Diagnostics,
            $"History translation lost or diagnostics rewritten: {saved.DisplayDetails}");
    }
}
