using System.Text.RegularExpressions;
using static UpdateCenter.Services.OfficialDriverPolicy;
using System.Runtime.InteropServices;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record BoardDeviceRow(string Key, string InfName, string Version, bool NeedsRestart);

internal static class BoardDeviceProfile
{
    private const string Codec = @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16&REV_1005";
    private const string Wifi = @"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00";
    private const string Radio = @"USB\VID_0A12&PID_0001&REV_5276";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private sealed record Rule(string Key, string Hardware, string Name, string Provider, string Class, string Version,
        string[] Compatible);
    // Inclusion needs an exact hardware ID. A compatible ID may only corroborate or veto.
    private static readonly Rule[] Rules =
    [
        new("hdxmsi", Codec, "Realtek High Definition Audio", "Realtek Semiconductor Corp.", "MEDIA", "6.0.9768.1",
            [@"HDAUDIO\FUNC_01&CTLR_VEN_1022&CTLR_DEV_15E3&VEN_10EC&DEV_0897&REV_1005",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&VEN_10EC&DEV_0897&REV_1005", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&REV_1005",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&CTLR_DEV_15E3&VEN_10EC&DEV_0897",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&VEN_10EC&DEV_0897", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&CTLR_DEV_15E3&VEN_10EC",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&VEN_10EC", @"HDAUDIO\FUNC_01&VEN_10EC",
             @"HDAUDIO\FUNC_01&CTLR_VEN_1022&CTLR_DEV_15E3", @"HDAUDIO\FUNC_01&CTLR_VEN_1022",
             @"HDAUDIO\FUNC_01&GF&VEN_10EC&DEV_0897&SUBSYS_1462EE16&REV_1005", @"HDAUDIO\FUNC_01"]),
        new("mtkwl6ex", Wifi, "RZ616 Wi-Fi 6E 160MHz", "MediaTek, Inc.", "Net", "3.4.0.1063",
            [@"PCI\VEN_14C3&DEV_0616&REV_00", @"PCI\VEN_14C3&DEV_0616", @"PCI\VEN_14C3&CC_028000",
             @"PCI\VEN_14C3&CC_0280", @"PCI\VEN_14C3", @"PCI\CC_028000&DT_0", @"PCI\CC_028000",
             @"PCI\CC_0280&DT_0", @"PCI\CC_0280"]),
        new("bth", Radio, "Generic Bluetooth Radio", "Microsoft", "Bluetooth", "10.0.26100.10270",
            [@"USB\COMPAT_VID_0A12&Class_E0&SubClass_01&Prot_01", @"USB\COMPAT_VID_0A12&Class_E0&SubClass_01",
             @"USB\COMPAT_VID_0A12&Class_E0", @"USB\Class_E0&SubClass_01&Prot_01", @"USB\Class_E0&SubClass_01",
             @"USB\Class_E0"])
    ];

    internal static bool Reserved(string id) =>
        id.StartsWith(Wifi[..21]+"&",StringComparison.OrdinalIgnoreCase) || Same(id,Radio[..21]) ||
        id.StartsWith(Radio[..21]+"&",StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<BoardDeviceRow> Capture(HardwareScanResult scan, JsonElement root)
    {
        if (!Same(scan.ComputerModel,"MS-7E16") || !OperatingSystem.IsWindowsVersionAtLeast(10,0,26320)) return [];
        return Inspect(scan,root,Environment.OSVersion.Version.Build,RuntimeInformation.OSArchitecture,
            IntelWiredRelease.Workstation(),OfficialDriverPackageService.ReadActiveInfSha256);
    }

    private static bool Published(string key,string name) => key=="bth" ? Same(name,"bth.inf") :
        Regex.IsMatch(name,@"\Aoem[0-9]{1,10}\.inf\z",Options);

    private static string? ExpectedHash(string key) =>
        key=="bth" ? WindowsRadioPackage.InfHash : BoardDevicePackage.InfHash(key);

    internal static IReadOnlyList<BoardDeviceRow> Inspect(HardwareScanResult scan, JsonElement root, int build,
        Architecture arch, bool client, Func<string,string?> readInf)
    {
        if (build!=26320 || arch!=Architecture.X64 || !client ||
            !Same(scan.ComputerManufacturer,"Micro-Star International Co., Ltd.") || !Same(scan.ComputerModel,"MS-7E16") ||
            !AmdDisplayProfile.Board(root) || !Same(scan.CpuManufacturer,"AuthenticAMD") ||
            !Same(scan.CpuName.Trim(),"AMD Ryzen 7 7800X3D 8-Core Processor")) return [];
        var result=new List<BoardDeviceRow>();
        foreach(var rule in Rules)
        {
            var id=rule.Hardware;
            // Do not infer the Bluetooth radio from the PCI Wi-Fi function, nor the codec from an audio endpoint.
            string family = rule.Key=="hdxmsi" ? @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897" : id[..21];
            bool Related(string candidate) => candidate.StartsWith(family,StringComparison.OrdinalIgnoreCase);
            var devices=scan.Instances.Where(d=>Related(d.DeviceId) || d.HardwareIds.Any(Related) ||
                d.CompatibleIds.Any(Related)).Take(2).ToList();
            if (devices is not [var device] || !device.IsSigned || device.Quantity!=1 ||
                device.IsProcessorOrChipset || device.DeviceErrorCode is not (0 or 14) ||
                !Same(device.DeviceClass,rule.Class) || !Same(device.DeviceName,rule.Name) ||
                !Same(device.Provider,rule.Provider) || device.InstalledVersion!=rule.Version ||
                !Published(rule.Key,device.InfName) || !HardwareMatches(device,id) ||
                !HardwareMatches(device,id[..id.LastIndexOf("&REV_",StringComparison.Ordinal)]) ||
                device.CompatibleIds.Any(x=>!rule.Compatible.Contains(x,StringComparer.OrdinalIgnoreCase))) continue;
            if (rule.Key=="hdxmsi")
            {
                if (device.HardwareIds.Count!=2 ||
                    !Regex.IsMatch(device.DeviceId,@"\A"+Regex.Escape(Codec)+@"\\[^\\\p{C}]{1,256}\z",Options)) continue;
            }
            else if (rule.Key=="bth")
            {
                // In this USB profile the revision is present only in the hardware IDs.
                if (device.HardwareIds.Count!=2 ||
                    !Regex.IsMatch(device.DeviceId,@"\A"+Regex.Escape(Radio[..21])+@"\\[^\\\p{C}]{1,256}\z",Options)) continue;
            }
            else if (OfficialDriverIdentity.Targets(devices,Wifi).Count!=1 ||
                device.HardwareIds.Any(x=>!Same(x,Wifi) && !Same(x,Wifi[..37]) &&
                    !Same(x,Wifi[..21]+"&CC_028000") && !Same(x,Wifi[..21]+"&CC_0280"))) continue;

            try
            {
                if (Same(readInf(device.InfName),ExpectedHash(rule.Key)))
                    result.Add(new(rule.Key,device.InfName,device.InstalledVersion,device.DeviceErrorCode==14));
            }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or System.Security.Cryptography.CryptographicException)
            {
                // A missing file invalidates only this component.
            }
        }
        return result;
    }

    internal static bool VerifyFiles(BoardDeviceRow row,CancellationToken token) =>
        CheckBinding(row,Path.Combine(Environment.SystemDirectory,"DriverStore","FileRepository"),
            AmdDisplayProfile.StoreInf,OfficialDriverPackageService.ReadActiveInfSha256,
            (key,folder,ct)=>key=="bth" ? WindowsRadioPackage.Verify(folder,ct) : BoardDevicePackage.Verify(key,folder,ct),token);

    internal static bool CheckBinding(BoardDeviceRow row, string repository, Func<string,string?> resolve,
        Func<string,string?> readInf, Func<string,string,CancellationToken,bool> verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (row.NeedsRestart || !Rules.Any(r=>r.Key==row.Key && r.Version==row.Version) ||
            !Published(row.Key,row.InfName) || ExpectedHash(row.Key) is not string digest ||
            !Same(readInf(row.InfName),digest)) return false;
        string? path=resolve(row.InfName);
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !Same(Path.GetFileName(path),row.Key+".inf") || Path.GetDirectoryName(path) is not string directory ||
            !Same(Path.GetDirectoryName(directory),repository) ||
            !Regex.IsMatch(Path.GetFileName(directory),@"\A"+Regex.Escape(row.Key)+@"\.inf_amd64_[0-9a-f]{16}\z",Options))
            return false;
        if (!verify(row.Key,directory,token)) return false;
        token.ThrowIfCancellationRequested();
        return Same(resolve(row.InfName),path) && Same(readInf(row.InfName),digest);
    }
}
