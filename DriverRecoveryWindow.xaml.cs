using System.Windows;
using System.Windows.Automation;
using UpdateCenter.Services;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class DriverRecoveryWindow : Window
{
    private bool _busy;
    private readonly string _prompt;

    internal DriverRecoveryWindow(IReadOnlyList<DriverBackupInfo> backups)
    {
        InitializeComponent();
        DialogPlacement.Attach(this);
        Title = Text("Recupera driver · Update Center", "Recover driver · Update Center");
        Heading.Text = Text("Backup locali dei driver", "Local driver backups");
        _prompt = backups.Count == 0
            ? Text("Nessun backup leggibile su questo PC.", "No readable backups on this PC.")
            : Text("Scegli una copia. Controlleremo i file e il dispositivo prima di chiederti conferma. La rete potrebbe interrompersi.",
                   "Select a backup. We will check the files and device before asking you to confirm. Network access may be interrupted.");
        Instructions.Text = _prompt;
        CancelButton.Content = Text("Annulla", "Cancel");
        RestoreButton.Content = Text("Verifica backup…", "Check backup…");
        AutomationProperties.SetName(BackupList, Heading.Text);
        BackupList.ItemsSource = backups.Select(info => new
        {
            Name = info.DeviceName,
            Details = Text($"{info.CreatedUtc.ToLocalTime():g} · Versione salvata {info.Version} · {info.InfName}",
                           $"{info.CreatedUtc.ToLocalTime():g} · Saved version {info.Version} · {info.InfName}")
        }).ToArray();
        BackupList.SelectionChanged += (_, _) => RestoreButton.IsEnabled = !_busy && BackupList.SelectedIndex >= 0;
        Closing += (_, args) => args.Cancel = _busy;
    }

    internal void SetWorking(string? message)
    {
        _busy = message != null;
        Instructions.Text = message ?? _prompt;
        BackupList.IsEnabled = CancelButton.IsEnabled = !_busy;
        RestoreButton.IsEnabled = !_busy && BackupList.SelectedIndex >= 0;
    }
}
