using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class DriverPolicyTests
{
    private const string Hardware = @"PCI\VEN_1111&DEV_2222&SUBSYS_33334444";
    private const string Instance = Hardware + @"\INSTANCE1";

    private static DriverInventoryItem Device() => new()
    {
        DeviceName = "Test Ethernet", DeviceId = Instance, DeviceClass = "Net",
        HardwareIds = [Hardware], CompatibleIds = [@"PCI\CC_0200"], InstalledVersion = "1.0.0.0",
        InfName = "oem42.inf", IsSigned = true, DeviceErrorCode = 0
    };

    private static UpdateItem Offer(string id = "Fixture.Network", string package = "") => new()
    {
        Id = id, Name = "Test Ethernet", Kind = UpdateKind.Driver, CanInstall = true, IsOptional = true,
        InstalledVersion = "1.0.0.0", AvailableVersion = "2.0.0.0", Source = "Catalog",
        DriverDeviceId = Instance, CompatibleHardwareIds = [Hardware], DriverPackageType = package, DriverInstallMode = DriverInstallModes.OfficialInfPackage
    };

    private static PlanItem Plan() => ElevatedUpdateRunner.ToPlanItem(Offer());
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private static void Rejected(PlanItem plan, DriverInventoryItem device)
    {
        try { OfficialDriverPackageService.ValidateInstalledDevice(plan, [device]); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Ineligible plan passed the final hardware check.");
    }

    private static async Task<MainViewModel> Scan(UpdateItem[] local, UpdateItem[] microsoft, bool partial = false, bool trial = false)
    {
        var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
        {
            QuickHardware = _ => Task.FromResult(new QuickHardwareSnapshot(
                new HardwareScanResult { Drivers = [Device()] }, new StorageHealthScanResult())),
            Hardware = _ => throw new InvalidOperationException("Expected quick hardware snapshot"),
            Drivers = (_, _) => Task.FromResult(new DriverScanResult
            {
                Updates = microsoft, SourceWarnings = partial ? ["incomplete"] : []
            }),
            Catalog = (_, _) => Task.FromResult(new OfficialDriverCatalogScanResult { Updates = local })
        });
        if (trial) vm.SetDriverTrial(true);
        await vm.ScanAsync();
        Check(vm.Progress == 100 && local.All(vm.Updates.Contains), "Fixture scan did not publish the catalog.");
        return vm;
    }

    internal static Task RunAsync() => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected");
        JsonStorage.SaveHistory([]);
        var failures = new List<string>();
        void Test(string name, Action action)
        {
            try { action(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures.Add(name); Console.WriteLine($"FAIL {name} {ex.Message}"); }
        }

        Test("D08 URL must identify an official HTTPS origin", () =>
        {
            Check(OfficialDriverCatalogService.IsOfficialUri("Intel", "https://downloadmirror.intel.com/sample.zip"),
                "Valid official subdomain rejected");
            foreach (var url in new[] { "https://intel.com.evil.invalid/x", "http://intel.com/x",
                "https://unexpected@intel.com/x", "https://intel.com:9443/x", "https://intel.com/x#fragment" })
                Check(!OfficialDriverCatalogService.IsOfficialUri("Intel", url), "Unexpected endpoint accepted " + url);
        });
        Test("D09 generic compatible ID is not a hardware match", () =>
        {
            var plan = Plan();
            plan.CompatibleHardwareIds = [@"PCI\CC_0200"];
            Rejected(plan, Device());
        });
        Test("D09 compatible evidence cannot impersonate the hardware list", () =>
        {
            var device = Device();
            device.HardwareIds = [@"PCI\VEN_1111&DEV_2222&SUBSYS_00001111"];
            device.CompatibleIds = [Hardware];
            Rejected(Plan(), device);
        });
        Test("D14 wrong device class cannot authorize INF", () =>
        {
            var device = Device(); device.DeviceClass = "Firmware"; Rejected(Plan(), device);
        });
        Test("D15 unchanged target despite a newer distribution", () =>
        {
            var plan = Plan(); plan.AvailableVersion = plan.InstalledVersion; Rejected(plan, Device());
        });
        // The simulated catalog has already performed package matching. Exercise
        // the UI policy both before and after the explicit session opt-in.
        static UpdateItem Pilot(string id = "Fixture.Network") => Offer(id, IntelConnectivity.Ethernet);
        var off = Pilot();
        var offVm = await Scan([off], []);
        Test("D9 vendor offer disabled until opt-in and a fresh scan", () =>
        {
            offVm.SetDriverTrial(true);
            Check(!off.CanInstall && !off.IsSelected && offVm.HomeActionableCount == 0, "Previous scan promoted");
        });
        var offer = Pilot();
        var vm = await Scan([offer], [], trial: true);
        Test("D18 initial selection excludes local INF", () =>
            Check(offer.CanInstall && !offer.IsSelected && vm.SelectedCount == 0, "Automatic selection"));
        Test("D18 select all requires a previous explicit INF choice", () =>
        {
            vm.SetAllSelected(false);
            vm.SelectAllWithConfirmation(_ => throw new InvalidOperationException("Misleading removal dialog"));
            Check(!offer.IsSelected, "Selected by bulk operation");
            offer.IsSelected = true;
            vm.SetAllSelected(true);
            Check(vm.SelectedItems.SequenceEqual([offer]), "Explicit selection lost");
            vm.SetAllSelected(false);
            Check(!offer.IsSelected, "Explicit deselection lost");
        });
        Test("D18 remote offer never installable", () =>
            Check(!HeadlessScanService.Map(offer).CanInstall, "Remote copy has no instance identity"));
        Test("D9 turning the trial off removes an explicit selection", () =>
        {
            offer.IsSelected = true;
            vm.SetDriverTrial(false);
            Check(!offer.IsSelected && !offer.CanInstall && vm.SelectedCount == 0 && vm.HomeActionableCount == 0, "Revoke");
        });
        var first = Pilot(); var second = Pilot("Fixture.Other");
        var duplicates = await Scan([first, second], [], trial: true);
        Test("D16 competing vendor targets cannot be chosen together", () =>
            Check(duplicates.HomeActionableCount == 0 && !first.CanInstall && !second.CanInstall, "Ambiguous vendor offers"));
        var wua = new UpdateItem { Id = Guid.NewGuid().ToString(), Name = "Test Ethernet", Kind = UpdateKind.Driver,
            DriverInstallMode = DriverInstallModes.WindowsUpdate, CanInstall = true };
        var concurrent = Pilot();
        var both = await Scan([concurrent], [wua], trial: true);
        Test("D17 ambiguous WUA mapping preserves Windows offer only", () =>
            Check(!concurrent.CanInstall && wua.CanInstall && both.SelectedItems.SequenceEqual([wua]), "Conflicting sources"));
        var pending = Pilot();
        await Scan([pending], [], partial: true, trial: true);
        Test("D17 incomplete Microsoft scan cannot exclude a conflict", () =>
            Check(!pending.CanInstall, "No conclusive scan"));
        Test("D19 different or unproven active INF is not a verified installation", () =>
        {
            var device = Device(); device.InstalledVersion = "2.0.0.0";
            Check(!OfficialDriverPackageService.EvaluateInstalledDrivers(Plan(), false, [device]).Verified,
                "Version alone was accepted");
        });
        var entry = new OfficialDriverCatalogEntry
        {
            Id = "Fixture.Network", DeviceName = "Test Ethernet", Vendor = "Intel", Version = "2.0.0.0",
            HardwareIds = [Hardware], Architectures = ["x64"], MinimumWindowsBuild = 22000,
            PackageType = "zip-inf", SignerSubjects = ["CN=Fixture"], Sha256 = new string('A', 64),
            DownloadUrl = "https://downloadmirror.intel.com/fixture.zip", ReleasePageUrl = "https://www.intel.com/fixture"
        };
        var catalog = new OfficialDriverCatalog { SchemaVersion = 1, CatalogVersion = "fixture", Entries = [entry] };
        IReadOnlyList<UpdateItem> Evaluate(IReadOnlyList<DriverInventoryItem> inventory, int build = 22631,
            System.Runtime.InteropServices.Architecture arch = System.Runtime.InteropServices.Architecture.X64) =>
            OfficialDriverCatalogService.Evaluate(catalog, inventory, build, arch, default).Updates;

        Test("D09 D12 synthetic catalog binds one physical adapter, never a compatible ID", () =>
        {
            var device = Device();
            var update = Evaluate([device]).Single();
            Check(update is { CanInstall: true, IsSelected: false, IsOptional: true, DriverDeviceId: Instance } &&
                update.IsVendorDriver && update.CompatibleHardwareIds.SequenceEqual([Hardware]), "Incomplete offer");
            Check(!Evaluate([device, Device()]).Any(), "Ambiguous offer");
            device.HardwareIds = []; device.CompatibleIds = [Hardware];
            Check(!Evaluate([device]).Any(), "Compatible ID qualified");
            Check(!Evaluate([Device()], 19045).Any() &&
                !Evaluate([Device()], 22631, System.Runtime.InteropServices.Architecture.Arm64).Any(), "Wrong OS");
        });
        Test("D12 PnP device without a driver also vetoes a match", () =>
        {
            var unbound = new { DeviceID = "OTHER", HardwareIds = new[] { Hardware }, CompatibleIds = Array.Empty<string>() };
            var json = System.Text.Json.JsonSerializer.SerializeToElement(new { Unbound = new[] { unbound } });
            var devices = HardwareInventoryService.CollectInstances(json, [Device()]);
            Check(!Evaluate(devices).Any(), "Unbound device ignored");
            try { OfficialDriverPackageService.ValidateInstalledDevice(Plan(), devices); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unbound device did not prevent dispatch");
        });
        Test("D16 D17 hardware evidence distinguishes identical names", () =>
        {
            var other = Device(); other.DeviceId = "OTHER"; other.HardwareIds = ["different"];
            var fromWindows = new UpdateItem { Id = "Microsoft", Name = other.DeviceName, Kind = UpdateKind.Driver, CanInstall = true,
                DriverInstallMode = DriverInstallModes.WindowsUpdate, WindowsDriverClass = "Net", WindowsDriverHardwareId = "different" };
            var local = Offer();
            OfficialDriverPolicy.ResolveSources([local], [fromWindows], [Device(), other], true);
            Check(local.CanInstall && fromWindows.CanInstall, "Suppressed unrelated device");
            other.DeviceId = Instance;
            OfficialDriverPolicy.ResolveSources([local], [fromWindows], [Device(), other], true);
            Check(!local.CanInstall && fromWindows.CanInstall, "Two offers for same instance");
        });
        Test("D18 forged remote request cannot authorize direct driver install", () =>
        {
            try { SessionUpdateBridge.Restore([new() { CanInstall = true, Kind = "Driver",
                DriverInstallMode = DriverInstallModes.OfficialInfPackage }], new()); }
            catch (InvalidDataException) { return; }
            throw new Exception("Remote plan accepted");
        });
        Test("D19 verify exact version, instance and active INF bytes", () =>
        {
            var active = Device();
            var hash = new string('A', 64);
            UpdateVerificationResult Proof(string? digest, bool restart = false) =>
                OfficialDriverPackageService.EvaluateInstalledDrivers(Plan(), restart, [active], hash,
                    name => name == active.InfName ? digest : null);
            Check(!Proof(hash).Verified && Proof(hash, true).Status == UpdateVerificationStatuses.PendingRestart,
                "Old driver reported as installed");
            active.InstalledVersion = "2.0.0.0";
            Check(!Proof(hash, true).Verified && Proof(hash, true).Status == UpdateVerificationStatuses.PendingRestart,
                "Promoted an active driver while a restart is pending");
            Check(Proof(hash).Verified && !Proof(new string('F', 64)).Verified && !Proof(null).Verified, "Wrong INF digest");
            active.InstalledVersion = "3.0.0.0";
            Check(!Proof(hash).Verified, "Unrelated newer driver accepted");
        });
        Test("D20 cancellation before dispatch and no kill switch after it", () =>
        {
            using var stop = new CancellationTokenSource();
            var launches = 0;
            Task<ProcessResult> Simulate(string file, string[] args, CancellationToken token, TimeSpan? timeout)
            {
                launches++;
                Check(!token.CanBeCanceled && timeout is null, "Cancelable in-flight process");
                Check(file == Path.Combine(Environment.SystemDirectory, "pnputil.exe") &&
                    args.SequenceEqual(["/add-driver", "test.inf", "/install"]), "Unexpected invocation");
                return Task.FromResult(new ProcessResult(0, "", ""));
            }
            try { OfficialDriverPackageService.Dispatch("test.inf", stop.Token, stop.Cancel, Simulate); }
            catch (OperationCanceledException) { }
            Check(launches == 0, "Cancellation ignored");
            var gates = 0;
            OfficialDriverPackageService.Dispatch("test.inf", default, () => gates++, Simulate);
            Check(gates == 1 && launches == 1, "Expected one invocation after final gate");
        });
        Test("D16 matching Windows hardware ID overrides class label", () =>
        {
            var local = Offer();
            var usb = new UpdateItem { Id = "Microsoft", Name = "USB", Kind = UpdateKind.Driver, CanInstall = true,
                DriverInstallMode = DriverInstallModes.WindowsUpdate, WindowsDriverClass = "USB", WindowsDriverHardwareId = Hardware };
            OfficialDriverPolicy.ResolveSources([local], [usb], [Device()], true);
            Check(!local.CanInstall && usb.CanInstall, "Class mismatch hid the same target");
        });
        Test("D16 publish only the resolved vendor offer to the driver inventory", () =>
        {
            var device = Device();
            var local = Evaluate([device]).Single();
            OfficialDriverPolicy.ResolveSources([local], [], [device], true);
            Check(device.HasUpdate && device.AvailableVersion == local.AvailableVersion && device.AvailableSource == local.Source,
                "Missing driver source and version");
        });
        Test("D18 vendor origin and network warning at consent", () =>
        {
            var local = Evaluate([Device()]).Single();
            var row = UpdateCenter.InstallationSummaryRow.From(
                new RunnerPlanItem(ElevatedUpdateRunner.ToPlanItem(local)), new UpdateCenter.InstallationSummaryHint(local));
            Check(row.HasWarning && !local.PriorityDescription.Contains("Windows Update") &&
                row.SourceLabel.Contains(entry.Vendor), "Missing vendor warning");
        });
        Test("D19 signed but missing or unhealthy adapter is never verified", () =>
        {
            foreach (var code in new int?[] { null, 10, 14, 22, 43, 45 })
            {
                var device = Device();
                device.DeviceErrorCode = code;
                device.InstalledVersion = "2.0.0.0";
                var proof = OfficialDriverPackageService.EvaluateInstalledDrivers(Plan(), false, [device],
                    entry.Sha256, _ => entry.Sha256);
                Check(!proof.Verified, "PnP status ignored");
                if (code == 14) Check(proof.Status == UpdateVerificationStatuses.PendingRestart, "Reboot missing");
                device.InstalledVersion = "1.0.0.0";
                Check(Evaluate([device]).Count == 0, "Offered update to unhealthy target");
                Rejected(Plan(), device);
            }
        });
        Test("D12 missing authorization mode has no permissive inventory fallback", () =>
        {
            var tampered = Plan(); tampered.DriverInstallMode = "";
            var device = Device();
            Rejected(tampered, device);
            device.InstalledVersion = tampered.AvailableVersion;
            Check(!OfficialDriverPackageService.EvaluateInstalledDrivers(tampered, false, [device]).Verified, "Missing mode");
        });
        Test("D16 ambiguous catalog identity cannot produce an offer", () =>
        {
            var duplicate = new OfficialDriverCatalog { SchemaVersion = 1, CatalogVersion = "fixture", Entries = [entry, entry] };
            Check(OfficialDriverCatalogService.Evaluate(duplicate, [Device()], 22631,
                System.Runtime.InteropServices.Architecture.X64, default).Updates.Count == 0, "Duplicate entry");
        });
        Test("D18 a simulated offer is never authorized by the embedded catalog", () =>
        {
            var plan = ElevatedUpdateRunner.ToPlanItem(Evaluate([Device()]).Single());
            try { OfficialDriverCatalogService.ValidateAuthorizedPackagePlan(plan); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Test offer accepted by production");
        });
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(", ", failures));
    });
}
