using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Store display data only. No package URLs, device identities, commands or approval state.
internal sealed record ScanOffer(string Kind, string Id, string Source, string Name, string Installed, string Available,
    int? Revision = null)
{
    internal static ScanOffer From(UpdateItem item) => new(item.Kind.ToString(), item.Id ?? "",
        item.Source ?? "", item.Name ?? "", item.InstalledVersion ?? "", item.AvailableVersion ?? "",
        item.Kind == UpdateKind.Driver && !string.IsNullOrWhiteSpace(item.WindowsUpdateId) ? item.WindowsUpdateRevision : null);
    internal bool Valid => !string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Name) &&
        Source is not null && Installed is not null && Available is not null && Kind is "Software" or "Runtime" or "Driver";
}

internal sealed record DeferredOffer(ScanOffer Offer, DateTime UntilUtc)
{
    internal bool Active(DateTime now) => Offer is { Valid: true, Kind: "Software" } &&
        UntilUtc.Kind == DateTimeKind.Utc && UntilUtc > now && UntilUtc <= now.AddDays(8);
}

internal sealed record ScanJournal(DateTime CheckedUtc, DateTime? PreviousUtc, ScanOffer[] Offers,
    ScanOffer[] Added, ScanOffer[] Gone)
{
    internal static ScanJournal Compare(ScanJournal? previous, IEnumerable<ScanOffer> offers, DateTime now)
    {
        var current = offers.Where(x => x.Valid).Distinct().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (previous?.Offers is not { } old || previous.CheckedUtc > now)
            return new(now, null, current, [], []);
        static object Key(ScanOffer row) => (row.Kind, row.Id.ToUpperInvariant(), row.Source.ToUpperInvariant(), row.Installed, row.Available, row.Revision);
        var prior = old.Where(x => x is { Valid: true }).ToArray();
        return new(now, previous.CheckedUtc, current, current.ExceptBy(prior.Select(Key), Key).ToArray(),
            prior.ExceptBy(current.Select(Key), Key).ToArray());
    }
}

public static partial class JsonStorage
{
    private static string DeferredPath => Path.Combine(AppPaths.DataDirectory, "deferred-versions.json");
    private static string JournalPath => Path.Combine(AppPaths.DataDirectory, "scan-changes.json");

    internal static DeferredOffer[] DeferredVersions(DateTime now) =>
        (ReadSnapshot<DeferredOffer[]>(DeferredPath, false) ?? []).Where(x => x?.Active(now) == true).ToArray();

    internal static DeferredOffer[] EditDeferred(ScanOffer offer, bool defer, DateTime now)
    {
        if (AppPaths.UpdateStartupPending) throw new IOException("Startup verification in progress.");
        var file = DeferredPath;
        return WithFileLock(file, () =>
        {
            var rows = (ReadPersistent<DeferredOffer[]>(file) ?? [])
                .Where(x => x?.Active(now) == true && x.Offer != offer).ToList();
            if (defer) rows.Add(new(offer, now.AddDays(7)));
            var result = rows.ToArray();
            WriteAtomic(file, result);
            return result;
        });
    }

    internal static ScanJournal? LastChanges() => ReadSnapshot<ScanJournal>(JournalPath, false);
    internal static void RecordCompleteScan(IEnumerable<ScanOffer> offers, DateTime now)
    {
        if (AppPaths.UpdateStartupPending) return;
        var file = JournalPath;
        WithFileLock(file, () =>
        {
            var old = ReadPersistent<ScanJournal>(file);
            if (old is not null && old.CheckedUtc > now && old.CheckedUtc <= DateTime.UtcNow) return false;
            WriteAtomic(file, ScanJournal.Compare(old, offers, now));
            return true;
        });
    }

    internal static List<HistoryEntry> KeepPendingHistory()
    {
        if (AppPaths.UpdateStartupPending) throw new IOException("Startup verification in progress.");
        var file = AppPaths.HistoryFile;
        return WithFileLock(file, () =>
        {
            var all = ReadPersistent<List<HistoryEntry>>(file) ?? [];
            RepairHistory(all);
            var remaining = SortHistory(all.Where(x => x.PendingVerificationPlan != null));
            WriteAtomic(file, remaining);
            return remaining;
        });
    }
}
