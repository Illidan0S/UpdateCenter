using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class AmdChipsetPanel : UserControl
{
    private AmdBundlePlan? _plan;
    private AmdChipsetSnapshot? _snapshot;
    private CancellationTokenSource? _active;
    private Dictionary<string,bool>? _checks;
    private bool _linkError;
    internal Task Pending { get; private set; } = Task.CompletedTask;
    private bool Ready => _active==null && _snapshot!=null && !_snapshot.Rows.Any(r=>r.NeedsRestart);

    public AmdChipsetPanel() => InitializeComponent();

    internal void Bind(MainViewModel vm, Func<AmdChipsetRow,CancellationToken,bool> verify, Action<string> open)
    {
        vm.ChipsetChanged += snapshot =>
        {
            var previous = _active;
            _active = null;
            previous?.Cancel();
            _snapshot = snapshot;
            _plan = vm.ChipsetPlan;
            _checks = null;
            _linkError = false;
            Details.IsExpanded = false;
            Refresh();
        };
        Verify.Click += (_, _) =>
        {
            if (vm.IsBusy || !Ready || _snapshot is not { } current) return;
            _active = new CancellationTokenSource();
            _checks = null;
            _linkError = false;
            Refresh();
            Pending = RunAsync(current, _active);
        };
        Source.Click += (_, _) =>
        {
            if (vm.IsBusy || !Ready) return;
            _linkError = false;
            try { open(AmdBundleGate.Notes); }
            catch (Exception) { _linkError = true; }
            Refresh();
        };
        Refresh();

        async Task RunAsync(AmdChipsetSnapshot snapshot, CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                var results = await Task.Run(() =>
                {
                    var checks = new Dictionary<string,bool>();
                    foreach (var row in snapshot.Rows)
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
        Visibility = _snapshot == null ? Visibility.Collapsed : Visibility.Visible;
        Verify.IsEnabled = Source.IsEnabled = Ready;
        Rows.Children.Clear();
        Rows.RowDefinitions.Clear();
        Outcome.Text = "";
        Summary.Text = Bundle.Text = Preflight.Text = "";
        if (_snapshot == null) return;
        var rows = _snapshot.Rows;
        int devices = rows.Sum(x=>x.Count), newer = rows.Count(x=>x.Newer);
        Title.Text = Text("Chipset AMD · Solo confronto", "AMD chipset · Comparison only");
        string count = rows.Count==1 ? Text("1 componente", "1 component") :
            Text($"{rows.Count} componenti", $"{rows.Count} components");
        string instances = devices==1 ? Text("1 dispositivo", "1 device") :
            Text($"{devices} dispositivi", $"{devices} devices");
        string later = newer==1 ? Text("1 versione più recente nelle note AMD", "1 newer version in AMD notes") :
            Text($"{newer} versioni più recenti nelle note AMD", $"{newer} newer versions in AMD notes");
        Summary.Text = rows.Any(r=>r.NeedsRestart)
            ? Text("Windows richiede un riavvio. Ripeti la scansione dopo il riavvio.",
                "Windows requires a restart. Scan again after restarting.")
            : $"{count} · {instances} · {later}";
        string package = _snapshot.Bundle ?? Text("non rilevato", "unknown");
        Bundle.Text = Text($"Pacchetto registrato {package} · Riferimento AMD 8.11.26.148 del 03/12/2026",
            $"Registered bundle {package} · AMD reference 8.11.26.148 dated 3 Dec 2026");
        var pair = rows.Where(r=>r.Key is "amdpsp" or "amdppkg").ToArray();
        bool aligned = pair.Length==2 && pair.All(r=>!r.NeedsRestart && r.Installed==r.Reference);
        string scope = aligned
            ? Text("PSP e PPM già allineati al riferimento AMD. Nessuna installazione proposta.",
                   "PSP and PPM match the AMD reference. No installation proposed.")
            : _plan is { } plan && AmdBundleGate.Fresh(plan.CheckedAt,DateTimeOffset.UtcNow)
            ? Text("Un pacchetto AMD per PSP e PPM. Da confermare la possibilità di escludere gli altri componenti.",
                   "One AMD bundle for PSP and PPM. Excluding other components is unconfirmed.")
            : Text("Dati insufficienti per confermare il pacchetto per PSP e PPM.",
                   "Insufficient evidence to confirm a bundle for PSP and PPM.");
        Preflight.Text = scope + " " + Text("Installazione diretta disabilitata. Modalità silenziosa e riavvio da verificare.",
            "Direct installation disabled. Silent mode and restart behavior are unverified.");
        Details.Header = Text("Versioni e verifica locale", "Versions and local verification");
        Verify.Content = Text("Verifica file locali", "Check local files");
        Source.Content = Text("Apri note AMD", "Open AMD notes");
        Outcome.Text = _active!=null ? Text("Verifica locale in corso…", "Checking local files…") :
            _linkError ? Text("Impossibile aprire le note AMD.", "Could not open AMD notes.") :
            _checks==null ? "" : Text($"File verificati per {_checks.Values.Count(x=>x)}/{rows.Count} componenti.",
                $"Files verified for {_checks.Values.Count(x=>x)}/{rows.Count} components.");
        Outcome.Visibility = Outcome.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        Limits.Text = Text(
            "La verifica locale controlla file e cataloghi dei driver per Windows 11. Non dimostra che i pacchetti PPKG siano stati applicati. BIOS, firmware, RAID, rete e grafica sono esclusi.",
            "Local checks cover Windows 11 driver files and catalogs. They cannot establish that PPKG provisioning was applied. BIOS, firmware, RAID, network and graphics are excluded.");
        Row(Text("Componente","Component"),Text("Sul PC","On PC"),Text("Rif. AMD","AMD ref."),Text("File locali","Local files"),false);
        foreach (var row in rows)
        {
            string status = _checks==null ? "—" : _checks[row.Key] ? Text("Verificati","Verified") : Text("Non verificati","Not verified");
            Row(row.Count==1 ? row.Name : $"{row.Name} ×{row.Count}", row.Installed, row.Reference, status, row.Newer);
        }
    }

    private void Row(string component,string installed,string reference,string result,bool newer)
    {
        int row = Rows.RowDefinitions.Count;
        Rows.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        string[] labels = [component,installed,reference,result];
        for (int i=0;i<labels.Length;i++)
        {
            var cell = new TextBlock
            {
                Text=labels[i], Padding=new Thickness(5,5,3,5), TextWrapping=TextWrapping.Wrap,
                FontWeight=row==0 || i==2 && newer ? FontWeights.SemiBold : FontWeights.Normal
            };
            cell.SetResourceReference(TextBlock.FontSizeProperty,"FontSize12");
            cell.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            if (row==0) cell.SetResourceReference(TextBlock.BackgroundProperty,"SurfaceAltBrush");
            Grid.SetRow(cell,row);
            Grid.SetColumn(cell,i);
            Rows.Children.Add(cell);
        }
    }
}
