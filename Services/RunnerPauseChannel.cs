using System.IO.Pipes;
using System.Security.Principal;

namespace UpdateCenter.Services;

// One connection per runner. The consent grant is still separate and mandatory.
// A poll has one outstanding reply on this stream. No command survives reconnection.
internal sealed class RunnerPauseChannel : IDisposable
{
    private const byte Poll = 1;
    private const byte Dispatch = 2;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private readonly NamedPipeClientStream _pipe;
    private readonly RunnerConsentChannel.Peer _owner;
    private readonly byte[] _frame = new byte[1];

    private static string Name(string signal, string status) =>
        $"UpdateCenter.Pause.{Path.GetFileNameWithoutExtension(signal)}.{Path.GetFileNameWithoutExtension(status)}";

    internal static IDisposable Listen(UpdatePauseController controller, string status, int runnerId)
    {
        var server = RunnerConsentChannel.Create(Name(controller.SignalPath, status));
        _ = ServeAsync(server, controller, runnerId);
        return server;
    }

    private static async Task ServeAsync(NamedPipeServerStream server, UpdatePauseController controller, int runnerId)
    {
        try
        {
            await server.WaitForConnectionAsync().ConfigureAwait(false);
            if (RunnerConsentChannel.PeerId(server, true) != runnerId)
            {
                controller.Stop("wrong-runner");
                return;
            }
            var frame = new byte[1];
            while (await server.ReadAsync(frame).ConfigureAwait(false) == 1)
            {
                if (frame[0] is not (Poll or Dispatch)) { controller.Stop("invalid-poll"); return; }
                frame[0] = (byte)(frame[0] == Dispatch
                    ? controller.CheckBoundary(dispatchOnly: true)
                    : await controller.PollAsync().ConfigureAwait(false));
                await server.WriteAsync(frame).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException or IOException)
        {
            // Normal runner exit also closes the stream. A lost reply stops the client.
        }
        catch (Exception) { controller.Stop("channel-failure"); }
        finally { server.Dispose(); }
    }

    internal RunnerPauseChannel(string signal, string status, int ownerId, CancellationToken token)
    {
        _owner = new RunnerConsentChannel.Peer(ownerId);
        _pipe = new NamedPipeClientStream(".", Name(signal, status), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            _pipe.ConnectAsync(Deadline, token).GetAwaiter().GetResult();
            if (RunnerConsentChannel.PeerId(_pipe, false) != ownerId) throw new UnauthorizedAccessException();
            _owner.EnsureAlive();
        }
        catch { Dispose(); throw; }
    }

    internal PauseDecision Check(CancellationToken token, bool dispatchOnly = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Deadline);
        _owner.EnsureAlive();
        _frame[0] = dispatchOnly ? Dispatch : Poll;
        _pipe.WriteAsync(_frame.AsMemory(), limit.Token).AsTask().WaitAsync(limit.Token).GetAwaiter().GetResult();
        _pipe.ReadExactlyAsync(_frame.AsMemory(), limit.Token).AsTask().WaitAsync(limit.Token).GetAwaiter().GetResult();
        _owner.EnsureAlive();
        return (PauseDecision)_frame[0];
    }

    public void Dispose()
    {
        _pipe.Dispose();
        _owner.Dispose();
    }
}
