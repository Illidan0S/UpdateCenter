using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class M1ObsTests
{
    private const string PackageId = "OBSProject.OBSStudio";
    private const string PackageName = "OBS Studio";
    private const string InstalledVersion = "32.2.1";
    private const string TargetVersion = "33.0.3";
    private const string ClientVersion = "v1.30.310";
    private const int WinGetFailure = unchecked((int)0x8A150006);
    private const string HashVerified = "Verifica dell'hash di installazione completata";
    private const string InstallerFailure = "Programma di installazione non riuscito con codice di uscita: '6'";

    internal static async Task RunAsync()
    {
        Check(Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory), "N", out _), "Isolated GUID data root required.");
        await IncidentRemainsFailed();
        await InstallerSuccessStillNeedsVerification();
        await VerifiedTargetCanOverrideInstallerFailure();
        await ChangedClientStopsBeforeInstaller();
        await new Fixture(0, InstalledVersion).RejectSimulationDrift(swapRegistration: false);
        await new Fixture(0, InstalledVersion).RejectSimulationDrift(swapRegistration: true);
    }

    private static async Task IncidentRemainsFailed()
    {
        // The OBS attempt ended at 17:55:39 CET on 2026-11-30.
        var fixture = new Fixture(WinGetFailure, InstalledVersion);
        var result = await fixture.RunAsync();
        Check(result.Phase == "winget-upgrade" && result.Outcome == UpdateOutcomes.Failed &&
              result.TerminalDisposition == ItemTerminalDisposition.Failed &&
              !result.Success && !result.InstallerSucceeded && !result.Verified && !result.RestartRequired,
            "The attempted OBS upgrade must end as a failure.");
        Check(result.VerificationStatus == UpdateVerificationStatuses.Unavailable &&
              result.Diagnostics.Contains("rawDisplayVersion=32.2.1; mappedTarget=33.0.3", StringComparison.Ordinal),
            "Verification must retain the unchanged registration version and approved target.");
        Check(result.ResultCode == WinGetFailure && result.FailureReason == UpdateFailureReasons.None &&
              result.Diagnostics.Contains("0x8A150006", StringComparison.Ordinal) &&
              result.Diagnostics.Contains(HashVerified, StringComparison.Ordinal) &&
              result.Message.Contains(InstallerFailure, StringComparison.Ordinal) &&
              result.Diagnostics.Contains(InstallerFailure, StringComparison.Ordinal),
            "Keep both reported exit codes and hash evidence without assigning a cause.");

        var summary = UpdateSessionSummary.From([result]);
        Check(summary.ProcessedTerminalCount == 1 && summary.FailedCount == 1 && summary.SucceededCount == 0 &&
              summary.NotAutomaticallyApplicableCount == 0 && summary.PendingVerificationCount == 0,
            "The OBS attempt must be counted as one failure.");
        var previousLanguage = LocalizationService.CurrentLanguage;
        try
        {
            LocalizationService.Initialize("it");
            Check(MainViewModel.GetHistoryResultLabel(result) == "Non riuscito" &&
                  !MainViewModel.ShouldRemoveCompletedUpdate(result), "The history outcome and retained offer must agree with the failure.");
        }
        finally { LocalizationService.Initialize(previousLanguage); }
        Console.WriteLine("PASS " + nameof(IncidentRemainsFailed));
    }

    private static async Task InstallerSuccessStillNeedsVerification()
    {
        var result = await new Fixture(0, InstalledVersion).RunAsync();
        Check(result.ResultCode == 0 && result.InstallerSucceeded && result.Success && !result.Verified &&
              result.VerificationStatus == UpdateVerificationStatuses.Unavailable &&
              result.TerminalDisposition == ItemTerminalDisposition.PendingVerification &&
              !MainViewModel.ShouldRemoveCompletedUpdate(result), "Exit zero must leave the unverified OBS offer visible.");
        Console.WriteLine("PASS " + nameof(InstallerSuccessStillNeedsVerification));
    }

    private static async Task VerifiedTargetCanOverrideInstallerFailure()
    {
        var result = await new Fixture(WinGetFailure, TargetVersion).RunAsync();
        Check(result.ResultCode == WinGetFailure && !result.InstallerSucceeded && result.Success && result.Verified &&
              result.VerificationStatus == UpdateVerificationStatuses.Verified &&
              result.TerminalDisposition == ItemTerminalDisposition.Succeeded &&
              MainViewModel.ShouldRemoveCompletedUpdate(result), "Independently verified target must determine the result and retain the original WinGet code.");
        Console.WriteLine("PASS " + nameof(VerifiedTargetCanOverrideInstallerFailure));
    }

    private static async Task ChangedClientStopsBeforeInstaller()
    {
        var result = await new Fixture(WinGetFailure, InstalledVersion).RunAsync(observedClient: "v1.30.300");
        Check(result.Outcome == UpdateOutcomes.ManualRequired && result.Phase == "winget-preflight" &&
              result.VerificationStatus == UpdateVerificationStatuses.NotRun &&
              result.TerminalDisposition == ItemTerminalDisposition.NotAutomaticallyApplicable &&
              result.Message.Contains(ClientVersion, StringComparison.Ordinal) &&
              result.Message.Contains("v1.30.300", StringComparison.Ordinal), "A changed client must stop before an installation attempt.");
        Console.WriteLine("PASS " + nameof(ChangedClientStopsBeforeInstaller));
    }

    private sealed class Fixture(int installerExitCode, string versionAfterDispatch)
    {
        // The Nov 30 command used machine/x64. The Nov 23 CLI identified the ARP key in the
        // 32-bit registry view. Only the relevant fields of the 33.0.3 manifest are replayed.
        private const string LocalId = @"ARP\Machine\X86\OBS Studio";
        private const string Scope = "machine";
        private const string Architecture = "x64";
        private const string InstallerType = "nullsoft";
        private const string Source = "winget";
        private static readonly string Manifest = $"""
            PackageIdentifier: {PackageId}
            PackageVersion: {TargetVersion}
            Scope: {Scope}
            InstallerType: {InstallerType}
            UpgradeBehavior: install
            ProductCode: OBS Studio
            Installers:
            - Architecture: {Architecture}
              InstallerUrl: https://github.com/obsproject/obs-studio/releases/download/33.0.3/OBS-Studio-33.0.3-Windows-x64-Installer.exe
              InstallerSha256: 700BE33C01468C2A1E43820BBCC49BA914F570F0F82250022BB680FBA43B2A67
            """;

        private string _client = ClientVersion;
        private string _observedLocalId = LocalId;
        private int _dispatches;
        private string RegisteredVersion => _dispatches == 0 ? InstalledVersion : versionAfterDispatch;

        public async Task RejectSimulationDrift(bool swapRegistration)
        {
            var exports = 0;
            Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                if (args is ["list", "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
                {
                    // Same name and version in the global inventory, different ARP key in the final details.
                    if (swapRegistration) _observedLocalId = LocalId + " Replacement";
                    return Task.FromResult(new ProcessResult(0,
                        "Name        Id                    Version  Source\n" +
                        "-------------------------------------------------\n" +
                        "OBS Studio  OBSProject.OBSStudio  32.2.1   winget\n", ""));
                }
                if (args is ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"])
                {
                    exports++;
                    return Task.FromResult(new ProcessResult(0, swapRegistration ? WinGetCommunitySourceTests.Official : "{}", ""));
                }
                return Execute(args, token, timeout);
            }
            var (offer, guard) = await PrepareAsync();
            var observation = await CoverageInventory.MeasureAsync(offer, true, guard, Read);
            Check(observation is { PreflightAdmitted: true, DispatchChecksPassed: false, SimulatedDispatch: false } &&
                observation.SourceVerified == (swapRegistration ? null : false) && exports == (swapRegistration ? 0 : 1) &&
                _dispatches == 0, $"EXE drift after preflight was not isolated: {observation}, exports={exports}");
            Console.WriteLine(swapRegistration ? "PASS ReplacedCopyStopsExeSimulation" : "PASS UntrustedSourceStopsExeSimulation");
        }

        private async Task<(UpdateItem, WinGetScopeGuard)> PrepareAsync()
        {
            var guard = new WinGetScopeGuard(Execute, ReadManifest, () => "S-1-5-21-1", (_, _) => Scope,
                Architecture, isAdministrator: () => false, windowsVersion: new Version(10, 0, 17763),
                readDisplayVersion: id => id == LocalId ? RegisteredVersion : null);
            var offer = new UpdateItem { Id = PackageId, Name = PackageName, Source = Source, Kind = UpdateKind.Software,
                InstalledVersion = InstalledVersion, AvailableVersion = TargetVersion, WinGetClientVersion = ClientVersion, CanInstall = true };
            offer.WinGetBinding = await guard.PrepareAsync(offer, Manifest, default);
            Check(offer.WinGetBinding is not null, "The synthetic OBS offer could not be bound.");
            return (offer, guard);
        }

        public async Task<ItemRunResult> RunAsync(string observedClient = ClientVersion)
        {
            var (offer, guard) = await PrepareAsync();
            var plan = ElevatedUpdateRunner.ToPlanItem(offer);
            _client = observedClient;

            var phases = new List<string>();
            var state = new ItemExecutionStateMachine();
            state.BeginInitialAttempt();
            var result = state.Complete(ElevatedUpdateRunner.InstallSoftwareWithBoundaries(plan, silent: true,
                interactive: false, Execute, guard, phase: phases.Add));
            var clientChanged = observedClient != ClientVersion;
            string[] expectedPhases = clientChanged ? ["winget-preflight"] : ["winget-preflight", "winget-installer", "winget-verification"];
            Check(phases.SequenceEqual(expectedPhases) && _dispatches == (clientChanged ? 0 : 1),
                "Unexpected preflight, installer or verification sequence for OBS.");
            return result;
        }

        private static Task<string?> ReadManifest(string id, string version, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(id == PackageId && version == TargetVersion, "Manifest request lost the exact OBS target.");
            return Task.FromResult<string?>(Manifest);
        }

        private Task<ProcessResult> Execute(IReadOnlyList<string> arguments, CancellationToken token, TimeSpan _)
        {
            token.ThrowIfCancellationRequested();
            if (arguments is ["--version"]) return Task.FromResult(new ProcessResult(0, _client, ""));
            if (arguments is ["list", "--id", PackageId, "--exact", "--source", Source, "--scope", Scope,
                "--details", "--disable-interactivity", "--nowarn"])
            {
                var details = $"{PackageName} [{PackageId}]\nVersion: {RegisteredVersion}\nLocal Identifier: {_observedLocalId}\n" +
                              $"Installed Scope: {Scope}\nInstalled Architecture: {Architecture}\nInstaller Type: exe\n";
                return Task.FromResult(new ProcessResult(0, details, ""));
            }

            Check(arguments is ["upgrade", "--id", PackageId, "--exact", "--version", TargetVersion, "--source", Source,
                "--accept-package-agreements", "--accept-source-agreements", "--nowarn", "--disable-interactivity", "--silent",
                "--scope", Scope, "--installer-type", InstallerType, "--architecture", Architecture],
                "Unexpected command at the simulated WinGet boundary: " + string.Join(' ', arguments));
            _dispatches++;
            var output = installerExitCode == 0 ? HashVerified : $"{HashVerified}\n{InstallerFailure}";
            return Task.FromResult(new ProcessResult(installerExitCode, output, "", "winget " + string.Join(' ', arguments)));
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
