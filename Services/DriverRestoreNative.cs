using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// Windows x64 only. Keep the compatible list attached to the one opened Net
// instance until DiInstallDevice returns. Never ask Windows for a best match.
internal static class DriverRestoreNative
{
    private static readonly Guid Net = new("4d36e972-e325-11ce-bfc1-08002be10318");
    private const int MaxPath = 260;
    private const uint SpostPath = 1, SpditCompatDriver = 2;
    private const uint DiEnumSingleInf = 0x00010000, DiQuietInstall = 0x00800000;
    private const uint DiFlagsExAllowExcludedDrvs = 0x00000800;
    private const int ErrorNoMoreItems = 259, ErrorInsufficientBuffer = 122;

    internal static bool Install(DriverBackupLease backup, Action beforeBind, CancellationToken token) =>
        Apply(backup.InfPath, backup.Info.InfSha256, backup.Info.DeviceId, backup.Info.Version,
            _ => { }, beforeBind, token);

    internal static bool RealtekPair(string deviceId, string version, string digest) =>
        OfficialDriverIdentity.MatchesInstance(RealtekEthernetProfile.Hardware, deviceId) &&
        (version == RealtekEthernetProfile.Version && Same(digest, RealtekEthernetProfile.InfHash) ||
         version == RealtekEthernetProfile.OriginalVersion && Same(digest, RealtekEthernetProfile.OriginalInfHash));

    // Caller holds the verified package lease and the local operation lock.
    // The returned flag is only the native reboot request, never proof of activation.
    internal static bool Apply(string infPath, string digest, string deviceId, string version,
        Action<string> staged, Action beforeBind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentNullException.ThrowIfNull(beforeBind);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !WinGetScopeGuard.CurrentIsAdministrator() ||
            !VersionValid(version) || string.IsNullOrEmpty(deviceId) || deviceId.Length >= MaxPath ||
            deviceId.Any(char.IsControl) || !deviceId.StartsWith(@"PCI\VEN_8086&DEV_", StringComparison.OrdinalIgnoreCase) &&
                !(RealtekPair(deviceId, version, digest) && RealtekEthernetProfile.Platform()))
            throw new InvalidDataException();

        var net = Net;
        var set = SetupDiCreateDeviceInfoList(ref net, 0);
        if (set == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var device = new Device { Size = Marshal.SizeOf<Device>() };
        bool listCreated = false;
        try
        {
            Require(SetupDiOpenDeviceInfoW(set, deviceId, 0, 0, ref device));
            var id = new StringBuilder(MaxPath);
            Require(SetupDiGetDeviceInstanceIdW(set, ref device, id, MaxPath, out _));
            if (device.Class != Net || !Same(id.ToString(), deviceId)) throw new InvalidDataException();

            string Publish()
            {
                var destination = new StringBuilder(MaxPath);
                Require(SetupCopyOEMInfW(infPath, 0, SpostPath, 0, destination, MaxPath, out _, 0));
                return destination.ToString();
            }

            static string Locate(string published)
            {
                var location = new StringBuilder(MaxPath);
                Require(SetupGetInfDriverStoreLocationW(published, 0, 0, location, MaxPath, out _));
                return location.ToString();
            }

            Func<bool> Select(string published)
            {
                var options = new InstallOptions { Size = Marshal.SizeOf<InstallOptions>() };
                Require(SetupDiGetDeviceInstallParamsW(set, ref device, ref options));
                options.DriverPath = published;
                options.Flags |= DiEnumSingleInf | DiQuietInstall;
                // PnP nodes commonly have ExcludeFromSelect. This only exposes them
                // in the exact INF's compatible list, never a global driver list.
                options.FlagsEx |= DiFlagsExAllowExcludedDrvs;
                Require(SetupDiSetDeviceInstallParamsW(set, ref device, ref options));
                Require(SetupDiBuildDriverInfoList(set, ref device, SpditCompatDriver));
                listCreated = true;
                var driver = new Driver { Size = Marshal.SizeOf<Driver>() };
                Require(SetupDiEnumDriverInfoW(set, ref device, SpditCompatDriver, 0, ref driver));
                var other = new Driver { Size = Marshal.SizeOf<Driver>() };
                bool multiple = SetupDiEnumDriverInfoW(set, ref device, SpditCompatDriver, 1, ref other);
                if (!multiple && Marshal.GetLastPInvokeError() != ErrorNoMoreItems)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());

                // SetupDiGetDriverInfoDetail guarantees the fixed fields even
                // when the trailing variable-length hardware ID list does not fit.
                var detail = new Detail { Size = Marshal.SizeOf<Detail>() };
                if (!SetupDiGetDriverInfoDetailW(set, ref device, ref driver, ref detail, detail.Size, out _) &&
                    Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (device.Class != Net || driver.Type != SpditCompatDriver ||
                    !MatchesCandidate(published, detail.InfPath, version, driver.Version, multiple) ||
                    RealtekPair(deviceId, version, digest) && (!Same(driver.Provider, RealtekEthernetProfile.Provider) ||
                        !Same(detail.Section, version == RealtekEthernetProfile.Version
                            ? "RTL8125BGSSTRxOptThrld500.ndi" : "RTL8125BG.ndi")))
                    throw new InvalidDataException();

                return () =>
                {
                    // Flags zero excludes null drivers, search UI and installation of
                    // additional CopyINF drivers on other devices. Never auto-reboot.
                    Require(DiInstallDevice(0, set, ref device, ref driver, 0, out bool reboot));
                    return reboot;
                };
            }

            return DriverBinding.Run(infPath, digest,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"),
                Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository"),
                Publish, Locate, staged, Select, beforeBind, token);
        }
        finally
        {
            if (listCreated) SetupDiDestroyDriverInfoList(set, ref device, SpditCompatDriver);
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    internal static bool MatchesCandidate(string expected, string actual, string version, ulong nativeVersion, bool multiple)
    {
        if (multiple || !Same(expected, actual) || !VersionValid(version)) return false;
        ulong packed = 0;
        foreach (var part in version.Split('.')) packed = (packed << 16) | ushort.Parse(part);
        return nativeVersion == packed;
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    // setupapi.h, Unicode x64. FILETIME is two DWORDs with 4-byte alignment.
    [StructLayout(LayoutKind.Sequential)]
    private struct Device
    {
        internal int Size;
        internal Guid Class;
        internal uint DevInst;
        internal nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InstallOptions
    {
        internal int Size;
        internal uint Flags, FlagsEx;
        internal nint Parent, Handler, Context, Queue, ClassReserved;
        internal uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] internal string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Driver
    {
        internal int Size;
        internal uint Type;
        internal nuint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Manufacturer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Provider;
        internal uint DateLow, DateHigh;
        internal ulong Version;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Detail
    {
        internal int Size;
        internal uint DateLow, DateHigh, CompatOffset, CompatLength;
        internal nuint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Section;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] internal string InfPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
        internal ushort HardwareId;
    }

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SetupDiCreateDeviceInfoList(ref Guid deviceClass, nint parent);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiOpenDeviceInfoW(nint set, string instanceId, nint parent, uint flags, ref Device device);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiGetDeviceInstanceIdW(nint set, ref Device device, StringBuilder id, int size, out int required);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupCopyOEMInfW(string inf, nint media, uint type, uint style, StringBuilder result,
        int size, out int required, nint component);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupGetInfDriverStoreLocationW(string fileName, nint alternatePlatform, nint locale,
        StringBuilder buffer, int size, out int required);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiGetDeviceInstallParamsW(nint set, ref Device device, ref InstallOptions options);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiSetDeviceInstallParamsW(nint set, ref Device device, ref InstallOptions options);

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiBuildDriverInfoList(nint set, ref Device device, uint type);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiEnumDriverInfoW(nint set, ref Device device, uint type, uint index, ref Driver driver);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiGetDriverInfoDetailW(nint set, ref Device device, ref Driver driver,
        ref Detail detail, int size, out int required);

    [DllImport("newdev.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DiInstallDevice(nint parent, nint set, ref Device device, ref Driver driver, uint flags, out bool reboot);

    [DllImport("setupapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiDestroyDriverInfoList(nint set, ref Device device, uint type);

    [DllImport("setupapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
}
