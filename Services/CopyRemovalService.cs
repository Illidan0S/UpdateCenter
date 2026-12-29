using System.Diagnostics;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record CopyRemovalCheck(CopyRemovalPlan? Plan, string Reason);
internal sealed record CopyRemovalResult(bool Started, bool Verified, string Message);
internal sealed record CopyRemovalFiles(string Directory, string Publisher, string Product, string Signer,
    string Application, string Executable, string Fingerprint);

// These are UI data only. Neither paths nor a request reconstructed from them are executable.
internal sealed record CopyToKeep(WinGetCopyChoice Choice, string Directory, string Signer);
internal sealed class CopyRemovalPlan(WinGetCopyChoice target, CopyRemovalFiles files, IReadOnlyList<CopyToKeep> keep)
{
    internal WinGetCopyChoice Target { get; } = target;
    internal string Directory { get; } = files.Directory;
    internal string Publisher { get; } = files.Publisher;
    internal string Signer { get; } = files.Signer;
    internal string Executable { get; } = files.Executable;
    internal IReadOnlyList<CopyToKeep> Keep { get; } = keep;
}

// No runner, elevation bridge, registry command line or WinGet uninstall. A foreground action
// issues a one-use request tied to the same window's row, selected copy and entire sibling set.
internal sealed class CopyRemovalService
{
    private sealed record Request(UpdateItem Row, WinGetCopyChoice Target, WinGetCopyChoice[] Copies,
        WinGetCopyChoice? Kept, string Client, string Account, bool Selected, WinGetScopeBinding? Binding)
    {
        internal bool Current() => Row.WinGetClientVersion == Client && Row.IsSelected == Selected &&
            Row.SelectedCopy == Kept && Row.WinGetBinding == Binding && Copies.SequenceEqual(Row.CopyChoices) &&
            IsCandidate(Row, Target);
    }

    private sealed record Approval(Request Request, CopyRemovalPlan Plan, CopyRemovalFiles[] Files)
    {
        private readonly long _created = Environment.TickCount64;
        internal bool Expired => Environment.TickCount64 - _created > TimeSpan.FromMinutes(10).TotalMilliseconds;
    }
    private Approval? _pending;
    private readonly WinGetCommand _read;
    private readonly Func<string?> _account;
    private readonly Func<WinGetCopyChoice, ICollection<IDisposable>, CopyRemovalFiles?> _inspect;
    private readonly Func<CopyRemovalFiles, Task<int>> _start;
    private readonly Func<WinGetCopyChoice, CopyRemovalFiles, bool> _absent;

    internal CopyRemovalService() : this(WinGetService.ExecuteAsync, CopyRemovalInno.Account,
        CopyRemovalInno.Inspect, Start, CopyRemovalInno.Absent) { }

    // Test doubles must replace the entire boundary, including the launcher.
    internal CopyRemovalService(WinGetCommand read, Func<string?> account,
        Func<WinGetCopyChoice, ICollection<IDisposable>, CopyRemovalFiles?> inspect,
        Func<CopyRemovalFiles, Task<int>> start, Func<WinGetCopyChoice, CopyRemovalFiles, bool> absent)
        => (_read, _account, _inspect, _start, _absent) = (read, account, inspect, start, absent);

    internal static bool IsCandidate(UpdateItem item, WinGetCopyChoice target) =>
        item is { Kind: UpdateKind.Software, PackageOperation: PackageOperations.Upgrade, WinGetClientIssue.Length: 0 } &&
        WinGetScopeGuard.IsOfficialSource(item.Source) && WinGetService.IsSafePackageId(item.Id) &&
        item.CopyChoices.Count is >= 2 and <= 16 && item.CopyChoices.Contains(target) &&
        item.CopyChoices.All(x => WinGetScopeGuard.ValidLocalId(x.LocalId, x.Scope) &&
            WinGetService.IsExactPackageVersion(x.InstalledVersion)) &&
        item.CopyChoices.Select(x => x.LocalId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == item.CopyChoices.Count &&
        (item.SelectedCopy is null || item.CopyChoices.Contains(item.SelectedCopy)) &&
        (!item.IsSelected || item.SelectedCopy is not null) &&
        !target.LocalId.Equals(item.SelectedCopy?.LocalId, StringComparison.OrdinalIgnoreCase) &&
        !target.LocalId.Equals(item.WinGetBinding?.LocalId, StringComparison.OrdinalIgnoreCase);

    internal async Task<CopyRemovalCheck> PrepareAsync(UpdateItem item, WinGetCopyChoice target, CancellationToken token)
    {
        Interlocked.Exchange(ref _pending, null);
        token.ThrowIfCancellationRequested();
        if (!IsCandidate(item, target)) return new(null, Changed());
        if (!item.CopyChoices.All(CopyRemovalInno.IsSupported))
            return new(null, CopyRemovalInno.Unsupported(item.CopyChoices));
        try
        {
            if (_account() is not { Length: > 0 } sid || !WinGetScopeGuard.IsSupportedClientVersion(item.WinGetClientVersion))
                return new(null, Changed());
            var request = new Request(item, target, item.CopyChoices.ToArray(), item.SelectedCopy, item.WinGetClientVersion,
                sid, item.IsSelected, item.WinGetBinding);
            if (!await ConfirmInventory(request, request.Copies, token).ConfigureAwait(false)) return new(null, Changed());
            var files = await Task.Run(() =>
            {
                using var pins = new Pins();
                return Inspect(request.Copies, pins, token);
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (files is null || !request.Current() || _account() != sid) return new(null, Changed());
            var keep = request.Copies.Select((copy, i) => new CopyToKeep(copy, files[i].Directory, files[i].Signer))
                .Where(copy => copy.Choice != target).ToArray();
            var plan = new CopyRemovalPlan(target, files[Array.IndexOf(request.Copies, target)], Array.AsReadOnly(keep));
            Interlocked.Exchange(ref _pending, new(request, plan, files));
            return new(plan, "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(null, Changed()); }
    }

    // Only the explicit confirmation handler may call this. Recheck even after a short dialog.
    internal async Task<CopyRemovalResult> RemoveAsync(UpdateItem item, CopyRemovalPlan plan, CancellationToken token)
    {
        var approval = Interlocked.Exchange(ref _pending, null);
        var started = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (approval is null || approval.Expired || !ReferenceEquals(approval.Plan, plan) ||
                !ReferenceEquals(approval.Request.Row, item)) return new(false, false, Changed());
            var request = approval.Request;
            if (!request.Current() || !await ConfirmInventory(request, request.Copies, token).ConfigureAwait(false))
                return new(false, false, Changed());

            var index = Array.IndexOf(request.Copies, request.Target);
            // Do not keep the files locked while the uninstaller is trying to remove them.
            var outcome = await Task.Run<Task<int>?>(() =>
            {
                using var pins = new Pins();
                var fresh = Inspect(request.Copies, pins, token);
                if (fresh is null || !fresh.SequenceEqual(approval.Files) || approval.Expired || !request.Current() ||
                    _account() != request.Account) return (Task<int>?)null;
                token.ThrowIfCancellationRequested();
                var completion = _start(fresh[index]);
                started = true;
                return completion;
            }, token).ConfigureAwait(false);
            if (outcome is null) return new(false, false, Changed());
            if (await outcome.WaitAsync(TimeSpan.FromMinutes(30), token).ConfigureAwait(false) != 0)
                return Unconfirmed();

            var survivors = request.Copies.Where(x => x != request.Target).ToArray();
            if (!await ConfirmInventory(request, survivors, token).ConfigureAwait(false)) return Unconfirmed();
            using var after = new Pins();
            var remaining = Inspect(survivors, after, token);
            if (remaining is null || !remaining.SequenceEqual(approval.Files.Where((_, i) => i != index)) ||
                !_absent(request.Target, approval.Files[index]) || _account() != request.Account) return Unconfirmed();
            return new(true, true, LocalizationService.Text(
                "Copia rimossa. Le altre installazioni sono state riconfermate. Ripeti la scansione.",
                "Copy removed. The other installations were verified again. Scan again."));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !started) { throw; }
        catch (Exception) { return started ? Unconfirmed() : new(false, false, Changed()); }
    }

    private async Task<bool> ConfirmInventory(Request request, WinGetCopyChoice[] expected, CancellationToken token)
    {
        if (_account() != request.Account || !await WinGetCommunitySource.VerifyAsync(_read, token).ConfigureAwait(false))
            return false;
        var client = await _read(["--version"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!client.Success || client.StandardOutput.Trim() != request.Client) return false;
        var args = WinGetScopeGuard.IdentityArguments(request.Row.Id, "winget", "");
        if (await WinGetClientContract.RejectionAsync(request.Client, args, _read, token).ConfigureAwait(false) is not null)
            return false;
        var result = await _read(args, token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.StandardOutput.Length > 256 * 1024) return false;
        var copies = WinGetScopeGuard.ParseCopyDetails(result.StandardOutput, request.Row.Id);
        return copies.Count == expected.Length && expected.All(x => copies.Any(c =>
            c.Identity.LocalId == x.LocalId && c.Identity.Name == x.Name && c.Identity.Version == x.InstalledVersion &&
            c.Identity.Architecture == x.Architecture && c.Identity.Scope == x.Scope &&
            c.Identity.InstallerType is "exe" or "inno"));
    }

    private CopyRemovalFiles[]? Inspect(WinGetCopyChoice[] copies, Pins pins, CancellationToken token)
    {
        var files = new List<CopyRemovalFiles>();
        foreach (var copy in copies)
        {
            token.ThrowIfCancellationRequested();
            if (_inspect(copy, pins) is not { } found ||
                files.Any(f => f.Product != found.Product || f.Publisher != found.Publisher ||
                    f.Directory.Equals(found.Directory, StringComparison.OrdinalIgnoreCase) ||
                    f.Application.Equals(found.Application, StringComparison.OrdinalIgnoreCase) ||
                    f.Executable.Equals(found.Executable, StringComparison.OrdinalIgnoreCase))) return null;
            files.Add(found);
        }
        return files.ToArray();
    }

    private sealed class Pins : List<IDisposable>, IDisposable
    {
        public void Dispose() { for (var i = Count - 1; i >= 0; i--) this[i].Dispose(); }
    }

    private static Task<int> Start(CopyRemovalFiles files)
    {
        // The freshly validated path is reconstructed from Program Files + the Inno AppId.
        // No shell, no elevation verb, no quiet flags and no environment-based command resolution.
        var process = Process.Start(new ProcessStartInfo(files.Executable)
        {
            UseShellExecute = false, WorkingDirectory = files.Directory
        }) ?? throw new InvalidOperationException();
        return WaitForExit(process);

        static async Task<int> WaitForExit(Process child)
        {
            using (child)
            {
                await child.WaitForExitAsync().ConfigureAwait(false);
                return child.ExitCode;
            }
        }
    }

    private static string Changed() => LocalizationService.Text(
        "Non è stato possibile confermare copie, permessi, firme o file in uso. Chiudi il programma e ripeti la scansione.",
        "The copies, permissions, signatures or files in use could not be verified. Close the app and scan again.");

    private static CopyRemovalResult Unconfirmed() => new(true, false, LocalizationService.Text(
        "Rimozione non confermata. Il programma potrebbe essere ancora attivo. Verifica le copie e ripeti la scansione.",
        "Removal not confirmed. The uninstaller may still be running. Check the copies and scan again."));
}
