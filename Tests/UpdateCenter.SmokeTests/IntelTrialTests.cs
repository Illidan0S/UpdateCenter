using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class IntelTrialTests
{
    private const string Wifi = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
    private const string Wired = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086";
    private static void Check(bool state, string error)
    {
        if (!state) throw new Exception(error);
    }

    private static DriverInventoryItem Device(string id) => new()
    {
        DeviceName = "Test Intel", DeviceId = id + @"\INSTANCE", Provider = "Intel", HardwareIds = [id],
        DeviceClass = "Net", DeviceErrorCode = 0, IsSigned = true, InstalledVersion = "1.0.0.0", InfName = "oem8.inf"
    };

    internal static void Outcomes()
    {
        var item = DeferredDriverTests.Plan(true);
        var target = Device(Wifi);
        target.InstalledVersion = item.AvailableVersion;
        UpdateVerificationResult Result(string? published = "oem8.inf", bool? link = true, bool reboot = false) =>
            IntelDriverReport.Evaluate(item, published, reboot, [target], _ => IntelWifiProfile.ActiveInfHash, id =>
            {
                Check(id == item.DriverDeviceId, "Wrong link queried");
                return link;
            });

        target.Provider = "Other";
        Check(!Result().Verified, "Wrong provider verified");
        target.Provider = "Intel";
        Check(!Result("oem9.inf").Verified, "Different published INF verified");
        var offline = Result(link: false);
        Check(!offline.Verified && offline.Diagnostics.Contains("bound=yes") && offline.Diagnostics.Contains("link=no"),
            "Binding mistaken for functioning link");
        Check(!Result(link: null).Verified, "Unknown link verified");
        Check(Result().Verified && Result().Diagnostics.Contains("store=oem8.inf"), "Healthy target rejected");
        Check(!Result(reboot: true).Verified && Result(reboot:true).Status == UpdateVerificationStatuses.PendingRestart,
            "Restart not preserved");
        target.DeviceErrorCode = 14;
        Check(!Result().Verified && Result().Status == UpdateVerificationStatuses.PendingRestart, "PnP reboot");
        target.DeviceErrorCode = 10;
        Check(!Result().Verified && Result().Diagnostics.Contains("bound=yes"), "Broken PnP reported healthy");
        target.DeviceErrorCode = 0;
        target.InstalledVersion = item.InstalledVersion;
        Check(!Result().Verified && Result().Diagnostics.Contains("bound=no"), "Store alone promoted to success");
        target.InstalledVersion = item.AvailableVersion;
        target.DeviceId += "other";
        Check(!Result().Verified, "Other physical device");
        Console.WriteLine("PASS Intel store, binding, exact instance/provider/INF, link, PnP and pending restart");
    }

    private static void CheckEmbedded()
    {
        var assembly = typeof(IntelTrialCatalog).Assembly;
        var pin = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(x => x.Key == "IntelTrialP256").Value!;
        using var stream = assembly.GetManifestResourceStream("UpdateCenter.IntelTrial")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var now = DateTimeOffset.UtcNow;
        Check(IntelTrialCatalog.Verify(bytes, pin, now).Entries.Count == 2, "Signed pilot content");
        static void Reject(Action operation)
        {
            try { operation(); }
            catch (Exception ex) when (ex is InvalidDataException or System.Security.Cryptography.CryptographicException) { return; }
            throw new Exception("Invalid pilot accepted");
        }
        Reject(() => IntelTrialCatalog.Verify(bytes, pin, now.AddDays(1)));
        Reject(() => IntelTrialCatalog.Verify(bytes, pin, now.AddDays(-1)));
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        Reject(() => IntelTrialCatalog.Verify(bytes, Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()), now));
        using var json = System.Text.Json.JsonDocument.Parse(bytes);
        var payload = json.RootElement.GetProperty("payload").GetBytesFromBase64();
        payload[payload.Length / 2] ^= 1;
        var tampered = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            payload, signature = json.RootElement.GetProperty("signature").GetString()
        });
        Reject(() => IntelTrialCatalog.Verify(tampered, pin, now));
        Console.WriteLine("PASS embedded signed trial, future, expiry, substituted key and altered payload rejected");
    }

    internal static Task EntryAsync(bool provisioned) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        Check(DriverCatalogFeed.Production == null, "Refusing an online-feed build");
        if (provisioned) CheckEmbedded();
        else Check(!IntelTrialCatalog.Embedded, "Trial still included in ordinary build");
        var app = VisualQaSafety.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var devices = new List<DriverInventoryItem> { Device(Wifi), Device(Wired) };
            var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware = _ => Task.FromResult(new QuickHardwareSnapshot(
                    new HardwareScanResult { Drivers = devices }, new StorageHealthScanResult())),
                Catalog = new OfficialDriverCatalogService().ScanAsync
            });
            var panel = new DriverSafetyPanel { DataContext = vm };
            Check(!vm.DriverTrial.Enabled && panel.RecoveryButton.IsEnabled, "Default or recovery unavailable");
            var approve = false;
            panel.BindTrial(vm, () => approve);
            void Click() => panel.ExperimentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(panel.ExperimentButton.IsEnabled == provisioned && panel.RecoveryButton.IsEnabled, "Availability");
            Click();
            Check(!vm.DriverTrial.Enabled, "Denial ignored");
            approve = true;
            Click();
            Check(vm.DriverTrial.Enabled == provisioned, "Trial activation does not match signed local build");
            await vm.ScanAsync();
            var offers = vm.Updates.Where(x => x.IsVendorDriver && x.CanInstall).ToList();
            Check(offers.Count == (provisioned ? 2 : 0), "Local offers not restricted to the two authorized devices");
            foreach (var offer in offers)
            {
                Check(!offer.IsSelected, "Preselected");
                offer.IsSelected = true;
                Check(vm.DriverTrial.Allows([offer], true), "Cannot select via the local trial");
                var item = ElevatedUpdateRunner.ToPlanItem(offer);
                var frozen = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [item] }, true).Items.Single();
                var row = InstallationSummaryRow.From(frozen, new InstallationSummaryHint(offer));
                Check(row.Warning.Contains("backup", StringComparison.OrdinalIgnoreCase), "Missing warning");
                OfficialDriverPackageService.ConfirmDispatch(item, default)();
                Check(new DriverSessionGrant(frozen).Take(item), "No matching grant");
                var device = Device(item.CompatibleHardwareIds.Single());
                device.InstalledVersion = item.AvailableVersion;
                string hash = item.DriverPackageType == IntelWifiProfile.Kind ? IntelWifiProfile.ActiveInfHash : IntelWiredRelease.InfHash;
                Check(IntelDriverReport.Evaluate(item, device.InfName, false, [device], _ => hash, _ => true).Verified,
                    "Expected association not verified");
                offer.IsSelected = false;
            }
            if (provisioned)
            {
                Click();
                Check(!vm.DriverTrial.Enabled && offers.All(x => !x.CanInstall), "Revocation");
                devices.Clear();
                devices.Add(Device(Wifi.Replace("00208086","00248086")));
                devices.Add(Device(Wired.Replace("00008086","99998086")));
                Click();
                await vm.ScanAsync();
                Check(vm.Updates.All(x => !x.IsVendorDriver || !x.CanInstall), "Unsigned subsystem accepted");
            }
            Console.WriteLine($"PASS WPF trial click, refusal, activation={provisioned}, synthetic scan, exact offers={offers.Count}");
            if (provisioned) Console.WriteLine("PASS Intel Wi-Fi and Ethernet, protected summary and local recheck, off revokes, other subsystems excluded");
        }
        finally { app.Shutdown(); }
    });
}
