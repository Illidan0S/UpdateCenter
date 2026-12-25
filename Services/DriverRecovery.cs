using System.Diagnostics;
using System.Windows;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

internal static class DriverRecovery
{
    internal const string Mode = "--driver-recovery";

    // Cosmetic values only. Neither paths nor backup IDs can be provided by the caller.
    internal static async Task LaunchAsync(string? fontSize)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { Mode, CurrentLanguage, ThemeService.IsDark ? "Scuro" : "Chiaro",
                TypographyService.Normalize(fontSize) }
        };
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        await child.WaitForExitAsync();
        if (child.ExitCode != 0) throw new InvalidOperationException();
    }

    internal static bool ValidArgs(string[] args) =>
        args is [Mode, "it" or "en", "Scuro" or "Chiaro", "Piccola" or "Media" or "Grande"];

    internal static int RunAdmin(string[] args)
    {
        if (!ValidArgs(args) || !WinGetScopeGuard.CurrentIsAdministrator() || !WpfRunnerConsent.HasInteractiveSession()) return 2;
        try
        {
            Initialize(args[1]);
            ThemeService.Apply(args[2]);
            TypographyService.Apply(args[3]);
            var backups = DriverBackupStore.Production.List();
            var dialog = new DriverRecoveryWindow(backups);
            dialog.RestoreButton.Click += async (_, _) =>
            {
                if (!dialog.RestoreButton.IsEnabled || dialog.BackupList.SelectedIndex < 0) return;
                var selected = backups[dialog.BackupList.SelectedIndex];
                dialog.SetWorking(Text("Verifica del backup e della scheda di rete…", "Checking the backup and network adapter…"));
                try
                {
                    var result = await Task.Run(() => Review(selected, observed =>
                        dialog.Dispatcher.Invoke(() => Confirm(dialog, selected, observed))));
                    if (result == null) return;
                    MessageBox.Show(dialog, result.Message, dialog.Title, MessageBoxButton.OK,
                        result.Verified ? MessageBoxImage.Information : MessageBoxImage.Warning);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(dialog, Text($"Recupero interrotto. {ex.Message}", $"Recovery stopped. {ex.Message}"),
                        dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { dialog.SetWorking(null); }
            };
            dialog.ShowDialog();
            return 0;
        }
        catch { return 1; }
    }

    private static bool Confirm(DriverRecoveryWindow dialog, DriverBackupInfo choice, string observed)
    {
        if (!WpfRunnerConsent.HasInteractiveSession()) return false;
        var accepted = MessageBox.Show(dialog, Text(
            $"{choice.DeviceName}\n{choice.DeviceId}\n\nVersione rilevata {observed}\nBackup del {choice.CreatedUtc.ToLocalTime():g} · {choice.Version}\n\nRipristinare il driver salvato? La rete potrebbe interrompersi e potrebbe servire un riavvio.",
            $"{choice.DeviceName}\n{choice.DeviceId}\n\nDetected version {observed}\nBackup from {choice.CreatedUtc.ToLocalTime():g} · {choice.Version}\n\nRestore the saved driver? Network access may be interrupted and a restart may be needed."),
            dialog.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (accepted) dialog.SetWorking(Text("Recupero del driver in corso…", "Recovering driver…"));
        return accepted && WpfRunnerConsent.HasInteractiveSession();
    }

    private static DriverRestoreResult? Review(DriverBackupInfo choice, Func<string, bool> confirm)
    {
        using var operation = DriverExperiment.EnterOperation();
        using var backup = DriverBackupStore.Production.Open(choice.Id, CancellationToken.None);
        if (backup.Info != choice) throw new InvalidDataException(Text("Backup modificato.", "Backup changed."));
        var devices = new HardwareInventoryService().ScanAsync(CancellationToken.None).GetAwaiter().GetResult().Instances;
        var observed = DriverRestoreEngine.Observe(choice, devices, OfficialDriverPackageService.ReadActiveInfSha256);
        if (observed == choice.Version)
        {
            var match = devices.Single(d => OfficialDriverPolicy.Same(d.DeviceId, choice.DeviceId));
            var proof = IntelDriverReport.Observe(match, null, choice.Version, choice.InfSha256, false,
                OfficialDriverPackageService.ReadActiveInfSha256, id => DriverNetworkGuard.TargetLink(id, CancellationToken.None),
                choice.Provider);
            return new(proof.Verified, false, Text("La versione salvata è già attiva. ", "The saved version is already active. ") + proof.Message);
        }
        return Authorize(choice, observed, confirm, WpfRunnerConsent.HasInteractiveSession,
            () => DriverRestoreEngine.Restore(backup, observed, CancellationToken.None));
    }

    internal static DriverRestoreResult? Authorize(DriverBackupInfo choice, string observed, Func<string, bool> confirm,
        Func<bool> interactive, Func<DriverRestoreResult> restore)
    {
        if (!interactive()) return null;
        if (observed != choice.TargetVersion || !confirm(observed) || !interactive()) return null;
        return restore();
    }
}
