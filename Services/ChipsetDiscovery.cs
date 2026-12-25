using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Metadata only. The installed INF and the online component name narrow the family.
// Neither the release notes nor a matching hardware family prove a new INF applies.
internal static class ChipsetDiscovery
{
    private const string Amd = "AMD Chipset";
    private const string Intel = "Intel Download Center";
    private const string WifiUrl = "https://www.intel.com/content/www/us/en/download/19351/windows-10-and-windows-11-wi-fi-drivers-for-intel-wireless-adapters.html";
    private const string NotesRoot = "https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-";
    private const string Four = @"[0-9]{1,5}(?:\.[0-9]{1,5}){3}";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(350);
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline;
    private sealed record Target(DriverInventoryItem Device, string Component);
    private sealed record Platform(string Chipset, string Cpu, string Url);

    internal static Task<IReadOnlyList<OnlineFinding>> ScanAsync(HardwareScanResult scan, OnlineContext context,
        CancellationToken token) => ScanAsync(scan, context, token, AmdDisplayProfile.StoreInf);

    internal static async Task<IReadOnlyList<OnlineFinding>> ScanAsync(HardwareScanResult scan, OnlineContext context,
        CancellationToken token, Func<string,string?> resolveInf)
    {
        token.ThrowIfCancellationRequested();
        if (!context.X64 || context.Build < 17763) return [];
        var platform = IdentifyPlatform(scan);
        List<Target> amd = [], intel = [];
        foreach (var row in scan.Drivers)
        {
            token.ThrowIfCancellationRequested();
            if (row.ConflictingIdentity || row.IsUnbound || row.DeviceErrorCode is not 0 || !row.IsSigned ||
                !Match(row.InfName, @"\Aoem[0-9]{1,10}\.inf\z").Success || !Valid(row.InstalledVersion)) continue;
            if (platform != null && Match(row.Provider, @"\AAdvanced Micro Devices,? Inc\.?\z").Success)
            {
                if (AmdComponent(row, resolveInf) is { } component) amd.Add(new(row, component));
            }
            else if (IgnoreCase.Equals(row.DeviceClass, "Net") &&
                     Match(row.Provider, @"\AIntel(?: Corporation)?\z").Success &&
                     IntelComponent(row, resolveInf) is { } model) intel.Add(new(row, model));
        }
        var batches = await Task.WhenAll(
            Check(amd, Amd, platform?.Url ?? "", () => ReadAmd(amd, platform!, context, token), token),
            Check(intel, Intel, WifiUrl, () => ReadIntel(intel, context, token), token)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return [.. batches.SelectMany(x => x)];
    }

    private static async Task<OnlineFinding[]> Check(List<Target> targets, string source, string url,
        Func<Task<OnlineFinding[]>> query, CancellationToken token)
    {
        if (targets.Count == 0) return [];
        try { return await query().ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidDataException
            or RegexMatchTimeoutException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            var (it, en) = ex switch
            {
                TimeoutException or OperationCanceledException => ("Tempo scaduto.", "Request timed out."),
                HttpRequestException { StatusCode: { } code } => ($"HTTP {(int)code}.", $"HTTP {(int)code}."),
                HttpRequestException => ("Fonte non raggiungibile.", "Source unreachable."),
                _ => ("Pagina o compatibilità non convalidata.", "Page or compatibility could not be validated.")
            };
            return targets.Select(t => new OnlineFinding(t.Device.DeviceId, source, OnlineState.Failed, "", url, it, en)).ToArray();
        }
    }

    internal static string? PlatformPage(HardwareScanResult scan) => IdentifyPlatform(scan)?.Url;

    private static Platform? IdentifyPlatform(HardwareScanResult scan)
    {
        if (!IgnoreCase.Equals(scan.CpuManufacturer, "AuthenticAMD")) return null;
        var boards = Matches(scan.BoardProduct, @"\b(X870E?|B850|B840|X670E?|B650E?|X570|B550|A520|X470|B450|X370|B350|A320)[MI]?\b");
        var cpu = Match(scan.CpuName.Trim(), @"\AAMD Ryzen [3579] ([235789])[0-9]{3}(X3D|XT?|G|F)?(?: |\z)");
        if (boards.Count != 1 || !cpu.Success) return null;
        string chipset = boards[0].Groups[1].Value.ToUpperInvariant();
        string socket = chipset[1] >= '6' ? "am5" : "am4";
        string series = cpu.Groups[1].Value;
        if ((socket == "am5") != (series[0] >= '7')) return null;
        string? family = (series, cpu.Groups[2].Value.ToUpperInvariant()) switch
        {
            ("8", "G") => "AMD Ryzen™ 8000G Series processors",
            ("8", _) or (_, "G") => null,
            ("9", _) => "AMD Ryzen™ 9000 Series processors",
            ("7" or "5", _) => $"AMD Ryzen™ {series}000 Series Desktop Processors",
            _ => "2nd/3rd Gen AMD Ryzen™ Desktop Processors"
        };
        return family == null ? null : new(chipset, family,
            $"https://www.amd.com/en/support/downloads/drivers.html/chipsets/{socket}/{chipset.ToLowerInvariant()}.html");
    }

    private static string? AmdComponent(DriverInventoryItem row, Func<string,string?> resolveInf)
    {
        string device = row.DeviceId.Split('\\').ElementAtOrDefault(1) ?? "";
        bool Pci(string pattern) => Match(device, @"\AVEN_1022&DEV_(" + pattern + @")&SUBSYS_[0-9A-F]{8}(?:&REV_[0-9A-F]{2})?\z").Success
            && row.DeviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
            && row.HardwareIds.Contains(@"PCI\" + device, IgnoreCase);
        bool Acpi(string suffix) => IgnoreCase.Equals(device, "AMDI" + suffix)
            && row.DeviceId.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase)
            && row.HardwareIds.Any(h => IgnoreCase.Equals(h, @"ACPI\" + device) ||
                IgnoreCase.Equals(h, @"ACPI\VEN_AMDI&DEV_" + suffix));
        (string inf, string label) = row.DeviceClass.ToUpperInvariant() switch
        {
            "SECURITYDEVICES" when Pci("1649|1486|15C7|14CA|17E0|15DF|1456") => ("amdpsp", "AMD PSP Driver"),
            "SYSTEM" when Pci("790B|780B") => ("smbusamd", "AMD SMBUS Driver"),
            "SYSTEM" when Acpi("0052") => ("amdppkg", "AMD PPM Provisioning File Driver"),
            "SYSTEM" when Acpi("0030") || Acpi("0031") => ("amdgpio2", "AMD GPIO2 Driver"),
            "SYSTEM" when Acpi("F031") || Acpi("F030") => ("amdgpio3", "PT GPIO Driver"),
            "SYSTEM" when Acpi("0101") => ("amd3dvcache", "AMD 3D V-Cache Performance Optimizer Driver"),
            _ => ("", "")
        };
        return inf != "" && (row.DriverService == "" || IgnoreCase.Equals(row.DriverService, inf))
            && IgnoreCase.Equals(Path.GetFileName(resolveInf(row.InfName)), inf + ".inf") ? label : null;
    }

    private static string? IntelComponent(DriverInventoryItem row, Func<string,string?> resolveInf)
    {
        if (row.DriverService != "" && !Match(row.DriverService, @"\ANetwtw(?:14|16)\z").Success) return null;
        var id = Match(row.DeviceId, @"\A(PCI\\VEN_8086&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8})(?:&REV_[0-9A-F]{2})?\\").Groups[1].Value;
        if (!IntelWifiInf.IsTarget(id) || !row.HardwareIds.Contains(id, IgnoreCase) ||
            row.HardwareIds.Concat(row.CompatibleIds).Any(h => h.Contains("&SUBSYS_", StringComparison.OrdinalIgnoreCase)
                && !Match(h, @"\A" + Regex.Escape(id) + @"(?:&REV_[0-9A-F]{2})?\z").Success) ||
            !IgnoreCase.Equals(IntelWifiInf.DeviceNameFor(id), row.DeviceName) ||
            !IgnoreCase.Equals(Path.GetFileName(resolveInf(row.InfName)), "netwtw6e.inf")) return null;
        return IgnoreCase.Equals(row.DeviceName, IntelWifiRelease.Ax210Name) ? "AX210" : "AX211";
    }

    private static async Task<OnlineFinding[]> ReadAmd(List<Target> targets, Platform platform, OnlineContext context, CancellationToken token)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var page = Markup(await context.Fetch(platform.Url, token).ConfigureAwait(false));
        string os = context.Build >= 22000 ? "Windows 11" : "Windows 10";
        if (Plain(One(page, @"<h1\b[^>]*>(.*?)</h1>").Groups[1].Value) != platform.Chipset + " Drivers and Downloads - Latest Version")
            throw new InvalidDataException();
        var systems = Matches(page, @"<button\b[^>]*>\s*(Windows [^<]+?)\s*</button>");
        var start = Unique(systems.Where(m => m.Groups[1].Value == os + " - 64-Bit Edition")).Index;
        var end = systems.FirstOrDefault(m => m.Index > start)?.Index ?? page.Length;
        var article = Unique(Matches(page[start..end], @"<article\b[^>]*>(.*?)</article>")
            .Where(m => Match(m.Value, @"<h4>\s*AMD Chipset Drivers\s*</h4>").Success)).Value;
        var bundle = One(article, @"<strong>Revision Number</strong>\s*<p>\s*(" + Four + @")\s*</p>").Groups[1].Value;
        var dateText = One(article, @"<strong>Release Date</strong>\s*<p>\s*([0-9]{4}-[0-9]{2}-[0-9]{2})\s*</p>").Groups[1].Value;
        string url = NotesRoot + bundle.Replace('.', '-') + ".html";
        if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || One(article, @"<a\s+href=""([^""]+)"">\s*Release Notes\s*</a>").Groups[1].Value != url)
            throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        var notes = Markup(await context.Fetch(url, token).ConfigureAwait(false));
        if (Plain(One(notes, @"<h1\b[^>]*>(.*?)</h1>").Groups[1].Value) != "AMD Ryzen™ Chipset Driver Release Notes " + bundle)
            throw new InvalidDataException();
        int column = os == "Windows 11" ? 2 : 1;
        var boards = Table(notes, "Chipset Support", 3);
        var cpus = Table(notes, "Processor Support", 3);
        if (Unique(boards.Where(r => r[0].StartsWith("AMD ", StringComparison.Ordinal) &&
                r[0][4..].Split('/', StringSplitOptions.TrimEntries).Contains(platform.Chipset)))[column] != "Yes"
            || Unique(cpus.Where(r => IgnoreCase.Equals(r[0], platform.Cpu)))[column] != "Yes")
            throw new InvalidDataException();
        var components = Table(notes, "Package Contents", 4);
        return targets.Select(target =>
        {
            var rows = components.Where(r => IgnoreCase.Equals(r[0], target.Component)).ToArray();
            if (rows.Length != 1 || !Valid(rows[0][column]))
                return new OnlineFinding(target.Device.DeviceId, Amd, OnlineState.Failed, "", url,
                    $"Versione {os} non identificata per {target.Component}.", $"{os} version not identified for {target.Component}.", date);
            return Compare(target, Amd, url, $"{platform.Chipset} · {os} x64 · AMD Chipset {bundle}", rows[0][column], date)
                with { ChipsetRelease = new(bundle,platform.Chipset,context.Build,checkedAt) };
        }).ToArray();
    }

    private static string[][] Table(string notes, string title, int width)
    {
        var heading = Unique(Matches(notes, @"<h2\b[^>]*>(.*?)</h2>").Where(m => Plain(m.Groups[1].Value) == title));
        int start = heading.Index + heading.Length;
        int end = notes.IndexOf("</table>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0 || end - start > 100_000) throw new InvalidDataException();
        string section = notes[start..end];
        if (section.Contains("<h2", StringComparison.OrdinalIgnoreCase) || Matches(section, @"<table\b").Count != 1)
            throw new InvalidDataException();
        var rows = Matches(section, @"<tr\b[^>]*>(.*?)</tr>").Select(m =>
            Matches(m.Groups[1].Value, @"<td\b[^>]*>(.*?)</td>").Select(c => Plain(c.Groups[1].Value)).ToArray()).ToArray();
        if (rows.Length < 2 || rows.Length != Matches(section, @"<tr\b").Count || rows.Any(r => r.Length != width)
            || rows[0][1] != "Windows 10" || rows[0][2] != "Windows 11") throw new InvalidDataException();
        return rows[1..];
    }

    private static async Task<OnlineFinding[]> ReadIntel(List<Target> targets, OnlineContext context, CancellationToken token)
    {
        var page = Markup(await context.Fetch(WifiUrl, token).ConfigureAwait(false));
        var header = One(Plain(page), @"Intel® Wireless Wi-Fi Drivers for Windows® 10 and Windows 11\* Latest Version ([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}) ([A-Za-z]+ [0-9]{1,2}, [0-9]{4}) ID #19351\b");
        string bundle = header.Groups[1].Value;
        if (!DateOnly.TryParseExact(header.Groups[2].Value, "MMMM d, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidDataException();
        var declaration = Unique(Matches(page, @"<p\b[^>]*>(.*?)</p>").Where(m =>
            m.Value.Contains("package installs the Wi-Fi driver version", StringComparison.OrdinalIgnoreCase)));
        var version = One(Plain(declaration.Value), @"\AThe " + Regex.Escape(bundle) + @" package installs the Wi-Fi driver version (" + Four +
            @") for the following Intel® Wireless Adapters:\z").Groups[1].Value;
        var following = page[(declaration.Index + declaration.Length)..];
        var scope = Match(following, @"\A\s*<p\b[^>]*>(.*?)</p>\s*<ul\b[^>]*>(.*?)</ul>");
        if (!scope.Success || Plain(scope.Groups[1].Value) != "Windows® 10 64-bit/ Windows 11*" || !Valid(version))
            throw new InvalidDataException();
        var names = Matches(scope.Groups[2].Value, @"<li\b[^>]*>(.*?)</li>").Select(m => Plain(m.Groups[1].Value)).ToHashSet();
        return targets.Select(target => names.Contains($"Intel® Wi-Fi 6E {target.Component} (Gig+)")
            ? Compare(target, Intel, WifiUrl, $"Intel Wi-Fi {bundle} · Windows {(context.Build >= 22000 ? 11 : 10)} x64", version, date)
            : new OnlineFinding(target.Device.DeviceId, Intel, OnlineState.Metadata, "", WifiUrl,
                "Modello assente dall’elenco del driver.", "Model absent from the driver list.", date)).ToArray();
    }

    private static OnlineFinding Compare(Target target, string source, string url, string release, string version, DateOnly date)
    {
        string prefix = $"{release} · {target.Component} {version}. ";
        var current = Version.Parse(target.Device.InstalledVersion);
        var published = Version.Parse(version);
        if (source == Amd && current.Major != published.Major)
            return new(target.Device.DeviceId, source, OnlineState.Metadata, "", url,
                prefix + "Ramo diverso, controllo manuale.", prefix + "Different branch, check manually.", date);
        bool newer = published > current;
        return new(target.Device.DeviceId, source, newer ? OnlineState.Candidate : OnlineState.Checked, newer ? version : "", url,
            prefix + "Confronto con le note del produttore. Applicabilità dell’INF e firma del nuovo pacchetto da confermare.",
            prefix + "Compared with vendor notes. New INF applicability and package signature are unconfirmed.", date);
    }

    // Ignore inactive release snippets, including previous versions left in comments.
    private static string Markup(string html)
    {
        var visible = Regex.Replace(html, @"<!--.*?-->|<(script|style|template|noscript)\b[^>]*>.*?</\1\s*>", " ", Options, Limit);
        if (Match(visible, @"<!--|<(script|style|template|noscript)\b").Success) throw new InvalidDataException();
        return visible;
    }

    private static bool Valid(string s) => Match(s, @"\A" + Four + @"\z").Success && Version.TryParse(s, out var v)
        && v.Major is > 0 and <= 65535 && v.Minor <= 65535 && v.Build <= 65535 && v.Revision <= 65535;
    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(
        Regex.Replace(html, @"<[^>]+>", " ", Options, Limit)), @"\s+", " ", Options, Limit).Trim();
    private static Match Match(string html, string pattern) => Regex.Match(html, pattern, Options, Limit);
    private static MatchCollection Matches(string html, string pattern) => Regex.Matches(html, pattern, Options, Limit);
    private static Match One(string html, string pattern) => Unique(Matches(html, pattern));
    private static T Unique<T>(IEnumerable<T> values) => values.Take(2).ToArray() is [var first] ? first : throw new InvalidDataException();
}

