using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UpdateCenter.Services;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter;

public partial class WindowsStatusPanel : UserControl
{
    private CancellationTokenSource? _active;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };
    private SystemUpdateCheck? _result;
    public WindowsStatusPanel()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => Render();
        Loaded += (_, _) => { Render(); _clock.Start(); };
        Unloaded += (_, _) => { _clock.Stop(); _active?.Cancel(); };
        IsVisibleChanged += (_, _) => Render();
        Render();
    }

    private void Render()
    {
        Header.Text = Text("Aggiornamenti di Windows", "Windows updates");
        Detail.Text = Text("Controllo separato del sistema. Per installare usa Windows Update.",
            "Separate system check. Install updates in Windows Update.");
        Open.Content = Text("Apri Windows Update", "Open Windows Update");
        Check.Content = _active != null ? Text("Annulla", "Cancel") : Text("Controlla Windows", "Check Windows");
        Check.IsEnabled = _active?.IsCancellationRequested != true;
        Status.Text = _active != null
            ? _active.IsCancellationRequested ? Text("Annullamento in corso…", "Cancelling…") : Text("Verifica in corso…", "Checking…")
            : _result?.Describe(DateTime.UtcNow) ?? Text("Nessuna verifica in questa sessione", "Not checked in this session");
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_active != null) { _active.Cancel(); Render(); return; }
        using var cancel = new CancellationTokenSource();
        _active = cancel;
        Render();
        try
        {
            var result = await Task.Run(() => WindowsSystemCheck.Search(cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            _result = result;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _result = new(SystemCheckState.Cancelled, null, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            LogService.Write($"Verifica Windows non disponibile ({ex.GetType().Name}).");
            _result = new(cancel.IsCancellationRequested ? SystemCheckState.Cancelled : SystemCheckState.Failed, null, DateTime.UtcNow);
        }
        finally { _active = null; Render(); }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            if (Window.GetWindow(this) is { } owner)
                DecisionDialog.Inform(owner, "Windows Update", Text("Apri Impostazioni di Windows e scegli Windows Update.",
                    "Open Windows Settings and select Windows Update."));
        }
    }
}
