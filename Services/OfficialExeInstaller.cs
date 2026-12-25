using System.Diagnostics;
using System.Net.Http;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class OfficialExeInstaller
{
    internal static ItemRunResult Install(PlanItem item, Action<int,string>? progress, CancellationToken token, Action? beforeDispatch)
    {
        const string preflight = "official-exe-preflight";
        var phase = preflight;
        try
        {
            token.ThrowIfCancellationRequested();
            OfficialDriverPackageService.ValidatePlan(item);
            IReadOnlyList<DriverInventoryItem> Inventory() =>
                new HardwareInventoryService().ScanAsync(token).GetAwaiter().GetResult().Instances;
            OfficialDriverPackageService.ValidateInstalledDevice(item, Inventory());
            phase = "official-exe-download";
            progress?.Invoke(15, LocalizationService.Text("Download dell'installer ufficiale…","Downloading the official installer…"));
            using var stage = OfficialExeStage.CreatePrivate();
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
                { Timeout = TimeSpan.FromMinutes(10) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("UpdateCenter");
                stage.Prepare(item, client, progress, token);
            }
            phase = preflight;
            progress?.Invoke(83, LocalizationService.Text("Ricontrollo del catalogo e del dispositivo…",
                "Rechecking the catalog and device…"));
            var process = Dispatch(stage, item, token, () =>
            {
                phase = "official-exe-install";
                progress?.Invoke(88, LocalizationService.Text("Avvio dell'installer ufficiale…","Starting the official installer…"));
                beforeDispatch?.Invoke();
            }, Inventory, () => OfficialDriverPackageService.ConfirmDispatch(item,token), Run);
            phase = "official-exe-verification";
            progress?.Invoke(99, LocalizationService.Text("Verifica del driver attivo…","Checking the active driver…"));
            return Complete(item,process,(restart,hash)=>OfficialDriverPackageService.VerifyInstalledDriver(item,restart,hash));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || phase == "official-exe-install") { throw; }
        catch (Exception ex)
        {
            LogService.Write("Installer ufficiale EXE rifiutato o non riuscito.",ex);
            return new ItemRunResult
            {
                Id=item.Id, Name=item.Name, Kind=item.Kind, Phase=phase, ResultCode=ex.HResult,
                Outcome=phase==preflight ? UpdateOutcomes.ManualRequired : UpdateOutcomes.Failed,
                VerificationStatus=UpdateVerificationStatuses.Failed,
                Message=LocalizationService.Text("Installer ufficiale non completato. Verifica la fonte e ripeti la scansione.",
                    "Official installer did not complete. Check the source and scan again."),
                Diagnostics=ex.ToString()
            };
        }
    }

    internal static ProcessResult Dispatch(OfficialExeStage stage, PlanItem item, CancellationToken token, Action? beforeDispatch,
        Func<IReadOnlyList<DriverInventoryItem>> inventory, Func<Action> confirm, Func<ProcessStartInfo,ProcessResult> launch)
    {
        token.ThrowIfCancellationRequested();
        if (OfficialExeProfile.InfDigest(item) is null || !stage.Matches(item)) throw new InvalidOperationException();
        var checkCurrent = confirm();
        token.ThrowIfCancellationRequested();
        OfficialDriverPackageService.ValidateInstalledDevice(item,inventory());
        checkCurrent();
        var start = new ProcessStartInfo
        {
            FileName = stage.FilePath,
            WorkingDirectory = Path.GetDirectoryName(stage.FilePath)!,
            UseShellExecute = false
        };
        token.ThrowIfCancellationRequested();
        beforeDispatch?.Invoke();
        token.ThrowIfCancellationRequested();
        if (!stage.Matches(item)) throw new InvalidOperationException();
        return launch(start);
    }

    // Only the pinned executable in the private directory. No shell, URL,
    // free-form switches, forced termination or automatic restart request.
    private static ProcessResult Run(ProcessStartInfo start)
    {
        var clock=Stopwatch.StartNew();
        using var process=Process.Start(start) ?? throw new InvalidOperationException();
        process.WaitForExit();
        return new ProcessResult(process.ExitCode,"","",ProcessId:process.Id,Duration:clock.Elapsed);
    }

    internal static ItemRunResult Complete(PlanItem item, ProcessResult process, Func<bool,string,UpdateVerificationResult> verify)
    {
        var digest=OfficialExeProfile.InfDigest(item) ?? throw new InvalidOperationException();
        var restart=process.ExitCode is 3010 or 1641;
        var succeeded=process.ExitCode==0 || restart;
        // Never credit this execution for a version already present after a failed installer.
        var evidence=succeeded ? verify(restart,digest) : new UpdateVerificationResult
        {
            Status=UpdateVerificationStatuses.Failed, IsDefinitive=true,
            Message=LocalizationService.Text($"Installer non completato (codice {process.ExitCode}).",
                $"Installer did not complete (code {process.ExitCode}).")
        };
        restart |= evidence.Status == UpdateVerificationStatuses.PendingRestart;
        if (restart || (evidence.Verified && (!evidence.IsDefinitive || evidence.Status != UpdateVerificationStatuses.Verified)))
            evidence = new UpdateVerificationResult
            {
                Status=restart ? UpdateVerificationStatuses.PendingRestart : UpdateVerificationStatuses.Unavailable,
                Message=restart ? LocalizationService.Text("Ricontrolla il driver dopo il riavvio.","Check the driver again after restarting.") :
                    LocalizationService.Text("Driver da verificare.","Driver pending verification."),
                Diagnostics=evidence.Diagnostics
            };
        var decision=UpdateResultPolicy.Resolve(succeeded,restart,evidence);
        return new ItemRunResult
        {
            Id=item.Id, Name=item.Name, Kind=item.Kind, Phase="official-exe-verification",
            ResultCode=process.ExitCode, Success=decision.Success, InstallerSucceeded=succeeded,
            Verified=decision.Verified, VerificationStatus=decision.VerificationStatus, Outcome=decision.Outcome,
            RestartRequired=restart, Message=evidence.Message,
            Diagnostics=$"EXE code={process.ExitCode} pid={process.ProcessId} duration={process.Duration}" +
                Environment.NewLine + evidence.Diagnostics
        };
    }
}
