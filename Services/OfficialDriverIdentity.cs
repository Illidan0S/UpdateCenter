using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Shared by the ZIP and EXE paths. The plan carries the active INF digest
// plus a digest of the complete entry without changing the local plan schema.
internal static class OfficialDriverIdentity
{
    internal static string OfferId(OfficialDriverCatalogEntry entry) =>
        OfficialExeProfile.IsExe(entry.PackageType) || entry.PackageType == IntelConnectivity.Ethernet
        ? (entry.PackageType == IntelConnectivity.Ethernet ? IntelEthernetProfile.Prefix : OfficialExeProfile.Prefix) +
            entry.ActiveInfSha256!.ToUpperInvariant() + "." +
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)))
        : entry.Id;

    internal static bool MatchesInstance(string hw,string instance)
    {
        if (!OfficialDriverPolicy.Supported(hw) || string.IsNullOrWhiteSpace(instance) || instance.Length > 4096) return false;
        string revision = hw.Contains("&REV_",StringComparison.OrdinalIgnoreCase) ? "" :
            hw.StartsWith("PCI",StringComparison.OrdinalIgnoreCase) ? "(?:&REV_[A-F0-9]{2})?" : "(?:&REV_[A-F0-9]{4})?";
        return Regex.IsMatch(instance, @"\A"+Regex.Escape(hw)+revision+@"\\[^\\\p{C}]+\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // Reject a second instance of the same controller family, even when
    // unbound or fitted to a different board. Identity still requires an exact ID.
    internal static List<DriverInventoryItem> Targets(IReadOnlyList<DriverInventoryItem> inventory,string id, bool bluetooth=false)
    {
        if (!OfficialDriverPolicy.Supported(id)) return [];
        var family = id[..21]; // PCI\VEN_vvvv&DEV_dddd or USB\VID_vvvv&PID_dddd
        bool Related(string? hw) => hw != null && hw.StartsWith(family,StringComparison.OrdinalIgnoreCase);
        var candidates=inventory.Where(x=>x.HardwareIds.Concat(x.CompatibleIds).Append(x.DeviceId).Any(Related)).Take(2).ToList();
        if (candidates is not [var target] ||
            !(bluetooth ? IntelBluetoothProfile.MatchesInstance(id,target.DeviceId) : MatchesInstance(id,target.DeviceId)) ||
            !OfficialDriverPolicy.HardwareMatches(target,id)) return [];
        string? revision = null, subsystem = null, intf = null;
        static bool Consistent(string value, int width, ref string? previous)
        {
            if (value.Length != width || !value.All(char.IsAsciiHexDigit)) return false;
            previous ??= value;
            return OfficialDriverPolicy.Same(previous,value);
        }
        foreach (var hw in target.HardwareIds.Concat(target.CompatibleIds).Append(target.DeviceId[..target.DeviceId.LastIndexOf('\\')]))
        {
            if (string.IsNullOrWhiteSpace(hw)) continue;
            bool pci=hw.StartsWith(@"PCI\VEN_",StringComparison.OrdinalIgnoreCase);
            bool usb=hw.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase);
            if (!pci && !usb) continue;
            var parts=hw.Split('&');
            if (!family.StartsWith(parts[0]+"&",StringComparison.OrdinalIgnoreCase)) return [];
            if (parts.Length<2) continue;
            if (pci && parts.Length==2 && Regex.IsMatch(parts[1],@"\ACC_(?:[A-F0-9]{4}|[A-F0-9]{6})\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
            if (!Related(hw) || hw.Length>21 && hw[21]!='&') return [];
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var part in parts.Skip(2))
            {
                var field=part.Split('_',2);
                if (field.Length!=2 || !seen.Add(field[0])) return [];
                var value=field[1];
                switch(field[0].ToUpperInvariant())
                {
                    case "SUBSYS": if (!pci || !Consistent(value,8,ref subsystem)) return []; break;
                    case "REV": if (!Consistent(value,pci ? 2 : 4,ref revision)) return []; break;
                    case "MI": if (!usb || !Consistent(value,2,ref intf)) return []; break;
                    case "CC": if (!pci || value.Length is not (4 or 6) || !value.All(char.IsAsciiHexDigit)) return []; break;
                    default: return [];
                }
            }
        }
        return candidates;
    }
}
