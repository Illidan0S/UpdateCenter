namespace UpdateCenter.Models;

// These identifiers travel in the existing local plan. They grant no authority.
internal static class IntelConnectivity
{
    internal const string Bluetooth = "exe-intel-bluetooth-v1";
    internal const string Ethernet = "zip-intel-ethernet-v1";

    internal static string? PackageNotice(string type) => type switch
    {
        Bluetooth => Services.LocalizationService.Text(
            "L’INF Intel richiama l’opzione di telemetria Bluetooth di Windows e configura il registro diagnostico WPP.",
            "The Intel INF references Windows Bluetooth telemetry opt-in and configures WPP diagnostic logging."),
        Ethernet => Services.LocalizationService.Text(
            "Il driver include e2fnmsg.dll per il registro eventi e usa il componente di sistema pci.inf.",
            "The driver includes e2fnmsg.dll for the event log and uses the Windows pci.inf component."),
        _ => null
    };

    internal static string DisconnectWarning => Services.LocalizationService.Text(
        "Mouse, tastiera e audio Bluetooth potrebbero disconnettersi. Prima di procedere prepara un metodo di controllo alternativo.",
        "Bluetooth mice, keyboards and audio may disconnect. Have another way to control the PC before continuing.");
}
