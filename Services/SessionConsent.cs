using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Only the interactive helper owns the decision. There is no two-argument
// fallback and no LAN field or file that can stand in for the one-use grant.
public static class SessionConsent
{
    public static int RunRunner(string[] args) => RunRunner(args, ElevatedUpdateRunner.RunWithConsentChannel);

    internal static int RunRunner(string[] args, Func<string, bool, string, int, long, int> run)
    {
        if (args is not ["--update-runner-user" or "--update-runner-admin", var path, "--consent-channel",
                var pipe, var pid, var created] || !Path.IsPathFullyQualified(path) ||
            !pipe.StartsWith(RunnerConsentChannel.Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(pipe[RunnerConsentChannel.Prefix.Length..], "N", out _) ||
            !int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var ownerId) || ownerId <= 0 ||
            !long.TryParse(created, NumberStyles.None, CultureInfo.InvariantCulture, out var ownerCreated) || ownerCreated <= 0)
            return 2;
        return run(path, args[0] == "--update-runner-admin", pipe, ownerId, ownerCreated);
    }

    public static Task<UpdateRunStatus?> RunAsync(NamedPipeClientStream agent, IReadOnlyList<UpdateItem> updates,
        AppSettings settings, Action<UpdateRunStatus> progress, CancellationToken token) =>
        RunCoreAsync(agent, updates, settings, progress, token, WpfRunnerConsent.ConfirmSession,
            Process.Start, Path.Combine(AppContext.BaseDirectory, "UpdateCenter.Agent.exe"), CancellationToken.None);

    internal static async Task<UpdateRunStatus?> RunCoreAsync(NamedPipeClientStream agent, IReadOnlyList<UpdateItem> updates,
        AppSettings settings, Action<UpdateRunStatus> progress, CancellationToken token,
        Func<IReadOnlyList<RunnerPlanSnapshot>, CancellationToken, bool> confirm, Func<ProcessStartInfo, Process?> launch,
        string agentImage, CancellationToken expiry)
    {
        if (updates.Count == 0) throw UnifiedConsentGate.RestartRequired();
        int pid = RunnerConsentChannel.PeerId(agent, server: false);
        if (!GetNamedPipeServerSessionId(agent.SafePipeHandle, out var session))
            throw UnifiedConsentGate.RestartRequired();
        using var consoleAgent = session == 0 ? null : new RunnerConsentChannel.Peer(pid, agentImage);
        using var review = CancellationTokenSource.CreateLinkedTokenSource(token, expiry);
        review.CancelAfter(RunnerConsentChannel.ConsentTimeout);
        using var stopWatch = new CancellationTokenSource();
        var lost = WatchAgentAsync(agent, review, stopWatch.Token);
        var issued = false;
        var declined = false;
        void CheckOwner()
        {
            token.ThrowIfCancellationRequested();
            if (lost.IsCompleted || !agent.IsConnected ||
                !PeekNamedPipe(agent.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out var bytes, IntPtr.Zero) || bytes != 0 ||
                RunnerConsentChannel.PeerId(agent, server: false) != pid ||
                session == 0 && !WindowsServiceControl.IsRunningProcess("UpdateCenterAgent", pid))
                throw new IOException("Agent disconnected or no longer the authenticated owner.");
            consoleAgent?.EnsureAlive();
            if (review.IsCancellationRequested)
                throw new TimeoutException("The interactive consent period expired.");
            if (!WpfRunnerConsent.HasInteractiveSession()) throw UnifiedConsentGate.RestartRequired();
        }
        bool Summary(IReadOnlyList<RunnerPlanSnapshot> plans)
        {
            CheckOwner();
            var approved = confirm(plans, review.Token);
            CheckOwner();
            declined = !approved;
            return approved;
        }
        void Begin()
        {
            CheckOwner();
            // Deliberately outside the coordinator's best-effort progress observer.
            progress(new UpdateRunStatus { State = "Running", Phase = "preparation", Total = updates.Count,
                Message = LocalizationService.Text("Piano confermato sul PC gestito.", "Plan confirmed on the managed PC.") });
        }
        try
        {
            CheckOwner();
            using var pause = new UpdatePauseController();
            var status = await new UpdateCoordinator().RunAsync(updates, settings, pause,
                progress, token, null, Summary, Begin, launch, () => { CheckOwner(); issued = true; });
            if (status.State == "Cancelled" && status.Results.Count > 0 && status.Results.Count < updates.Count)
                UpdateCoordinator.CompleteInterruptedSession(status, updates, status.Message);
            return status;
        }
        catch (OperationCanceledException ex) when (!issued && !lost.IsCompleted && !token.IsCancellationRequested &&
            (declined || ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }))
        {
            return null; // No grant was sent. Never mislabel interrupted execution as a refusal.
        }
        finally
        {
            stopWatch.Cancel();
            await lost;
        }
    }

    // After the complete request and proof frames, the Agent only reads.
    // EOF, a failed read or any extra byte revokes all still-pending grants.
    private static async Task WatchAgentAsync(NamedPipeClientStream pipe, CancellationTokenSource review,
        CancellationToken stop)
    {
        try { await pipe.ReadAsync(new byte[1], stop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        review.Cancel();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(SafePipeHandle pipe, IntPtr buffer, uint size, IntPtr read,
        out uint available, IntPtr remaining);
}
