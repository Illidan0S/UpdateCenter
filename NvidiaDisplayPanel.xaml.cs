using System.Windows;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class NvidiaDisplayPanel : System.Windows.Controls.UserControl
{
    private NvidiaDisplaySnapshot? _snapshot;
    private CancellationTokenSource? _active;
    private string? _published;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public NvidiaDisplayPanel() => InitializeComponent();

    internal void Bind(MainViewModel vm) =>
        Bind(vm, NvidiaGameReadySource.LatestAsync);

    internal void Bind(MainViewModel vm, Func<CancellationToken,Task<string>> latest)
    {
        vm.NvidiaDisplayChanged += snapshot =>
        {
            var previous = _active;
            _active = null;
            previous?.Cancel();
            _snapshot = snapshot;
            _published = null;
            Details.IsExpanded = false;
            Refresh();
        };
        Compare.Click += (_, _) =>
        {
            if (vm.IsBusy || _active != null || _snapshot is not { NeedsRestart:false }) return;
            _active = new CancellationTokenSource();
            Refresh();
            Pending = RunAsync(_active);
        };
        Refresh();

        async Task RunAsync(CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                var result = await latest(token);
                if (!token.IsCancellationRequested) _published = result;
            }
            catch (Exception)
            {
                // Discard late failures after a rescan and keep server details private.
                if (!token.IsCancellationRequested) _published = "";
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
        Compare.IsEnabled = _snapshot is { NeedsRestart:false } && _active == null;
        Title.Text = Text("GeForce RTX 4070 Ti · Solo confronto", "GeForce RTX 4070 Ti · Comparison only");
        Summary.Text = Text($"Driver associato all’ultima scansione · NVIDIA {NvidiaDisplayPackage.WindowsVersion}",
            $"Driver bound at last scan · NVIDIA {NvidiaDisplayPackage.WindowsVersion}") +
            (_snapshot?.NeedsRestart == true
                ? Text(" · Windows richiede un riavvio. Ripeti la scansione dopo il riavvio.",
                    " · Windows requires a restart. Scan again after restarting.")
                : Text($" · Stesso INF del pacchetto DCH {NvidiaDisplayPackage.Release}. Ramo Game Ready o Studio non determinato.",
                    $" · Same INF as the {NvidiaDisplayPackage.Release} DCH package. Game Ready or Studio branch unknown."));
        Privacy.Text = Text(
            "Il confronto online invia a NVIDIA il modello e il sistema operativo. Nessun driver viene scaricato o installato.",
            "Online comparison sends the model and operating system to NVIDIA. No driver is downloaded or installed.");
        Compare.Content = Text("Confronta Game Ready online", "Compare Game Ready online");
        Details.Header = Text("Componenti e limiti", "Components and limitations");
        Limits.Text = Text(
            "Il confronto riguarda il driver video. Per Audio HD, PhysX, opzioni di telemetria e supporto OEM consulta NVIDIA App. Il confronto non verifica il funzionamento della GPU o eventuali riavvii di sistema in sospeso. Il recupero dei driver di rete non copre la GPU.",
            "The comparison covers the display driver. Check NVIDIA App for HD Audio, PhysX, telemetry options and OEM support. The comparison does not test GPU operation or check for pending system restarts. Network driver recovery does not cover the GPU.");
        Comparison.Text = _active != null
            ? Text("Controllo su NVIDIA in corso…", "Checking NVIDIA…") : ComparisonText();
        Comparison.Visibility = Comparison.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private string ComparisonText()
    {
        if (_published == null) return "";
        if (!Version.TryParse(_published, out var found))
            return Text("Confronto non disponibile. Consulta NVIDIA.", "Comparison unavailable. Check with NVIDIA.");
        int compare = found.CompareTo(Version.Parse(NvidiaDisplayPackage.Release));
        return $"Game Ready {_published} · " + (compare switch
        {
            > 0 => Text("Versione più recente. Verifica manualmente ramo e compatibilità con NVIDIA.",
                "Newer release. Check branch and compatibility manually with NVIDIA."),
            < 0 => Text("Il catalogo riporta una versione precedente. Mantieni il driver attuale.",
                "The catalog reports an older release. Keep your current driver."),
            _ => Text("Il numero è lo stesso del riferimento locale.", "Same version number as the local reference.")
        });
    }
}
