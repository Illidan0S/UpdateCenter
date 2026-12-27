using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<ScanOffer, UpdateItem> _hiddenVersions = [];
    private HashSet<ScanOffer> _deferred = [];

    partial void ResetDeferredResults()
    {
        _hiddenVersions.Clear();
        _deferred = JsonStorage.DeferredVersions(DateTime.UtcNow).Select(x => x.Offer).ToHashSet();
    }

    private partial bool IsDeferredVersion(UpdateItem item)
    {
        if (_deferred.Count == 0 || !item.IsDeferrable) return false;
        var offer = ScanOffer.From(item);
        if (!_deferred.Contains(offer)) return false;
        _hiddenVersions[offer] = item;
        return true;
    }

    internal bool DeferVersion(UpdateItem item, ScanOffer original)
    {
        if (IsBusy || !Updates.Contains(item) || !item.IsDeferrable || ScanOffer.From(item) != original) return false;
        _deferred = JsonStorage.EditDeferred(original, true, DateTime.UtcNow).Select(x => x.Offer).ToHashSet();
        _hiddenVersions[original] = item;
        item.IsSelected = false;
        RemoveUpdates(x => ReferenceEquals(x, item));
        RefreshUpdatesView();
        return true;
    }

    internal bool RestoreVersion(ScanOffer offer)
    {
        if (IsBusy) return false;
        _deferred = JsonStorage.EditDeferred(offer, false, DateTime.UtcNow).Select(x => x.Offer).ToHashSet();
        // A persisted record alone can never become an installable row.
        if (!_hiddenVersions.Remove(offer, out var item) || ScanOffer.From(item) != offer ||
            !item.IsDeferrable || Updates.Any(x => x.Kind == item.Kind && string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
            return false;
        item.IsSelected = false;
        AddUpdates([item]);
        return Updates.Contains(item);
    }

    partial void OnScanResultsReady(bool fullScan, bool complete)
    {
        if (!fullScan || !complete) return;
        try
        {
            JsonStorage.RecordCompleteScan(Updates.Select(ScanOffer.From).Concat(_hiddenVersions.Keys),
                Settings.LastCompleteScanUtc ?? DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or System.Text.Json.JsonException or InvalidDataException)
        {
            LogService.Write("Confronto fra scansioni non disponibile.", ex);
        }
    }

    public void ClearConcludedHistory()
    {
        var remaining = JsonStorage.KeepPendingHistory();
        _sessionOnlyHistory.RemoveAll(x => x.PendingVerificationPlan == null);
        ReplaceHistory(remaining);
    }
}
