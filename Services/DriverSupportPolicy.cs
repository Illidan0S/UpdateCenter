using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

// Browser destinations are deliberately stricter than the feeds used by discovery.
// Never accept the download field, a URL from a manifest, or a device instance ID.
internal static class DriverSupportPolicy
{
    internal const string NvidiaApp = "https://www.nvidia.com/en-us/software/nvidia-app/";
    internal const string AdrenalinPage = "https://www.amd.com/en/products/software/adrenalin.html";
    internal const string GHubPage = "https://www.logitechg.com/en-us/software/ghub";
    internal static VendorApplication? ApplicationFor(string url) => url switch
    {
        NvidiaApp => VendorApplication.Nvidia,
        AdrenalinPage => VendorApplication.Adrenalin,
        GHubPage => VendorApplication.GHub,
        _ => null
    };
    internal static bool IsGHubDevice(DriverInventoryItem row) =>
        !row.ConflictingIdentity && !row.IsUnbound && row.Provider.Equals("Logitech",StringComparison.OrdinalIgnoreCase) &&
        row.HardwareIds.Any(x=>x.StartsWith(@"LGHUBDEVICE\VID_046D&PID_",StringComparison.OrdinalIgnoreCase) ||
            x.Equals(@"ROOT\LGHUBVirtualBus",StringComparison.OrdinalIgnoreCase));
    internal const string MsiBoard = "https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support";
    internal const string WifiReference = "https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=18130bb5-2ffd-4b10-b9a3-1cd04bfcabf3";
    private const string Search = "https://www.catalog.update.microsoft.com/Search.aspx?q=";
    private const string Notes = "https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-";
    private const string Chipsets = "https://www.amd.com/en/support/downloads/drivers.html/chipsets/";
    private const string Intel = "https://www.intel.com/content/www/us/en/";
    private const string Wifi = @"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00";
    private const string PublicId = @"(?:PCI\\VEN_[0-9A-F]{4}|HDAUDIO\\FUNC_01&VEN_[0-9A-F]{4})&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}";
    private static readonly Dictionary<string,string> Oem = new(StringComparer.Ordinal)
    {
        [MsiBoard]="MSI X670E Gaming Plus WiFi",
        ["https://www.msi.com/support/download/"]="MSI",
        ["https://www.asus.com/support/download-center/"]="ASUS",
        ["https://www.gigabyte.com/Support/Consumer/Download"]="GIGABYTE",
        ["https://www.dell.com/support/home/drivers"]="Dell",
        ["https://support.hp.com/drivers"]="HP",
        ["https://pcsupport.lenovo.com/"]="Lenovo",
        ["https://www.acer.com/support/drivers-and-manuals"]="Acer"
    };
    private static readonly Dictionary<string,string> Pages = new(StringComparer.Ordinal)
    {
        [NvidiaApp]="NVIDIA App",
        ["https://www.nvidia.com/en-us/drivers/"]="NVIDIA",
        ["https://www.nvidia.com/en-us/geforce/drivers/"]="NVIDIA GeForce",
        ["https://www.amd.com/en/products/software/adrenalin.html"]="AMD Adrenalin",
        ["https://www.amd.com/en/support/downloads/drivers.html/processors/ryzen/ryzen-7000-series/amd-ryzen-7-7800x3d.html"]="AMD Ryzen 7 7800X3D",
        ["https://www.amd.com/en/support/download/drivers.html"]="AMD",
        [Intel+"support/detect.html"]="Intel DSA",
        [Intel+"download-center/home.html"]="Intel",
        [Intel+"support/products/80939/graphics.html"]="Intel Graphics",
        [Intel+"download/915475/intel-wireless-wi-fi-drivers-for-intel-wi-fi-6-ax200.html"]="Intel AX200",
        [Intel+"download/19351/windows-10-and-windows-11-wi-fi-drivers-for-intel-wireless-adapters.html"]="Intel Wi-Fi",
        [IntelWifiProfile.ReleasePage]="Intel Wi-Fi",
        [IntelEthernetProfile.Page]="Intel Ethernet",
        [IntelBluetoothProfile.Page]="Intel Bluetooth",
        [Intel+"download/18293/intel-network-adapter-driver-for-windows-10.html"]="Intel Ethernet",
        ["https://www.realtek.com/Download/List?cate_id=584"]="Realtek PCIe",
        ["https://www.realtek.com/Download/List?cate_id=585"]="Realtek USB",
        ["https://www.realtek.com/Download/Index"]="Realtek",
        ["https://epson.com/Support/sl/s"]="Epson",
        ["https://www.epson.it/it_IT/support"]="Epson Italia",
        ["https://www.epson.it/it_IT/support/sc/epson-workforce-wf-2760dwf/s/s1476"]="Epson WF-2760",
        ["https://www.logitechg.com/en-us/software/ghub"]="Logitech G HUB",
        ["https://support.logi.com/hc/it/articles/360025298133-Logitech-G-HUB"]="Logitech G HUB",
        ["https://support.logi.com/hc/it"]="Logitech",
        ["https://vb-audio.com/Cable/"]="VB-Audio",
        [WifiReference]="Microsoft Update Catalog",
        [RealtekEthernetProfile.Page]="Microsoft Update Catalog"
    };
    private static readonly HttpClient BrowserCheck = new(new SocketsHttpHandler
    {
        AllowAutoRedirect=false, UseCookies=false, ConnectTimeout=TimeSpan.FromSeconds(5),
        PooledConnectionLifetime=TimeSpan.FromMinutes(3)
    });
    private static bool Is(string text,string pattern) => Regex.IsMatch(text,@"\A(?:"+pattern+@")\z",RegexOptions.CultureInvariant);

    internal static bool Allowed(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length>320) return false;
        if (Pages.ContainsKey(url) || Oem.ContainsKey(url)) return true;
        if (url.StartsWith(Chipsets,StringComparison.Ordinal))
            return Is(url[Chipsets.Length..],@"am5/(?:x870e?|b850|b840|x670e?|b650e?)\.html|am4/(?:x570|b550|a520|x470|b450|x370|b350|a320)\.html");
        if (url.StartsWith(Notes,StringComparison.Ordinal))
            return Is(url[Notes.Length..],@"[0-9]{1,5}(?:-[0-9]{1,5}){3}\.html");
        if (!url.StartsWith(Search,StringComparison.Ordinal)) return false;
        var id=Uri.UnescapeDataString(url[Search.Length..]);
        return Is(id,PublicId) && url==Search+Uri.EscapeDataString(id);
    }

    internal static string? CatalogSearch(DriverInventoryItem row)
    {
        if (row.ConflictingIdentity || row.DeviceClass.ToUpperInvariant() is not
            ("NET" or "MEDIA" or "SECURITYDEVICES" or "SYSTEM" or "BLUETOOTH")) return null;
        var ids = row.HardwareIds.Select(x=>Regex.Match(x.ToUpperInvariant(),
            @"\A("+PublicId+@")(?:&REV_[0-9A-F]{2,4})?\z",RegexOptions.CultureInvariant))
            .Where(m=>m.Success).Select(m=>m.Groups[1].Value).Distinct().ToArray();
        if (ids is not [var id] || !Is(row.DeviceId.ToUpperInvariant(),
            Regex.Escape(id)+@"(?:&REV_[0-9A-F]{2,4})?\\[^\\\p{C}]{1,256}")) return null;
        return Search+Uri.EscapeDataString(id);
    }

    // Only the pinned, signed board profile can surface this dated manual reference.
    // The catalog entry lists the subsystem but no revision. It never becomes an offer.
    internal static bool HasMsiReference(DriverInventoryItem row) =>
        !row.HasUpdate && row.ProfileKey=="mtkwl6ex" && row.IsSigned && !row.IsUnbound && !row.ConflictingIdentity &&
        row.DeviceErrorCode==0 && row.InstalledVersion=="3.4.0.1063" &&
        row.DeviceClass.Equals("Net",StringComparison.OrdinalIgnoreCase) &&
        row.HardwareIds.Contains(Wifi,StringComparer.OrdinalIgnoreCase) &&
        row.HardwareIds.Contains(Wifi[..^7],StringComparer.OrdinalIgnoreCase) &&
        row.DeviceId.StartsWith(Wifi+@"\",StringComparison.OrdinalIgnoreCase);

    internal static void Capture(HardwareScanResult scan, DriverInventoryItem row, string? graphics,
        IReadOnlyList<OnlineFinding> sources)
    {
        var links=new List<string>();
        void Add(string? url)
        {
            if (url!=null && Allowed(url) && !links.Contains(url)) links.Add(url);
        }
        if (graphics!=null)
        {
            Add(graphics switch
            {
                "NVIDIA App"=>NvidiaApp,
                "NVIDIA"=>"https://www.nvidia.com/en-us/drivers/",
                "AMD Adrenalin"=>"https://www.amd.com/en/products/software/adrenalin.html",
                "Intel DSA"=>Intel+"support/detect.html",
                _=>null
            });
        }
        else
        {
            if (sources.Any(x=>x.Source=="AMD Chipset" && x.DeviceId==row.DeviceId))
                Add(ChipsetDiscovery.PlatformPage(scan));
            bool msi=HasMsiReference(row);
            if (msi) { Add(WifiReference); Add(MsiBoard); }
            foreach (var f in sources.Where(x=>x.DeviceId==row.DeviceId && x.State==OnlineState.Candidate))
                if (!f.Url.StartsWith(Notes,StringComparison.Ordinal) && f.Url!=WifiReference) Add(f.Url);
            if (row.DeviceClass.ToUpperInvariant() is "PRINTQUEUE" or "PRINTER" or "IMAGE" or "SOFTWAREDEVICE" &&
                Regex.IsMatch(row.DeviceName,@"\bEPSON(?:\d{3,5})?\b.*\bWF[- ]?2760(?:DWF)?\b",RegexOptions.IgnoreCase))
                Add("https://www.epson.it/it_IT/support/sc/epson-workforce-wf-2760dwf/s/s1476");
            foreach (var link in row.SupportLinks)
            {
                if (link.IsInstalledApplication || link.Url==WifiReference || link.Url==RealtekEthernetProfile.Page ||
                    link.Url.StartsWith(Search,StringComparison.Ordinal)) continue;
                Add(link.Url);
            }
            if (links.Count==0 && row.Assessment is DriverAssessment.Review or DriverAssessment.Incomplete or DriverAssessment.Candidate &&
                (row.DeviceId.StartsWith(@"PCI\",StringComparison.OrdinalIgnoreCase) ||
                 row.DeviceId.StartsWith(@"ACPI\",StringComparison.OrdinalIgnoreCase) ||
                 row.DeviceId.StartsWith(@"HDAUDIO\",StringComparison.OrdinalIgnoreCase)))
                Add(scan.VendorTools.FirstOrDefault(x=>Oem.ContainsKey(x.Url))?.Url);
            Add(CatalogSearch(row));
        }
        row.SupportPages=links.AsReadOnly();
        row.VerifiedApplications=scan.VerifiedApplications;
        row.VendorTool=graphics switch
        {
            "NVIDIA App"=>VendorApplication.Nvidia,
            "AMD Adrenalin"=>VendorApplication.Adrenalin,
            null when IsGHubDevice(row)=>VendorApplication.GHub,
            _=>null
        };
    }

    internal static IReadOnlyList<VendorSupportItem> ForRow(DriverInventoryItem row)
    {
        if (row.ConflictingIdentity || row.DeviceId.Length==0) return [];
        var result=new List<VendorSupportItem>();
        foreach (var url in row.SupportPages)
        {
            if (!Allowed(url) || (url==WifiReference && !HasMsiReference(row)) ||
                (url.StartsWith(Search,StringComparison.Ordinal) && url!=CatalogSearch(row))) continue;
            bool notes=url.StartsWith(Notes,StringComparison.Ordinal);
            bool search=url.StartsWith(Search,StringComparison.Ordinal);
            bool chipset=url.StartsWith(Chipsets,StringComparison.Ordinal);
            bool gpu=row.Assessment==DriverAssessment.Managed;
            string name=chipset ? "AMD "+url.Split('/')[^1].Split('.')[0].ToUpperInvariant() :
                notes ? Text("Note AMD","AMD notes") : search ? "Microsoft Update Catalog" :
                Oem.TryGetValue(url,out var oem) ? oem : Pages[url];
            var action=search ? Text("Cerca nel Catalogo Microsoft","Search Microsoft Catalog") :
                url==WifiReference ? Text("Scheda MSI su Microsoft","MSI entry on Microsoft") :
                notes ? name : gpu ? Text($"Pagina di {name}",$"{name} website") :
                Text($"Supporto {name}",$"{name} support");
            var description=gpu ? Text($"Verifica il pacchetto grafico con {name}. I componenti associati si aggiornano insieme.",
                    $"Check the graphics package with {name}. Related components are updated together.") :
                search ? Text("Ricerca manuale per ID hardware del modello. Compatibilità da confermare.",
                    "Manual search by model hardware ID. Compatibility needs confirmation.") :
                url==WifiReference ? Text("MSI segnala 3.6.0.1434, versione non confermata per questa revisione.",
                    "MSI lists 3.6.0.1434, version unconfirmed for this revision.") :
                row.Assessment==DriverAssessment.Candidate ?
                    Text("Controllo manuale sulla pagina ufficiale. Compatibilità e versione da confermare.",
                         "Check the official page manually. Compatibility and version need confirmation.") :
                    Text("Pagina di supporto, versione non confermata.","Support page, version unconfirmed.");
            result.Add(new() { Name=name, Url=url, SourceLabel=name, ActionLabel=action+" ↗", Description=description,
                Tool=ApplicationFor(url)==row.VendorTool ? row.VendorTool : null, Applications=row.VerifiedApplications });
        }
        return result;
    }

    internal const string WindowsOptions="ms-settings:windowsupdate-optionalupdates";
    internal static VendorSupportItem? Advanced(VendorSupportItem item,HashSet<VendorApplication>? verified=null)
    {
        if (!string.IsNullOrWhiteSpace(item.ApplicationPath) && item.Url!="https://www.nvidia.com/en-us/geforce/drivers/") return null;
        var page=item.Url switch
        {
            "https://www.nvidia.com/en-us/geforce/drivers/" when item.Tool==VendorApplication.Nvidia || item.IsInstalledApplication => NvidiaApp,
            "https://www.amd.com/en/support/download/drivers.html" when item.Tool==VendorApplication.Adrenalin => AdrenalinPage,
            "https://support.logi.com/hc/it/articles/360025298133-Logitech-G-HUB" when item.Tool==VendorApplication.GHub => GHubPage,
            _=>item.Url
        };
        if (ApplicationFor(page) is { } app)
            return new VendorSupportItem
            {
                Name=VendorApplications.Name(app), Url=page, Tool=app, Applications=verified ?? [],
                SourceLabel=app switch { VendorApplication.Nvidia=>"NVIDIA", VendorApplication.GHub=>"Logitech", _=>"AMD" }
            };
        return item.Url==WindowsOptions || Allowed(item.Url) ? item : null;
    }

    // Never follow a redirect, pass credentials or buffer a driver. A browser can
    // still navigate independently once the user has left the application.
    internal static async Task<bool> CheckPageAsync(string url, CancellationToken token, HttpClient? client=null)
    {
        if (!Allowed(url)) return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("UpdateCenter/2.1.2");
            request.Headers.Accept.ParseAdd("text/html, application/xhtml+xml");
            using var response=await (client??BrowserCheck).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,
                limit.Token).ConfigureAwait(false);
            return !limit.IsCancellationRequested && response.StatusCode==HttpStatusCode.OK &&
                response.RequestMessage?.RequestUri?.OriginalString==url &&
                response.Headers.Location==null && !response.Headers.Contains("Refresh") &&
                response.Content.Headers.ContentDisposition==null &&
                response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is "text/html" or "application/xhtml+xml";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (HttpRequestException) { return false; }
    }
}
