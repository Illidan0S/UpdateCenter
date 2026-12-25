using UpdateCenter.Models;

namespace UpdateCenter.Services;

// USB radio only. A Bluetooth peripheral, composite child or PCI Wi-Fi function
// cannot authorize this EXE. The complete signer, SHA-256 and active INF hash
// are independent requirements of the signed catalog and the EXE verifier.
internal static class IntelBluetoothProfile
{
    internal const string Page = "https://www.intel.com/content/www/us/en/download/18649/intel-wireless-bluetooth-drivers-for-windows-10-and-windows-11.html";
    internal const string Download = "https://downloadmirror.intel.com/932829/BT-24.90.0-64UWD-Win10-Win11.exe";
    internal const string Sha512 = "636A552CD02DABFF565FABF613E1612C219D9222A277C8047E4106224481605916C05C48AE0DFABA81674955592D0E3E2C556BECBB56AB257A13EA5AACEB454F";
    internal const string Digest = "020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8";
    private const string Publisher = "CN=Intel Corporation, O=Intel Corporation, S=California, C=US, OID.2.5.4.15=Private Organization, OID.1.3.6.1.4.1.311.60.2.1.2=California, OID.1.3.6.1.4.1.311.60.2.1.3=US, SERIALNUMBER=1636032";
    private const string Inf32 = "B9E7846DF5E916D82777D3CD4441004162EAA3F91A1B29208FF57EB9017CFFF4";
    private const string Inf33 = "D4B9CFA92AB3967EC7985F0FFD329CA338F9DFD78CC2416ECFF764342027462A";
    private const string Prefix = @"USB\VID_8087&";

    internal static bool Reserved(string url, string page) =>
        OfficialDriverPolicy.Same(page, Page) ||
        Uri.TryCreate(url,UriKind.Absolute,out var uri) &&
            Uri.UnescapeDataString(uri.AbsolutePath).EndsWith("/BT-24.90.0-64UWD-Win10-Win11.exe",
                StringComparison.OrdinalIgnoreCase);

    // Signed catalog IDs must include the revision named by the actual INF.
    // The USB instance path often omits it, so hardware evidence is mandatory.
    private static string? ExpectedInf(string hardware) => hardware.ToUpperInvariant() switch
    {
        @"USB\VID_8087&PID_0032&REV_0000" or @"USB\VID_8087&PID_0032&REV_0001" => Inf32,
        @"USB\VID_8087&PID_0033&REV_0000" or @"USB\VID_8087&PID_0033&REV_0001" => Inf33,
        _ => null
    };

    internal static bool Matches(string name, string hardware, string url, string version, string page,
        string signer, string sha256, string? inf) =>
        name == "Intel(R) Wireless Bluetooth(R)" && version == "24.90.0.3" && url == Download && page == Page &&
        OfficialDriverPolicy.Same(signer,Publisher) && OfficialDriverPolicy.Same(sha256,Digest) &&
        OfficialDriverPolicy.Same(ExpectedInf(hardware),inf);

    internal static bool MatchesInstance(string id, string instance) =>
        ExpectedInf(id) != null && (OfficialDriverIdentity.MatchesInstance(id,instance) ||
            instance.StartsWith(id[..21]+@"\",StringComparison.OrdinalIgnoreCase) &&
            OfficialDriverIdentity.MatchesInstance(id[..21],instance));

    internal static bool IntelUsb(string? id) => id?.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase) == true;

    // The same reviewed EXE contains ibtpci.inf as well as several USB radio
    // packages. An unbound device is sufficient to veto a possible second target.
    internal static bool PossibleTarget(string? id) => IntelUsb(id) ||
        id is { Length: >= 21 } && id[..21].ToUpperInvariant() is
            @"PCI\VEN_8086&DEV_4D76" or @"PCI\VEN_8086&DEV_6E74" or @"PCI\VEN_8086&DEV_A876" or
            @"PCI\VEN_8086&DEV_E376" or @"PCI\VEN_8086&DEV_E476";

    internal static List<DriverInventoryItem> Targets(IReadOnlyList<DriverInventoryItem> inventory, string id)
    {
        if (ExpectedInf(id) == null) return [];
        var candidates = OfficialDriverIdentity.Targets(inventory,id,bluetooth:true);
        if (candidates is not [var target] ||
            inventory.Any(d => !ReferenceEquals(d,target) &&
                d.HardwareIds.Concat(d.CompatibleIds).Append(d.DeviceId).Any(PossibleTarget)) ||
            target.HardwareIds.Concat(target.CompatibleIds).Append(target.DeviceId)
                .Any(x => x?.Contains("&MI_",StringComparison.OrdinalIgnoreCase) == true)) return [];
        return candidates;
    }
}
