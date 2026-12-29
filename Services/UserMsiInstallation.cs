using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record UserMsiInstallation(MsiRegistrationEvidence Registration, string Signer,
    string FilesDigest, UserMsiDatabase Database);

internal static partial class MsiRegistrationReader
{
    // The ARP entry identifies the WinGet row, not the Windows Installer context.
    // Only the standalone per-user path may consume this evidence. Never expose
    // it as machine evidence through the normal Read(localId, ...) API.
    internal static UserMsiInstallation? ReadUserInstallation(string localId, WinGetInstallerVariant recipe,
        string advertisedVersion, string accountSid)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64 ||
            recipe is not { Type: "msi" or "wix", Architecture: "x86", HasVersionMapping: true,
                MappingDisplayName.Length: > 0, DisplayVersion.Length: > 0, Hash.Length: 64 } ||
            !recipe.Hash.All(Uri.IsHexDigit) || !MsiPackageFacts.IsCode(recipe.ProductCode) ||
            !MsiPackageFacts.IsCode(recipe.MappingUpgradeCode) ||
            !MsiPackageFacts.SameCode(recipe.ProductCode, recipe.MappingProductCode) ||
            !SoftwareVersionEvidence.IsValidVersion(advertisedVersion)) return null;

        var product = recipe.ProductCode.ToUpperInvariant();
        var userId = @"ARP\User\X86\" + product;
        var machineRow = string.Equals(localId, @"ARP\Machine\X86\" + product, StringComparison.OrdinalIgnoreCase);
        if (!machineRow && !string.Equals(localId, userId, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var caller = WindowsIdentity.GetCurrent();
            if (string.IsNullOrEmpty(accountSid) || caller.User?.Value != accountSid || !UserMsiPolicyAllows() ||
                Read(userId, recipe.DisplayVersion) is not { Context: 2 } registration ||
                registration.UserSid != accountSid || UserCachePath(product, accountSid) is not { } path) return null;

            using var folder = PinInspectionFolder(Path.GetDirectoryName(path)!);
            using var locked = OpenInspectionFile(path);
            if (locked.Length is 0 or > UserMsiTarget.Limit || !SingleUserFile(locked) ||
                !Convert.ToHexString(SHA256.HashData(locked)).Equals(recipe.Hash, StringComparison.OrdinalIgnoreCase))
                return null;
            locked.Position = 0;
            if (OfficialExeTrust.VerifiedSubject(locked) is not { } signer || !OfficialExeTrust.FullSubject(signer) ||
                MsiPackageReader.ReadUserDatabase(path) is not { Facts: { Architecture: "x86", AllUsers: "" } facts } database ||
                !MsiPackageFacts.SameCode(facts.ProductCode, product) ||
                !MsiPackageFacts.SameCode(facts.PackageCode, registration.PackageCode) ||
                !MsiPackageFacts.SameCode(facts.UpgradeCode, recipe.MappingUpgradeCode) ||
                facts.Language != registration.Language || facts.ProductVersion != registration.ProductVersion ||
                facts.ProductVersion != recipe.DisplayVersion || database.Name != recipe.MappingDisplayName ||
                string.IsNullOrWhiteSpace(database.Manufacturer) ||
                !new X500DistinguishedName(signer).EnumerateRelativeDistinguishedNames().Any(rdn =>
                    !rdn.HasMultipleElements && rdn.GetSingleElementType().Value == "2.5.4.10" &&
                    rdn.GetSingleElementValue() == database.Manufacturer)) return null;

            bool Current() => UserMsiFamilyMatches(database, product, accountSid) &&
                UserArpMatches(database, product, machineRow) && UserCachePath(product, accountSid) == path &&
                Read(userId, recipe.DisplayVersion) == registration;
            if (!Current() || UserFilesDigest(database, product, accountSid, advertisedVersion, signer) is not { } digest ||
                !Current() || !UserMsiPolicyAllows()) return null;
            return new(registration with { PackageArchitecture = facts.Architecture }, signer, digest, database);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or InvalidOperationException or NotSupportedException or COMException
            or CryptographicException or InvalidDataException or BadImageFormatException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    private static bool UserMsiPolicyAllows()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var policy = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Installer");
            if (policy is null) continue;
            foreach (var name in new[] { "AlwaysInstallElevated", "DisableMSI", "DisableUserInstalls" })
                if (policy.GetValue(name) is not (null or 0)) return false;
        }
        return true;
    }

    private static string? UserMsiProperty(string product, string sid, string property)
    {
        var text = new StringBuilder(4096);
        uint count = 4096;
        return MsiGetProductInfoExW(product, sid, 2, property, text, ref count) == 0 ? text.ToString() : null;
    }

    private static string? UserCachePath(string product, string sid)
    {
        if (UserMsiProperty(product, sid, "LocalPackage") is not { } path) return null;
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        return cache.Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(Path.GetFileName(path), @"\A[A-Za-z0-9_-]{1,80}\.[Mm][Ss][Ii]\z") ? path : null;
    }

    private static bool UserMsiFamilyMatches(UserMsiDatabase db, string product, string sid) =>
        OnlyCompanionProduct(db.Facts.UpgradeCode.ToUpperInvariant()) == product &&
        db.OtherFamilies.All(family => MsiPackageFacts.IsCode(family) &&
            MsiEnumRelatedProductsW(family.ToUpperInvariant(), 0, 0, new StringBuilder(39)) == 259) &&
        MsiEnumPatchesExW(product, sid, 2, 15, 0, new StringBuilder(39), new StringBuilder(39),
            out _, null, IntPtr.Zero) == 259 &&
        UserMsiProperty(product, sid, "AssignmentType") == "0" &&
        UserMsiProperty(product, sid, "InstalledProductName") == db.Name &&
        UserMsiProperty(product, sid, "Publisher") == db.Manufacturer;

    private static bool UserArpMatches(UserMsiDatabase db, string product, bool machineRow)
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        bool found = false;
        // The current user's uninstall key is shared between registry views.
        foreach (var (hive, view, expected) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry32, machineRow),
            (RegistryHive.LocalMachine, RegistryView.Registry64, false),
            (RegistryHive.CurrentUser, RegistryView.Default, !machineRow)
        })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var arp = root.OpenSubKey(key);
            if (arp is null) { if (expected) return false; continue; }
            foreach (var name in arp.GetSubKeyNames())
            {
                using var item = arp.OpenSubKey(name);
                if (item is null) return false;
                var display = item.GetValue("DisplayName", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var sameCode = MsiPackageFacts.SameCode(name, product);
                if (!sameCode && !string.Equals(display, db.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (!sameCode || !expected || found || display != db.Name ||
                    item.GetValue("Publisher") as string != db.Manufacturer ||
                    item.GetValue("DisplayVersion") as string != db.Facts.ProductVersion ||
                    item.GetValue("WindowsInstaller") is not 1 || item.GetValue("SystemComponent") is not (null or 0))
                    return false;
                found = true;
            }
        }
        return found;
    }

    private static string? UserFilesDigest(UserMsiDatabase db, string product, string sid, string version, string signer)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root) || Path.IsPathRooted(db.RelativeDirectory) ||
            db.RelativeDirectory.Split('\\').Any(part => part is "" or "." or ".." || part.Contains('/')) ||
            db.Files.Length is 0 or > 64 || !db.Files.Any(f => f.ExpectedOnX64 && IsExe(f))) return null;
        var directory = Path.Combine(root, db.RelativeDirectory);
        using var pins = PinInspectionFolder(directory);
        var names = db.Files.Where(f => f.ExpectedOnX64).Select(f => f.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool ExactDirectory() => Directory.EnumerateFileSystemEntries(directory).Take(db.Files.Length + 1)
            .Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(names.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        if (!ExactDirectory() || db.Files.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != db.Files.Length)
            return null;

        var held = new List<FileStream>();
        try
        {
            var proof = new StringBuilder(directory).Append('\0');
            foreach (var file in db.Files.OrderBy(f => f.ComponentCode, StringComparer.Ordinal))
            {
                if (!MsiPackageFacts.IsCode(file.ComponentCode) || Path.GetFileName(file.FileName) != file.FileName ||
                    file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !IsExe(file) && !file.FileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;
                var path = Path.Combine(directory, file.FileName);
                if (!UserComponentMatches(product, sid, file, path)) return null;
                if (!file.ExpectedOnX64) continue;
                var stream = OpenInspectionFile(path);
                held.Add(stream);
                if (!SingleUserFile(stream) || stream.Length != file.Size || file.Size is <= 0 or > 64 * 1024 * 1024 ||
                    OfficialExeTrust.VerifiedSubject(stream) != signer) return null;
                var info = FileVersionInfo.GetVersionInfo(path);
                if (info.CompanyName != db.Manufacturer || info.ProductVersion != version ||
                    $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}" != file.Version)
                    return null;
                if (IsExe(file))
                {
                    stream.Position = 0;
                    OfficialExeTrust.ValidateImage(stream);
                }
                stream.Position = 0;
                proof.Append(file.ComponentCode).Append('\0').Append(file.FileName).Append('\0')
                    .Append(Convert.ToHexString(SHA256.HashData(stream))).Append('\0');
            }
            foreach (var file in db.Files)
            {
                if (!UserComponentMatches(product, sid, file, Path.Combine(directory, file.FileName))) return null;
                if (!file.ExpectedOnX64 || !IsExe(file)) continue;
                var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file.FileName));
                try { if (running.Length != 0) return null; }
                finally { foreach (var process in running) process.Dispose(); }
            }
            return ExactDirectory() ? WinGetScopeGuard.Digest(proof.ToString()) : null;
        }
        finally { foreach (var handle in held) handle.Dispose(); }

        static bool IsExe(UserMsiFile file) => file.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool UserComponentMatches(string product, string sid, UserMsiFile file, string path)
    {
        var owner = new StringBuilder(39);
        var user = new StringBuilder(256);
        uint size = 256;
        if (MsiEnumClientsExW(file.ComponentCode, null, 7, 0, owner, out var context, user, ref size) != 0 ||
            context != 2 || user.ToString() != sid || !MsiPackageFacts.SameCode(owner.ToString(), product)) return false;
        size = 256;
        if (MsiEnumClientsExW(file.ComponentCode, null, 7, 1, owner, out _, user, ref size) != 259) return false;
        var value = new StringBuilder(4096);
        size = 4096;
        int state = MsiGetComponentPathExW(product, file.ComponentCode, sid, 2, value, ref size);
        return file.ExpectedOnX64 ? state == 3 && path.Equals(value.ToString(), StringComparison.OrdinalIgnoreCase)
            : state is -7 or 2 && value.Length == 0; // NOTUSED or ABSENT, also absent from the pinned directory.
    }

    private static bool SingleUserFile(FileStream stream) => FinalPathMatches(stream.SafeFileHandle, stream.Name) &&
        GetFileInformationByHandle(stream.SafeFileHandle, out var info) && info.Links == 1;

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct UserFileInfo { [FieldOffset(40)] internal uint Links; }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out UserFileInfo info);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiGetComponentPathExW(string product, string component, string userSid, uint context,
        StringBuilder path, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiEnumClientsExW(string component, string? userSid, uint context, uint index,
        StringBuilder product, out uint installedContext, StringBuilder sid, ref uint length);
}
