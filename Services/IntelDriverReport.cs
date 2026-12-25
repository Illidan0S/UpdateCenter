using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// Store evidence, actual association, local health and reboot are independent facts.
// A successful native return alone never establishes any of the latter three.
internal static class IntelDriverReport
{
    internal static bool Pilot(PlanItem item) => item.DriverPackageType is IntelWifiProfile.Kind or IntelConnectivity.Ethernet or RealtekEthernetProfile.Kind;

    internal static string Provider(PlanItem item) => item.DriverPackageType == RealtekEthernetProfile.Kind
        ? RealtekEthernetProfile.Provider : "Intel";

    internal static bool Published(string? name) => name != null &&
        Regex.IsMatch(name, @"\Aoem[0-9]{1,10}\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static UpdateVerificationResult Evaluate(PlanItem item, string? published, bool reboot,
        IReadOnlyList<DriverInventoryItem> inventory, Func<string,string?> digest, Func<string,bool?> link)
    {
        if (!Pilot(item)) throw new InvalidOperationException();
        var expected = item.DriverPackageType switch
        {
            RealtekEthernetProfile.Kind => RealtekEthernetProfile.InfHash,
            IntelConnectivity.Ethernet => IntelWiredRelease.InfHash,
            _ => IntelWifiProfile.ActiveInfHash
        };
        var matches = OfficialDriverPackageService.MatchingDevices(item, inventory);
        var target = matches is [var match] && match.Quantity == 1 && Same(match.DeviceId, item.DriverDeviceId) &&
            Same(match.DeviceClass, "Net") && HardwareMatches(match, item.CompatibleHardwareIds.Single()) ? match : null;
        return Observe(target, published, item.AvailableVersion, expected, reboot, digest, link, Provider(item));
    }

    // Passed only a uniquely identified instance. For a later, read-only recheck the store
    // receipt is unavailable, so verify the currently published OEM name and exact digest.
    internal static UpdateVerificationResult Observe(DriverInventoryItem? target, string? published,
        string version, string expected, bool reboot, Func<string,string?> digest, Func<string,bool?> link, string provider = "Intel")
    {
        bool? bound = null, connected = null;
        int? pnp = target?.DeviceErrorCode;
        reboot |= pnp == 14;
        if (target != null)
        {
            if (!target.IsSigned || !Same(target.Provider, provider) || !Same(target.InstalledVersion, version) ||
                !Published(target.InfName) || published != null && !Same(published, target.InfName))
                bound = false;
            else
            {
                try { if (digest(target.InfName) is { } actual) bound = Same(actual, expected); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (bound == true && pnp == 0)
            {
                try { connected = link(target.DeviceId); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
        }
        bool verified = !reboot && bound == true && pnp == 0 && connected == true;
        bool failed = !reboot && (bound == false || pnp is not (null or 0));
        string yes = Text("sì", "yes"), no = Text("no", "no"), unknown = Text("da verificare", "unknown");
        string State(bool? value) => value.HasValue ? value.Value ? yes : no : unknown;
        static string Tag(bool? value) => value.HasValue ? value.Value ? "yes" : "no" : "unknown";
        string store = published ?? Text("non rilevato in questa verifica", "not observed in this check");
        return new UpdateVerificationResult
        {
            Verified = verified, IsDefinitive = verified || failed,
            Status = reboot ? UpdateVerificationStatuses.PendingRestart : verified ? UpdateVerificationStatuses.Verified :
                failed ? UpdateVerificationStatuses.Failed : UpdateVerificationStatuses.Unavailable,
            Message = Text($"Driver Store {store} · Associato {State(bound)} · PnP {pnp?.ToString() ?? unknown} · Collegamento locale {State(connected)} · Riavvio richiesto {State(reboot)}.",
                $"Driver Store {store} · Bound {State(bound)} · PnP {pnp?.ToString() ?? unknown} · Local link {State(connected)} · Restart requested {State(reboot)}."),
            Diagnostics = $"store={published ?? "unobserved"} bound={Tag(bound)} pnp={pnp?.ToString() ?? "unknown"} " +
                $"link={Tag(connected)} reboot={Tag(reboot)} providerMatch={Tag(target == null ? null : Same(target.Provider, provider))} " +
                $"versionMatch={Tag(target == null ? null : Same(target.InstalledVersion, version))}"
        };
    }

    internal static string Staging(string? published) => published == null
        ? Text("Presenza nel Driver Store non verificata.", "Driver Store presence not verified.")
        : Text($"Driver Store verificato ({published}). Associazione e funzionamento non confermati.",
            $"Driver Store verified ({published}). Binding and operation unconfirmed.");
}
