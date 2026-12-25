using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

// Manual support only. No driver URL contains data from the PC, and these cards
// never participate in update discovery, version comparison or installation.
internal static class DriverGuides
{
    private const string Amd = "https://www.amd.com/en/support/download/drivers.html";
    private const string Intel = "https://www.intel.com/content/www/us/en/download-center/home.html";
    private const string Realtek = "https://www.realtek.com/Download/Index";
    private const string Nvidia = "https://www.nvidia.com/en-us/drivers/";
    private static readonly Regex Hardware = new(
        @"^(?:(?<bus>USB)\\VID_(?<vendor>[A-F0-9]{4})&PID_|" +
        @"(?<bus>PCI)\\VEN_(?<vendor>[A-F0-9]{4})&DEV_|" +
        @"(?<bus>HDAUDIO|INTELAUDIO)\\FUNC_01&VEN_(?<vendor>[A-F0-9]{4})&DEV_)(?<device>[A-F0-9]{4})(?=&|\\|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Subsystem = new(@"&SUBSYS_([A-F0-9]{8})(?=&|\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static IEnumerable<VendorSupportItem> ForInventory(HardwareScanResult scan, VendorSupportItem? oem,
        Func<string> findNvidiaApp, int windowsBuild)
    {
        var tools = new List<VendorSupportItem>();
        var generic = new HashSet<string>();
        var covered = new HashSet<string>();
        var seen = new HashSet<(string Model, string Version, string Subsystem, string Source)>();
        var nvidia = new Lazy<string>(findNvidiaApp);
        if (Contains(scan.CpuManufacturer + " " + scan.CpuName, "AMD")) generic.Add("AMD");
        if (Contains(scan.CpuManufacturer + " " + scan.CpuName, "Intel")) generic.Add("Intel");

        foreach (var driver in scan.Drivers)
        {
            driver.SupportLinks.Clear();
            // Do not infer a device or bus from the PC model, a general compatible
            // ID, a marketing name by itself or the CPU vendor.
            var ids = driver.HardwareIds.Append(driver.DeviceId).Select(id => id.Trim()).ToArray();
            var models = ids.Select(id => Hardware.Match(id)).Where(m => m.Success)
                .Select(m => (Bus: m.Groups["bus"].Value.ToUpperInvariant(),
                    Vendor: m.Groups["vendor"].Value.ToUpperInvariant(), Code: m.Groups["device"].Value.ToUpperInvariant()))
                .Distinct().ToArray();
            if (models.Length != 1)
            {
                if (models.Length == 0)
                    foreach (var brand in new[] { "AMD", "Intel", "NVIDIA", "Realtek" })
                        if (Contains(driver.Manufacturer + " " + driver.Provider, brand)) generic.Add(brand);
                continue;
            }
            var (bus, vendor, code) = models[0];
            var subsystems = ids.Select(id => Subsystem.Match(id)).Where(m => m.Success)
                .Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToArray();
            if (subsystems.Length > 1) continue;
            var subsystem = subsystems.FirstOrDefault() ?? "";
            var type = driver.DeviceClass.ToUpperInvariant();
            var model = driver.DeviceName;
            var version = driver.InstalledVersion.Trim();
            var oemUrl = oem?.Url;
            void Guide(string brand, string title, string url, string it, string en, string app = "",
                VendorApplication? tool = null)
            {
                covered.Add(brand);
                var origin = url == oemUrl ? oem!.SourceLabel : brand;
                var known = Version.TryParse(version, out _);
                var evidence = subsystem.Length == 0 ? model : $"{model} · SUBSYS {subsystem}";
                var guide = new VendorSupportItem
                {
                    Name = title, SourceLabel = origin, ApplicationPath = app, Url = url, Tool = tool,
                    ConfidenceLabel = Text("Verifica manuale", "Manual check"),
                    CompatibilityLabel = Text($"Rilevato da Windows · {evidence}", $"Detected by Windows · {evidence}"),
                    ActionLabel = app.Length > 0 ? Text("Apri NVIDIA App", "Open NVIDIA App")
                        : Text($"Apri supporto {origin}", $"Open {origin} support"),
                    Description = Text(
                        (known ? $"Driver installato {version}. " : "Versione non disponibile. ") + it,
                        (known ? $"Installed driver {version}. " : "Version unavailable. ") + en)
                };
                // Each matching device retains its own guide even if the global list
                // already contains that support destination. Links are not offers.
                driver.SupportLinks.Add(guide);
                if (seen.Add((title, version, subsystem, url))) tools.Add(guide);
            }

            switch (bus, vendor, type)
            {
                case ("PCI", "10DE", "DISPLAY"):
                    var geforce = Contains(model, "GeForce");
                    Guide("NVIDIA", model, geforce ? "https://www.nvidia.com/en-us/geforce/drivers/" : Nvidia,
                        geforce ? "Su notebook verifica prima il produttore. Scegli Game Ready o Studio." : "Verifica modello e ramo, incluso RTX Enterprise.",
                        geforce ? "Check the laptop maker first. Choose Game Ready or Studio." : "Check the model and branch, including RTX Enterprise.",
                        geforce ? nvidia.Value : "", geforce ? VendorApplication.Nvidia : null);
                    break;
                case ("PCI", "1002", "DISPLAY"):
                    var radeon = Contains(model, "Radeon");
                    Guide("AMD", model, Amd,
                        radeon ? "Preferisci Recommended. Optional è facoltativo. Su notebook verifica prima il produttore." : "Verifica la famiglia della GPU sul sito AMD.",
                        radeon ? "Prefer Recommended. Choose Optional only if needed. Check the laptop maker first." : "Check the GPU family on AMD’s website.",
                        tool: radeon ? VendorApplication.Adrenalin : null);
                    break;
                case ("PCI", "1022", "SYSTEM") when driver.IsProcessorOrChipset || Contains(model, "SMBus") || Contains(model, "GPIO"):
                    Guide("AMD", $"AMD chipset · {model}", oemUrl ?? Amd,
                        "Verifica il chipset della scheda madre e i singoli componenti.",
                        "Check the motherboard chipset and its individual components.");
                    break;
                case ("PCI", "8086", "DISPLAY"):
                    Guide("Intel", model, oemUrl ?? "https://www.intel.com/content/www/us/en/support/products/80939/graphics.html",
                        "Verifica i driver grafici specifici per il tuo PC.", "Check for graphics drivers specific to your PC.");
                    break;
                case ("PCI", "8086", "NET") when code == "2723" && HasModel(model, "AX200"):
                    Guide("Intel", "Intel Wi-Fi 6 AX200", "https://www.intel.com/content/www/us/en/download/915475/intel-wireless-wi-fi-drivers-for-intel-wi-fi-6-ax200.html",
                        "Usa il ramo dedicato ad AX200.", "Use the dedicated AX200 branch.");
                    break;
                case ("PCI", "8086", "NET") when code == "2725" && HasModel(model, "AX210"):
                case ("PCI", "8086", "NET") when code == "51F0" && HasModel(model, "AX211"):
                    var ax = code == "2725" ? "AX210" : "AX211";
                    Guide("Intel", $"Intel Wi-Fi 6E {ax}", "https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html",
                        $"Verifica la versione per {ax} nelle note Intel.", $"Check the {ax} driver version in Intel’s release notes.");
                    break;
                case ("PCI", "8086", "NET") when Contains(model, "I225-") || Contains(model, "I226-"):
                    if (!IntelEthernetMatches(model, code))
                    {
                        Guide("Intel", model, Intel, "Modello non confermato. Verifica la scheda nel centro download Intel.",
                            "Model unconfirmed. Check the adapter in the Intel Download Center.");
                        break;
                    }
                    var win11 = windowsBuild >= 22000;
                    var os = win11 ? "Windows 11" : "Windows 10";
                    Guide("Intel", model, win11
                            ? "https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html"
                            : "https://www.intel.com/content/www/us/en/download/18293/intel-network-adapter-driver-for-windows-10.html",
                        $"Verifica il modello Ethernet per {os}.", $"Check the Ethernet model for {os}.");
                    break;
                case ("PCI", "10EC", "NET") when code is "8125" or "8126" or "8127" or "8168":
                case ("USB", "0BDA", "NET") when code is "8152" or "8153" or "8154" or "8156" or "8157" or "8159":
                    var pci = bus == "PCI";
                    Guide("Realtek", $"Realtek RTL{code} · {(pci ? "PCIe" : "USB")}",
                        pci ? "https://www.realtek.com/Download/List?cate_id=584" : "https://www.realtek.com/Download/List?cate_id=585",
                        "Verifica il ramo Ethernet e il risparmio energetico.", "Check the Ethernet branch and power saving options.");
                    break;
                case ("PCI", "10EC", "NET") when Contains(model, "Wi-Fi") || Contains(model, "Wireless") || Contains(model, "RTL88"):
                case ("USB", "0BDA", "NET") when Contains(model, "Wi-Fi") || Contains(model, "Wireless"):
                case ("USB", "0BDA", "BLUETOOTH"):
                case ("HDAUDIO" or "INTELAUDIO", "10EC", "MEDIA"):
                    Guide("Realtek", model, oemUrl ?? Realtek,
                        "Preferisci i driver personalizzati del produttore del PC o della scheda madre.",
                        "Prefer custom drivers from the PC or motherboard maker.");
                    break;
                case ("PCI", "8086", _): generic.Add("Intel"); break;
                case ("PCI", "1022" or "1002", _): generic.Add("AMD"); break;
                case ("PCI", "10EC", _) or ("USB", "0BDA", _): generic.Add("Realtek"); break;
            }
        }

        foreach (var brand in generic.Except(covered))
            tools.Add(new VendorSupportItem
            {
                Name = Text($"Supporto {brand}", $"{brand} support"), SourceLabel = brand,
                Description = Text("Verifica il modello esatto prima di scegliere un driver.",
                    "Check the exact model before choosing a driver."),
                CompatibilityLabel = Text($"Produttore {brand} rilevato", $"Detected manufacturer · {brand}"),
                ConfidenceLabel = Text("Verifica manuale", "Manual check"),
                ActionLabel = Text($"Apri supporto {brand}", $"Open {brand} support"),
                Url = brand switch { "AMD" => Amd, "Intel" => Intel, "Realtek" => Realtek, _ => Nvidia }
            });
        return tools;
    }

    // Intel igc_hw.h PCI IDs intersected with the Windows 10 and 11 download lists.
    // Unknown, blank-NVM and virtual variants get no family-specific recommendation.
    private static bool IntelEthernetMatches(string name, string code)
    {
        var model = code switch
        {
            "15F2" => "I225-LM", "15F3" => "I225-V", "0D9F" => "I225-IT", "3100" => "I225-K",
            "125B" => "I226-LM", "125C" => "I226-V", "125D" => "I226-IT", "3102" => "I226-K",
            _ => null
        };
        return model is not null && HasModel(name, model) &&
            Regex.Count(name, @"\bI22[56]-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) == 1;
    }

    private static bool HasModel(string name, string model) =>
        Regex.IsMatch(name, $@"\b{Regex.Escape(model)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Contains(string value, string term) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
}
