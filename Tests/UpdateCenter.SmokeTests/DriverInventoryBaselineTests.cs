using System.Xml.Linq;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverInventoryBaselineTests
{
    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        LocalizationService.Initialize("it");
        var bad = new List<string>();
        void Test(bool ok, string description)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {description}");
            if (!ok) bad.Add(description);
        }
        var a = new DriverInventoryItem { DeviceId = @"PCI\VEN_1234&DEV_5678\A", DeviceName = "Test device" };
        var b = new DriverInventoryItem { DeviceId = @"PCI\VEN_1234&DEV_5678\B", DeviceName = a.DeviceName };
        var u = new DriverInventoryItem { DeviceId = @"ACPI\QA\0" };
        Test(a.Status != "Aggiornato" && !a.HasUpdate, "Unverified device must not say Aggiornato");
        var scan = new HardwareScanResult { Drivers = [a,b,a], Instances = [a,b,a,u] };
        var api = typeof(DriverInventoryItem).Assembly.GetType("UpdateCenter.Services.DriverEvidence");
        if (api != null)
        {
            var apply = api.GetMethod("Apply", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;
            apply.Invoke(null, [scan,null,null,DateTimeOffset.UtcNow,false,false,null]);
        }
        Test(scan.Drivers.Count == 3 && scan.Drivers.Select(d=>d.DeviceId).ToHashSet().SetEquals([a.DeviceId,b.DeviceId,u.DeviceId]),
            "Distinct instances, no duplicate sample, include unbound");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"MainWindow.xaml"))) root = root.Parent;
        var markup = XDocument.Load(Path.Combine(root!.FullName,"MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = markup.Descendants().Single(e=>(string?)e.Attribute(x+"Name")=="DriverInventoryGrid");
        Test(!grid.Descendants().Any(e=>e.Name.LocalName.EndsWith("Panel") &&
            e.Name.LocalName is "DriverSafetyPanel" or "NvidiaDisplayPanel" or "BoardDevicesPanel" or "AmdChipsetPanel"),
            "No vendor or safety stack in the inventory header");
        Test(markup.Descendants().Any(e=>(string?)e.Attribute(x+"Name")=="DriverStatusChoice"),
            "Dedicated status filter");
        if (bad.Count > 0) throw new InvalidOperationException(string.Join(", ",bad));
    }
}
