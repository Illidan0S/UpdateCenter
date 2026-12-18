using System.Security;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed class WinGetApplicabilitySuppression
{
    public string PackageId { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string AvailableVersion { get; set; } = "";
    public string Source { get; set; } = "";
    public string EvidenceSha256 { get; set; } = "";
    public DateTime RecordedUtc { get; set; }
}

public static class WinGetApplicabilityStore
{
    private static readonly TimeSpan LegacyRetention = TimeSpan.FromDays(180);

    internal static IReadOnlyList<WinGetApplicabilitySuppression> ReadForScan()
    {
        AppPaths.EnsureCreated();
        var snapshot = JsonStorage.ReadSnapshot<List<WinGetApplicabilitySuppression>>(
            AppPaths.WinGetApplicabilityFile, waitForCreation: false);
        return FilterCurrent(snapshot ?? []);
    }

    public static IReadOnlyList<UpdateItem> ExcludeSuppressed(IReadOnlyList<UpdateItem> items)
    {
        var entries = ReadForScan();
        return items.Where(item => !IsSuppressed(entries, item)).ToList();
    }

    internal static bool IsSuppressed(IReadOnlyList<WinGetApplicabilitySuppression> entries, UpdateItem item) =>
        Contains(entries, item.Source, item.Id, item.InstalledVersion, item.AvailableVersion,
            item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion);

    internal static bool IsChoiceSuppressed(IReadOnlyList<WinGetApplicabilitySuppression> entries,
        UpdateItem item, WinGetCopyChoice choice) =>
        Contains(entries, item.Source, item.Id, choice.InstalledVersion, choice.AvailableVersion,
            choice.ObservedBinding, null, item.WinGetClientVersion);

    public static bool RecordNotApplicable(PlanItem item)
    {
        if (AppPaths.UpdateStartupPending) return false;
        // Unbound failures remain in the run history. They cannot establish which local copy was refused.
        var evidence = Fingerprint(item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion);
        if (evidence is null || string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Id) ||
            string.IsNullOrWhiteSpace(item.InstalledVersion) || string.IsNullOrWhiteSpace(item.AvailableVersion)) return false;
        var path = AppPaths.WinGetApplicabilityFile;
        try
        {
            return JsonStorage.WithFileLock(path, () =>
            {
                var entries = FilterCurrent(JsonStorage.ReadPersistent<List<WinGetApplicabilitySuppression>>(path) ?? []);
                entries.RemoveAll(entry => SameTarget(entry, item.Source, item.Id, item.InstalledVersion, item.AvailableVersion)
                    && entry.EvidenceSha256 == evidence);
                entries.Add(new WinGetApplicabilitySuppression
                {
                    Source = item.Source,
                    EvidenceSha256 = evidence,
                    PackageId = item.Id.Trim(),
                    InstalledVersion = item.InstalledVersion.Trim(),
                    AvailableVersion = item.AvailableVersion.Trim(),
                    RecordedUtc = DateTime.UtcNow
                });
                JsonStorage.WriteAtomic(path, entries.OrderByDescending(x => x.RecordedUtc)
                    .Where((entry, index) => index < 512 || !string.IsNullOrEmpty(entry.EvidenceSha256)).ToList());
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            LogService.Write("Impossibile salvare l'esclusione di applicabilità WinGet.", ex);
            return false;
        }
    }

    internal static bool Matches(WinGetApplicabilitySuppression entry, UpdateItem item) => IsSuppressed([entry], item);

    private static bool Contains(IReadOnlyList<WinGetApplicabilitySuppression> entries, string source, string id,
        string installed, string target, WinGetScopeBinding? binding, WinGetVerificationBinding? verification, string client)
    {
        // A pre-upgrade version triple has no copy or manifest evidence. Keep it on disk and
        // let the current compatibility check decide the result for each candidate independently.
        if (entries.Count == 0) return false;
        var evidence = Fingerprint(binding, verification, client);
        return evidence is not null && entries.Any(entry => entry.EvidenceSha256 == evidence &&
            SameTarget(entry, source, id, installed, target));
    }

    private static bool SameTarget(WinGetApplicabilitySuppression entry, string source, string id,
        string installed, string target) =>
        string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entry.PackageId, id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entry.InstalledVersion, installed, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entry.AvailableVersion, target, StringComparison.OrdinalIgnoreCase);

    private static string? Fingerprint(WinGetScopeBinding? binding, WinGetVerificationBinding? verification, string client)
    {
        // Both bindings capture the manifest digest, scope, SID, architecture and local registration.
        // Including the actual dispatch recipe also reopens evaluation if installer evidence changes.
        // The catalog rank may change even while every installation and target detail stays identical.
        if (binding is not null)
            return WinGetScopeGuard.Digest(JsonSerializer.Serialize(binding with { IsAlternative = false }));
        if (verification is not null && !string.IsNullOrWhiteSpace(client))
            return WinGetScopeGuard.Digest(JsonSerializer.Serialize(new { ClientVersion = client, Verification = verification }));
        return null;
    }

    private static List<WinGetApplicabilitySuppression> FilterCurrent(IEnumerable<WinGetApplicabilitySuppression> entries)
    {
        var limit = DateTime.UtcNow - LegacyRetention;
        return entries
            .Where(x => x is not null && (x.RecordedUtc >= limit || !string.IsNullOrEmpty(x.EvidenceSha256)) &&
                        !string.IsNullOrWhiteSpace(x.PackageId) &&
                        !string.IsNullOrWhiteSpace(x.AvailableVersion))
            .ToList();
    }
}
