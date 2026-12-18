using System.Text;
using System.Text.Json;
using UpdateCenter.Contracts;
using UpdateCenter.Core;

namespace UpdateCenter.Agent;

// Owned by the AgentWorker, deliberately absent from the persisted operation registry.
internal sealed class ScanEvidenceStore(TimeProvider? clock = null)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);
    private const int MaxScans = 256;
    private const int MaxBytes = 4 * AgentProtocol.MaximumMessageBytes;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<Guid, Entry> _scans = new();
    private readonly object _gate = new();

    private sealed record Entry(ApprovalIdentity Owner, DateTime CompletedUtc, long Saved,
        Dictionary<string, JsonElement> Proofs, int Size);

    internal void Remember(Guid scanId, ApprovalIdentity owner, ScanResult result,
        IReadOnlyDictionary<string, JsonElement> evidence)
    {
        if (scanId == Guid.Empty || result.Updates.Count > AgentProtocol.MaximumScanItems)
            throw Invalid();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var proofs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var size = 0;
        foreach (var item in result.Updates.Where(SessionEvidence.IsPackage))
        {
            if (!seen.Add($"{item.Kind}\n{item.Id}")) throw Invalid();
            if (!item.CanInstall) continue;
            var key = SessionEvidence.Key(item);
            if (!evidence.TryGetValue(key, out var proof) || proof.ValueKind != JsonValueKind.Object) throw Invalid();
            size = checked(size + 68 + Encoding.UTF8.GetByteCount(proof.GetRawText()));
            if (size > AgentProtocol.MaximumMessageBytes) throw Invalid();
            proofs.Add(key, proof.Clone());
        }
        if (proofs.Count != evidence.Count) throw Invalid();
        if (proofs.Count == 0) return;

        lock (_gate)
        {
            Prune();
            var now = _clock.GetUtcNow().UtcDateTime;
            if (_scans.ContainsKey(scanId) || result.CompletedUtc > now || now - result.CompletedUtc > Lifetime)
                throw Invalid();
            while (_scans.Count >= MaxScans || _scans.Values.Sum(x => x.Size) + size > MaxBytes)
                _scans.Remove(_scans.MinBy(x => x.Value.Saved).Key);
            _scans.Add(scanId, new(owner, result.CompletedUtc, _clock.GetTimestamp(), proofs, size));
        }
    }

    internal IReadOnlyDictionary<string, JsonElement> Take(Guid scanId, ApprovalIdentity owner,
        IReadOnlyList<RemoteUpdateItem> updates)
    {
        var selected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var keys = updates.Where(SessionEvidence.IsPackage).Select(SessionEvidence.Key).ToArray();
        if (keys.Length == 0) return selected;
        lock (_gate)
        {
            Prune();
            if (!_scans.TryGetValue(scanId, out var scan) || scan.Owner != owner) throw Invalid();
            foreach (var key in keys)
                if (!scan.Proofs.TryGetValue(key, out var proof) || !selected.TryAdd(key, proof))
                    throw Invalid();

            // Validate the entire selection before spending anything. Never reissue after a failed handoff.
            foreach (var key in keys) scan.Proofs.Remove(key);
            if (scan.Proofs.Count == 0) _scans.Remove(scanId);
            return selected;
        }
    }

    private void Prune()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var (id, scan) in _scans)
            if (now < scan.CompletedUtc || now - scan.CompletedUtc > Lifetime ||
                _clock.GetElapsedTime(scan.Saved) > Lifetime)
                _scans.Remove(id);
    }

    private static InvalidDataException Invalid() =>
        new("Prove locali non disponibili per questa selezione e sessione. Ripeti la scansione sul PC gestito.");
}
