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
            item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion,
            item.UnboundIdentitySha256, item.UnboundManifestSha256);

    internal static bool IsHashRefusal(IReadOnlyList<WinGetApplicabilitySuppression> entries, UpdateItem item) =>
        Contains(entries, item.Source, item.Id, item.InstalledVersion, item.AvailableVersion,
            item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion,
            item.UnboundIdentitySha256, item.UnboundManifestSha256, hashOnly: true);

    internal static bool HasRecordedHashRefusal(PlanItem item) =>
        Contains(ReadForScan(), item.Source, item.Id, item.InstalledVersion, item.AvailableVersion,
            item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion,
            item.UnboundIdentitySha256, item.UnboundManifestSha256, hashOnly: true);

    internal static bool IsChoiceSuppressed(IReadOnlyList<WinGetApplicabilitySuppression> entries,
        UpdateItem item, WinGetCopyChoice choice) =>
        Contains(entries, item.Source, item.Id, choice.InstalledVersion, choice.AvailableVersion,
            choice.ObservedBinding, null, item.WinGetClientVersion) ||
        choice.ObservedBinding is { CopySelection: not null } binding &&
        Contains(entries, item.Source, item.Id, choice.InstalledVersion, choice.AvailableVersion,
            WinGetScopeGuard.AutomaticCopyBinding(binding), null, item.WinGetClientVersion);

    public static bool RecordNotApplicable(PlanItem item) =>
        Record(item, Fingerprint(item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion));

    internal static bool RecordHashMismatch(PlanItem item) =>
        item.PackageOperation == PackageOperations.Upgrade && WinGetScopeGuard.IsOfficialSource(item.Source) &&
        Record(item, HashEvidence(item.WinGetBinding, item.WinGetVerification, item.WinGetClientVersion,
            item.UnboundIdentitySha256, item.UnboundManifestSha256));

    private static bool Record(PlanItem item, string? evidence)
    {
        if (AppPaths.UpdateStartupPending) return false;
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
        string installed, string target, WinGetScopeBinding? binding, WinGetVerificationBinding? verification, string client,
        string? identity = null, string? manifest = null, bool hashOnly = false)
    {
        if (entries.Count == 0) return false;
        var evidence = hashOnly ? null : Fingerprint(binding, verification, client);
        var hash = HashEvidence(binding, verification, client, identity, manifest);
        return entries.Any(entry => SameTarget(entry, source, id, installed, target) &&
            (evidence is not null && entry.EvidenceSha256 == evidence || hash is not null && entry.EvidenceSha256 == hash));
    }

    // Separate the two causes without changing the persistent JSON contract. A name and
    // version alone cannot identify an installation. The unbound digest includes its SID.
    private static string? HashEvidence(WinGetScopeBinding? binding, WinGetVerificationBinding? verification,
        string client, string? identity, string? manifest)
    {
        static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
        static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
        if (!Present(client)) return null;
        if (binding is not null)
        {
            if (verification is not null || !Present(binding.LocalId) || !Present(binding.AccountSid) ||
                binding.ClientVersion != client || !Digest(binding.ManifestSha256)) return null;
        }
        else if (verification is not null)
        {
            if (!Present(verification.OldLocalId) || !Present(verification.AccountSid) ||
                !Digest(verification.ManifestSha256)) return null;
        }
        else if (!Digest(identity) || !Digest(manifest)) return null;

        var proof = Fingerprint(binding, verification, client) ?? $"{client}/{identity}/{manifest}";
        return WinGetScopeGuard.Digest("InstallerHashMismatch/" + proof);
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
