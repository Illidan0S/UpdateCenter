using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// Last inventory only. No package, URL, plan, installation state or network recovery capability.
internal sealed record NvidiaDisplaySnapshot(bool NeedsRestart);

internal static class NvidiaDisplayProfile
{
    internal const string Family = @"PCI\VEN_10DE&DEV_2782";
    private const string Hardware = Family + "&SUBSYS_16E110DE&REV_A1";
    private const string Vendor = @"PCI\VEN_10DE";

    internal static NvidiaDisplaySnapshot? Capture(IReadOnlyList<DriverInventoryItem> devices)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26320) ||
            Environment.OSVersion.Version.Build != 26320 || RuntimeInformation.OSArchitecture != Architecture.X64 ||
            !devices.Any(d => HardwareMatches(d, Hardware))) return null;

        return Inspect(devices, Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture,
            IntelWiredRelease.Workstation(), OfficialDriverPackageService.ReadActiveInfSha256);
    }

    private static bool OtherNvidiaDisplay(DriverInventoryItem device)
    {
        var ids = device.HardwareIds.Concat(device.CompatibleIds).Append(device.DeviceId);
        bool vendor = ids.Any(id => id.StartsWith(Vendor, StringComparison.OrdinalIgnoreCase)) ||
            Same(device.Provider, "NVIDIA") || device.DeviceName.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase);
        return vendor && (Same(device.DeviceClass, "Display") ||
            ids.Any(id => id.Contains("CC_03", StringComparison.OrdinalIgnoreCase)));
    }

    internal static NvidiaDisplaySnapshot? Inspect(IReadOnlyList<DriverInventoryItem> devices,
        int build, Architecture architecture, bool workstation, Func<string,string?> readInf)
    {
        if (build != 26320 || architecture != Architecture.X64 || !workstation ||
            OfficialDriverIdentity.Targets(devices, Hardware) is not [var gpu] ||
            gpu.Quantity != 1 || gpu.IsProcessorOrChipset || !gpu.IsSigned || gpu.DeviceErrorCode is not (0 or 14) ||
            !Same(gpu.DeviceName, "NVIDIA GeForce RTX 4070 Ti") || !Same(gpu.Provider, "NVIDIA") ||
            !Same(gpu.DeviceClass, "Display") || gpu.InstalledVersion != NvidiaDisplayPackage.WindowsVersion ||
            !Regex.IsMatch(gpu.InfName, @"\Aoem[0-9]{1,10}\.inf\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase) ||
            devices.Any(d => d != gpu && OtherNvidiaDisplay(d))) return null;

        // A class-compatible ID can veto a conflicting device, never qualify one.
        foreach (var id in gpu.HardwareIds.Concat(gpu.CompatibleIds))
        {
            // The collected Windows 11 desktop also reports these two bare class IDs.
            if (Same(id, @"PCI\CC_030000&DT_1") || Same(id, @"PCI\CC_0300&DT_1")) continue;
            int at = id.IndexOf("CC_", StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && id[(at+3)..] is not ("0300" or "030000")) return null;
        }
        try
        {
            return Same(readInf(gpu.InfName), NvidiaDisplayPackage.InfHash)
                ? new NvidiaDisplaySnapshot(gpu.DeviceErrorCode == 14) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or System.Security.Cryptography.CryptographicException)
        {
            return null; // An optional read must not abort inventory.
        }
    }
}
