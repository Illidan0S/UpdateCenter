using System.Net.Http;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class ChipsetDiscoveryTests
{
    // Reduced page structures from AMD B550 + Ryzen chipset notes and Intel download #19351.
    // Versions are deliberately changed, including different Windows 10 and 11 columns.
    internal const string BoardPage = """
        <h1>B550 Drivers and Downloads - Latest Version</h1>
        <button>Windows 11 - 64-Bit Edition</button>
        <article class="container-fluid driver-download-details"><h4>AMD Chipset Drivers</h4>
        <strong>Revision Number</strong><p>9.2.3.400</p>
        <strong>Release Date</strong><p>2026-11-07</p>
        <a href="https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-9-2-3-400.html">Release Notes</a></article>
        <article><h4>AMD RAID Drivers</h4><strong>Revision Number</strong><p>99.9.9.9</p></article>
        """;
    internal const string Notes = """
        <h1>AMD Ryzen™ Chipset Driver Release Notes 9.2.3.400</h1>
        <h2>Chipset Support&nbsp;</h2>
        <table><tbody><tr><td>&nbsp;</td><td>Windows 10</td><td>Windows 11</td></tr>
        <tr><td>AMD B550</td><td>Yes</td><td>Yes</td></tr></tbody></table>
        <h2>Processor Support</h2>
        <table><tbody><tr><td>&nbsp;</td><td>Windows 10</td><td>Windows 11</td></tr>
        <tr><td>AMD Ryzen™ 5000 Series Desktop Processors</td><td>Yes</td><td>Yes</td></tr></tbody></table>
        <h2>Package Contents</h2><p>Components</p>
        <table><tbody><tr><td>&nbsp;</td><td><b>Windows 10</b></td><td><b>Windows 11</b></td><td>Change Details</td></tr>
        <tr><td>AMD Ryzen Power Plan / AMD Processor Power Management Support</td><td>8.0.1.13</td><td>8.0.1.13</td><td></td></tr>
        <tr><td>AMD PPM Provisioning File Driver&nbsp;</td><td>8.0.0.64</td><td>8.0.0.71</td><td></td></tr>
        <tr><td>AMD PSP Driver</td><td>5.47.0.1</td><td>5.69.0.3</td><td></td></tr></tbody></table>
        """;
    private const string WifiPage = """
        <h1>Intel® Wireless Wi-Fi Drivers for Windows® 10 and Windows 11*</h1>
        <span>Latest</span><span>Version 24.92.0</span><span>December 3, 2026</span><span>ID #19351</span>
        <p>The <strong>24.92.0</strong> package installs the Wi-Fi driver version <strong>24.92.0.5 </strong>for the following Intel® Wireless Adapters:</p>
        <p>Windows® 10 64-bit/ Windows 11*</p><ul><li><span>Intel® Wi-Fi 6E AX211 (Gig+)</span></li>
        <li>Intel® Wi-Fi 6E AX210 (Gig+)</li></ul>
        """;

    internal static void Run()
    {
        static void Require(bool good, string why)
        {
            if (!good) throw new InvalidOperationException(why);
        }
        const string pci = @"PCI\VEN_1022&DEV_1486&SUBSYS_12341043&REV_00";
        const string wifi = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
        var psp = new DriverInventoryItem
        {
            DeviceId = pci + @"\LOCAL_ONLY", HardwareIds = [pci], DeviceClass = "SecurityDevices",
            Provider = "Advanced Micro Devices Inc.", InfName = "oem1.inf", DriverService = "amdpsp",
            IsSigned = true, DeviceName = "AMD PSP 11.0 Device", DeviceErrorCode = 0, InstalledVersion = "5.48.0.0"
        };
        var ppm = new DriverInventoryItem
        {
            DeviceId = @"ACPI\AMDI0052\LOCAL_ONLY", HardwareIds = [@"ACPI\VEN_AMDI&DEV_0052", @"ACPI\AMDI0052"],
            Provider = "Advanced Micro Devices, Inc.", InfName = "oem2.inf", DriverService = "AmdPpkg",
            DeviceClass = "System", DeviceName = "AMD Provisioning Packages", IsSigned = true,
            DeviceErrorCode = 0, InstalledVersion = "8.0.0.64"
        };
        var ax = new DriverInventoryItem
        {
            DeviceId = wifi + @"&REV_01\LOCAL_ONLY", HardwareIds = [wifi + "&REV_01", wifi],
            Provider = "Intel", DeviceClass = "Net", DeviceName = "Intel(R) Wi-Fi 6E AX210 160MHz",
            InfName = "oem3.inf", DriverService = "Netwtw14", DeviceErrorCode = 0, IsSigned = true,
            InstalledVersion = "24.80.0.1"
        };
        var scan = new HardwareScanResult { BoardProduct = "PRIME B550M-A", CpuManufacturer = "AuthenticAMD",
            CpuName = "AMD Ryzen 5 5600X 6-Core Processor", Drivers = [psp,ppm,ax] };
        var requests = new List<string>();
        string page = BoardPage, notes = Notes, intel = WifiPage, pspInf = "amdpsp.inf";
        Exception? error = null;
        Task<string> Fetch(string url, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            requests.Add(url);
            if (url == "https://www.intel.com/content/www/us/en/download/19351/windows-10-and-windows-11-wi-fi-drivers-for-intel-wireless-adapters.html")
                return Task.FromResult(intel);
            if (error != null) throw error;
            return url switch
            {
                "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am4/b550.html" => Task.FromResult(page),
                "https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-9-2-3-400.html" => Task.FromResult(notes),
                _ => throw new InvalidOperationException("Unexpected URL or disclosure of local information.")
            };
        }
        IReadOnlyList<OnlineFinding> Scan(int build = 26100, bool x64 = true, CancellationToken token = default)
        {
            requests.Clear();
            return ChipsetDiscovery.ScanAsync(scan, new(build, x64, Fetch), token, inf => inf switch
            {
                "oem1.inf" => pspInf, "oem2.inf" => "amdppkg.inf", "oem3.inf" => "Netwtw6e.INF", _ => null
            }).GetAwaiter().GetResult();
        }
        var result = Scan();
        Require(result.Count(x => x.State == OnlineState.Candidate) == 3, "B550 and AX210 should expose three live component candidates.");
        Require(result.Single(x => x.DeviceId == psp.DeviceId) is { Version: "5.69.0.3", Released: var date }
            && date == new DateOnly(2026,11,7), "Wrong AMD package, date or Windows column.");
        Require(result.Single(x => x.DeviceId == ppm.DeviceId).Version == "8.0.0.71", "Power plan confused with PPM provisioning.");
        Require(result.Single(x => x.DeviceId == ax.DeviceId).Version == "24.92.0.5", "Intel package substituted for driver.");
        Require(requests.Count == 3 && requests.Distinct().Count() == 3 && requests.All(x => !x.Contains("LOCAL_ONLY")
            && !x.Contains("SUBSYS") && !x.Contains("PRIME")), "Unexpected family requests or local identifiers.");
        Require(scan.Drivers.All(x => !x.HasUpdate && !x.CanOpenUpdate), "Metadata changed installation state.");
        page = BoardPage.Replace("Windows 11", "Windows 10");
        result = Scan(19045);
        Require(result.Count(x => x.State == OnlineState.Checked) == 2 && result.Count(x => x.Version != "") == 1,
            "Windows 10 older or equal component promoted.");
        page = BoardPage;
        foreach (var malformed in new[] { "<html/>", Notes.Replace("AMD B550","AMD B650"),
            Notes.Replace("5000 Series", "7000 Series"), Notes.Replace("9.2.3.400","9.2.3.401"),
            Notes.Replace("</table>", ""), Notes.Replace("Windows 11", "Windows 12") })
        {
            notes = malformed;
            Require(Scan().Count(x => x.State == OnlineState.Failed && x.Version == "") == 2,
                "Invalid AMD release, processor, board, table or OS accepted.");
        }
        notes = Notes.Replace("AMD PPM Provisioning File Driver","AMD Provisioning for OEM");
        Require(Scan().Single(x => x.DeviceId == ppm.DeviceId).State == OnlineState.Failed, "OEM provisioning confused with PPM.");
        notes = Notes.Replace("5.69.0.3", "7.0.0.1");
        Require(Scan().Single(x => x.DeviceId == psp.DeviceId).State == OnlineState.Metadata, "Cross-branch PSP proposed.");
        notes = Notes;
        page = BoardPage.Replace("www.amd.com", "example.invalid");
        Require(Scan().Count(x => x.State == OnlineState.Failed) == 2 && requests.Count == 2, "Untrusted notes URL followed.");
        page = BoardPage;
        intel = WifiPage.Replace("24.92.0.5", "24.92.0");
        Require(Scan().Single(x => x.DeviceId == ax.DeviceId).State == OnlineState.Failed, "Invalid Intel INF version.");
        intel = WifiPage.Replace("AX210 (Gig+)", "AX210 (Gig+) Embedded Kit");
        Require(Scan().Single(x => x.DeviceId == ax.DeviceId).State != OnlineState.Candidate, "Intel product variant confused.");
        intel = WifiPage;
        notes = Notes.Replace("<tr><td>AMD PSP Driver", "<tr><td></td><td>AMD PSP Driver");
        Require(Scan().Count(x => x.State == OnlineState.Failed) == 2, "Broken AMD row accepted.");
        notes = Notes.Replace("<tr><td>AMD PSP Driver", "<!-- <tr><td>AMD PSP Driver")
            .Replace("5.69.0.3</td><td></td></tr>", "5.69.0.3</td><td></td></tr> -->");
        Require(Scan().Single(x => x.DeviceId == psp.DeviceId).State == OnlineState.Failed, "Commented AMD release accepted.");
        notes = Notes;
        page = BoardPage.Replace("<article class", "<button>Windows 10 - 32-Bit Edition</button><article class");
        Require(Scan().Count(x => x.State == OnlineState.Failed) == 2, "Crossed an OS section boundary.");
        page = BoardPage;
        ax.HardwareIds.Add(@"PCI\VEN_8086&DEV_2725&SUBSYS_12345678");
        Require(!Scan().Any(x => x.DeviceId == ax.DeviceId), "Contradictory Intel subsystem admitted.");
        ax.HardwareIds.RemoveAt(2);
        intel = WifiPage.Replace("<p>The", "<!-- <p>The").Replace("</ul>", "</ul> -->");
        Require(Scan().Single(x => x.DeviceId == ax.DeviceId).State == OnlineState.Failed, "Commented Intel release accepted.");
        intel = WifiPage;
        foreach (var exception in new Exception[] { new HttpRequestException("offline"), new TimeoutException() })
        {
            error = exception;
            Require(Scan().Count(x => x.State == OnlineState.Failed) == 2 && requests.Count == 2,
                "AMD failure must neither hide Intel nor imply full coverage.");
        }
        error = null;
        try { Scan(token:new CancellationToken(true)); throw new InvalidOperationException("Cancellation lost."); }
        catch (OperationCanceledException) { }
        Require(Scan(x64:false).Count == 0 && requests.Count == 0, "Ineligible architecture queried.");
        pspInf = "other.inf";
        ppm.DriverService = "WrongService";
        ax.HardwareIds = [@"PCI\VEN_8086&DEV_2725&SUBSYS_12345678"];
        Require(!Scan().Any(x => x.State == OnlineState.Candidate) && requests.Count == 0,
            "Wrong installed INF, service or Intel OEM queried.");
        Console.WriteLine("PASS ChipsetDiscovery • AMD/Intel, B550, OS, branch, dates, family privacy, offline and cancellation.");
    }
}

