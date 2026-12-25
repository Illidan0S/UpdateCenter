using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// Read-only evidence for one integrated GPU. Never create an UpdateItem or a network recovery plan.
internal sealed record AmdDisplaySnapshot(string InfName, bool NeedsRestart);

internal static class AmdDisplayProfile
{
    internal const string Family = @"PCI\VEN_1002&DEV_164E";
    private const string Hardware = Family + "&SUBSYS_7E161462&REV_CB";
    private const string Msi = "Micro-Star International Co., Ltd.";
    private const string Provider = "Advanced Micro Devices, Inc.";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static AmdDisplaySnapshot? Capture(HardwareScanResult scan, JsonElement input)
    {
        if (!Same(scan.ComputerModel,"MS-7E16") || !OperatingSystem.IsWindowsVersionAtLeast(10,0,26320))
            return null;
        return Inspect(scan, input, Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture,
            IntelWiredRelease.Workstation(), OfficialDriverPackageService.ReadActiveInfSha256);
    }

    internal static bool Board(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("Board", out var board) ||
            board.ValueKind != JsonValueKind.Object) return false;
        bool Match(string field, string expected) => board.TryGetProperty(field, out var value) &&
            value.ValueKind == JsonValueKind.String && Same(value.GetString()?.Trim(), expected);
        return Match("Manufacturer", Msi) && Match("Product","X670E GAMING PLUS WIFI (MS-7E16)") && Match("Version","1.0");
    }

    private static bool OtherAmdDisplay(DriverInventoryItem device)
    {
        var ids = device.HardwareIds.Concat(device.CompatibleIds).Append(device.DeviceId);
        bool amd = Same(device.Provider, Provider) || Same(device.Provider, "AMD") ||
            device.DeviceName.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
            ids.Any(id => id.StartsWith(@"PCI\VEN_1002", StringComparison.OrdinalIgnoreCase));
        return amd && (Same(device.DeviceClass, "Display") ||
            ids.Any(id => id.Contains("CC_03", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool Published(string name) => Regex.IsMatch(name, @"\Aoem[0-9]{1,10}\.inf\z", Options);

    internal static AmdDisplaySnapshot? Inspect(HardwareScanResult scan, JsonElement input, int build,
        Architecture architecture, bool workstation, Func<string,string?> readInf)
    {
        if (build != 26320 || architecture != Architecture.X64 || !workstation ||
            !Same(scan.ComputerManufacturer, Msi) || !Same(scan.ComputerModel, "MS-7E16") || !Board(input) ||
            !Same(scan.CpuManufacturer, "AuthenticAMD") || !Same(scan.CpuName.Trim(), "AMD Ryzen 7 7800X3D 8-Core Processor") ||
            OfficialDriverIdentity.Targets(scan.Instances, Hardware) is not [var gpu] ||
            gpu.Quantity != 1 || !gpu.IsSigned || gpu.IsProcessorOrChipset || gpu.DeviceErrorCode is not (0 or 14) ||
            !Same(gpu.DeviceClass, "Display") || !Same(gpu.DeviceName, "AMD Radeon(TM) Graphics") ||
            !Same(gpu.Provider, Provider) || gpu.InstalledVersion != AmdDisplayPackage.WindowsVersion ||
            !Published(gpu.InfName) || scan.Instances.Any(d => d != gpu && OtherAmdDisplay(d))) return null;

        foreach (var id in gpu.HardwareIds.Concat(gpu.CompatibleIds))
        {
            if (Same(id, @"PCI\CC_030000&DT_1") || Same(id, @"PCI\CC_0300&DT_1")) continue;
            int at = id.IndexOf("CC_", StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && id[(at+3)..] is not ("0300" or "030000")) return null;
        }
        try
        {
            return Same(readInf(gpu.InfName), AmdDisplayPackage.InfHash)
                ? new AmdDisplaySnapshot(gpu.InfName, gpu.DeviceErrorCode == 14) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    internal static bool VerifyFiles(AmdDisplaySnapshot snapshot, CancellationToken token) =>
        CheckBinding(snapshot, Path.Combine(Environment.SystemDirectory,"DriverStore","FileRepository"),
            StoreInf, OfficialDriverPackageService.ReadActiveInfSha256, AmdDisplayPackage.Verify, token);

    // Check both sides of the read. Even a matching package only describes files belonging
    // to the last scan. It cannot certify the running device or any proposed successor.
    internal static bool CheckBinding(AmdDisplaySnapshot snapshot, string repository, Func<string,string?> resolve,
        Func<string,string?> readInf, Func<string,CancellationToken,bool> verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string inf = snapshot.InfName;
        if (snapshot.NeedsRestart || !Published(inf) || !Same(readInf(inf), AmdDisplayPackage.InfHash)) return false;
        string? path = resolve(inf);
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !Same(Path.GetFileName(path), "u0196283.inf") || Path.GetDirectoryName(path) is not string directory ||
            !Same(Path.GetDirectoryName(directory), repository) ||
            !Regex.IsMatch(Path.GetFileName(directory), @"\Au0196283\.inf_amd64_[0-9a-f]{16}\z", Options))
            return false;
        if (!verify(directory, token)) return false;
        token.ThrowIfCancellationRequested();
        return Same(resolve(inf), path) && Same(readInf(inf), AmdDisplayPackage.InfHash);
    }

    internal static string? StoreInf(string inf)
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf);
        var buffer = new StringBuilder(260);
        return SetupGetInfDriverStoreLocationW(file, 0, 0, buffer, buffer.Capacity, out int required) &&
            required is > 0 and <= 260 ? buffer.ToString() : null;
    }

    [DllImport("setupapi.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern bool SetupGetInfDriverStoreLocationW(string file, nint platform, nint locale,
        StringBuilder buffer, int capacity, out int required);
}
