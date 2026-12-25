using System.Globalization;
using System.Text.RegularExpressions;
using static UpdateCenter.Services.DriverInfPackage;

namespace UpdateCenter.Services;

// Recognize one unambiguous AMD64 Net model, CAT and SYS. This is not a
// general-purpose INF parser. Every supported directive has an explicit scope.
internal static class DriverInfProfile
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    internal static void Validate(string text, string expectedId, string target, int build, string catalog, string binary)
    {
        var sections = Parse(text);
        Dictionary<string, string> Take(string name)
        {
            if (!sections.Remove(name, out var fields)) throw Invalid();
            return fields;
        }
        var version = Take("Version");
        var catalogKeys = version.Keys.Where(key => key.Equals("CatalogFile", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("CatalogFile.NTamd64", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (catalogKeys is not [var cat] || !IgnoreCase.Equals(version[cat], catalog) ||
            !EqualsField(version, "Signature", "\"$Windows NT$\"") || !EqualsField(version, "Class", "Net") ||
            !EqualsField(version, "ClassGUID", "{4d36e972-e325-11ce-bfc1-08002be10318}") ||
            !version.TryGetValue("DriverVer", out var driverVer) || !version.ContainsKey("Provider") ||
            !Only(version, "Signature", "Class", "ClassGUID", "DriverVer", "Provider", "PnpLockdown", cat) ||
            version.ContainsKey("PnpLockdown") && !EqualsField(version, "PnpLockdown", "1")) throw Invalid();

        var parts = SplitPair(driverVer);
        if (!DateOnly.TryParseExact(parts.First, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            parts.Second != target || target.Split('.') is not { Length: 4 } numbers ||
            !numbers.All(s => ushort.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
                n < ushort.MaxValue) || numbers.All(s => s.All(c => c == '0'))) throw Invalid();

        var (models, decoration) = SplitPair(SingleValue(Take("Manufacturer")));
        var platform = Regex.Match(decoration, @"\ANTamd64(?:\.10\.0(?:\.\.\.([1-9][0-9]{4,5}))?)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!Simple(models) || !platform.Success || platform.Groups[1].Success &&
            (!int.TryParse(platform.Groups[1].Value, CultureInfo.InvariantCulture, out var minimum) ||
                minimum < 14393 || minimum > build)) throw Invalid();
        var (install, id) = SplitPair(SingleValue(Take(models + "." + decoration)));
        if (!Simple(install) || !IgnoreCase.Equals(id, expectedId)) throw Invalid();

        // No redirects to additional packages, implicit driver versions, auxiliary
        // executables, registry scripts or alternate device/service destinations.
        var section = sections.ContainsKey(install + ".NTamd64") ? install + ".NTamd64" : install + ".NT";
        var files = Take(section);
        if (!Only(files, "CopyFiles", "Characteristics", "BusType") || !EqualsField(files, "CopyFiles", "@" + binary))
            throw Invalid();
        var services = Take(section + ".Services");
        if (!services.TryGetValue("AddService", out var add) || services.Count != 1 ||
            add.Split(',', StringSplitOptions.TrimEntries) is not [var name, var flags, var service] ||
            !Simple(name) || !Simple(service) || flags is not ("2" or "0x00000002")) throw Invalid();
        var settings = Take(service);
        if (!Only(settings, "DisplayName", "ServiceType", "StartType", "ErrorControl", "ServiceBinary") ||
            !EqualsField(settings, "ServiceType", "1") || !EqualsField(settings, "StartType", "3") ||
            !EqualsField(settings, "ErrorControl", "1") || !EqualsField(settings, "ServiceBinary", @"%13%\" + binary))
            throw Invalid();
        var destinations = Take("DestinationDirs");
        var source = Take("SourceDisksFiles");
        var disks = Take("SourceDisksNames");
        if (destinations.Count != 1 || !EqualsField(destinations, "DefaultDestDir", "13") ||
            source.Count != 1 || !EqualsField(source, binary, "1") ||
            disks.Count != 1 || !disks.ContainsKey("1") || disks["1"].Contains(',')) throw Invalid();
        if (sections.Remove("Strings", out var strings) && strings.Any(pair =>
                !Simple(pair.Key) || pair.Value.Contains('%'))) throw Invalid();
        if (sections.Count != 0) throw Invalid();
    }

    private static Dictionary<string, Dictionary<string, string>> Parse(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(IgnoreCase);
        Dictionary<string, string>? fields = null;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length > 2048 || line.Any(c => c != '\t' && (c < ' ' || c > '~'))) throw Invalid();
            var value = line.Split(';', 2)[0].Trim();
            if (value.Length == 0) continue;
            if (value.EndsWith('\\') || value.Count(c => c == '"') % 2 != 0 ||
                value.Contains("firmware", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("BIOS", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("UEFI", StringComparison.OrdinalIgnoreCase)) throw Invalid();
            if (value.StartsWith('['))
            {
                if (!value.EndsWith(']') || sections.Count >= 12 ||
                    !sections.TryAdd(value[1..^1], fields = new(IgnoreCase))) throw Invalid();
                continue;
            }
            var parts = value.Split('=', StringSplitOptions.TrimEntries);
            if (fields is null || parts is not [var key, var data] || key.Length == 0 || data.Length == 0 ||
                !fields.TryAdd(key, data)) throw Invalid();
        }
        return sections;
    }

    private static bool Simple(string value) => Regex.IsMatch(value, @"\A[A-Za-z_][A-Za-z0-9_-]{0,126}\z");
    private static bool Only(Dictionary<string, string> fields, params string[] keys) =>
        fields.Keys.All(key => keys.Contains(key, IgnoreCase));
    private static bool EqualsField(Dictionary<string, string> fields, string name, string value) =>
        IgnoreCase.Equals(fields.GetValueOrDefault(name), value);
    private static string SingleValue(Dictionary<string, string> fields) =>
        fields.Count == 1 ? fields.Values.First() : throw Invalid();
    private static (string First, string Second) SplitPair(string value) =>
        value.Split(',', StringSplitOptions.TrimEntries) is [var first, var second] ? (first, second) : throw Invalid();
}
