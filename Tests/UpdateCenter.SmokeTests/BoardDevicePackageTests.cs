using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Services;

internal static class BoardDevicePackageTests
{
    internal static void Run(string root)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() &&
            Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory), "N", out _), "Expected an isolated GUID root.");

        // A catalog proof is local to one package, not the whole audio stack or a future update.
        const string codec = @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16";
        var audio = CheckPackage(root, "hdxmsi", "MEDIA", "Realtek Semiconductor Corp.", "6.0.9768.1", "HDXRT.CAT");
        audio("Manufacturer", "%MfgName%", "AzaliaManufacturerID,NTamd64.10.0...16299");
        audio("AzaliaManufacturerID.NTamd64.10.0...16299", "\"Realtek High Definition Audio\"", "IntcAzAudModel," + codec);
        audio("IntcAzAudModel.NTamd64.Services", "AddService", "IntcAzAudAddService,0x00000002,IntcAzAudServiceInstall");
        audio("IntcAzAudServiceInstall", "ServiceBinary", @"%10%\system32\drivers\RTKVHD64.sys");

        var ext = CheckPackage(root, "hdx_msiext_rtk", "Extension", "Realtek Semiconductor Corp.", "6.0.9768.1", "HDXRTExt.cat");
        ext("Version", "ExtensionId", "{C3A63EDD-2D27-4B66-B155-5E94B43D926A}");
        ext("Manufacturer", "%MfgName%", "DeviceExtensions,NTamd64.10.0...16299");
        ext("DeviceExtensions.NTamd64.10.0...16299", "%Device.ExtensionDesc%", "DeviceExtension_Install," + codec);
        foreach (var (component, id) in new[] { ("APO","AID_0001"), ("SRV","SID_0001"), ("HSA","HID_0001") })
        {
            ext("DeviceExtension_Install.Components", "AddComponent", $"Realtek{component},,Realtek{component}_Install");
            ext($"Realtek{component}_Install", "ComponentIDs", $"VEN_10EC&{id}");
        }
        var apo = CheckPackage(root, "realtekapo", "AudioProcessingObject", "Realtek", "13.0.6000.1905", "RealtekAPO.cat");
        apo("ApoComponents.NTamd64.10.0...22000", "%Apo.ComponentDesc%", @"ApoComponent_Install,SWC\VEN_10EC&AID_0001");
        var service = CheckPackage(root, "realtekservice", "SoftwareComponent", "Realtek", "1.0.1061.0", "RealtekService.cat");
        service("SrvComponents.NTamd64.10.0...22000", "%Srv.ComponentDesc%", @"SrvComponent_HCR_Install,SWC\VEN_10EC&SID_0001");
        service("Realtek_Service_Install", "ServiceBinary", @"%13%\RtkAudUService64.exe");
        var hsa = CheckPackage(root, "realtekhsa", "SoftwareComponent", "Realtek", "11.0.6000.399", "RealtekHSA.cat");
        hsa("HsaComponents.NTamd64.10.0...15063", "%Hsa.ComponentDesc%", @"HsaComponent_Install,SWC\VEN_10EC&HID_0001");
        hsa("HsaComponent_Install.Software", "AddSoftware", "RealtekAudioControl,,Realtek_Audio_Control_Install");
        hsa("Realtek_Audio_Control_Install", "SoftwareID", "pfn://RealtekSemiconductorCorp.RealtekAudioControl_dt26b99r8h8gj");
        Console.WriteLine("PASS MSI codec and extension match SUBSYS_1462EE16 without REV. APO, service and HSA declarations only.");
        var wifi = CheckPackage(root, "mtkwl6ex", "Net", "MediaTek, Inc.", "3.4.0.1063", "mtkwl6ex.cat");
        wifi("Manufacturer", "%MediaTek%", "MediaTek,NTAMD64.10.0...16299");
        wifi("MediaTek.NTAMD64.10.0...16299", "%RZ616.DeviceDescExA%", @"AMD7922_DEFAULT.ndi,PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3");
        wifi("Strings", "RZ616.DeviceDescExA", "\"RZ616 Wi-Fi 6E 160MHz\"");
        wifi("AMD7922_DEFAULT.ndi.NT.Services", "AddService", "%ServiceName%,2,Generic.Service,common.EventLog");
        wifi("Generic.Service", "ServiceBinary", @"%13%\mtkwl6ex.sys");
        Console.WriteLine("PASS RZ616 Wi-Fi model, subsystem without REV and service. No Bluetooth inference.");

        const string key = "mtkwl6ex";
        string source = Path.Combine(root, key);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            BoardDevicePackage.Verify(key, source, cancelled.Token);
            throw new InvalidOperationException("Cancellation ignored.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }
        foreach (var invalid in new[] { "", ".", @"\\server.invalid\share", @"\\?\" + source,
                     source + ":stream", Path.Combine(source, ".") })
            Check(!BoardDevicePackage.Verify(key, invalid, default), "Unsafe directory path accepted.");
        foreach (var invalid in new[] { "", "MTKWL6EX", @"..\mtkwl6ex", "bth", "nvaudio" })
            Check(BoardDevicePackage.InfHash(invalid) == null && !BoardDevicePackage.Verify(invalid, source, default),
                "Unknown identity admitted.");
        Check(!BoardDevicePackage.Verify("hdxmsi", source, default), "Interchanged audio and Wi-Fi packages.");

        var temp = Path.Combine(AppPaths.DataDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string FileAt(string extension) => Path.Combine(temp, key + extension);
        void Copy(string extension) => File.Copy(Path.Combine(source, key + extension), FileAt(extension));
        try
        {
            Copy(".inf");
            Copy(".cat");
            Check(!BoardDevicePackage.Verify(key, temp, default), "Missing SYS accepted.");
            Copy(".sys");
            Check(BoardDevicePackage.Verify(key, temp, default), "Unaltered copy failed verification.");
            foreach (var extension in new[] { ".inf", ".sys", ".cat" })
            {
                var path = FileAt(extension);
                var content = File.ReadAllBytes(path);
                content[0] ^= 1;
                File.WriteAllBytes(path, content);
                Check(!BoardDevicePackage.Verify(key, temp, default), $"Altered {extension} accepted.");
                content[0] ^= 1;
                File.WriteAllBytes(path, content);
            }
        }
        finally
        {
            foreach (var extension in new[] { ".inf", ".sys", ".cat" }) File.Delete(FileAt(extension));
            Directory.Delete(temp);
        }
        Console.WriteLine("PASS cancellation, invalid paths/keys, device swap, missing SYS, altered INF/SYS/CAT of equal size.");
    }

    private static Action<string,string,string> CheckPackage(string root, string key, string deviceClass,
        string company, string version, string catalog)
    {
        var directory = Path.Combine(root, key);
        Check(BoardDevicePackage.Verify(key, directory, default), $"Unverified package {key}.");
        var file = Path.Combine(directory, key + ".inf");
        var data = File.ReadAllBytes(file);
        Check(Convert.ToHexString(SHA256.HashData(data)) == BoardDevicePackage.InfHash(key), "Wrong INF digest.");
        var text = data.AsSpan().StartsWith(Encoding.Unicode.Preamble)
            ? Encoding.Unicode.GetString(data[2..]) : Encoding.Latin1.GetString(data);
        var lines = text.Split('\n').Select(l => l.Split(';', 2)[0].Trim()).ToArray();
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        IEnumerable<string> Values(string section, string field) => lines.SkipWhile(l => !Same(l, "[" + section + "]")).Skip(1)
            .TakeWhile(l => !l.StartsWith('[')).Select(l => l.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(pair => pair.Length == 2 && Same(pair[0], field)).Select(pair => pair[1]);
        string Value(string section, string field) => Values(section, field).Single();
        string provider = Value("Version", "Provider").Trim('%');
        Check(Value("Strings", provider).Trim('"') == company && Same(Value("Version", "Class"), deviceClass) &&
            Same(Value("Version", "CatalogFile"), catalog) &&
            Version.Parse(Value("Version", "DriverVer").Split(',')[1].Trim()) == Version.Parse(version),
            $"Version/provider/class mismatch for {key}.");
        Console.WriteLine($"PASS {key} {version}, pinned SHA-256, Microsoft WHCP " +
            (key is "hdxmsi" or "mtkwl6ex" ? "INF and SYS." : "INF only."));
        static string Normalize(string value) => string.Join(",", value.Split(',', StringSplitOptions.TrimEntries));
        return (section, field, expected) => Check(Values(section, field).Count(value => Same(Normalize(value), expected)) == 1,
            $"Missing or ambiguous [{section}] {field} = {expected} in {key}.");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
