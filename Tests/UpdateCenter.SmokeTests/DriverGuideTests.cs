using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class DriverGuideTests
{
    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        Console.WriteLine("Isolated driver guide root " + Path.GetFileName(AppPaths.DataDirectory));
        var language = LocalizationService.CurrentLanguage;
        var failed = new List<string>();
        try
        {
            LocalizationService.Initialize("it");
            foreach (var test in new Action[] { AmdCpuOnly, AmdChipsetAndDisplay, NvidiaRoutes, NvidiaAudioOnly, RealtekNetwork, IntelFamilies, IntelEthernetEvidence, WindowsRelease, GenericFallback, OemVariants, AmbiguousIdentity, OemLanguage })
            {
                try { test(); Console.WriteLine($"PASS {test.Method.Name}"); }
                catch (Exception ex) { failed.Add(test.Method.Name); Console.WriteLine($"FAIL {test.Method.Name} {ex.Message}"); }
            }
            await AdvisoryOnly();
            Console.WriteLine("PASS language switch, manual guides outside available updates, Home and selection");
            Check(failed.Count == 0, "Driver guide failures " + string.Join(", ", failed));
        }
        finally { LocalizationService.Initialize(language); }
    });

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static DriverInventoryItem Device(string name, string kind, string id, string version = "1.2.3.4") =>
        new() { DeviceName = name, DeviceClass = kind, HardwareIds = [id], DeviceId = id + @"\INSTANCE", InstalledVersion = version };

    private static List<VendorSupportItem> Guides(HardwareScanResult inventory) =>
        HardwareInventoryService.BuildVendorTools(inventory, () => "", 22631);

    private static void NvidiaRoutes()
    {
        var inventory = new HardwareScanResult { ComputerManufacturer = "Dell", ComputerModel = "Fixture Laptop",
            Drivers = [Device("NVIDIA GeForce RTX 4070 Laptop GPU", "Display", @"PCI\VEN_10DE&DEV_2820")] };
        var tools = Guides(inventory);
        Check(tools[0].Url.StartsWith("https://www.dell.com/") &&
            tools.Any(x => x.Url == "https://www.nvidia.com/en-us/geforce/drivers/" && x.Description.Contains("Studio")
                && x.Description.Contains("Game Ready") && !x.IsInstalledApplication), "Missing OEM priority or NVIDIA selector");
        const string app = @"C:\Fixture\NVIDIA Corporation\NVIDIA app\CEF\NVIDIA App.exe";
        var installed = HardwareInventoryService.BuildVendorTools(inventory, () => app, 22631);
        Check(installed.Single(x => x.IsInstalledApplication).LaunchTarget == app, "Lost existing NVIDIA App path");
    }

    private static void NvidiaAudioOnly()
    {
        var audioOnly = new HardwareScanResult { Drivers =
            [Device("NVIDIA HDMI Audio", "MEDIA", @"PCI\VEN_10DE&DEV_22BC")] };
        var tools = HardwareInventoryService.BuildVendorTools(audioOnly,
            () => throw new InvalidOperationException("Probed an NVIDIA application based on audio alone"), 22631);
        Check(!tools.Any(x => x.Name.Contains("GPU")), "HDMI Audio was treated as a display device");
    }

    private static void AmdCpuOnly()
    {
        var tools = Guides(new HardwareScanResult { CpuManufacturer = "AuthenticAMD", CpuName = "AMD Ryzen",
            Drivers = [Device("AMD High Definition Audio", "MEDIA", @"PCI\VEN_1002&DEV_AA01"),
                Device("Intel Arc", "DISPLAY", @"PCI\VEN_8086&DEV_56A0")] });
        Check(tools.All(x => !(x.Name + x.Description).Contains("Radeon")), "AMD audio or CPU offered Radeon");
        Check(tools.Any(x => x.Url.Contains("80939/graphics")), "Intel display guide missing");
    }

    private static void AmdChipsetAndDisplay()
    {
        var tools = Guides(new HardwareScanResult { Drivers = [
            Device("AMD Radeon RX", "DISPLAY", @"PCI\VEN_1002&DEV_73BF"),
            Device("AMD SMBus", "System", @"PCI\VEN_1022&DEV_790B"),
            Device("AMD RAID", "SCSIAdapter", @"PCI\VEN_1022&DEV_7902")
        ] });
        Check(tools.Any(x => x.Name.Contains("Radeon") && x.Description.Contains("Recommended") && x.Description.Contains("Optional")) &&
            tools.Any(x => x.Name.Contains("chipset", StringComparison.OrdinalIgnoreCase) && x.Description.Contains("1.2.3.4")),
            "Missing separate AMD chipset and GPU guidance");
        Check(!tools.Any(x => x.Name.Contains("RAID")), "RAID must not become an ordinary chipset recommendation");
    }

    private static void RealtekNetwork()
    {
        var tools = Guides(new HardwareScanResult { Drivers = [
            Device("Realtek 2.5GbE", "NET", @"PCI\VEN_10EC&DEV_8125&SUBSYS_11223344"),
            Device("Realtek 2.5GbE", "NET", @"USB\VID_0BDA&PID_8156"),
            Device("Realtek 2.5GbE", "NET", @"USB\VID_0BDA&PID_8156"),
            Device("Misleading RTL8125", "NET", @"PCI\VEN_1ABC&DEV_8125")
        ] });
        var pci = tools.Single(x => x.Url == "https://www.realtek.com/Download/List?cate_id=584");
        var usb = tools.Single(x => x.Url == "https://www.realtek.com/Download/List?cate_id=585");
        Check(pci.Name.Contains("8125") && usb.Name.Contains("8156") &&
            pci.Description.Contains("1.2.3.4") && usb.Description.Contains("1.2.3.4"), "Target model or installed version missing");
        Check(!tools.Any(x => x.Name.Contains("Misleading")), "Other PCI vendor was routed to Realtek");
        Check(tools.All(x => !x.Url.Contains("SUBSYS") && !x.Url.Contains("INSTANCE") && !x.IsInstalledApplication),
            "Private hardware details sent to a support URL");
    }

    private static void IntelFamilies()
    {
        var tools = Guides(new HardwareScanResult { Drivers = [
            Device("Intel(R) Wi-Fi 6 AX200 160MHz", "NET", @"PCI\VEN_8086&DEV_2723"),
            Device("Intel(R) Wi-Fi 6E AX210 160MHz", "NET", @"PCI\VEN_8086&DEV_2725"),
            Device("Intel(R) Wi-Fi 6E AX211 160MHz", "NET", @"PCI\VEN_8086&DEV_51F0"),
            Device("Intel(R) Ethernet Controller I226-V", "NET", @"PCI\VEN_8086&DEV_125C")
        ] });
        Check(tools.Any(x => x.Name.Contains("AX200") && x.Url.Contains("/915475/")) &&
            tools.Any(x => x.Name.Contains("AX210") && x.Url.Contains("/18231/")), "Intel AX200 and AX210 branches mixed");
        Check(tools.Any(x => x.Name.Contains("AX211") && x.Url.Contains("/18231/")), "No AX211 guidance");
        Check(tools.Any(x => x.Name.Contains("I226") && x.Url.Contains("/727998/") && x.Description.Contains("Windows 11")),
            "Expected Windows 11 Ethernet guidance");
    }

    private static void IntelEthernetEvidence()
    {
        static DriverInventoryItem Adapter(string id, string model) =>
            Device("Intel Ethernet Controller " + model, "Net", @"PCI\VEN_8086&DEV_" + id);
        foreach (var (id, model) in new[] { ("2723", "I226-V"), ("2723", "I225-V"), ("125C", "I225-V"),
            ("125C", "I226-LM"), ("125C", "I226-VV"), ("ABCD", "I226-IT"), ("15FD", "I225-V") })
        {
            var tools = Guides(new HardwareScanResult { Drivers = [Adapter(id, model)] });
            Check(tools.Any(x => x.Url.EndsWith("/download-center/home.html")) &&
                tools.All(x => !x.Url.Contains("/727998/") && !x.Url.Contains("/18293/")),
                $"Intel device {id} with unconfirmed model {model} received an Ethernet-specific route");
        }
        foreach (var (id, model) in new[] { ("15F2", "I225-LM"), ("15F3", "I225-V"), ("0D9F", "I225-IT"),
            ("3100", "I225-K"), ("125B", "I226-LM"), ("125C", "I226-V"), ("125D", "I226-IT"), ("3102", "I226-K") })
        {
            var tools = Guides(new HardwareScanResult { Drivers = [Adapter(id, model)] });
            Check(tools.Any(x => x.Name.Contains(model) && x.Url.Contains("/727998/")), $"Lost {model} route");
        }
        var mixed = Guides(new HardwareScanResult { Drivers = [Adapter("2723", "I226-V"), Adapter("15F2", "I225-LM")] });
        Check(mixed.Count(x => x.Url.Contains("/727998/")) == 1 && mixed.Any(x => x.Url.EndsWith("/download-center/home.html")),
            "A different adapter hid the Intel fallback for the ambiguous one");
    }

    private static void WindowsRelease()
    {
        var tools = HardwareInventoryService.BuildVendorTools(new HardwareScanResult { Drivers =
            [Device("Intel Ethernet Controller I226-V", "Net", @"PCI\VEN_8086&DEV_125C")] }, () => "", 19045);
        Check(tools.Any(x => x.Url.Contains("/18293/") && x.Description.Contains("Windows 10")) &&
            !tools.Any(x => x.Url.Contains("/727998/")), "Windows 10 received a Windows 11 guide");
    }

    private static void GenericFallback()
    {
        var unknown = Device("Realtek adapter", "Net", @"PCI\VEN_10EC&DEV_BBBB");
        unknown.CompatibleIds = [@"PCI\VEN_10EC&DEV_8125"];
        var guides = Guides(new HardwareScanResult { Drivers = [unknown] });
        Check(guides.Any(x => x.Url == "https://www.realtek.com/Download/Index") &&
            guides.All(x => !x.Url.Contains("584")), "Generic compatible ID inferred a specific Ethernet family");
    }

    private static void OemVariants()
    {
        static HardwareScanResult Oem(string name, string id) => new()
        {
            ComputerManufacturer = "Dell Inc.", ComputerModel = "Fixture 9000",
            Drivers = [Device(name, "Net", id), Device("Realtek(R) Audio", "MEDIA", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_1220")]
        };
        var first = Guides(Oem("Realtek RTL8852BE", @"PCI\VEN_10EC&DEV_B852&SUBSYS_11221028"));
        var second = Guides(Oem("MediaTek Wi-Fi", @"PCI\VEN_14C3&DEV_7922&SUBSYS_21221028"));
        Check(first[0].Url.StartsWith("https://www.dell.com/") &&
            first.Any(x => x.Name.Contains("8852BE") && x.Url.StartsWith("https://www.dell.com/") &&
                x.CompatibilityLabel.Contains("11221028")), "No OEM Wi-Fi guidance with subsystem evidence");
        Check(second.All(x => !x.Name.Contains("8852BE")), "Board name alone selected a different Wi-Fi module");
        Check(second.Any(x => x.Name.Contains("Audio") && x.Url.StartsWith("https://www.dell.com/")),
            "Realtek audio lost the PC vendor's customization route");
    }

    private static void AmbiguousIdentity()
    {
        var item = Device("Realtek 2.5GbE", "NET", @"PCI\VEN_10EC&DEV_8125&SUBSYS_11223344");
        item.HardwareIds.Add(@"PCI\VEN_10EC&DEV_8125&SUBSYS_55667788");
        var tools = Guides(new HardwareScanResult { Drivers = [item,
            Device("Intel AX2000", "Net", @"PCI\VEN_8086&DEV_2723"),
            Device("Realtek Ethernet", "Net", @"USB\VID_0BDA&DEV_8156"),
            Device("Realtek Ethernet", "Net", @"PCI\VEN_10EC&PID_8125")] });
        Check(tools.All(x => !x.Url.Contains("584") && !x.Url.Contains("585") && !x.Url.Contains("/915475/")),
            "An ambiguous subsystem, invalid bus or partial product name routed to a specific family");
    }

    private static void OemLanguage()
    {
        var tool = Guides(new HardwareScanResult { ComputerManufacturer = "Micro-Star", ComputerModel = "MS-7E16" })[0];
        var italianDescription = tool.Description;
        var italianReason = tool.CompatibilityLabel;
        try
        {
            LocalizationService.Initialize("en");
            tool.NotifyLanguageChanged();
            Check(tool.Description != italianDescription && tool.CompatibilityLabel != italianReason &&
                tool.ActionLabel.Contains("Open"), "English OEM support text missing");
        }
        finally { LocalizationService.Initialize("it"); }
        var other = Guides(new HardwareScanResult { ComputerManufacturer = "Micro-Star", ComputerModel = "MS-7E16A" })[0];
        Check(other.Url != tool.Url, "Partial motherboard model name matched a different product");
    }

    private static async Task AdvisoryOnly()
    {
        var inventory = new HardwareScanResult { Drivers = [Device("Realtek GBE", "NET", @"PCI\VEN_10EC&DEV_8125", "—")] };
        inventory.VendorTools = Guides(inventory);
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware = _ => Task.FromResult(new QuickHardwareSnapshot(inventory, new StorageHealthScanResult())),
            Hardware = _ => Task.FromResult(inventory)
        });
        await vm.ScanAsync();
        Check(vm.Updates.Count == 0 && vm.HomeActionableCount == 0 && vm.SelectedCount == 0 && vm.AvailableCount == 0,
            "Manual guidance counted as an installable offer");
        var guide = vm.VendorTools.Single(x => x.Name.Contains("8125"));
        var previous = guide.Description;
        Check(guide.Url.StartsWith("https://www.realtek.com/") && !guide.IsInstalledApplication &&
            guide.Description.Contains("disponibile") && guide.SourceLabel.Contains("Realtek"), "Unknown version or origin not stated");
        LocalizationService.Initialize("en");
        guide.NotifyLanguageChanged();
        Check(previous != guide.Description && guide.Description.Contains("unavailable") && guide.ActionLabel.Contains("Open"),
            "Guidance did not switch to English in place");
        LocalizationService.Initialize("it");
        guide.NotifyLanguageChanged();
        Check(guide.Description == previous, "Guidance did not switch back to Italian");
    }
}
