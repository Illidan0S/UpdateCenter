using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class DriverInventoryEngineTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 24, 10, 15, 0, TimeSpan.Zero);
    private const string Id = @"PCI\VEN_1234&DEV_5678&SUBSYS_12345678&REV_01";
    private const string Compatible = @"PCI\VEN_1234&DEV_5678";

    private static DriverInventoryItem Adapter(string instance = "A") => new()
    {
        DeviceId = Id + @"\" + instance, HardwareIds = [Id, Id[..^7]], CompatibleIds = [Compatible],
        DeviceClass = "Net", DeviceName = "Fabrikam Ethernet Controller", Provider = "Fabrikam",
        InstalledVersion = "1.9.0.0", DeviceErrorCode = 0, InfName = "oem53.inf", IsSigned = true
    };

    private static UpdateItem Offer(string hardware, string deviceClass = "Net", string key = "test") => new()
    {
        Id = "WU." + key, WindowsUpdateId = Guid.NewGuid().ToString(), WindowsUpdateRevision = 1,
        Kind = UpdateKind.Driver, Source = "Windows Update", DriverInstallMode = DriverInstallModes.WindowsUpdate,
        Name = $"{deviceClass} - 88.9.6.1", AvailableVersion = "24/12/2026",
        WindowsDriverHardwareId = hardware, WindowsDriverClass = deviceClass,
        CanInstall = true, IsSelected = false
    };

    private static DriverScanResult Wua(params UpdateItem[] offers) =>
        new() { Updates = offers, SourcesChecked = ["Windows Update"] };

    private static DriverInventoryItem Assess(DriverScanResult? windows, bool attempted = true,
        bool catalogFailed = false, params DriverReference[] references)
    {
        var input = Adapter();
        var scan = new HardwareScanResult { Drivers = [input] };
        DriverEvidence.Apply(scan, windows, null, Stamp, attempted, catalogFailed, references);
        var row = scan.Drivers.Single();
        Check(!ReferenceEquals(input,row) && input.InstalledVersion == "1.9.0.0" && !input.HasUpdate,
            "The evidence projection changed an operational record");
        Check(!row.Status.Equals("Aggiornato",StringComparison.OrdinalIgnoreCase) &&
            !row.Status.Equals("Up to date",StringComparison.OrdinalIgnoreCase), "Global certainty without evidence");
        return row;
    }

    private static void Sources()
    {
        var empty = Assess(Wua());
        Check(empty.Assessment == DriverAssessment.NoOffer && empty.Status == "Nessun aggiornamento trovato" &&
            empty.AvailableSource == "Windows Update" &&
            !empty.HasUpdate && empty.AvailableVersion == "—" && empty.CheckedAt == Stamp, "Empty successful search");
        Check(Assess(null,false).Assessment == DriverAssessment.Unchecked &&
            Assess(null).Assessment == DriverAssessment.Incomplete &&
            Assess(new DriverScanResult()).Assessment == DriverAssessment.Incomplete &&
            Assess(Wua(),true,true).Assessment == DriverAssessment.Incomplete &&
            Assess(new DriverScanResult { SourcesChecked = ["Windows Update"], SourceWarnings = ["offline"] })
                .Assessment == DriverAssessment.Incomplete, "No check, failed or partial source advertised as current");
        var exact = Assess(Wua(Offer(Id)));
        Check(exact.Assessment == DriverAssessment.Available && exact.HasUpdate &&
            exact.AvailableVersion == "—" && exact.CheckedAt == Stamp &&
            exact.AvailableSource.Contains("Windows") && exact.CompatibilityDetail.Length > 0 &&
            exact.SourceConfidence.Length > 0, "WUA exact match missing provenance or date/title became a version");
        Check(Assess(Wua(Offer(Compatible))).Assessment == DriverAssessment.Review,
            "Compatible ID qualified as an exact WUA offer");
        Check(!Assess(Wua(Offer(Id, "Display"))).HasUpdate, "Wrong device class accepted");
        var review = Assess(new DriverScanResult { SourcesChecked = ["Windows Update"], ReviewHardwareIds = [Id] });
        Check(review.Assessment == DriverAssessment.Review && !review.CanOpenUpdate, "Review-only suggestion lost");
        var duplicated = new HardwareScanResult { Drivers = [Adapter(),Adapter("B")] };
        DriverEvidence.Apply(duplicated,Wua(Offer(Id)),null,Stamp);
        Check(duplicated.Drivers.Count==2 && duplicated.Drivers.All(x=>x.Assessment==DriverAssessment.Review &&
            !x.CanOpenUpdate), "An offer on shared hardware was assigned to a single instance");
        var anonymous = Adapter();
        anonymous.DeviceId = "";
        var incompleteIdentity = new HardwareScanResult { Drivers = [anonymous, Adapter()] };
        DriverEvidence.Apply(incompleteIdentity,Wua(Offer(Id)),null,Stamp);
        Check(incompleteIdentity.Instances.Count==2 && incompleteIdentity.Instances.Contains(anonymous) &&
            incompleteIdentity.Drivers is [{ DeviceId.Length: > 0, Assessment: DriverAssessment.Review,
                HasUpdate: false, CanOpenUpdate: false }],
            "A signed anonymous observation must veto ambiguous WUA association without adding a device");
        Console.WriteLine("PASS WUA exact, compatible, ambiguous, anonymous veto, wrong class, review-only, empty, not run, error and partial");
    }

    private static void Versions()
    {
        DriverReference Reference(string version, bool exact = true, string name = "Fabrikam") =>
            new(Adapter().DeviceId, name, version, exact, "Fixture per istanza e componente");
        DriverInventoryItem Vendor(params DriverReference[] refs) => Assess(Wua(), true, false, refs);
        var newer = Vendor(Reference("1.10.0.0"));
        Check(newer.HasUpdate && newer.AvailableVersion == "1.10.0.0" && !newer.CanOpenUpdate &&
            newer.AvailableSource.Contains("Fabrikam"), "1.10 must be newer than 1.9 without dispatch");
        var equal = Vendor(Reference("1.9.0.0"));
        Check(equal.Assessment==DriverAssessment.Aligned && !equal.HasUpdate &&
            equal.CheckedAt==Stamp && equal.AvailableSource.Contains("Fabrikam"), "Exact alignment needs time and source");
        foreach (var row in new[] { Vendor(Reference("1.8.0.0")), Vendor(Reference("2.0.0.0",false)),
            Vendor(Reference("Studio 600.12",false)), Vendor(Reference("2.0.0.0"), Reference("3.0.0.0",true,"OEM")) })
            Check(row.Assessment==DriverAssessment.Review && !row.HasUpdate && !row.CanOpenUpdate,
                "Downgrade, ambiguous OEM/branch or conflicting versions authorized an update");
        var conflict = Assess(Wua(Offer(Id)),true,false,Reference("9.0.0.0",false));
        Check(conflict.HasUpdate && conflict.AvailableVersion=="—", "WUA inherited an unqualified vendor version");
        var other = Vendor(Reference("9.9.9.9") with { DeviceId = Adapter("B").DeviceId });
        Check(other.Assessment==DriverAssessment.NoOffer, "Cross-instance comparison");
        LocalizationService.Initialize("en");
        Check(equal.Status != "Allineato alla fonte" && newer.Status == "Update available" &&
            Assess(Wua()).Status == "No update found" && Assess(Wua()).AvailableSource == "Windows Update", "English state missing");
        LocalizationService.Initialize("it");
        Console.WriteLine("PASS numeric ordering, exact equality, absent comparison, competing sources, no extra dispatch, IT/EN");
    }

    private static void OfficialLinks()
    {
        const string hardware = @"PCI\VEN_10EC&DEV_8125&SUBSYS_7E161462&REV_05";
        DriverInventoryItem Realtek(string suffix) => new()
        {
            DeviceId = hardware + @"\" + suffix, HardwareIds = [hardware], DeviceClass = "NET",
            DeviceName = "Realtek Gaming 2.5GbE Family Controller", Provider = "Realtek",
            InstalledVersion = "10.1.2.3", InfName = "oem8.inf"
        };
        var unknown = new DriverInventoryItem
        {
            DeviceId = @"PCI\VEN_CAFE&DEV_9999\A", DeviceClass = "NET",
            HardwareIds = [@"PCI\VEN_CAFE&DEV_9999"], DeviceName = "QA Ethernet"
        };
        var scan = new HardwareScanResult { Drivers = [Realtek("A"),Realtek("B"),unknown] };
        scan.VendorTools = HardwareInventoryService.BuildVendorTools(scan, () => "", 26100);
        DriverEvidence.Apply(scan,Wua(),null,Stamp);
        var known = scan.Drivers.Where(d=>d.DeviceId!=unknown.DeviceId).ToArray();
        Check(known.Length==2 && known.All(d=>d.SupportLinks.Any(link=>
            link.Url.StartsWith("https://www.realtek.com/",StringComparison.OrdinalIgnoreCase))) &&
            scan.Drivers.Single(d=>d.DeviceId==unknown.DeviceId).SupportLinks.Count==0,
            "Official guide not attached to both matching instances or leaked to unknown network device");
        Check(scan.Drivers.All(d=>d.Assessment==DriverAssessment.NoOffer && !d.CanOpenUpdate && !d.HasUpdate),
            "An official support guide is not an update offer");
        Console.WriteLine("PASS Realtek RTL8125 official guides on both instances, no bleed to unknown device, no offer");
    }

    internal static MainViewModel Model(int count)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() && count>=8,"Isolated inventory required");
        // Fictional client unrelated to the MSI machine. The two audio instances share a package and hardware ID.
        var hardware = new HardwareScanResult
        {
            ComputerManufacturer = "Fabrikam", ComputerModel = "Atlas 15 · QA", CpuName = "QA mobile processor",
            Drivers = [Adapter()]
        };
        var names = new[] { "Audio USB Studio", "Audio USB Studio", "Bluetooth USB", "Camera HD", "DisplayPort",
            "Ethernet 2.5 Gb", "NVIDIA HDMI Audio", "Surface Dock", "Touchpad HID", "Wi-Fi 6E" };
        for (int i=1;i<count-1;i++)
        {
            var id = $@"PCI\VEN_CAFE&DEV_{(i==2 ? 1 : i):X4}&SUBSYS_76543210&REV_01";
            var row = new DriverInventoryItem
            {
                DeviceId = id + $@"\Q{i:000}", HardwareIds = [id], CompatibleIds = [id[..21]],
                DeviceClass = i switch { 1 or 2 or 7 => "MEDIA", 3 => "Bluetooth", 4 => "Camera", 5 => "Display",
                    6 or 10 => "Net", _ => "System" },
                DeviceName = i<=names.Length ? names[i-1] : $"USB Controller {i:000}",
                Provider = "Contoso", InstalledVersion = i<=2 ? "6.0.1.20" : $"10.0.{i}.1",
                DeviceErrorCode = i==4 ? 43 : 0, InfName = i<=2 ? "oem1.inf" : $"oem{i}.inf", IsSigned = true,
                DriverDate = new DateTime(2026,5,4)
            };
            hardware.Drivers.Add(row);
        }
        var camera=hardware.Drivers[4];
        hardware.Drivers.Add(Adapter("a"));
        var devices = JsonSerializer.SerializeToElement(new
        {
            Unbound = new[] { new { DeviceID = @"ACPI\QAZ1001\UNBOUND", DeviceClass = "", DeviceName = "",
                Manufacturer = "", DeviceErrorCode = 28, HardwareIds = new[]{ @"ACPI\QAZ1001" }, CompatibleIds = Array.Empty<string>() } }
        });
        hardware.Instances = HardwareInventoryService.CollectInstances(devices,hardware.Drivers);
        hardware.Problems.Add(new DriverProblemItem { DeviceId = camera.DeviceId, DeviceName = camera.DeviceName, ErrorCode = 43 });
        hardware.Problems.Add(new DriverProblemItem { DeviceId = @"ACPI\QAZ1001\UNBOUND", DeviceName = "", ErrorCode = 28 });
        var offers=Wua(Offer(Id), Offer(camera.HardwareIds[0], camera.DeviceClass, "camera"),
            Offer(hardware.Drivers[1].CompatibleIds[0], "MEDIA", "audio"));
        return new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware = _=>Task.FromResult(new QuickHardwareSnapshot(hardware,new StorageHealthScanResult())),
            Drivers = (_,_)=>Task.FromResult(offers)
        }, DialogUiFixture.RejectingAppService());
    }

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        LocalizationService.Initialize("it");
        Sources();
        Versions();
        OfficialLinks();
        var vm=Model(500);
        await vm.ScanAsync();
        Check(vm.DriverCount==500 && vm.DriverInventory.Select(x=>x.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count()==500,
            "Instance counts, including the recaptured id, are inconsistent");
        var unbound = vm.DriverInventory.Single(x=>x.IsUnbound);
        Check(unbound.InstalledVersion=="—" && unbound.DisplayName.Length>0 && unbound.IsProblem, "Unknown device omitted");
        Check(vm.InventoryUpdateCount==2 && vm.InventoryReviewCount==2 && vm.InventoryProblemCount==2,
            $"Mixed counters: {vm.InventoryUpdateCount}/{vm.InventoryReviewCount}/{vm.InventoryProblemCount}");
        Check(vm.DriverInventory.Count(x=>x.InfName=="oem1.inf")==2 &&
            vm.DriverInventory.Count(x=>x.IsProblem && x.HasUpdate)==1, "Grouped package or lost PnP dimension");
        foreach(var status in Enum.GetValues<DriverAssessment>())
        {
            vm.DriverStatusFilter=status.ToString();
            Check(vm.VisibleDriverCount==vm.DriverInventory.Count(x=>x.Assessment==status),"Status filter "+status);
        }
        vm.DriverStatusFilter="Problems";
        Check(vm.VisibleDriverCount==2,"Problems filter");
        vm.DriverStatusFilter="Tutti";
        vm.DriverInventoryFilter="Audio";
        Check(vm.VisibleDriverCount==3,"Audio category must include HDMI audio separately from graphics");
        vm.DriverSearchText="oem1.inf";
        Check(vm.VisibleDriverCount==2,"Search + category");
        vm.DriverInventoryFilter="Tutti";
        vm.DriverSearchText=@"ACPI\QAZ1001\UNBOUND";
        Check(vm.VisibleDriverCount==1 && vm.DriverCount==500 && vm.InventoryProblemCount==2,
            "Search should not change inventory counts");
        Console.WriteLine("PASS 500 devices on unrelated PC, distinct IDs, repeated capture, shared INF, unknown/unbound, filters and PnP");
    });
}
