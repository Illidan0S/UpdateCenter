using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class BoardDevicesPanel : UserControl
{
    private const string Support = "https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support";
    private IReadOnlyList<BoardDeviceRow> _rows = [];
    private CancellationTokenSource? _active;
    private Dictionary<string,bool>? _checks;
    private bool _linkError;
    internal Task Pending { get; private set; } = Task.CompletedTask;
    private bool Ready => _active==null && _rows.Count>0 && !_rows.Any(r=>r.NeedsRestart);

    public BoardDevicesPanel() => InitializeComponent();

    internal void Bind(MainViewModel vm, Func<BoardDeviceRow,CancellationToken,bool> verify, Action<string> open)
    {
        vm.BoardDevicesChanged += snapshot =>
        {
            var previous = _active;
            _active = null;
            previous?.Cancel();
            _rows = snapshot;
            _checks = null;
            _linkError = false;
            Details.IsExpanded = false;
            Refresh();
        };
        Verify.Click += (_, _) =>
        {
            if (vm.IsBusy || !Ready) return;
            _active = new CancellationTokenSource();
            _checks = null;
            _linkError = false;
            Refresh();
            Pending = RunAsync(_rows, _active);
        };
        Source.Click += (_, _) =>
        {
            if (vm.IsBusy || !Ready) return;
            _linkError = false;
            try { open(Support); }
            catch (Exception) { _linkError = true; }
            Refresh();
        };
        Refresh();

        async Task RunAsync(IReadOnlyList<BoardDeviceRow> rows, CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                var results = await Task.Run(() =>
                {
                    var checks = new Dictionary<string,bool>();
                    foreach (var row in rows)
                    {
                        token.ThrowIfCancellationRequested();
                        try { checks[row.Key] = verify(row,token); }
                        catch (Exception) { checks[row.Key] = false; }
                    }
                    return checks;
                },token);
                if (!token.IsCancellationRequested) _checks = results;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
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
        Visibility = _rows.Count==0 ? Visibility.Collapsed : Visibility.Visible;
        Verify.IsEnabled = Source.IsEnabled = Ready;
        Title.Text = Text("Audio e connessioni wireless", "Audio and wireless devices");
        Details.Header = Text("Driver e verifica locale", "Drivers and local verification");
        Verify.Content = Text("Verifica file di base", "Check base files");
        Source.Content = Text("Apri supporto MSI", "Open MSI support");
        var names=new List<string>();
        Display("hdxmsi", AudioTitle, AudioText, "Realtek ALC897",
            Text("Catalogo Microsoft, gennaio 2024 · 6.0.9629.1, precedente. Il controllo del codec esclude estensione OEM, effetti APO, servizio e app HSA.",
                "Microsoft Catalog, January 2024 · 6.0.9629.1, older. The codec check excludes the OEM extension, APO effects, service and HSA app."));
        Display("mtkwl6ex", WifiTitle, WifiText, "RZ616 Wi-Fi 6E",
            Text("Catalogo Microsoft, luglio 2026 · 3.6.0.1434, più recente. Compatibilità da confermare. Nessuna prova di connessione.",
                "Microsoft Catalog, July 2026 · 3.6.0.1434, newer. Compatibility unconfirmed. Connectivity untested."));
        Display("bth", RadioTitle, RadioText, "Bluetooth USB",
            Text("Driver Microsoft 10.0.26100.10270 incluso in Windows. Modulo integrato e versione Bluetooth non determinati. I riferimenti WPP indicano funzioni diagnostiche.",
                "Microsoft driver 10.0.26100.10270 is included in Windows. Onboard module and Bluetooth version unknown. WPP entries describe diagnostic features."));
        Summary.Text = _rows.Any(r=>r.NeedsRestart)
            ? Text("Windows richiede un riavvio. Ripeti la scansione dopo il riavvio.",
                "Windows requires a restart. Scan again after restarting.")
            : string.Join(" · ",names);
        Outcome.Text = _active!=null ? Text("Verifica locale in corso…", "Checking local files…") :
            _linkError ? Text("Impossibile aprire il supporto MSI.", "Could not open MSI support.") :
            _checks==null ? "" : Text($"Pacchetti di base verificati {_checks.Values.Count(x=>x)}/{_rows.Count}. Nessuna installazione.",
                $"Base packages verified {_checks.Values.Count(x=>x)}/{_rows.Count}. Nothing installed.");
        Outcome.Visibility = Outcome.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;

        void Display(string key,TextBlock heading,TextBlock content,string label,string message)
        {
            var row=_rows.FirstOrDefault(x=>x.Key==key);
            heading.Visibility=content.Visibility=row==null ? Visibility.Collapsed : Visibility.Visible;
            if (row==null) { heading.Text=content.Text=""; return; }
            names.Add(label);
            heading.Text=key=="bth" ? label+" · Generic Bluetooth Radio" : $"{label} · {row.Version}";
            string status=_checks==null ? "" : _checks[key]
                ? Text(" File di base verificati.", " Base files verified.")
                : Text(" File di base non verificati.", " Base files not verified.");
            content.Text=message+status;
        }
    }
}
