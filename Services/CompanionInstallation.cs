using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace UpdateCenter.Services;

internal sealed record CompanionInstallation(WinGetCopyEvidence Copy, CompanionFacts Package, string LocalId);

internal static partial class MsiRegistrationReader
{
    private const string CompanionPublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    // The hidden machine MSI and the caller's registered MSIX have separate
    // identities. Rebuild the link from the cached database on every read.
    internal static CompanionInstallation? ReadCompanionInstallation(string upgradeCode,
        MsixPackageRegistration package, bool requireStopped)
    {
        if (!MsiPackageFacts.IsCode(upgradeCode) || package is not { Architecture: "x64" } ||
            RuntimeInformation.OSArchitecture != Architecture.X64) return null;
        try
        {
            var family = upgradeCode.ToUpperInvariant();
            if (OnlyCompanionProduct(family) is not { } code) return null;
            var localId = @"ARP\Machine\X64\" + code;
            if (ReadCompanionCopy(code, localId) is not { MsiRegistration: { } installed } copy ||
                CompanionCachePath(code) is not { } path) return null;

            using var pins = new CompanionDirectories();
            pins.Pin(Path.GetDirectoryName(path)!);
            using var locked = OpenInspectionFile(path);
            if (locked.Length is 0 or > 384L * 1024 * 1024 || OfficialExeTrust.VerifiedSubject(locked) != CompanionPublisher ||
                MsiPackageReader.ReadDatabase(path) is not { Architecture: "x64", AllUsers: "1" } facts ||
                !MsiPackageFacts.SameCode(facts.ProductCode, code) || !MsiPackageFacts.SameCode(facts.UpgradeCode, family) ||
                !MsiPackageFacts.SameCode(facts.PackageCode, installed.PackageCode) ||
                facts.Language != installed.Language || facts.ProductVersion != installed.ProductVersion ||
                SoftwareVersionEvidence.Compare(facts.ProductVersion, package.Version) != SoftwareVersionRelation.Equal ||
                MsiPackageReader.ReadCompanion(path, facts, Environment.OSVersion.Version) is not { } embedded ||
                !MatchesRegisteredCompanion(package, embedded, pins) ||
                OnlyCompanionProduct(family) != code || CompanionCachePath(code) != path ||
                ReadCompanionCopy(code, localId) != copy || !CompanionServiceReady(embedded, requireStopped, pins))
                return null;
            return new(copy with { MsiRegistration = installed with { PackageArchitecture = facts.Architecture } },
                embedded, localId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or InvalidOperationException or NotSupportedException or COMException
            or CryptographicException or InvalidDataException or BadImageFormatException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    private static string? OnlyCompanionProduct(string family)
    {
        var product = new StringBuilder(39);
        if (MsiEnumRelatedProductsW(family, 0, 0, product) != 0 || !MsiPackageFacts.IsCode(product.ToString()))
            return null;
        var code = product.ToString().ToUpperInvariant();
        return MsiEnumRelatedProductsW(family, 0, 1, product) == 259 ? code : null;
    }

    private static WinGetCopyEvidence? ReadCompanionCopy(string code, string localId)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code);
        if (entry is null || entry.GetValue("SystemComponent") is not 1 || entry.GetValue("WindowsInstaller") is not 1 ||
            entry.GetValue("Publisher") as string != "Microsoft Corporation" ||
            entry.GetValue("DisplayVersion") is not string version || !SoftwareVersionEvidence.IsValidVersion(version) ||
            Read(localId, version) is not { Context: 4, UserSid: "" } registration ||
            MsiEnumPatchesExW(code, null, 4, 15, 0, new StringBuilder(39), new StringBuilder(39),
                out _, null, IntPtr.Zero) != 259) return null;
        // Read() also rejects transforms, instance installations and competing contexts.
        // There is no need to parse or follow the ARP uninstall command.
        return new(version, MsiRegistration: registration);
    }

    private static string? CompanionCachePath(string code)
    {
        uint count = 4096;
        var value = new StringBuilder((int)count);
        if (MsiGetProductInfoExW(code, null, 4, "LocalPackage", value, ref count) != 0) return null;
        var path = value.ToString();
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        return Path.IsPathFullyQualified(path) && Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase) &&
            cache.Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(Path.GetFileName(path), @"\A[A-Za-z0-9_-]{1,80}\.[Mm][Ss][Ii]\z") ? path : null;
    }

    private static bool MatchesRegisteredCompanion(MsixPackageRegistration expected, CompanionFacts embedded,
        CompanionDirectories pins)
    {
        if (embedded.Publisher != CompanionPublisher || embedded.Family != expected.FamilyName || embedded.FullName != expected.FullName ||
            embedded.PackageVersion != expected.Version || embedded.Architecture != expected.Architecture) return false;
        var registrations = new PackageManager().FindPackagesForUserWithPackageTypes("", expected.FamilyName, PackageTypes.Main)
            .Take(2).ToArray();
        if (registrations is not [var package] || package.IsDevelopmentMode || package.IsFramework || package.IsResourcePackage ||
            package.SignatureKind is not (PackageSignatureKind.Developer or PackageSignatureKind.Store) ||
            !package.Status.VerifyIsOK()) return false;
        var id = package.Id;
        var version = id.Version;
        if (id.Publisher != CompanionPublisher || id.FamilyName != expected.FamilyName || id.FullName != expected.FullName ||
            id.Architecture.ToString().ToLowerInvariant() != expected.Architecture ||
            $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}" != expected.Version) return false;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var apps = Path.Combine(programs, "WindowsApps");
        var directory = Path.Combine(apps, id.FullName);
        if (!directory.Equals(package.InstalledLocation.Path, StringComparison.OrdinalIgnoreCase)) return false;
        // WindowsApps is traversable by the caller but denies opening the
        // directory itself. Pin both its parent and the registered package,
        // then resolve the actual paths from the open handles.
        pins.Pin(programs);
        if (!PlainDirectory(apps)) return false;
        pins.PinPackage(directory);
        using var manifest = OpenInspectionFile(Path.Combine(directory, "AppxManifest.xml"));
        using var blocks = OpenInspectionFile(Path.Combine(directory, "AppxBlockMap.xml"));
        using var signature = OpenInspectionFile(Path.Combine(directory, "AppxSignature.p7x"));
        static bool Match(FileStream file, string sha256) => FinalPathMatches(file.SafeFileHandle, file.Name) &&
            file.Length is > 0 and <= 16 * 1024 * 1024 &&
            Convert.ToHexString(SHA256.HashData(file)) == sha256;
        return Match(manifest, embedded.ManifestSha256) && Match(blocks, embedded.BlockMapSha256) &&
            Match(signature, embedded.SignatureSha256) && PlainDirectory(apps) && package.Status.VerifyIsOK();
    }

    private static bool PlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool FinalPathMatches(SafeFileHandle handle, string path)
    {
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        return length > 0 && length < buffer.Capacity &&
            buffer.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder name, uint size, uint flags);

    private static bool CompanionServiceReady(CompanionFacts embedded, bool requireStopped, CompanionDirectories pins)
    {
        const uint connect = 1, queryStatus = 4, enumerateDependents = 8, allStates = 3, acceptsStop = 1;
        var name = embedded.Service;
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var entry = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        // The signed MSI establishes the only allowed relative directory, file
        // and start mode. Never resolve a path taken from the service command.
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), embedded.RelativeServicePath);
        if (entry is null || entry.GetValue("ObjectName") as string != "LocalSystem" ||
            entry.GetValue("Start") is not int start || start != embedded.ServiceStart ||
            entry.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command ||
            command != "\"" + path + "\"") return false;
        pins.Pin(Path.GetDirectoryName(path)!);
        using var executable = OpenInspectionFile(path);
        if (OfficialExeTrust.VerifiedSubject(executable) != embedded.Publisher ||
            FileVersionInfo.GetVersionInfo(path).ProductVersion != embedded.PackageVersion) return false;
        using var manager = OpenSCManagerW(null, null, connect);
        if (manager.IsInvalid) return false;
        using var service = OpenServiceW(manager, name, queryStatus | enumerateDependents);
        // A nonempty or inaccessible dependency list is fatal, even if all the
        // dependents are currently stopped. No start, stop or configuration rights.
        var buffer = new byte[64];
        var size = Marshal.SizeOf<CompanionServiceStatus>();
        return !service.IsInvalid && QueryServiceStatusEx(service, 0, out var before, size, out _) &&
            EnumDependentServicesW(service, allStates, buffer, buffer.Length, out _, out var count) && count == 0 &&
            QueryServiceStatusEx(service, 0, out var after, size, out _) &&
            before.State == after.State && before.ProcessId == after.ProcessId &&
            after.Type == WindowsServiceControl.ServiceWin32OwnProcess && after.Flags == 0 &&
            (after.State == WindowsServiceControl.ServiceStopped && after.ProcessId == 0 ||
             !requireStopped && after.State == WindowsServiceControl.ServiceRunning && after.ProcessId != 0 &&
             (after.ControlsAccepted & acceptsStop) != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompanionServiceStatus
    {
        internal uint Type, State, ControlsAccepted, ExitCode, ServiceExitCode, Checkpoint, WaitHint, ProcessId, Flags;
    }

    private sealed class CompanionServiceHandle : SafeHandle
    {
        private CompanionServiceHandle() : base(IntPtr.Zero, true) { }
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern CompanionServiceHandle OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern CompanionServiceHandle OpenServiceW(CompanionServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool QueryServiceStatusEx(CompanionServiceHandle service, int level,
        out CompanionServiceStatus status, int size, out int needed);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool EnumDependentServicesW(CompanionServiceHandle service, uint states,
        [Out] byte[] buffer, int size, out int needed, out int returned);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    internal static IDisposable PinInspectionFolder(string directory)
    {
        var pins = new CompanionDirectories();
        try { pins.Pin(directory); return pins; }
        catch { pins.Dispose(); throw; }
    }

    private static void RequireLocalInspectionPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not { Length: 3 } root ||
            !Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(root).DriveType != DriveType.Fixed || path[root.Length..].Split(Path.DirectorySeparatorChar)
                .Any(part => part.Length == 0 || part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.')))
            throw new IOException();
    }

    // Deny rename/delete while checking children.
    private sealed class CompanionDirectories : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];

        internal void Pin(string directory)
        {
            directory = Path.TrimEndingDirectorySeparator(directory);
            RequireLocalInspectionPath(directory);
            var root = Path.GetPathRoot(directory)!;
            var current = root;
            foreach (var part in directory[root.Length..].Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                PinOne(current);
            }
        }

        internal void PinPackage(string package)
        {
            RequireLocalInspectionPath(package);
            if (!FinalPathMatches(PinOne(package), package)) throw new IOException();
        }

        private SafeFileHandle PinOne(string path)
        {
            var handle = OpenCompanionPath(path, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open,
                0x02000000 | 0x00200000, IntPtr.Zero); // BACKUP_SEMANTICS | OPEN_REPARSE_POINT
            _handles.Add(handle);
            if (handle.IsInvalid || (File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                != FileAttributes.Directory) throw new IOException();
            return handle;
        }

        public void Dispose() { foreach (var handle in _handles) handle.Dispose(); }
    }

    // Hold PinInspectionFolder for the parent for the entire inspection.
    internal static FileStream OpenInspectionFile(string path)
    {
        RequireLocalInspectionPath(path);
        using var handle = OpenCompanionPath(path, 0x80000000, FileShare.Read, IntPtr.Zero, FileMode.Open,
            0x00200000, IntPtr.Zero); // GENERIC_READ, OPEN_REPARSE_POINT
        if (handle.IsInvalid || (File.GetAttributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException();
        // Transfer the read lock without a gap. Authenticode needs a named
        // FileStream as well as a handle to choose the MSI provider.
        return File.OpenRead(path);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenCompanionPath(string path, uint access, FileShare share,
        IntPtr security, FileMode creation, uint flags, IntPtr template);
}
