using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Metadata only. The MSI site is interactive. Realtek publishes installer versions.
// Lenovo's machine-type XML sometimes provides a separate, dated INF detection rule.
internal static class BoardDiscovery
{
    private const string Pcie = "https://www.realtek.com/Download/List?cate_id=584";
    private const string Lenovo = "https://pcsupport.lenovo.com/";
    private const string Wifi = "Networking Wireless LAN", Radio = "Bluetooth and Modem", Audio = "Audio";
    private const string Ethernet = "Realtek PCIe", Oem = "Lenovo System Update";
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);

    private static Match Find(string text, string pattern) =>
        Regex.Match(text, pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Limit);

    internal static async Task<IReadOnlyList<OnlineFinding>> ScanAsync(
        HardwareScanResult scan, OnlineContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!context.X64 || context.Build < 17763) return [];
        var results = new List<OnlineFinding>();
        var pci = new List<(DriverInventoryItem Row, string Model)>();
        var components = new List<(DriverInventoryItem Row, string Category, string Id)>();
        bool msi = IsMsi(scan.ComputerManufacturer) && (scan.BoardManufacturer.Length == 0 || IsMsi(scan.BoardManufacturer));
        string? msiPage = msi ? scan.VendorTools.FirstOrDefault(x =>
            Find(x.Url, @"\Ahttps://www\.msi\.com/Motherboard/[a-z0-9-]{3,80}/support\z").Success)?.Url : null;
        foreach (var row in scan.Drivers)
        {
            if (row.ConflictingIdentity || row.DeviceId.Length == 0) continue;
            var instance = row.DeviceId.ToUpperInvariant();
            var ids = row.HardwareIds.Select(x => x.ToUpperInvariant()).Distinct().ToArray();
            if (Ids.Equals(row.DeviceClass, "Net"))
            {
                var lan = Find(instance, @"\APCI\\VEN_10EC&DEV_(8125|8126|8127|8168)(?:&|\\)");
                if (lan.Success && ids.Any(id => id.StartsWith(instance[..21], StringComparison.Ordinal)) &&
                    !ids.Any(id => id.StartsWith(@"PCI\VEN_", StringComparison.Ordinal) &&
                        !id.StartsWith(instance[..21], StringComparison.Ordinal)))
                    pci.Add((row, "RTL" + lan.Groups[1].Value));
            }

            // Only a hardware ID present in the instance can select an OEM family. USB
            // Bluetooth is never inferred from a wireless LAN function or board name.
            var group = row.DeviceClass.ToUpperInvariant() switch
            {
                "NET" when Find(instance, @"\APCI\\VEN_(14C3|17CB|8086|10EC)&DEV_[0-9A-F]{4}&SUBSYS_").Success &&
                    Find(row.DeviceName, @"Wi[- ]?Fi|Wireless|WLAN|802\.11").Success => Wifi,
                "MEDIA" when instance.StartsWith(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_", StringComparison.Ordinal) => Audio,
                "BLUETOOTH" when Find(instance, @"\AUSB\\VID_(0E8D|0489|13D3|10AB|04CA|35F5|8087|2C7C)&PID_").Success => Radio,
                _ => null
            };
            if (group is null) continue;
            var exact = ids.Where(id => Find(id, group == Radio
                ? @"\AUSB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?\z"
                : @"\A(?:PCI\\VEN_[0-9A-F]{4}|HDAUDIO\\FUNC_01&VEN_10EC)&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}\z").Success).ToArray();
            if (exact is not [var hardware] || !(instance.StartsWith(hardware + @"\", StringComparison.Ordinal) ||
                instance.StartsWith(hardware + "&REV_", StringComparison.Ordinal))) continue;
            if (msi && (group != Audio || hardware.Contains("&SUBSYS_1462", StringComparison.Ordinal)))
                results.Add(new(row.DeviceId, "MSI", OnlineState.Manual, "", msiPage ?? "https://www.msi.com/support/download/",
                    "Supporto OEM manuale. Controlla modello, ID e ramo nel catalogo interattivo MSI.",
                    "Manual OEM support. Check the model, ID and branch in MSI's interactive catalog."));
            if (group == Radio || (group == Wifi && hardware.EndsWith("17AA", StringComparison.Ordinal)) ||
                (group == Audio && hardware.Contains("&SUBSYS_17AA", StringComparison.Ordinal)))
                components.Add((row, group, hardware));
        }

        if (pci.Count > 0) await ReadRealtekAsync(pci, results, context, token).ConfigureAwait(false);
        if (components.Count > 0 && context.Build >= 22000 && Ids.Equals(scan.ComputerManufacturer.Trim(), "LENOVO") &&
            Find(scan.ComputerModel.Trim(), @"\A(2[01][A-Z0-9]{2})(?:[A-Z0-9]{6})?\z") is { Success: true } model)
            await ReadLenovoAsync(model.Groups[1].Value.ToUpperInvariant(), components, results, context, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return results;
    }

    private static bool IsMsi(string manufacturer) => Ids.Equals(manufacturer, "MSI") ||
        manufacturer.StartsWith("Micro-Star International", StringComparison.OrdinalIgnoreCase);

    private static bool MetadataError(Exception ex) => ex is HttpRequestException or TimeoutException or
        InvalidDataException or RegexMatchTimeoutException or XmlException;

    private static OnlineFinding Failed(DriverInventoryItem row, string source, string url, Exception error)
    {
        var (it, en) = error switch
        {
            TimeoutException => ("Tempo di attesa esaurito.", "Request timed out."),
            HttpRequestException e when e.StatusCode != null => ($"HTTP {(int)e.StatusCode}.", $"HTTP {(int)e.StatusCode}."),
            HttpRequestException => ("Fonte non raggiungibile.", "Source unreachable."),
            _ => ("Metadati incompleti o non riconosciuti.", "Incomplete or unrecognized metadata.")
        };
        return new(row.DeviceId, source, OnlineState.Failed, "", url, it, en);
    }

    private static async Task ReadRealtekAsync(List<(DriverInventoryItem Row, string Model)> devices,
        List<OnlineFinding> results, OnlineContext context, CancellationToken token)
    {
        try
        {
            string html = await context.Fetch(Pcie, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string title = Block(html, "id=\"downloadTitle\">", "</h1>");
            if (!title.StartsWith("Realtek PCIe ", StringComparison.Ordinal)) throw new InvalidDataException();
            string models = Block(html, "id=\"downloadDescription\">", "</div>");
            string section = Block(html, "id=\"downloadItems\">", "</table>");
            string table = Block(section, ">Windows</h2>", "</tbody>");
            var packages = Package(table, "Win10/Win11 Auto Installation Program (NDIS)", "NDIS");
            if (context.Build >= 22000)
                packages += " · " + Package(table, "Win11 Auto Installation Program (NetAdapterCx)", "NetAdapterCx");
            foreach (var (row, model) in devices)
            {
                if (!Find(models, @"\b" + model + @"[A-Z]*\b").Success)
                {
                    results.Add(Failed(row, Ethernet, Pcie, new InvalidDataException()));
                    continue;
                }
                string service = Ids.Equals(row.DriverService, "rt640x64") ? " · rt640x64 (NDIS)" : "";
                results.Add(new(row.DeviceId, Ethernet, OnlineState.Metadata, "", Pcie,
                    $"{model}{service}. Pacchetti standard {packages}. Versioni degli installer, non INF. Verifica ramo e risparmio energetico.",
                    $"{model}{service}. Standard packages {packages}. Installer versions, not INF versions. Check branch and power saving."));
            }
        }
        catch (Exception ex) when (MetadataError(ex))
        {
            foreach (var (row, _) in devices) results.Add(Failed(row, Ethernet, Pcie, ex));
        }
    }

    private static string Block(string text, string start, string end)
    {
        int begin = text.IndexOf(start, StringComparison.Ordinal);
        if (begin < 0) throw new InvalidDataException();
        begin += start.Length;
        int stop = text.IndexOf(end, begin, StringComparison.Ordinal);
        return stop > begin ? text[begin..stop] : throw new InvalidDataException();
    }

    private static string Package(string table, string description, string branch)
    {
        // Match an entire standard row. Disabled-power-saving and server releases
        // have different descriptions and must never be used as substitutes.
        var rows = Regex.Matches(table, @"<tr>\s*<td class=""download-cell"">(?:(?!</td>).)*</td>\s*<td>" +
            Regex.Escape(description) + @"</td>\s*<td>([0-9]{1,4}(?:\.[0-9]{1,5}){2,3})</td>\s*" +
            @"<td>([0-9]{4}/[0-9]{2}/[0-9]{2})</td>\s*<td>[^<>]*</td>\s*</tr>",
            RegexOptions.Singleline | RegexOptions.CultureInvariant, Limit);
        if (rows.Count != 1 || !DateOnly.TryParseExact(rows[0].Groups[2].Value, "yyyy/MM/dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new InvalidDataException();
        return $"{branch} {rows[0].Groups[1].Value} ({date:yyyy-MM-dd})";
    }

    private static async Task ReadLenovoAsync(string machine,
        List<(DriverInventoryItem Row, string Category, string Id)> components, List<OnlineFinding> results,
        OnlineContext context, CancellationToken token)
    {
        XElement[] entries;
        try
        {
            var index = ReadXml(await context.Fetch($"https://download.lenovo.com/catalog/{machine}_Win11.xml", token)
                .ConfigureAwait(false), "packages");
            entries = index.Elements("package").ToArray();
            if (entries.Length is 0 or > 512 || (string?)index.Attribute("count") != entries.Length.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException();
        }
        catch (Exception ex) when (MetadataError(ex))
        {
            foreach (var (row, _, _) in components) results.Add(Failed(row, Oem, Lenovo, ex));
            return;
        }
        foreach (var family in components.GroupBy(c => c.Category))
        {
            token.ThrowIfCancellationRequested();
            var subset = entries.Where(x => (string?)x.Element("category") == family.Key).Take(3).ToArray();
            var packages = new List<XElement>();
            if (subset.Length is 1 or 2)
            {
                try
                {
                    foreach (var entry in subset)
                    {
                        token.ThrowIfCancellationRequested();
                        string url = entry.Element("location")?.Value ?? "";
                        var digest = entry.Element("checksum");
                        if (!Find(url, @"\Ahttps://download\.lenovo\.com/pccbbs/mobiles/[a-z0-9_-]{1,80}\.xml\z").Success ||
                            digest is null || (string?)digest.Attribute("type") != "sha256" || digest.Value.Length != 64)
                            throw new InvalidDataException();
                        string xml = await context.Fetch(url, token).ConfigureAwait(false);
                        // The UTF-8 BOM can be consumed by the HTTP decoder.
                        if (!Ids.Equals(Sha(xml), digest.Value) && !Ids.Equals(Sha("\uFEFF" + xml), digest.Value))
                            throw new InvalidDataException();
                        packages.Add(ReadXml(xml, "Package"));
                    }
                }
                catch (Exception ex) when (MetadataError(ex))
                {
                    foreach (var (row, _, _) in family) results.Add(Failed(row, Oem, Lenovo, ex));
                    continue;
                }
            }

            foreach (var (row, _, id) in family)
            {
                var matches = packages.Select(x => MatchLenovo(x, row, id, family.Key, machine)).OfType<OnlineFinding>().ToArray();
                results.Add(matches is [var match] ? match : new(row.DeviceId, Oem, OnlineState.Metadata, "", Lenovo,
                    $"Catalogo OEM {machine} · Windows 11. Nessun confronto INF univoco per ID, ramo e requisiti.",
                    $"OEM catalog {machine} · Windows 11. No unambiguous INF comparison for this ID, branch and requirements."));
            }
        }
    }

    private static string Sha(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static XElement ReadXml(string text, string root)
    {
        using var input = new StringReader(text.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512 * 1024
        });
        var element = XDocument.Load(reader).Root;
        if (element?.Name != root) throw new InvalidDataException();
        return element;
    }

    private static OnlineFinding? MatchLenovo(XElement package, DriverInventoryItem row, string id, string family, string machine)
    {
        // Accept only the simple Windows 11 AND / exact hardware OR shape. No script,
        // registry prerequisite or arbitrary package instruction is interpreted.
        var detect = package.Element("DetectVersion");
        var rules = package.Element("Dependencies")?.Element("And");
        var driver = package.Element("DetectInstall")?.Element("_Driver");
        string version = driver?.Element("Version")?.Value ?? "";
        string title = package.Element("Title")?.Elements("Desc").FirstOrDefault(x => (string?)x.Attribute("id") == "EN")?.Value ?? "";
        if (!row.IsSigned || row.IsUnbound || row.DeviceErrorCode != 0 ||
            !Find(row.InfName, @"\Aoem[0-9]{1,10}\.inf\z").Success ||
            (string?)package.Element("Vendor") != "Lenovo" || (string?)package.Attribute("hide") != "False" ||
            (string?)package.Element("PackageType")?.Attribute("type") != "2" ||
            !title.Contains(family switch { Wifi => "Wireless LAN Driver", Radio => "Bluetooth Driver", _ => "Audio Driver" },
                StringComparison.OrdinalIgnoreCase) || !ProviderMatches(title, row, family) ||
            detect == null || (string?)detect.Attribute("type") != "Inf" || !ContainsId(detect, "_PnPID", id) ||
            rules == null || package.Elements("Dependencies").Count() != 1 ||
            package.Element("Dependencies")!.Elements().Count() != 1 ||
            rules.Elements().Any(x => x.Name.NamespaceName != "" || x.Name.LocalName is not ("_OS" or "_Bios" or "Or")) ||
            rules.Elements("_OS").Count() != 1 || rules.Element("_OS")!.Elements().Count() != 1 ||
            (string?)rules.Element("_OS")?.Element("OS") != "WIN11" ||
            rules.Elements("Or").Count() != 1 || !ContainsId(rules.Element("Or")!, "_PnPID", id) ||
            rules.Elements("_Bios").Count() > 1 || (rules.Element("_Bios") is { } bios && !ContainsId(bios, "Level", "*")) ||
            driver == null || package.Elements("DetectInstall").Count() != 1 || package.Element("DetectInstall")!.Elements().Count() != 1 ||
            driver.Elements().Any(x => x.Name.NamespaceName != "" || x.Name.LocalName is not ("HardwareID" or "Version" or "Date") || x.HasElements) ||
            !ContainsId(driver, "HardwareID", id) || driver.Elements("Version").Count() != 1 ||
            !Find(version, @"\A[0-9]{1,5}(?:\.[0-9]{1,5}){3}\^\z").Success ||
            !Version.TryParse(version[..^1], out var target) || !Version.TryParse(row.InstalledVersion, out var current) ||
            current.Revision < 0 || current.Major != target.Major || current.Minor != target.Minor ||
            !DateOnly.TryParseExact((string?)driver.Element("Date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var infDate) ||
            !DateOnly.TryParseExact((string?)package.Element("ReleaseDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var release) ||
            infDate > release) return null;
        string evidence = $"OEM {machine} · Windows 11 · {id} · INF {target} ({infDate:yyyy-MM-dd})";
        return new(row.DeviceId, Oem, target > current ? OnlineState.Candidate : OnlineState.Checked,
            target > current ? target.ToString() : "", Lenovo,
            $"{evidence}. Regola di rilevamento Lenovo. Conferma sul sito la compatibilità del pacchetto e la firma.",
            $"{evidence}. Lenovo detection rule. Confirm package compatibility and signature with Lenovo.", release);
    }

    private static bool ContainsId(XElement element, string name, string id) =>
        (name == "HardwareID" || element.Elements().All(x => x.Name == name && !x.HasElements)) &&
        element.Elements(name).Any(x => !x.HasElements && Ids.Equals(x.Value, id));

    private static bool ProviderMatches(string title, DriverInventoryItem row, string family)
    {
        string vendor = title.Split(' ')[0].ToUpperInvariant();
        if (vendor == "RZ616") vendor = "MEDIATEK";
        if (vendor is not ("MEDIATEK" or "REALTEK" or "INTEL" or "QUALCOMM") ||
            !row.Provider.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)) return false;
        if (row.DriverService.Length == 0) return true;
        return (vendor, family) switch
        {
            ("MEDIATEK", Wifi) => Find(row.DriverService, @"\Amtkwl[a-z0-9]*\z").Success,
            ("MEDIATEK", Radio) => Find(row.DriverService, @"\Amtkbt[a-z0-9]*\z").Success,
            ("INTEL", Wifi) => Find(row.DriverService, @"\ANetwtw[a-z0-9]*\z").Success,
            ("INTEL", Radio) => Ids.Equals(row.DriverService, "ibtusb"),
            ("QUALCOMM", Wifi) => Find(row.DriverService, @"\Aqcwlan[a-z0-9]*\z").Success,
            ("QUALCOMM", Radio) => Find(row.DriverService, @"\Aqca[a-z0-9]*\z").Success,
            ("REALTEK", Audio) => Ids.Equals(row.DriverService, "IntcAzAudAddService"),
            _ => false
        };
    }
}
