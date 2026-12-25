using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class OfficialDriverPolicy
{
    internal static bool Supported(string id) => DriverInfPackage.IsSupportedId(id);

    internal static bool VersionValid(string value) =>
        value is { Length: > 0 and <= 23 } && value.Split('.') is [_, _, _, _] parts &&
        parts.All(x => x.Length is > 0 and <= 5 && x.All(char.IsAsciiDigit) && ushort.TryParse(x, out _));

    internal static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static bool HardwareMatches(DriverInventoryItem device, string id) =>
        device.HardwareIds.Any(h => Same(id, h));

    // PnPUtil may consider every device reporting an ID, including compatible IDs.
    // Those can veto uniqueness but cannot qualify a device for an offer.
    internal static List<DriverInventoryItem> PotentialMatches(IReadOnlyList<DriverInventoryItem> inventory, string id) =>
        inventory.Where(x => HardwareMatches(x, id) || x.CompatibleIds.Any(h => Same(id, h))).Take(2).ToList();

    internal static bool MatchesClass(DriverInventoryItem device, string packageType) =>
        Same(device.DeviceClass, packageType == IntelConnectivity.Bluetooth ? "Bluetooth" : "Net");

    internal static bool Eligible(DriverInventoryItem device, string hardwareId, string target, string packageType = "zip-inf") =>
        !device.IsUnbound && !device.MissingDriverName && device.Quantity == 1 && device.DeviceErrorCode == 0 && MatchesClass(device, packageType) && Supported(hardwareId) &&
        HardwareMatches(device, hardwareId) && !string.IsNullOrWhiteSpace(device.DeviceId) &&
        device.IsSigned && ActiveInfName(device.InfName) && VersionValid(device.InstalledVersion) &&
        VersionValid(target) && DriverVersionComparer.Compare(target, device.InstalledVersion) > 0;

    internal static bool ActiveInfName(string? name) => name is { Length: > 4 and <= 255 } &&
        Regex.IsMatch(name, @"\A[a-z0-9_][a-z0-9_.-]*\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Preserve Microsoft's own decisions. An unresolved offer vetoes the
    // corresponding class. An unclassified offer can affect either class.
    internal static void ResolveSources(IReadOnlyList<UpdateItem> candidates, IReadOnlyList<UpdateItem> microsoft,
        IReadOnlyList<DriverInventoryItem> inventory, bool complete)
    {
        var local = candidates.Where(x => x.IsVendorDriver).ToArray();
        if (local.Length == 0) return;
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownNet = !complete;
        var unknownBluetooth = !complete;
        foreach (var update in microsoft.Where(x => x.Kind == UpdateKind.Driver && !x.IsVendorDriver))
        {
            var cls = update.WindowsDriverClass;
            var possibleNetwork = string.IsNullOrWhiteSpace(cls) || Same(cls, "Net") ||
                Same(cls, "Network adapters") || Same(cls, "Schede di rete");
            var id = update.WindowsDriverHardwareId;
            var matches = string.IsNullOrWhiteSpace(id) ? [] : PotentialMatches(inventory, id);
            if (matches is [var matched] && matched.Quantity == 1 && !string.IsNullOrWhiteSpace(matched.DeviceId))
            {
                conflicts.Add(matched.DeviceId);
                continue;
            }
            unknownNet |= possibleNetwork || matches.Any(x => Same(x.DeviceClass, "Net"));
            unknownBluetooth |= string.IsNullOrWhiteSpace(cls) || Same(cls, "Bluetooth") || Same(cls, "BTH") ||
                Same(cls, "USB") || Same(cls, "USBDevice") ||
                IntelBluetoothProfile.PossibleTarget(id) || matches.Any(x => Same(x.DeviceClass, "Bluetooth"));
        }

        foreach (var group in local.GroupBy(x => x.DriverDeviceId, StringComparer.OrdinalIgnoreCase))
        {
            var offers = group.ToList();
            var overlap = conflicts.Contains(group.Key);
            var unknown = offers.Any(x => x.DriverPackageType == IntelConnectivity.Bluetooth ? unknownBluetooth : unknownNet);
            if (!unknown && !overlap && offers is [var offer] && !string.IsNullOrWhiteSpace(group.Key))
            {
                var devices = inventory.Where(x => Same(x.DeviceId, group.Key)).Take(2).ToArray();
                if (devices is [var device] && device.Quantity == 1)
                {
                    if (offer.CanInstall && !device.HasUpdate)
                    {
                        device.HasUpdate = true;
                        device.AvailableVersion = offer.AvailableVersion;
                        device.AvailableSource = offer.Source;
                        device.SourceConfidence = offer.SourceConfidence;
                        device.CompatibilityDetail = offer.CompatibilityDetail;
                    }
                    continue;
                }
            }
            foreach (var item in offers)
            {
                item.CanInstall = false;
                item.IsSelected = false;
                item.Status = LocalizationService.Text("Solo verifica", "Review only");
                item.ResultDetails = overlap
                    ? LocalizationService.Text("Windows Update propone già un driver per questo dispositivo.",
                        "Windows Update already offers a driver for this device.")
                    : LocalizationService.Text("Non è possibile confermare un solo aggiornamento per questo dispositivo. Verifica la fonte ufficiale.",
                        "A unique update for this device could not be confirmed. Check the official source.");
            }
        }
    }
}
