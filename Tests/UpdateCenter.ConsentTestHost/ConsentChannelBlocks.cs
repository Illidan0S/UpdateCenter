using System.Diagnostics;
using UpdateCenter.Models;
using UpdateCenter.ConsentTestHost;

namespace UpdateCenter.Services;

// The manual M8 host never creates a pipe, launches a runner or transfers a grant.
// Real IPC is tested separately by the smoke harness with simulated effects.
internal sealed class PipeRunnerConsent : IRunnerConsent
{
    internal PipeRunnerConsent(string pipe, int owner, long created, string path, bool administrator) =>
        NativeBlock.Deny<int>("native consent channel");
    public bool Confirm(RunnerPlanSnapshot plan, CancellationToken token) => NativeBlock.Deny<bool>("native consent channel");
}

internal sealed class PreparedUpdateSession : IAsyncDisposable
{
    internal static Task<PreparedUpdateSession> PrepareAsync(IReadOnlyList<UpdateItem> items, AppSettings settings,
        UpdatePauseController pause, CancellationToken token, Func<ProcessStartInfo, ReadOnlyProcess?>? launch = null,
        Action? beforeGrant = null) =>
        NativeBlock.Deny<Task<PreparedUpdateSession>>("native prepared runners");
    internal bool Confirm(Func<IReadOnlyList<RunnerPlanSnapshot>, bool> summary, Action progress,
        IReadOnlyList<UpdateItem> items, AppSettings settings) => NativeBlock.Deny<bool>("native session consent");
    internal PreparedRunnerBatch? Batch(bool administrator) => NativeBlock.Deny<PreparedRunnerBatch>("native prepared batch");
    internal Task ReleaseAsync(PreparedRunnerBatch batch, CancellationToken token) => NativeBlock.Deny<Task>("native consent release");
    internal IReadOnlyList<UpdateItem> ConfirmedItems => NativeBlock.Deny<IReadOnlyList<UpdateItem>>("native confirmed targets");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class PreparedRunnerBatch
{
    internal bool IsReleased => NativeBlock.Deny<bool>("native release state");
    internal RunnerPlanSnapshot Snapshot => NativeBlock.Deny<RunnerPlanSnapshot>("native plan snapshot");
    internal string PlanPath => NativeBlock.Deny<string>("native plan path");
    internal string StatusPath => NativeBlock.Deny<string>("native status path");
    internal ReadOnlyProcess? Process => NativeBlock.Deny<ReadOnlyProcess>("native prepared process");
}

internal static class UnifiedConsentGate
{
    internal static InvalidOperationException RestartRequired() => new NativeOperationBlockedException("native consent session");
}

// The manual host accepts only unbound synthetic plans. A bound plan must fail
// before presentation, and any unexpected attempt to use its metadata is blocked.
internal sealed class WinGetScopeGuard
{
    internal static bool ValidBinding(WinGetScopeBinding binding) => false;
    internal static bool ValidVerificationBinding(WinGetVerificationBinding proof) => false;
    internal static bool RequiresMachineMsiProperty(WinGetScopeBinding binding) =>
        NativeBlock.Deny<bool>("unsupported MSI binding");
    internal Task<UpdateVerificationResult> VerifyAsync(PlanItem item, CancellationToken token = default) =>
        NativeBlock.Deny<Task<UpdateVerificationResult>>("scope verification");
}

internal sealed record WinGetSatisfiedDependency(string Id, string MinimumVersion, string LocalId,
    string Name, string Version, string Architecture, string DisplayVersion,
    string? InstallerType = null, string? Publisher = null);

internal static class WinGetDependencyPolicy
{
    internal static WinGetSatisfiedDependency[]? Read(string? snapshot) =>
        NativeBlock.Deny<WinGetSatisfiedDependency[]>("unsupported dependency snapshot");
}

public sealed record ReleaseNotesInfo;

// No external endpoints exist in this host. Only its own simulated runner may advance.
internal sealed class RunnerPauseChannel : IDisposable
{
    internal RunnerPauseChannel(string signal, string status, int ownerId, CancellationToken token)
    {
        if (ownerId != Environment.ProcessId) NativeBlock.Deny<int>("external pause owner");
    }
    internal static IDisposable Listen(UpdatePauseController controller, string status, int runnerId) =>
        NativeBlock.Deny<IDisposable>("native pause channel");
    internal PauseDecision Check(CancellationToken token, bool dispatchOnly = false) => PauseDecision.Continue;
    public void Dispose() { }
}
