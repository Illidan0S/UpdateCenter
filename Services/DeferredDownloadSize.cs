using System.Runtime.CompilerServices;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Never persist the payload URL or accept a lookup from an unverified row.
// Only a single eligible payload, resolved by the manifest service, may register.
internal static class DeferredDownloadSize
{
    private sealed record Estimate(string Version, WinGetScopeBinding? Binding,
        Func<CancellationToken, Task<long>> Read);
    private static readonly ConditionalWeakTable<UpdateItem, Estimate> Pending = new();

    internal static void Register(UpdateItem item, Func<CancellationToken, Task<long>> read) =>
        Pending.AddOrUpdate(item, new(item.AvailableVersion, item.WinGetBinding, read));

    internal static async Task FillAsync(IReadOnlyList<UpdateItem> rows, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var requests = new SemaphoreSlim(4);
        var tasks = rows.Distinct().Select(async item =>
        {
            if (!item.CanInstall || item.DownloadSizeBytes > 0 || !Pending.TryGetValue(item, out var query)) return;
            try
            {
                await requests.WaitAsync(limit.Token);
                long bytes;
                try
                {
                    if (!item.CanInstall || item.DownloadSizeBytes > 0 || item.AvailableVersion != query.Version ||
                        item.WinGetBinding != query.Binding || !Pending.TryGetValue(item, out var live) || !ReferenceEquals(live, query)) return;
                    bytes = await query.Read(limit.Token).WaitAsync(limit.Token);
                }
                finally { requests.Release(); }
                if (bytes <= 0 || !item.CanInstall || item.DownloadSizeBytes > 0 ||
                    item.AvailableVersion != query.Version || item.WinGetBinding != query.Binding ||
                    !Pending.TryGetValue(item, out var current) || !ReferenceEquals(current, query)) return;
                item.DownloadSizeBytes = bytes;
                item.Size = WinGetManifestSafetyService.FormatBytes(bytes);
                Pending.Remove(item);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or TimeoutException)
            {
                // Optional estimate only. Preflight explicitly reports unknown sizes.
            }
        }).ToArray();
        await Task.WhenAll(tasks);
        token.ThrowIfCancellationRequested();
    }
}
