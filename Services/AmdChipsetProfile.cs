using Microsoft.Win32;
using System.Text.RegularExpressions;
using static UpdateCenter.Services.OfficialDriverPolicy;
using System.Runtime.InteropServices;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record AmdChipsetRow(string Key, string Name, string Installed, string Reference,
    string InfName, int Count, bool NeedsRestart)
{
    internal bool Newer => Version.Parse(Reference) > Version.Parse(Installed);
}

internal sealed record AmdChipsetSnapshot(string? Bundle, IReadOnlyList<AmdChipsetRow> Rows);

internal static class AmdChipsetProfile
{
    private const string Amd = "Advanced Micro Devices, Inc.";
    private const string Io = "Advanced Micro Devices, Inc";
    private const string Sm = @"PCI\VEN_1022&DEV_790B&SUBSYS_7E161462&REV_71";
    private const string Psp = @"PCI\VEN_1022&DEV_1649&SUBSYS_7E161462&REV_00";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private sealed record Component(string Key, string Label, string Hardware, string Name, string Provider,
        string Installed, string Reference, int Count=1);

    // Per-component Windows 11 versions from AMD release 8.11.26.148. The bundle number is never
    // compared to an INF and a later reference never produces an installable item.
    private static readonly Component[] Rules =
    [
        new("amdpsp", "PSP", Psp, "AMD PSP 11.0 Device", "Advanced Micro Devices Inc.", "5.44.0.0", "5.53.0.0"),
        new("amdppkg", "PPM Provisioning", @"ACPI\AMDI0052", "AMD Provisioning Packages", Amd, "8.0.0.62", "8.0.0.66"),
        new("smbusamd", "SMBus", Sm, "AMD SMBus", Io, "5.12.0.44", "5.12.0.44"),
        new("amdgpio2", "GPIO2", @"ACPI\AMDI0030", "AMD GPIO Controller", Io, "2.2.0.137", "2.2.0.137"),
        new("amdgpio3", "PT GPIO", @"ACPI\AMDIF031", "AMD GPIO Controller", Amd, "3.0.5.0", "3.0.5.0", 2),
        new("amd3dvcache", "3D V-Cache", @"ACPI\AMDI0101", "AMD 3D V-Cache Performance Optimizer", Amd, "1.0.0.12", "1.0.0.12")
    ];

    internal static bool Reserved(string id) =>
        id.StartsWith(Sm[..21] + "&", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(Psp[..21] + "&", StringComparison.OrdinalIgnoreCase);

    internal static AmdChipsetSnapshot? Capture(HardwareScanResult scan, JsonElement input)
    {
        if (!Same(scan.ComputerModel,"MS-7E16") || !OperatingSystem.IsWindowsVersionAtLeast(10,0,26320)) return null;
        return Inspect(scan, input, Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture,
            IntelWiredRelease.Workstation(), OfficialDriverPackageService.ReadActiveInfSha256, ReadBundle);
    }

    internal static string? Bundle(string? name, string? publisher, string? value) =>
        Same(name,"AMD Chipset Software") && Same(publisher,Amd) && value != null && VersionValid(value) ? value : null;

    private static string? ReadBundle()
    {
        // This is a label reported by the registered suite. It cannot prove any individual driver.
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AMD_Chipset_IODrivers", false);
        string? Value(string field) => key?.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        return Bundle(Value("DisplayName"), Value("Publisher"), Value("DisplayVersion"));
    }

    private static string? Optional(Func<string?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    internal static AmdChipsetSnapshot? Inspect(HardwareScanResult scan, JsonElement input, int build,
        Architecture arch, bool client, Func<string,string?> readInf, Func<string?> readBundle)
    {
        if (build!=26320 || arch!=Architecture.X64 || !client ||
            !Same(scan.ComputerManufacturer,"Micro-Star International Co., Ltd.") || !Same(scan.ComputerModel,"MS-7E16") ||
            !AmdDisplayProfile.Board(input) || !Same(scan.CpuManufacturer,"AuthenticAMD") ||
            !Same(scan.CpuName.Trim(),"AMD Ryzen 7 7800X3D 8-Core Processor")) return null;

        var rows = new List<AmdChipsetRow>();
        foreach (var rule in Rules)
        {
            var devices = rule.Hardware is Psp or Sm ? Pci(scan.Instances, rule) : Acpi(scan.Instances, rule);
            if (devices.Count != rule.Count || devices.Any(d =>
                d.Quantity != 1 || d.IsUnbound || d.ConflictingIdentity || !d.IsSigned || d.DeviceErrorCode is not (0 or 14) ||
                !Same(d.DeviceName, rule.Name) || !Same(d.Provider, rule.Provider) ||
                !Same(d.DeviceClass, rule.Hardware==Psp ? "SecurityDevices" : "System") ||
                (d.DriverService != "" && !Same(d.DriverService,rule.Key)) ||
                d.InstalledVersion != devices[0].InstalledVersion || !Published(d.InfName) ||
                !Same(d.InfName,devices[0].InfName))) continue;
            var inf = devices[0].InfName;
            var installed = devices[0].InstalledVersion;
            if (ExpectedHash(rule,installed) is not string digest || !Same(Optional(()=>readInf(inf)),digest)) continue;
            rows.Add(new(rule.Key,rule.Label,installed,rule.Reference,inf,devices.Count,
                devices.Any(d=>d.DeviceErrorCode==14)));
        }
        // The ACPI identifiers alone are not board-specific. Require at least one signed,
        // subsystem- and revision-specific PCI match before showing anything.
        return rows.Any(x=>x.Key is "smbusamd" or "amdpsp") ? new(Optional(readBundle), rows) : null;
    }

    private static List<DriverInventoryItem> Pci(IReadOnlyList<DriverInventoryItem> devices, Component rule)
    {
        var matches = OfficialDriverIdentity.Targets(devices, rule.Hardware);
        if (matches is not [var device]) return [];
        var code = rule.Hardware==Psp ? "1080" : "0C05";
        foreach (var id in device.HardwareIds.Concat(device.CompatibleIds))
        {
            int at = id.IndexOf("CC_", StringComparison.OrdinalIgnoreCase);
            if (at<0) continue;
            if (rule.Hardware==Psp && (Same(id,@"PCI\CC_1080&DT_0") || Same(id,@"PCI\CC_108000&DT_0"))) continue;
            if (!Same(id[(at+3)..],code) && !Same(id[(at+3)..],code+"00")) return [];
        }
        return matches;
    }

    private static List<DriverInventoryItem> Acpi(IReadOnlyList<DriverInventoryItem> devices, Component rule)
    {
        string id=rule.Hardware, shortId=id[5..], full=@"ACPI\VEN_AMDI&DEV_"+shortId[4..];
        bool Alias(string value) => Same(value,id) || Same(value,full) || Same(value,"*"+shortId) || Same(value,shortId);
        var matches=devices.Where(d=>d.DeviceId.StartsWith(id+@"\",StringComparison.OrdinalIgnoreCase) ||
            d.HardwareIds.Any(Alias) || d.CompatibleIds.Any(Alias)).Take(rule.Count+1).ToList();
        if (matches.Count!=rule.Count ||
            matches.Select(d=>d.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rule.Count ||
            matches.Any(d=>!HardwareMatches(d,id) || !d.HardwareIds.All(Alias) || !d.CompatibleIds.All(Alias) ||
                !Regex.IsMatch(d.DeviceId,@"\A"+Regex.Escape(id)+@"\\[^\\\p{C}]{1,256}\z",Options))) return [];
        return matches;
    }

    private static bool Published(string name) => Regex.IsMatch(name,@"\Aoem[0-9]{1,10}\.inf\z",Options);

    private static string? ExpectedHash(Component rule, string installed) =>
        installed == rule.Installed ? AmdChipsetPackage.InfHash(rule.Key) :
        installed == rule.Reference ? AmdChipsetPackage.TargetInfHash(rule.Key) : null;

    internal static bool VerifyFiles(AmdChipsetRow row, CancellationToken token)
    {
        bool Verify(string key, string directory, CancellationToken ct) =>
            row.Installed == row.Reference && AmdChipsetPackage.TargetInfHash(key) != null
                ? AmdChipsetPackage.VerifyTarget(key,directory,ct)
                : AmdChipsetPackage.Verify(key,directory,ct);
        return CheckBinding(row, Path.Combine(Environment.SystemDirectory,"DriverStore","FileRepository"),
            AmdDisplayProfile.StoreInf, OfficialDriverPackageService.ReadActiveInfSha256, Verify, token);
    }

    internal static bool CheckBinding(AmdChipsetRow row, string repository, Func<string,string?> resolve,
        Func<string,string?> readInf, Func<string,string,CancellationToken,bool> verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rule=Rules.SingleOrDefault(r=>r.Key==row.Key);
        if (row.NeedsRestart || rule==null || row.Reference!=rule.Reference || row.Count!=rule.Count ||
            ExpectedHash(rule,row.Installed) is not string expected || !Published(row.InfName) ||
            !Same(readInf(row.InfName),expected))
            return false;
        string? path=resolve(row.InfName);
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !Same(Path.GetFileName(path),row.Key+".inf") || Path.GetDirectoryName(path) is not string directory ||
            !Same(Path.GetDirectoryName(directory),repository) ||
            !Regex.IsMatch(Path.GetFileName(directory),@"\A"+Regex.Escape(row.Key)+@"\.inf_amd64_[0-9a-f]{16}\z",Options))
            return false;
        if (!verify(row.Key,directory,token)) return false;
        token.ThrowIfCancellationRequested();
        return Same(resolve(row.InfName),path) && Same(readInf(row.InfName),expected);
    }
}
