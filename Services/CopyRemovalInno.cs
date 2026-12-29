using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static partial class MsiRegistrationReader
{
    // Share existing final-path and hard-link checks. The parent stays pinned through dispatch.
    internal static bool SingleCopyRemovalFile(FileStream stream) => SingleUserFile(stream);
}

internal static class CopyRemovalInno
{
    private const string Arp = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string Prefix = @"ARP\Machine\X64\";
    private const string Suffix = "_is1";

    internal static string? Account()
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64 || WinGetScopeGuard.CurrentIsAdministrator() ||
            !Environment.UserInteractive) return null;
        using var identity = WindowsIdentity.GetCurrent();
        return identity.IsAuthenticated && !identity.IsSystem ? identity.User?.Value : null;
    }

    // Only canonical Inno AppIds naming a single leaf in Program Files.
    internal static bool IsSupported(WinGetCopyChoice copy) =>
        copy is { Scope: "machine", Architecture: "x64" } && copy.LocalId.StartsWith(Prefix, StringComparison.Ordinal) &&
        Regex.IsMatch(copy.LocalId[Prefix.Length..], @"\A[A-Za-z0-9][A-Za-z0-9_ +.-]{0,88}[A-Za-z0-9]_is1\z") &&
        !copy.LocalId.Contains("..", StringComparison.Ordinal);

    internal static string Unsupported(IReadOnlyList<WinGetCopyChoice> copies)
    {
        // The icon value is only a reason to block. Never open it, follow a UNC path or derive a command from it.
        try
        {
            var icons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var copy in copies)
            {
                if (!WinGetScopeGuard.ValidLocalId(copy.LocalId, copy.Scope)) continue;
                var parts = copy.LocalId.Split('\\');
                using var root = RegistryKey.OpenBaseKey(copy.Scope == "user" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                    parts[2] == "X64" ? RegistryView.Registry64 : RegistryView.Registry32);
                using var key = root.OpenSubKey(Arp + parts[3]);
                if (key?.GetValue("DisplayIcon", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
                    continue;
                var icon = Regex.Replace(raw, @",\s*-?\d+\z", "").Trim('"');
                if (Path.IsPathFullyQualified(icon) && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !icons.Add(icon))
                    return LocalizationService.Text(
                        "Più registrazioni indicano lo stesso eseguibile. Disinstallarne una potrebbe rimuovere anche la copia da conservare.",
                        "Multiple registrations point to the same executable. Removing one could also remove the copy you intend to keep.");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or System.Security.SecurityException) { }
        return LocalizationService.Text(
            "Il percorso del programma non dimostra quale copia verrà rimossa. Serve un disinstallatore separato e verificabile in una cartella di sistema protetta.",
            "The application path does not prove which copy will be removed. A separate verified uninstaller in a protected system folder is required.");
    }

    internal static CopyRemovalFiles? Inspect(WinGetCopyChoice copy, ICollection<IDisposable> pins)
    {
        if (!IsSupported(copy)) return null;
        var keyName = copy.LocalId[Prefix.Length..];
        var appId = keyName[..^Suffix.Length];
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var directory = Path.Combine(root, appId);
        var exe = Path.Combine(directory, "unins000.exe");
        var dat = Path.ChangeExtension(exe, ".dat");
        var msg = Path.ChangeExtension(exe, ".msg");
        if (!WinGetCopyEvidenceReader.ValidMachineExeLocation(directory) || !UniqueRegistration(keyName, false)) return null;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var entry = machine.OpenSubKey(Arp + keyName);
        object? Value(string key) => entry?.GetValue(key, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (entry is null || Value("WindowsInstaller") is not null || Value("SystemComponent") is not null ||
            Value("NoRemove") is not null || Value("ParentKeyName") is not null ||
            Value("Inno Setup: Setup Version") is not string setup || !setup.StartsWith("6.", StringComparison.Ordinal) ||
            Value("Inno Setup: App Path") as string != directory || Value("InstallLocation") as string != directory + "\\" ||
            Value("UninstallString") as string != "\"" + exe + "\"" ||
            Value("DisplayName") as string != copy.Name || Value("DisplayVersion") as string != copy.InstalledVersion ||
            Value("Publisher") is not string publisher || string.IsNullOrWhiteSpace(publisher) ||
            publisher.Length > 160 || publisher.Any(char.IsControl) ||
            Value("DisplayIcon") is not string icon || !Regex.IsMatch(Path.GetFileName(icon), @"\A[A-Za-z0-9_. -]+\.exe\z") ||
            icon != Path.Combine(directory, Path.GetFileName(icon)) || icon.Equals(exe, StringComparison.OrdinalIgnoreCase))
            return null;

        pins.Add(MsiRegistrationReader.PinInspectionFolder(directory));
        if (!Protected(new DirectoryInfo(root)) || !Protected(new DirectoryInfo(directory))) return null;
        var application = Open(icon, pins);
        var uninstaller = Open(exe, pins);
        var log = Open(dat, pins);
        var messages = Open(msg, pins);
        if (application is null || uninstaller is null || log is null || messages is null) return null;
        OfficialExeTrust.ValidateImage(application);
        OfficialExeTrust.ValidateImage(uninstaller);
        var signer = OfficialExeTrust.VerifiedSubject(application);
        if (signer is null || !OfficialExeTrust.FullSubject(signer) || OfficialExeTrust.VerifiedSubject(uninstaller) != signer)
            return null;
        application.Position = 0;
        using var image = new PEReader(application, PEStreamOptions.LeaveOpen);
        var program = FileVersionInfo.GetVersionInfo(icon);
        var remover = FileVersionInfo.GetVersionInfo(exe);
        if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64 || program.CompanyName != publisher ||
            program.ProductName is not { Length: > 0 } product || program.FileVersion != program.ProductVersion ||
            program.ProductVersion != copy.InstalledVersion && program.ProductVersion != copy.InstalledVersion + ".0" ||
            copy.Name != product && copy.Name != product + " " + copy.InstalledVersion ||
            remover.CompanyName?.Trim() != publisher || remover.FileDescription?.Trim() != "Setup/Uninstall" ||
            remover.ProductName?.Trim() != copy.Name || !LogMatches(log, appId, product, copy) ||
            InUse(icon) || InUse(exe)) return null;
        return new(directory, publisher, product, signer, icon, exe,
            string.Join(".", new[] { application, uninstaller, log, messages }.Select(Digest)));
    }

    // The local AppId and uninstall journal must identify the same registration.
    // Unknown formats stay manual. Never interpret, replay or edit uninstall records.
    internal static bool LogMatches(Stream stream, string appId, string product, WinGetCopyChoice copy)
    {
        if (stream.Length < 448) return false;
        Span<byte> header = stackalloc byte[448];
        stream.ReadExactly(header);
        static string Read(ReadOnlySpan<byte> part)
        {
            int end = part.IndexOf((byte)0);
            return end < 0 || part[end..].IndexOfAnyExcept((byte)0) >= 0 ? "" : Encoding.ASCII.GetString(part[..end]);
        }
        var name = Read(header[192..320]);
        return Read(header[..64]) == "Inno Setup Uninstall Log (b) 64-bit" && Read(header[64..192]) == appId &&
            (name == product || name == copy.Name || name == product + " " + copy.InstalledVersion.Split('.')[0]) &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[320..]) is >= 1048 and <= 1055 &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[324..]) > 0 &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[328..]) == stream.Length;
    }

    private static FileStream? Open(string path, ICollection<IDisposable> pins)
    {
        var stream = MsiRegistrationReader.OpenInspectionFile(path);
        pins.Add(stream);
        return stream.Length is > 0 and <= 128 * 1024 * 1024 && MsiRegistrationReader.SingleCopyRemovalFile(stream) &&
            Protected(new FileInfo(path)) ? stream : null;
    }

    private static bool InUse(string path)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try { return processes.Length != 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static string Digest(FileStream stream)
    {
        stream.Position = 0;
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Permit privileged owners only. An ordinary principal must not be able to modify the
    // launcher, the installation directory or the unsigned companion files before UAC.
    private static bool Protected(FileSystemInfo path)
    {
        const string installer = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        static bool Trusted(SecurityIdentifier? sid) => sid?.Value is "S-1-5-18" or "S-1-5-32-544" or installer;
        FileSystemSecurity acl = path is DirectoryInfo directory ? directory.GetAccessControl() : ((FileInfo)path).GetAccessControl();
        var sd = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (!Trusted(sd.Owner) || sd.DiscretionaryAcl is null) return false;
        const int mutation = 0x10000000 | 0x40000000 | (int)(FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);
        foreach (var ace in sd.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce common || common.IsCallback ||
                common.AceQualifier == AceQualifier.AccessAllowed && (common.AccessMask & mutation) != 0 &&
                !Trusted(common.SecurityIdentifier)) return false;
        }
        return true;
    }

    private static bool UniqueRegistration(string name, bool absent)
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(Arp + name);
            if ((key is not null) != (!absent && hive == RegistryHive.LocalMachine && view == RegistryView.Registry64)) return false;
        }
        return true;
    }

    internal static bool Absent(WinGetCopyChoice copy, CopyRemovalFiles files) =>
        IsSupported(copy) && UniqueRegistration(copy.LocalId[Prefix.Length..], true) &&
        Missing(files.Executable) && Missing(files.Application) && Missing(Path.ChangeExtension(files.Executable, ".dat"));

    private static bool Missing(string path)
    {
        try { File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }
}
