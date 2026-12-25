using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// For the independently pinned Netwtw6e.INF from Intel IT 24.90.0 only.
// The package digest and exact member digests are prerequisites, not inferred
// from declarations in this file. This is intentionally not a general INF parser.
internal static class IntelWifiInf
{
    private const string Model10 = "Device.NTamd64.10.0...17735";
    private const string Model11 = "Device.NTamd64.10.0...21262";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    private sealed record Route(string Name, string Token, string Install, string Series, string Msi);
    private static readonly Route Ax210 = new(IntelWifiRelease.Ax210Name, "NIC_210_2x2_AX_6G",
        "Install_GEN_SLR_TyP_210_AX_6G_2x2_WinT", "14", "solar");
    private static readonly Dictionary<string, Route> Targets = ReviewedTargets();
    private static readonly Route[] Routes = Targets.Values.Distinct().ToArray();

    // Only the combinations listed for these two tokens in both model sections.
    // Other products share the PCI device codes, including Killer and Wi-Fi 7 BE211.
    private static Dictionary<string, Route> ReviewedTargets()
    {
        var result = new Dictionary<string, Route>(IgnoreCase);
        foreach (var sub in new[] { "00208086", "00248086", "20208086", "40208086", "60208086", "60248086", "E0208086", "E0248086" })
            result.Add(@"PCI\VEN_8086&DEV_2725&SUBSYS_" + sub, Ax210);

        void AddAx211(string platform, string series, string msi, params string[] devices)
        {
            var route = new Route(IntelWifiRelease.Ax211Name, "NIC_211_2x2_AX_6G",
                $"Install_GEN_{platform}_GfP2_211_AX_6G_2x2_WinT", series, msi);
            foreach (var device in devices)
            foreach (var sub in new[] { "00908086", "00948086", "00988086", "009C8086", "40908086" })
                result.Add($@"PCI\VEN_8086&DEV_{device}&SUBSYS_{sub}", route);
        }
        AddAx211("SLR", "14", "solar", "51F0", "51F1", "54F0", "7A70", "7AF0", "7F70");
        AddAx211("MAG", "14", "magnetar", "7E40");
        AddAx211("BLZ", "16", "blazar_legacy", "4D40", "7740", "A840");
        AddAx211("SCP", "16", "scorpius_legacy", "E340", "E440");
        return result;
    }

    internal static bool IsTarget(string id) => id is not null && Targets.ContainsKey(id);
    internal static string? DeviceNameFor(string id) => Targets.GetValueOrDefault(id)?.Name;

    internal static IReadOnlySet<string> Validate(string text, string expectedId, int build)
    {
        if (build < 17763 || !IsTarget(expectedId) || string.IsNullOrEmpty(text) ||
            text.Length > 524288 || text.Contains('\0')) throw Invalid();
        var sections = Parse(text);
        List<string> Lines(string name) =>
            sections.TryGetValue(name, out var lines) && lines.Count != 0 ? lines : throw Invalid();
        Dictionary<string, string> Fields(string name)
        {
            var fields = new Dictionary<string, string>(IgnoreCase);
            foreach (var line in Lines(name))
            {
                var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || parts[0].Length == 0 || !fields.TryAdd(parts[0], parts[1])) throw Invalid();
            }
            return fields;
        }

        var version = Fields("Version");
        if (version.Count != 8) throw Invalid();
        Expect(version, "Signature", "\"$Windows NT$\"");
        Expect(version, "Compatible", "1");
        Expect(version, "Class", "Net");
        Expect(version, "ClassGUID", "{4d36e972-e325-11ce-bfc1-08002be10318}");
        Expect(version, "Provider", "%PROVIDER_NAME%");
        Expect(version, "DriverVer", "10/25/2026,24.90.0.3");
        Expect(version, "PnpLockdown", "1");
        Expect(version, "CatalogFile", "Netwtw6e.cat");

        var manufacturer = Fields("Manufacturer");
        if (manufacturer.Count != 1) throw Invalid();
        Expect(manufacturer, "%COMPANY_NAME%", "Device,NTamd64.10.0...17735,NTamd64.10.0...21262");
        var strings = Fields("Strings");
        foreach (var key in sections.Keys.Where(k => k.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase)).Append("Strings"))
        {
            var labels = key == "Strings" ? strings : Fields(key);
            Expect(labels, "PROVIDER_NAME", "\"Intel\"");
            Expect(labels, "COMPANY_NAME", "\"Intel Corporation\"");
            foreach (var route in Routes)
                Expect(labels, route.Token, $"\"{route.Name}\"");
        }

        // Every model in this INF can be matched by /install. These two sections
        // bind the same 237 IDs, even though several other service routes differ.
        // This profile permits no additional compatible IDs or generic PCI IDs.
        HashSet<string> ReadModels(string section)
        {
            var ids = new HashSet<string>(IgnoreCase);
            foreach (var line in Lines(section))
            {
                var model = line.Split('=', StringSplitOptions.TrimEntries);
                if (model.Length != 2 || !Regex.IsMatch(model[0], @"\A%[A-Za-z0-9_]+%\z") ||
                    !strings.ContainsKey(model[0][1..^1]) ||
                    model[1].Split(',', StringSplitOptions.TrimEntries) is not [var route, var id] ||
                    !sections.ContainsKey(route) ||
                    !Regex.IsMatch(id, @"\APCI\\VEN_8086&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}\z",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) || !ids.Add(id))
                    throw Invalid();
                if (Targets.TryGetValue(id, out var expected))
                {
                    if (!IgnoreCase.Equals(model[0], "%" + expected.Token + "%") ||
                        !IgnoreCase.Equals(route, expected.Install)) throw Invalid();
                }
                else if (Routes.Any(r => IgnoreCase.Equals(model[0], "%" + r.Token + "%") ||
                                        IgnoreCase.Equals(route, r.Install))) throw Invalid();
            }
            if (ids.Count != 237 || !ids.IsSupersetOf(Targets.Keys)) throw Invalid();
            return ids;
        }
        var older = ReadModels(Model10);
        var newer = ReadModels(Model11);
        var applicable = build >= 21262 ? newer : older;
        if (!applicable.Contains(expectedId) || !newer.SetEquals(older)) throw Invalid();

        // Both models use WinT on both OS branches. AX211 has four device-specific
        // routes, two distinct service payloads and different MSI registry sections.
        foreach (var route in Routes)
        {
            var n = route.Series;
            var main = Fields(route.Install);
            var hardware = Fields(route.Install + ".HW");
            var services = Fields(route.Install + ".Services");
            if (main.Count != 10 || hardware.Count != 3 || services.Count != 3) throw Invalid();
            foreach (var section in new[] { main, hardware, services }) Expect(section, "Include", "netvwifibus.inf");
            Expect(main, "Needs", "VWiFiBus.CopyFiles");
            Expect(hardware, "Needs", "VWiFiBus.PnPFilterRegistration.HW");
            Expect(services, "Needs", "VWiFiBus.Services");
            Expect(main, "Characteristics", "0x84");
            Expect(main, "BusType", "5");
            Expect(main, "*IfType", "71");
            Expect(main, "*MediaType", "16");
            Expect(main, "*PhysicalMediaType", "9");
            Expect(main, "CopyFiles", $"CopyFiles_Driver_{n}_WinT,CopyFiles_IHV_Router_{n}_WinT");
            Expect(services, "AddService", $"Netwtw{n},2,NIC_Service_{n}_WinT,Common_EventLog_{n}_WinT");

            Expect(main, "DelReg", $"DelReg_Common_{n}");
            var options = route == Ax210 ? "Reg_NDI_TYP_14" : $"Reg_NDI_WIFI_SENSING_{n},Reg_NDI_GFP2_{n}";
            Expect(main, "AddReg", $"Reg_Common_{n},Reg_Common_WPP_{n},Reg_NDI_{n},Reg_NDI_INT_WDI_{n},Reg_IHV_Router_{n}," +
                $"Reg_EnableChLoad4ApSelection_{n},Reg_2x2_{n},Reg_NDI_2x2_{n},Reg_NDI_AX_{n},Reg_NDI_6G_{n},Reg_AX_6G_{n}," +
                $"Reg_6E_{n},{options},Reg_{route.Token}");
            Expect(hardware, "AddReg", $"Reg_DMA_Remapping_HW_{n},MSI_NDIS_{route.Msi}.reg_{n}");
            foreach (var refs in new[] { main["DelReg"], main["AddReg"], hardware["AddReg"] })
                foreach (var name in refs.Split(',', StringSplitOptions.TrimEntries)) _ = Lines(name);
        }

        var destinations = Fields("DestinationDirs");
        var source = Fields("SourceDisksFiles");
        Expect(destinations, "DefaultDestDir", "13");
        foreach (var n in new[] { "14", "16" })
        {
            var service = Fields($"NIC_Service_{n}_WinT");
            if (service.Count != 6 || !strings.ContainsKey("NIC_Service_DispName_WINT_64")) throw Invalid();
            Expect(service, "DisplayName", "\"___\" %NIC_Service_DispName_WINT_64%");
            Expect(service, "ServiceType", "1");
            Expect(service, "StartType", "3");
            Expect(service, "ErrorControl", "1");
            Expect(service, "ServiceBinary", $@"%13%\Netwtw{n}.sys");
            Expect(service, "LoadOrderGroup", "NDIS");

            var driver = $"CopyFiles_Driver_{n}_WinT";
            var router = $"CopyFiles_IHV_Router_{n}_WinT";
            Expect(destinations, driver, "13");
            Expect(destinations, router, "13");
            if (!Lines(driver).SequenceEqual([$"Netwtw{n}.sys,,,2", $"netwfw{n}.dat,,,2"], IgnoreCase) ||
                !Lines(router).SequenceEqual([$"IntelIHVRouter{n}.dll,,,2"], IgnoreCase))
                throw Invalid();
            foreach (var file in new[] { $"Netwtw{n}.sys", $"Netwfw{n}.dat", $"IntelIHVRouter{n}.dll" })
                Expect(source, file, "1,,");

            var eventLog = Fields($"Common_EventLog_{n}_WinT");
            if (eventLog.Count != 1) throw Invalid();
            Expect(eventLog, "AddReg", $"Reg_CommonAddEventLog_{n}_WinT");
            _ = Lines(eventLog["AddReg"]);
        }
        return applicable;
    }

    private static Dictionary<string, List<string>> Parse(string text)
    {
        var sections = new Dictionary<string, List<string>>(IgnoreCase);
        List<string>? current = null;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            var value = line.Split(';', 2)[0].Trim();
            if (value.Length == 0) continue;
            if (value.Contains("firmware", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("bios", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("uefi", StringComparison.OrdinalIgnoreCase)) throw Invalid();
            if (value.StartsWith('['))
            {
                if (value.Length < 3 || !value.EndsWith(']') || !sections.TryAdd(value[1..^1], current = []))
                    throw Invalid();
            }
            else if (current is null) throw Invalid();
            else current.Add(value);
        }
        return sections;
    }

    private static void Expect(Dictionary<string, string> fields, string key, string expected)
    {
        if (!fields.TryGetValue(key, out var actual) ||
            !actual.Split(',', StringSplitOptions.TrimEntries).SequenceEqual(expected.Split(','), IgnoreCase)) throw Invalid();
    }

    private static InvalidOperationException Invalid() => new(LocalizationService.Text(
        "Il file INF non corrisponde al profilo Intel Wi-Fi AX210/AX211 24.90.0 verificato.",
        "The INF does not match the reviewed Intel Wi-Fi AX210/AX211 24.90.0 profile."));
}
