using System.Reflection;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Short-lived local pilot. The signed bytes and trust anchor must both be in the
// binary. No input from argv, the settings file, user-writable cache or network.
internal static class IntelTrialCatalog
{
    private static readonly Assembly Assembly = typeof(IntelTrialCatalog).Assembly;
    private static readonly string? Pin = Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(x => x.Key is "IntelTrialP256" or "RealtekTrialP256")?.Value;

    private static string Resource => RealtekBuild ? "UpdateCenter.RealtekTrial" : "UpdateCenter.IntelTrial";
    internal static bool Embedded => Pin != null || Assembly.GetManifestResourceInfo(Resource) != null;
    internal static bool RealtekBuild => Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(x => x.Key == "RealtekTrialP256");

    internal static bool Configured => Embedded || DriverCatalogFeed.Production != null;

    internal static OfficialDriverCatalog Read()
    {
        if (Pin == null || DriverCatalogFeed.Production != null) throw Invalid();
        using var stream = Assembly.GetManifestResourceStream(Resource) ?? throw Invalid();
        if (stream.Length is <= 0 or > SignedDriverCatalog.MaxBytes) throw Invalid();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Verify(bytes, Pin, DateTimeOffset.UtcNow);
    }

    internal static OfficialDriverCatalog Verify(byte[] bytes, string pin, DateTimeOffset now)
    {
        var signed = SignedDriverCatalog.Verify(bytes, pin, now);
        if (RealtekBuild)
        {
            if (signed.ExpiresUtc - signed.IssuedUtc > TimeSpan.FromDays(1) ||
                !RealtekEthernetProfile.Trial(signed.Catalog)) throw Invalid();
            return signed.Catalog;
        }
        var entries = signed.Catalog.Entries;
        if (signed.ExpiresUtc - signed.IssuedUtc > TimeSpan.FromDays(1) ||
            signed.Catalog.CatalogVersion != "intel-trial-v1" || entries.Count is < 1 or > 2 ||
            entries.Select(e => e.PackageType).Distinct().Count() != entries.Count ||
            entries.Any(e => e.PackageType is not (IntelWifiProfile.Kind or IntelConnectivity.Ethernet) ||
                !OfficialDriverCatalogService.ValidFeedEntry(e))) throw Invalid();
        return signed.Catalog;
    }

    private static InvalidDataException Invalid() => new(LocalizationService.Text(
        "Catalogo driver locale non verificabile. Usa Windows Update o il supporto del produttore.",
        "The local driver catalog could not be verified. Use Windows Update or manufacturer support."));
}
