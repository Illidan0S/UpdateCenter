using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace UpdateCenter.Services;

// Registration of a Burn engine and context of its child MSIs are independent.
// This reader expects the two authenticated manifests and does not resolve or
// execute any uninstall command, package source, script or registered path.
internal sealed record BurnChainInstallation(string State, string PathState, string LauncherState)
{
    internal static BurnChainInstallation? Read(BurnChain chain, string sid) =>
        MsiRegistrationReader.ReadBurnInstallation(chain, sid);
}

internal static partial class MsiRegistrationReader
{
    internal static BurnChainInstallation? ReadBurnInstallation(BurnChain chain, string sid)
    {
        try
        {
            using var caller = WindowsIdentity.GetCurrent();
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (RuntimeInformation.OSArchitecture != Architecture.X64 || caller.User?.Value != sid ||
                new WindowsPrincipal(caller).IsInRole(WindowsBuiltInRole.Administrator) || !UserMsiPolicyAllows() ||
                chain.ExcludedFamilies is not { Length: > 0 and <= 128 } || chain.Parts.Length is 0 or > 32 || chain.Absent.Length is 0 or > 128 ||
                !MsiPackageFacts.IsCode(chain.Product) || !MsiPackageFacts.IsCode(chain.Upgrade) ||
                !MsiPackageFacts.IsCode(chain.LauncherFamily) || !OfficialExeTrust.FullSubject(chain.Signer) ||
                !new X500DistinguishedName(chain.Signer).EnumerateRelativeDistinguishedNames().Any(x =>
                    !x.HasMultipleElements && x.GetSingleElementType().Value == "2.5.4.10" &&
                    x.GetSingleElementValue() == chain.Publisher) ||
                !string.Equals(Path.GetDirectoryName(chain.Directory), programs, StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse(chain.Version, out var raw) || !BurnRegistrations(chain) ||
                BurnCore(chain, raw) is not { } core || BurnPathDigest(chain.Directory) is not { } paths)
                return null;

            var crt = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, "ucrtbase.dll"));
            if (crt.FileMajorPart != 10 || crt.FileMinorPart != 0 || crt.FileBuildPart < 10137) return null;
            using var pins = PinInspectionFolder(chain.Directory);
            using var cache = PinInspectionFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer"));
            var parts = new List<string>();
            foreach (var part in chain.Parts.OrderBy(p => p.Code, StringComparer.Ordinal))
            {
                if (BurnComponent(chain, part) is not { } evidence) return null;
                parts.Add(evidence);
            }
            if (BurnLauncherDigest(chain, sid) is not { } launcher ||
                !BurnDirectoryProtected(chain.Directory, programs)) return null;

            using var first = OpenInspectionFile(core.Exe);
            using var second = OpenInspectionFile(core.Windowed);
            if (BurnImage(first, chain, raw, core.Version, Subsystem.WindowsCui) is not { } exe ||
                BurnImage(second, chain, raw, core.Version, Subsystem.WindowsGui) is not { } windowed ||
                !BurnRegistrations(chain) || BurnCore(chain, raw) != core || BurnPathDigest(chain.Directory) != paths ||
                !UserMsiPolicyAllows()) return null;

            var state = WinGetScopeGuard.Digest(JsonSerializer.Serialize(new
            {
                sid, chain.Product, chain.Provider, chain.Version, chain.Features, chain.Directory,
                displayVersion = core.Version, core.Exe, core.Windowed, exeHash = exe, windowedHash = windowed, parts
            }));
            return new(state, paths, launcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or InvalidOperationException or NotSupportedException or COMException
            or CryptographicException or InvalidDataException or BadImageFormatException or System.ComponentModel.Win32Exception
            or FormatException or OverflowException)
        { return null; }
    }

    private static string? BurnString(RegistryKey key, string name) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s &&
        key.GetValueKind(name) == RegistryValueKind.String ? s : null;

    private static bool BurnRegistrations(BurnChain chain)
    {
        if (MsiEnumRelatedProductsW(chain.Upgrade, 0, 0, new StringBuilder(39)) != 259) return false;
        foreach (var family in chain.ExcludedFamilies!)
            if (!MsiPackageFacts.IsCode(family) || MsiEnumRelatedProductsW(family, 0, 0, new StringBuilder(39)) != 259)
                return false;
        foreach (var absent in chain.Absent)
        {
            uint length = 256;
            if (!MsiPackageFacts.IsCode(absent) ||
                MsiEnumProductsExW(absent, null, 7, 0, new StringBuilder(39), out _, new StringBuilder(256), ref length) != 259)
                return false;
        }

        var expected = chain.Parts.ToDictionary(p => p.Code, StringComparer.OrdinalIgnoreCase);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var engine = false;
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Package Cache", chain.Product, chain.FileName);
        foreach (var (hive, view) in new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32)
        })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            var user = hive == RegistryHive.CurrentUser;
            using var provider = root.OpenSubKey(@"Software\Classes\Installer\Dependencies\" + chain.Provider);
            if (user)
            {
                using var deps = provider?.OpenSubKey("Dependents");
                if (provider is null || !MsiPackageFacts.SameCode(BurnString(provider, "") ?? "", chain.Product) ||
                    BurnString(provider, "Version") != chain.Version || BurnString(provider, "DisplayName") != chain.Name ||
                    deps?.GetSubKeyNames() is not [var owner] || !MsiPackageFacts.SameCode(owner, chain.Product)) return false;
            }
            else if (provider is not null) return false;

            using var arp = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (arp is null) return false;
            foreach (var key in arp.GetSubKeyNames())
            {
                if (chain.Absent.Contains(key, StringComparer.OrdinalIgnoreCase)) return false;
                using var entry = arp.OpenSubKey(key);
                if (entry is null) return false;
                var name = BurnString(entry, "DisplayName");
                var providerKey = BurnString(entry, "BundleProviderKey");
                var codes = entry.GetValue("BundleUpgradeCode", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (MsiPackageFacts.SameCode(key, chain.Product) || string.Equals(name, chain.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(providerKey, chain.Provider, StringComparison.OrdinalIgnoreCase) ||
                    codes is string[] ids && ids.Contains(chain.Upgrade, StringComparer.OrdinalIgnoreCase) ||
                    codes is string id && MsiPackageFacts.SameCode(id, chain.Upgrade))
                {
                    if (engine || !user || !MsiPackageFacts.SameCode(key, chain.Product) || providerKey != chain.Provider ||
                        !string.Equals(BurnString(entry, "BundleCachePath"), cache, StringComparison.OrdinalIgnoreCase) ||
                        codes is not string[] values || values is not [var family] ||
                        !MsiPackageFacts.SameCode(family, chain.Upgrade) || name != chain.Name ||
                        BurnString(entry, "BundleVersion") != chain.Version || BurnString(entry, "DisplayVersion") != chain.Version ||
                        BurnString(entry, "Publisher") != chain.Publisher || entry.GetValue("WindowsInstaller") is not (null or 0) ||
                        entry.GetValue("SystemComponent") is not (null or 0)) return false;
                    engine = true;
                }
                else if (expected.TryGetValue(key, out var part))
                {
                    if (user || view != RegistryView.Registry64 || name != part.Name || !found.Add(key) ||
                        BurnString(entry, "Publisher") != chain.Publisher || BurnString(entry, "DisplayVersion") != chain.Version ||
                        entry.GetValue("SystemComponent") is not 1 || entry.GetValue("WindowsInstaller") is not 1 ||
                        entry.GetValue("Language") is not int language || language.ToString(System.Globalization.CultureInfo.InvariantCulture) != part.Language)
                        return false;
                }
                else if (chain.Parts.Any(p => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)) ||
                    BurnString(entry, "Publisher") == chain.Publisher && BurnString(entry, "DisplayVersion") == chain.Version)
                    return false;
            }
        }
        return engine && found.Count == chain.Parts.Length;
    }

    private static string? BurnComponent(BurnChain chain, BurnChainPart part)
    {
        var local = @"ARP\Machine\X64\" + part.Code;
        if (!MsiPackageFacts.IsCode(part.Code) || !MsiPackageFacts.IsCode(part.Family) ||
            OnlyCompanionProduct(part.Family) != part.Code ||
            Read(local, chain.Version) is not { Context: 4, UserSid: "" } reg ||
            reg.Language != part.Language || reg.ProductVersion != chain.Version ||
            MsiEnumPatchesExW(part.Code, null, 4, 15, 0, new StringBuilder(39), new StringBuilder(39), out _, null, IntPtr.Zero) != 259 ||
            CompanionCachePath(part.Code) is not { } path) return null;
        using var locked = OpenInspectionFile(path);
        if (!SingleUserFile(locked) || locked.Length is 0 or > 64 * 1024 * 1024 ||
            OfficialExeTrust.VerifiedSubject(locked) != chain.Signer ||
            MsiPackageReader.ReadDatabase(path, true) is not { Architecture: "x64", AllUsers: "" } db ||
            !MsiPackageFacts.SameCode(db.ProductCode, part.Code) || !MsiPackageFacts.SameCode(db.PackageCode, reg.PackageCode) ||
            !MsiPackageFacts.SameCode(db.UpgradeCode, part.Family) || db.Language != reg.Language ||
            db.ProductVersion != chain.Version || db.Rules.Any(r => !MsiPackageFacts.SameCode(r.Family, part.Family) &&
                !MsiPackageFacts.SameCode(r.Family, chain.Upgrade)) ||
            CompanionCachePath(part.Code) != path || Read(local, chain.Version) != reg) return null;
        locked.Position = 0;
        return reg.PackageCode + ":" + Convert.ToHexString(SHA256.HashData(locked));
    }

    private static (string Version, string Exe, string Windowed)? BurnCore(BurnChain chain, Version raw)
    {
        if (Path.GetDirectoryName(chain.LocationKey) is not { } coreKey ||
            !string.Equals(coreKey, Path.GetDirectoryName(chain.FeatureKey), StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(coreKey) is not { } parent || !parent.StartsWith(@"Software\", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(coreKey) != raw.ToString(2)) return null;
        var line = raw.ToString(2);
        bool Variant(string n) => n == line || n.StartsWith(line + "-", StringComparison.Ordinal);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(parent);
            var variants = key?.GetSubKeyNames().Where(Variant).ToArray() ?? [];
            if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry64)
            {
                if (variants is not [var only] || only != line || key is null || !BurnKeyProtected(key)) return null;
                // The embedded versioned helper also enumerates Store registrations.
                using var store = root.OpenSubKey(@"Software\Microsoft\AppModel\Lookaside\user\" + parent);
                if (store?.GetSubKeyNames().Any(Variant) == true) return null;
            }
            else if (variants.Length != 0) return null;
        }
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var core = machine.OpenSubKey(coreKey);
        using var features = machine.OpenSubKey(chain.FeatureKey);
        using var location = machine.OpenSubKey(chain.LocationKey);
        if (core is null || location is null || features is null || !BurnKeyProtected(core) ||
            !BurnKeyProtected(features) || !BurnKeyProtected(location) ||
            BurnString(core, "SysVersion") != line || BurnString(core, "SysArchitecture") != "64bit" ||
            BurnString(core, "Version") is not { } version || !Version.TryParse(version, out var current) ||
            current.ToString(2) != line || !chain.Name.Contains(" " + version + " ", StringComparison.Ordinal) ||
            BurnString(location, "") != chain.Directory + "\\" ||
            BurnString(location, "ExecutablePath") is not { } exe || BurnString(location, "WindowedExecutablePath") is not { } windowed ||
            Path.GetDirectoryName(exe) != chain.Directory || Path.GetDirectoryName(windowed) != chain.Directory ||
            Path.GetExtension(exe) != ".exe" || Path.GetExtension(windowed) != ".exe" ||
            string.Equals(exe, windowed, StringComparison.OrdinalIgnoreCase)) return null;
        var paths = core.GetSubKeyNames().Where(n => n.EndsWith("Path", StringComparison.OrdinalIgnoreCase) &&
            !n.Equals(Path.GetFileName(chain.LocationKey), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (paths is not [var modules]) return null;
        using var search = core.OpenSubKey(modules);
        if (search is null || !BurnKeyProtected(search) || search.SubKeyCount != 0 ||
            BurnString(search, "") != chain.Directory + @"\Lib\;" + chain.Directory + @"\DLLs\") return null;
        var names = features.GetValueNames().Order(StringComparer.Ordinal).ToArray();
        return string.Join('|', names) == chain.Features && names.All(n => BurnString(features, n) == chain.Version)
            ? (version, exe, windowed) : null;
    }

    private static string? BurnPathDigest(string directory)
    {
        using var user = Registry.CurrentUser.OpenSubKey("Environment");
        using var machine = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        const RegistryValueOptions raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
        if (machine?.GetValue("Path", null, raw) is not string system || machine.GetValueKind("Path") != RegistryValueKind.ExpandString ||
            user?.GetValue("Path", null, raw) is not string profile || user.GetValueKind("Path") != RegistryValueKind.ExpandString) return null;
        foreach (var target in new[] { directory, Path.Combine(directory, "Scripts") })
        {
            bool Matches(string path) => path.Trim().Trim('"').TrimEnd('\\').Equals(target, StringComparison.OrdinalIgnoreCase);
            if (system.Split(';').Count(Matches) != 1 || profile.Split(';').Any(Matches)) return null;
        }
        return WinGetScopeGuard.Digest(system + '\0' + profile);
    }

    private static bool BurnKeyProtected(RegistryKey key) =>
        BurnAccessProtected(key.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access),
            (int)(RegistryRights.WriteKey & ~RegistryRights.ReadPermissions | RegistryRights.CreateLink |
                RegistryRights.Delete | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership));

    private static bool BurnAccessProtected(ObjectSecurity acl, int modifications)
    {
        static bool Trusted(string? sid) => sid is "S-1-5-18" or "S-1-5-32-544" or
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // System, Administrators, TrustedInstaller
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (!Trusted(descriptor.Owner?.Value) || descriptor.DiscretionaryAcl is null) return false;
        modifications |= 0x50000000; // GENERIC_WRITE / GENERIC_ALL
        foreach (GenericAce ace in descriptor.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce entry || entry.IsCallback || entry.AceQualifier != AceQualifier.AccessDenied &&
                (entry.AccessMask & modifications) != 0 && !Trusted(entry.SecurityIdentifier.Value)) return false;
        }
        return true;
    }

    private static bool BurnDirectoryProtected(string directory, string programs)
    {
        static bool Protected(FileSystemInfo item)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
            return BurnAccessProtected(item is DirectoryInfo dir ? dir.GetAccessControl(sections) : ((FileInfo)item).GetAccessControl(sections),
                (int)(FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions |
                    FileSystemRights.TakeOwnership | FileSystemRights.DeleteSubdirectoriesAndFiles));
        }

        // The bundle can launch a machine process over installed modules. Do
        // not inspect only the main PE and overlook user-writable descendants.
        if (!Protected(new DirectoryInfo(programs))) return false;
        int remaining = 65536;
        bool Walk(DirectoryInfo parent, int depth)
        {
            if (depth > 32 || !Protected(parent)) return false;
            foreach (var item in parent.EnumerateFileSystemInfos())
            {
                if (--remaining < 0 || !(item is DirectoryInfo sub ? Walk(sub, depth + 1) : Protected(item))) return false;
            }
            return true;
        }
        return Walk(new DirectoryInfo(directory), 0);
    }

    private static string? BurnImage(FileStream locked, BurnChain chain, Version raw, string version, Subsystem type)
    {
        if (!SingleUserFile(locked) || locked.Length is 0 or > 32 * 1024 * 1024 ||
            OfficialExeTrust.VerifiedSubject(locked) != chain.Signer) return null;
        locked.Position = 0;
        OfficialExeTrust.ValidateImage(locked);
        locked.Position = 0;
        using var pe = new PEReader(locked, PEStreamOptions.LeaveOpen);
        var info = FileVersionInfo.GetVersionInfo(locked.Name);
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.PEHeader?.Subsystem != type ||
            info.CompanyName != chain.Publisher || info.OriginalFilename != Path.GetFileName(locked.Name) ||
            info.ProductVersion != version || info.FileVersion != version || info.FileMajorPart != raw.Major ||
            info.FileMinorPart != raw.Minor || info.FileBuildPart != raw.Build) return null;
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(locked.Name));
        try { if (running.Length != 0) return null; }
        finally { foreach (var process in running) process.Dispose(); }
        locked.Position = 0;
        return Convert.ToHexString(SHA256.HashData(locked));
    }

    private static string? BurnLauncherDigest(BurnChain chain, string sid)
    {
        if (MsiEnumRelatedProductsW(chain.LauncherFamily, 0, 0, new StringBuilder(39)) == 259)
            return WinGetScopeGuard.Digest(chain.LauncherFamily + ":none");
        // An existing launcher must be newer than either bundle's payload,
        // be a single verified user installation, and remain unchanged.
        if (OnlyCompanionProduct(chain.LauncherFamily) is not { } code || UserCachePath(code, sid) is not { } path)
            return null;
        using var locked = OpenInspectionFile(path);
        if (!SingleUserFile(locked) || locked.Length is 0 or > UserMsiTarget.Limit ||
            OfficialExeTrust.VerifiedSubject(locked) != chain.Signer ||
            MsiPackageReader.ReadUserDatabase(path) is not { } database ||
            !MsiPackageFacts.SameCode(database.Facts.ProductCode, code) ||
            !MsiPackageFacts.SameCode(database.Facts.UpgradeCode, chain.LauncherFamily) ||
            database.Manufacturer != chain.Publisher ||
            MsiUpgradeRule.VersionKey(database.Facts.ProductVersion) is not { } installed ||
            MsiUpgradeRule.VersionKey(chain.LauncherVersion) is not { } target || installed <= target ||
            Read(@"ARP\User\X86\" + code, database.Facts.ProductVersion) is not { Context: 2 } reg ||
            reg.UserSid != sid || !MsiPackageFacts.SameCode(reg.PackageCode, database.Facts.PackageCode) ||
            reg.Language != database.Facts.Language || !UserMsiFamilyMatches(database, code, sid)) return null;
        var machine = UserArpMatches(database, code, true);
        if (!machine && !UserArpMatches(database, code, false)) return null;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), database.RelativeDirectory);
        using var pins = PinInspectionFolder(folder);
        var file = database.Files.First(f => f.ExpectedOnX64 && f.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        using var exe = OpenInspectionFile(Path.Combine(folder, file.FileName));
        if (FileVersionInfo.GetVersionInfo(exe.Name).ProductVersion is not { } version ||
            UserFilesDigest(database, code, sid, version, chain.Signer) is not { } files || UserCachePath(code, sid) != path)
            return null;
        locked.Position = 0;
        return WinGetScopeGuard.Digest(JsonSerializer.Serialize(new
        {
            machine, reg, files, cache = Convert.ToHexString(SHA256.HashData(locked))
        }));
    }
}
