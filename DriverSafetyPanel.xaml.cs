using System.Windows.Automation;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class DriverSafetyPanel : System.Windows.Controls.UserControl
{
    public DriverSafetyPanel()
    {
        InitializeComponent();
        Refresh(false);
    }

    internal void BindTrial(ViewModels.MainViewModel vm, Func<bool> confirm)
    {
        ExperimentButton.Click += (_, _) =>
        {
            if (vm.IsBusy || !Services.IntelTrialCatalog.Configured) return;
            var enable = !vm.DriverTrial.Enabled;
            if (enable && !confirm()) return;
            vm.SetDriverTrial(enable);
            Refresh(vm.DriverTrial.Enabled);
        };
        Refresh(vm.DriverTrial.Enabled);
    }

    internal void Refresh(bool enabled)
    {
        bool realtek = Services.IntelTrialCatalog.RealtekBuild;
        string profile = realtek ? "Realtek Ethernet" : "Intel Wi-Fi / Ethernet";
        SafetyTitle.Text = enabled
            ? Text($"Prova {profile} · attiva per questa sessione", $"{profile} trial · enabled for this session")
            : Text("Driver di rete sperimentali · disattivati", "Experimental network drivers · off");
        ExperimentButton.IsEnabled = Services.IntelTrialCatalog.Configured;
        SafetyHint.Text = enabled
            ? Text("Ripeti la scansione e seleziona un solo driver. Servono alimentazione di rete, una seconda connessione e un backup verificato.",
                   "Scan again and select one driver. AC power, a second connection and a verified backup are required.")
            : Text($"Prova locale per {profile}. Windows Update e il recupero dei driver salvati restano disponibili.",
                   $"Local trial for {profile}. Windows Update and recovery of saved drivers remain available.");
        if (!ExperimentButton.IsEnabled && !enabled)
            SafetyHint.Text = Text("La prova richiede un catalogo firmato. Puoi usare Windows Update o recuperare un driver salvato.",
                                   "The trial requires a signed catalog. You can use Windows Update or recover a saved driver.");
        ExperimentButton.Content = enabled ? Text("Disattiva prova", "Disable trial") : Text("Attiva per la sessione…", "Enable for this session…");
        RecoveryButton.Content = Text("Recupera driver…", "Recover driver…");
        AutomationProperties.SetName(ExperimentButton, (string)ExperimentButton.Content);
        AutomationProperties.SetName(RecoveryButton, (string)RecoveryButton.Content);
    }
}
