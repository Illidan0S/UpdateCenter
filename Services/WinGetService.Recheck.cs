using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed partial class WinGetService
{
    internal static bool SameOffer(UpdateItem before, UpdateItem after) =>
        before.Id == after.Id && before.Name == after.Name && before.Source == after.Source &&
        before.Kind == after.Kind && before.PackageOperation == after.PackageOperation &&
        before.InstalledVersion == after.InstalledVersion && before.AvailableVersion == after.AvailableVersion;

    // The old row is a search constraint only. No retained plan, scope, copy choice
    // or consent may authorize a replacement. Only the normal scanner can build it.
    internal async Task<UpdateItem?> RecheckAsync(UpdateItem requested, bool silent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!requested.CanRecheckWinGet) return null;
        var client = requested.WinGetClientVersion;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (args is ["upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn"] or
                ["list", "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
                return _execute([args[0], "--disable-interactivity", "--nowarn"], ct, timeout);
            if (args is not (["--version"] or ["list" or "show", ..] or ["source", "export", ..] or
                ["pin", "list", ..] or ["upgrade" or "install", "--help"]))
                throw new InvalidOperationException("Unexpected operation during WinGet recheck.");
            return _execute(args, ct, timeout);
        }

        var scan = new WinGetService(Read, _manifestSafety, _resolveUniqueCopies);
        using var source = WinGetCommunitySource.Observe(Read, token);
        if (!await WinGetCommunitySource.IsCurrentAsync(token).ConfigureAwait(false)) return null;
        var fresh = await scan.ScanCoreAsync(false, silent, token, requested).ConfigureAwait(false);
        if (fresh is PartialSoftwareScan or ScanWithMissingSource || fresh is not [var row] ||
            !SameOffer(requested, row) || row.WinGetClientVersion != client || row.WinGetClientIssue.Length != 0 ||
            requested.WinGetBinding is { } previous && previous != row.WinGetBinding ||
            requested.WinGetVerification is { } proof && proof != row.WinGetVerification ||
            requested.UnboundIdentitySha256 is { } identity && identity != row.UnboundIdentitySha256 ||
            requested.UnboundManifestSha256 is { } digest && digest != row.UnboundManifestSha256)
            return null;
        row.IsSelected = false;
        if (requested.HasCopyChoices && (!row.CanInstall || row.IsCopyAutoSelected))
        {
            // A partial inventory must not erase known copy IDs, even on an
            // unsuccessful retry followed by another click on the same row.
            if (requested.CopyChoices.Count != row.CopyChoices.Count ||
                requested.CopyChoices.Any(old => old.LocalId.Length != 0 && !row.CopyChoices.Any(copy =>
                    old.LocalId == copy.LocalId && old.Scope == copy.Scope && old.Architecture == copy.Architecture &&
                    old.Name == copy.Name && old.InstalledVersion == copy.InstalledVersion))) return null;
        }
        if (row.CanInstall)
        {
            // Ambiguity resolving to a single installation still needs a fresh
            // full scan if we cannot match it to one of the original copies.
            if (row.HasCopyChoices && (!row.IsCopyAutoSelected || !requested.HasCopyChoices) ||
                row.WinGetBinding is not { } binding ||
                requested.HasCopyChoices && !requested.CopyChoices.Any(x => x.LocalId == binding.LocalId &&
                    x.Scope == binding.Scope && x.Architecture == binding.Architecture &&
                    x.Name == row.Name && x.InstalledVersion == row.InstalledVersion)) return null;
            var plan = ElevatedUpdateRunner.ToPlanItem(row);
            if (!row.IsCopyAutoSelected && !await HasSingleInventoryRowAsync(plan, Read, token).ConfigureAwait(false) ||
                !await WinGetAlternativePins.AllowsAsync(row.Id, row.Source, row.AvailableVersion, binding.LocalId, Read, token)
                    .ConfigureAwait(false) ||
                await _manifestSafety.GuardFor(Read).ValidateAsync(plan, token, BuildOperationArguments(plan, silent))
                    .ConfigureAwait(false) is not null) return null;
        }
        var finalClient = await scan.IdentifyClientAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return requested.CanRecheckWinGet && requested.WinGetClientVersion == client && finalClient == client ? row : null;
    }
}
