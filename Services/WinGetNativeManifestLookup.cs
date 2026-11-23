using System.ComponentModel;

namespace UpdateCenter.Services;

internal delegate string? WinGetCachedManifest(string id, string version, out bool mayPopulate, out bool rejected, out bool absentVersion);
internal sealed record WinGetNativeManifest(string? Projection, bool AbsentVersion = false);

internal sealed class WinGetNativeManifestLookup(WinGetCachedManifest read, WinGetCommand execute)
{
    // The signed source package and its authenticated manifest bytes are checked on every read.
    // 'show' can populate WinGet's own cache. Its console output is never consumed as a manifest.
    private readonly SemaphoreSlim _populate = new(1);
    private readonly Dictionary<(string, string), DateTimeOffset> _retryAfter = [];

    internal async Task<WinGetNativeManifest?> ReadAsync(string id, string version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var merged = read(id, version, out var mayPopulate, out var rejected, out var absentVersion);
        if (rejected || absentVersion || merged is not null || !mayPopulate) return Project();
        await _populate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // A different reader may have populated this exact version while we waited.
            merged = read(id, version, out mayPopulate, out rejected, out absentVersion);
            if (rejected || absentVersion || merged is not null || !mayPopulate) return Project();
            var key = (id, version);
            if (_retryAfter.TryGetValue(key, out var until) && DateTimeOffset.UtcNow < until) return null;
            try
            {
                await execute(["show", "--id", id, "--exact", "--source", "winget", "--version", version,
                    "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or Win32Exception)
            {
                token.ThrowIfCancellationRequested();
            }
            token.ThrowIfCancellationRequested();
            merged = read(id, version, out _, out rejected, out absentVersion);
            if (merged is null)
            {
                if (_retryAfter.Count >= 128) _retryAfter.Remove(_retryAfter.Keys.First());
                _retryAfter[key] = DateTimeOffset.UtcNow.AddSeconds(30);
            }
            else _retryAfter.Remove(key);
            return Project();
        }
        finally { _populate.Release(); }

        WinGetNativeManifest? Project()
        {
            if (rejected) return new(null);
            if (absentVersion) return new(null, AbsentVersion: true);
            return merged is null ? null : new(WinGetMergedManifest.ForInspection(merged, id, version));
        }
    }
}
