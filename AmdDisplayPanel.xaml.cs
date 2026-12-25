using System.Windows;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class AmdDisplayPanel : System.Windows.Controls.UserControl
{
    // Fixed support pages only. Neither address is taken from inventory or from a download feed.
    private const string ProductPage = "https://www.amd.com/en/support/downloads/drivers.html/processors/ryzen/ryzen-7000-series/amd-ryzen-7-7800x3d.html";
    private const string BoardPage = "https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support";
    private AmdDisplaySnapshot? _snapshot;
    private CancellationTokenSource? _active;
    private bool? _verified;
    private bool _linkError;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public AmdDisplayPanel() => InitializeComponent();

    internal void Bind(MainViewModel vm, Func<AmdDisplaySnapshot,CancellationToken,bool> verify, Action<string> open)
    {
        vm.RadeonChanged += snapshot =>
        {
            var previous = _active;
            _active = null;
            previous?.Cancel();
            _snapshot = snapshot;
            _verified = null;
            _linkError = false;
            Details.IsExpanded = false;
            Refresh();
        };
        Verify.Click += (_, _) =>
        {
            if (vm.IsBusy || _active != null || _snapshot is not { NeedsRestart:false } selection) return;
            _active = new CancellationTokenSource();
            _linkError = false;
            Refresh();
            Pending = VerifyAsync(selection, _active);
        };
        Product.Click += (_, _) => Browse(ProductPage);
        Board.Click += (_, _) => Browse(BoardPage);
        Refresh();

        void Browse(string url)
        {
            if (vm.IsBusy || _active != null || _snapshot is not { NeedsRestart:false }) return;
            _linkError = false;
            try { open(url); }
            catch (Exception) { _linkError = true; }
            Refresh();
        }

        async Task VerifyAsync(AmdDisplaySnapshot selection, CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                bool result = await Task.Run(() => verify(selection, token), token);
                if (!token.IsCancellationRequested) _verified = result;
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) _verified = false;
            }
            finally
            {
                if (_active == request)
                {
                    _active = null;
                    Refresh();
                }
                request.Dispose();
            }
        }
    }

    internal void Refresh()
    {
        Visibility = _snapshot == null ? Visibility.Collapsed : Visibility.Visible;
        Verify.IsEnabled = Product.IsEnabled = Board.IsEnabled = _snapshot is { NeedsRestart:false } && _active == null;
        Title.Text = Text("Radeon integrata · Ryzen 7 7800X3D", "Integrated Radeon · Ryzen 7 7800X3D");
        Summary.Text = Text($"Driver Windows all’ultima scansione · {AmdDisplayPackage.WindowsVersion} · MSI X670E Gaming Plus WiFi",
            $"Windows driver at last scan · {AmdDisplayPackage.WindowsVersion} · MSI X670E Gaming Plus WiFi") +
            (_snapshot?.NeedsRestart == true
                ? Text(" · Windows richiede un riavvio. Ripeti la scansione dopo il riavvio.",
                    " · Windows requires a restart. Scan again after restarting.") : "");
        Reference.Text = Text(
            "Riferimento AMD del 16/12/2026 · Adrenalin 26.12.1 WHQL. Compatibilità dell’aggiornamento da confermare. Nessuna installazione.",
            "AMD reference dated 16 Dec 2026 · Adrenalin 26.12.1 WHQL. Update compatibility is unconfirmed. No installation.");
        Verify.Content = Text("Verifica file del driver", "Check driver files");
        Product.Content = Text("Apri sito AMD", "Open AMD website");
        Board.Content = Text("Apri supporto MSI", "Open MSI support");
        Outcome.Text = _active != null ? Text("Controllo locale in corso…", "Checking local files…") :
            _linkError ? Text("Impossibile aprire il sito di supporto.", "Could not open the support page.") :
            _verified switch
            {
                true => Text("File della scansione verificati. INF e SYS corrispondono al catalogo firmato Microsoft.",
                    "Scanned driver files verified. INF and SYS match the Microsoft-signed catalog."),
                false => Text("File non verificati. Ripeti la scansione prima di consultare il supporto.",
                    "Driver files not verified. Scan again before contacting support."),
                _ => ""
            };
        Outcome.Visibility = Outcome.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Details.Header = Text("Confronto versioni e limiti", "Version comparison and limitations");
        Limits.Text = Text(
            "Le note AMD riportano due versioni Windows successive, 32.0.32031.5009 e 32.0.21045.35002. Non indicano quale si applichi a questa scheda. La versione Adrenalin installata è sconosciuta. La verifica locale riguarda i file grafici della scansione. Sono esclusi chipset, componenti aggiuntivi, telemetria, test grafico, stato di riavvio del sistema e recupero.",
            "AMD lists two newer Windows versions, 32.0.32031.5009 and 32.0.21045.35002. The notes do not identify which applies to this board. The installed Adrenalin version is unknown. The local check covers the scanned graphics files only. It excludes the chipset, add-ons, telemetry, graphics operation, system restart status and recovery.");
    }
}
