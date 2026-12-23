using System.Text.Json;
using System.Windows.Threading;

namespace UpdateCenter.Services;

internal enum PauseDecision : byte { Stop, Continue, Paused, Resumed, CancelRemaining }

// Never propagate a queue command into the process/installer cancellation token.
internal sealed class RemainingCancelledException : OperationCanceledException
{
    internal const string Phase = "cancel-remaining";
    internal static string ItemMessage => LocalizationService.Text(
        "Annullato prima dell’avvio su richiesta dell’utente.",
        "Cancelled before starting at the user’s request.");
    internal static string SummaryMessage => LocalizationService.Text(
        "Aggiornamenti rimanenti annullati. Gli esiti già ottenuti sono conservati.",
        "Remaining updates cancelled. Existing results have been retained.");
}

// The UI process owns the state for the whole queue, including subsequent batches.
// The file is a witness only. Even a perfectly formed replacement cannot issue a command.
public sealed class UpdatePauseController : IDisposable
{
    private enum State { Running, Requested, Paused, ResumeRequested, Stopped, CancelRemaining }
    private readonly object _gate = new();
    private readonly Dispatcher? _dispatcher;
    private State _state;
    private byte[] _expected = [];
    private bool _disposed;

    public UpdatePauseController() : this(AppPaths.DataDirectory) { }

    internal UpdatePauseController(Dispatcher dispatcher) : this() => _dispatcher = dispatcher;

    internal UpdatePauseController(string signalDirectory, Guid? session = null)
    {
        SignalPath = Path.Combine(signalDirectory, $"update-pause-{session ?? Guid.NewGuid():N}.signal");
        try
        {
            AppPaths.EnsureCreated();
            JsonStorage.WithFileLock(SignalPath, () =>
            {
                using var file = new FileStream(SignalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                _expected = JsonSerializer.SerializeToUtf8Bytes(Guid.NewGuid());
                file.Write(_expected);
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogService.WriteEvent("pause", "initialize", "stopped", details: "previous=Starting reason=signal-unavailable");
            throw new IOException(LocalizationService.Text(
                "Impossibile inizializzare la pausa sicura. Nessun aggiornamento avviato.",
                "Could not initialize safe pause. No updates started."));
        }
    }

    public string SignalPath { get; }
    public bool IsPauseRequested { get { lock (_gate) return _state is State.Requested or State.Paused; } }
    internal bool IsStopped { get { lock (_gate) return _state == State.Stopped; } }

    internal bool IsCancelRemainingRequested { get { lock (_gate) return _state == State.CancelRemaining; } }

    internal void CancelRemaining()
    {
        lock (_gate)
        {
            if (_state is State.Stopped or State.CancelRemaining) return;
            // A stop needs no file write and wins over a pending pause or resume.
            Trace("cancel-remaining", "accepted", "explicit");
            _state = State.CancelRemaining;
        }
    }

    public void RequestPause() => Command(State.Running, State.Requested, "pause");
    public void Resume() => Command(State.Paused, State.ResumeRequested, "resume");

    private void Command(State required, State next, string command)
    {
        lock (_gate)
        {
            if (_state != required)
            {
                Trace(command, "ignored", "unexpected-state");
                return;
            }
            if (!ValidateSignal(command, rotate: true)) return;
            Trace(command, "accepted", "explicit");
            _state = next;
        }
    }

    internal async Task<PauseDecision> PollAsync()
    {
        // A pipe worker can still reply while the UI which owns Resume is hung.
        // Probe only a confirmed pause. Never hold the state lock during a dispatch.
        if (_dispatcher is not null)
        {
            bool paused;
            lock (_gate) paused = _state == State.Paused;
            if (paused)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await _dispatcher.InvokeAsync(() => { }, DispatcherPriority.Normal, limit.Token)
                        .Task.WaitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
                {
                    Stop("owner-unresponsive");
                    return PauseDecision.Stop;
                }
            }
        }
        return CheckBoundary();
    }

    internal PauseDecision CheckBoundary(bool dispatchOnly = false)
    {
        lock (_gate)
        {
            if (_state == State.CancelRemaining) return PauseDecision.CancelRemaining;
            if (_state == State.Stopped || !ValidateSignal("check")) return PauseDecision.Stop;
            // Preflight belongs to the current item. A pending pause must wait
            // until the next boundary, but a cancellation can still prevent launch.
            if (dispatchOnly)
                return _state is State.Running or State.Requested ? PauseDecision.Continue : PauseDecision.Stop;
            switch (_state)
            {
                case State.Running: return PauseDecision.Continue;
                case State.Requested:
                    Trace("pause", "confirmed", "boundary");
                    _state = State.Paused;
                    return PauseDecision.Paused;
                case State.Paused: return PauseDecision.Paused;
                case State.ResumeRequested:
                    Trace("resume", "consumed", "boundary");
                    _state = State.Running;
                    return PauseDecision.Resumed;
                default: return PauseDecision.Stop;
            }
        }
    }

    private bool ValidateSignal(string command, bool rotate = false)
    {
        try
        {
            var valid = JsonStorage.WithFileLock(SignalPath, () =>
            {
                using (var file = new FileStream(SignalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (file.Length != _expected.Length) return false;
                    Span<byte> actual = stackalloc byte[_expected.Length];
                    file.ReadExactly(actual);
                    if (!actual.SequenceEqual(_expected)) return false;
                }
                if (rotate)
                {
                    var revision = Guid.NewGuid();
                    JsonStorage.WriteAtomic(SignalPath, revision, "pause");
                    _expected = JsonSerializer.SerializeToUtf8Bytes(revision);
                }
                return true;
            }, createDirectory: false, timeoutMs: 250);
            if (valid) return true;
            Trace(command, "stopped", "wrong-revision");
        }
        catch (FileNotFoundException) { Trace(command, "stopped", "signal-missing"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Trace(command, "stopped", "signal-unavailable"); }
        _state = State.Stopped;
        return false;
    }

    internal void Stop(string reason)
    {
        lock (_gate)
        {
            if (_state is State.Stopped or State.CancelRemaining) return;
            Trace("stop", "stopped", reason);
            _state = State.Stopped;
        }
    }

    private void Trace(string command, string outcome, string reason) =>
        LogService.WriteEvent("pause", command, outcome, details: $"previous={_state} reason={reason}");

    internal static string StopMessage => LocalizationService.Text(
        "Coda arrestata per sicurezza. Impossibile confermare lo stato della pausa. Gli esiti ottenuti sono conservati.",
        "Queue stopped for safety. The pause state could not be confirmed. Existing results have been retained.");

    public void Cleanup()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_state is State.Requested or State.Paused or State.ResumeRequested)
                Trace("cleanup", "stopped", "session-ended");
            _state = State.Stopped;
            JsonStorage.TryDeleteChannel(SignalPath);
        }
    }

    public void Dispose() => Cleanup();
}
