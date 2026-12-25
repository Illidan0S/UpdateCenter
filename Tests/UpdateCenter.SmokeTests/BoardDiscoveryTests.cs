using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class BoardDiscoveryTests
{
    private const string Realtek = "https://www.realtek.com/Download/List?cate_id=584";
    private const string Catalog = "https://download.lenovo.com/catalog/21D2_Win11.xml";
    private const string Descriptor = "https://download.lenovo.com/pccbbs/mobiles/n3gw420p_2_.xml";
    private const string Wifi = @"PCI\VEN_14C3&DEV_0616&SUBSYS_E0C717AA";
    private const string Ethernet = @"PCI\VEN_10EC&DEV_8125&SUBSYS_7E161462";
    private const string Radio = @"USB\VID_0E8D&PID_0616&MI_00";

    // Reduced from Realtek category 584 and Lenovo's 21D2 Windows 11 metadata, 2026-12-24.
    private const string Pcie = """
        <h1 class="page-title" id="downloadTitle">Realtek PCIe FE / GbE / 2.5GbE / 5G / 10G Family Controller Software</h1>
        <div class="col" id="downloadDescription"><p><span>&nbsp; RTL8125 / RTL8125B(G) / RTL8125D</span></p></div>
        <div class="rows items" id="downloadItems"><h2 class="title">Windows</h2>
        <table class="table"><tbody>
        <tr><td class="download-cell"><a>Link</a></td><td>Win11 Auto Installation Program (NetAdapterCx) - Not Support Power Saving</td><td>11.034.20</td><td>2026/12/23</td><td>3 MB</td></tr>
        <tr><td class="download-cell"><a>Link</a></td><td>Win11 Auto Installation Program (NetAdapterCx)</td><td>11.034.50</td><td>2026/12/23</td><td>3 MB</td></tr>
        <tr><td class="download-cell"><a>Link</a></td><td>Win10/Win11 Auto Installation Program (NDIS)</td><td>10.80.50</td><td>2026/10/05</td><td>5 MB</td></tr>
        </tbody></table></div>
        """;
    private const string Lenovo = """
        <Package name="WLAN_N3GW4" id="n3gw420p" version="26.40.2.589" hide="False">
          <Title default="EN"><Desc id="EN">RZ616 Wireless LAN Driver - 11</Desc></Title>
          <DetectVersion type="Inf"><_PnPID><![CDATA[PCI\VEN_14C3&DEV_0616&SUBSYS_E0C717AA]]></_PnPID></DetectVersion>
          <Vendor>Lenovo</Vendor><ReleaseDate>2026-11-20</ReleaseDate><PackageType type="2"/>
          <DetectInstall><_Driver><HardwareID><![CDATA[PCI\VEN_14C3&DEV_0616&SUBSYS_E0C717AA]]></HardwareID>
            <Date>2026-09-28</Date><Version>26.040.2.0589^</Version></_Driver></DetectInstall>
          <Dependencies><And><_Bios><Level>*</Level><Level>N3GET*</Level></_Bios><_OS><OS>WIN11</OS></_OS>
          <Or><_PnPID><![CDATA[PCI\VEN_14C3&DEV_0616&SUBSYS_E0C717AA]]></_PnPID></Or></And></Dependencies>
        </Package>
        """;

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException("BoardDiscovery: " + error);
    }

    private static DriverInventoryItem Device(string id, string version, string provider, string name, string kind = "Net") =>
        new() { DeviceId = id + @"\LOCAL-INSTANCE", DeviceClass = kind, HardwareIds = [id], DeviceName = name,
            IsSigned = true, Provider = provider, InstalledVersion = version, InfName = "oem8.inf", DeviceErrorCode = 0 };

    private static IReadOnlyList<OnlineFinding> Search(HardwareScanResult pc, Func<string, string> metadata,
        int build = 26100, bool x64 = true, CancellationToken token = default) =>
        BoardDiscovery.ScanAsync(pc, new OnlineContext(build, x64, (url, _) => Task.FromResult(metadata(url))), token)
            .GetAwaiter().GetResult();

    internal static void Run()
    {
        var eth = Device(Ethernet, "10.54.1111.2021", "Realtek", "Realtek Gaming 2.5GbE");
        var lan = new HardwareScanResult { Drivers = [eth] };
        string Page(string url) => url == Realtek ? Pcie : throw new InvalidOperationException("Unrequested device");
        var current = Search(lan, Page);
        Require(current is [{ State: OnlineState.Metadata, Version: "", Url: Realtek }] &&
            current[0].Detail.Contains("10.80.50") && current[0].Detail.Contains("11.034.50") &&
            current[0].Detail.Contains("NDIS") && current[0].Detail.Contains("NetAdapterCx") &&
            !current[0].Detail.Contains("11.034.20"), "PCIe package branches must stay separate from INF versions");
        var other = Search(lan, _ => Pcie.Replace("10.80.50", "10.95.70"), 19045);
        Require(other is [{ State: OnlineState.Metadata }] && other[0].Detail.Contains("10.95.70") &&
            !other[0].Detail.Contains("11.034.50"), "Windows 10 must exclude Windows 11 releases");
        foreach (var broken in new[] { "<html>denied", Pcie.Replace("</table>", ""), Pcie.Replace("RTL8125", "RTL8126"),
            Pcie.Replace("2026/10/05", "bogus"), Pcie.Replace("NDIS", "NDIS<script>") })
            Require(Search(lan, _ => broken) is [{ State: OnlineState.Failed }], "Invalid Realtek table");
        Require(Search(lan, _ => throw new TimeoutException()) is [{ State: OnlineState.Failed }], "Timeout");
        Require(Search(lan, _ => throw new HttpRequestException()) is [{ State: OnlineState.Failed }], "Offline");
        Require(Search(lan, _ => throw new InvalidOperationException(), x64: false).Count == 0, "Architecture");
        var foreign = Device(@"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3", "3.4.0.1063", "MediaTek, Inc.", "RZ616 Wi-Fi");
        var usb = Device(@"USB\VID_0A12&PID_0001", "10.0.1.1", "Microsoft", "Generic Bluetooth Radio", "Bluetooth");
        var msi = new HardwareScanResult { ComputerManufacturer = "Micro-Star International Co., Ltd.",
            BoardManufacturer = "Micro-Star International Co., Ltd.", Drivers = [foreign, usb] };
        Require(Search(msi, _ => throw new InvalidOperationException("MSI 403")) is
            [{ State: OnlineState.Manual, DeviceId: var id }] && id == foreign.DeviceId, "MSI guidance must exclude the generic radio");

        var wifi = Device(Wifi, "26.40.2.500", "MediaTek, Inc.", "RZ616 Wi-Fi 6E");
        var laptop = new HardwareScanResult { ComputerManufacturer = "LENOVO", ComputerModel = "21D2CTO1WW", Drivers = [wifi] };
        IReadOnlyList<OnlineFinding> LenovoScan(string xml, string family = "Networking Wireless LAN", string url = Descriptor,
            string? hash = null, int build = 26100)
        {
            hash ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
            string index = $"""<packages count="1"><package><location>{url}</location><category>{family}</category><oslangs/><checksum type="sha256">{hash}</checksum></package></packages>""";
            return Search(laptop, request => request switch
            {
                Catalog => index, Descriptor => xml, _ => throw new InvalidOperationException("Unexpected outgoing data")
            }, build);
        }
        var result = LenovoScan(Lenovo);
        Require(result is [{ State: OnlineState.Candidate, Version: "26.40.2.589" }] &&
            result[0].Released == new DateOnly(2026, 11, 20) && !wifi.HasUpdate && !wifi.CanOpenUpdate, "Exact OEM ID, INF and release");
        Require(LenovoScan(Lenovo.Replace("26.040.2.0589", "26.040.3.0005").Replace("26.40.2.589", "90.1.2.3"))
            is [{ State: OnlineState.Candidate, Version: "26.40.3.5" }], "Use dated INF detection, never the package number");
        Require(LenovoScan(Lenovo.Replace("26.040.2.0589", "26.040.2.0490")) is [{ State: OnlineState.Checked, Version: "" }],
            "Do not offer older INF from a higher package");
        foreach (string unsuitable in new[] { Lenovo.Replace("E0C717AA", "123417AA"), Lenovo.Replace("WIN11", "WIN10"),
            Lenovo.Replace("26.040.2.0589", "30.010.2.0589"), Lenovo.Replace("_Driver", "_App"), Lenovo.Replace("Inf", "Reg"),
            Lenovo.Replace("<_OS>", "<_Restrict/><_OS>"), Lenovo.Replace("type=\"2\"", "type=\"3\"") })
            Require(LenovoScan(unsuitable) is [{ State: OnlineState.Metadata, Version: "" }], "Reject unrelated package or unsupported prerequisites");
        wifi.DriverService = "otherdriver";
        Require(LenovoScan(Lenovo) is [{ State: OnlineState.Metadata }], "Reject conflicting service");
        wifi.DriverService = "mtkwlex";
        Require(LenovoScan(Lenovo.Replace("</Dependencies>", "<Not/></Dependencies>")) is [{ State: OnlineState.Metadata }],
            "Do not ignore prerequisites outside the supported conjunction");
        Require(LenovoScan(Lenovo.Replace("</_Driver>", "<Command/></_Driver>")) is [{ State: OnlineState.Metadata }],
            "Do not interpret unknown INF detector rules");
        Require(LenovoScan(Lenovo, build: 19045).Count == 0, "No cross-platform query");
        Require(LenovoScan(Lenovo, url: "https://download.lenovo.com.attacker.invalid/a.xml") is [{ State: OnlineState.Failed }], "Descriptor host");
        Require(LenovoScan(Lenovo, hash: new string('A', 64)) is [{ State: OnlineState.Failed }], "Descriptor checksum");
        Require(LenovoScan("<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///never'>]><a>&x;</a>") is [{ State: OnlineState.Failed }], "No DTD");
        laptop.Drivers = [Device(Radio, "26.40.2.112", "MediaTek, Inc.", "RZ616 Bluetooth", "Bluetooth"), usb];
        Require(LenovoScan(Lenovo.Replace(Wifi, Radio).Replace("Wireless LAN", "Bluetooth"), "Bluetooth and Modem")
            is [{ State: OnlineState.Candidate, DeviceId: var matched }] && matched != usb.DeviceId, "Radio matched independently");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { Search(lan, _ => throw new InvalidOperationException(), token: cts.Token); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Cancelled discovery continued");
    }
}
