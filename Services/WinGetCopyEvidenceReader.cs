using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class WinGetCopyEvidenceReader
{
    internal static WinGetCopyEvidence? Read(string localId) => Read(localId, locationOnly: false, out _);

    internal static (string Location, string DisplayVersion)? ReadMachineExeLocation(string localId)
    {
        var copy = Read(localId, locationOnly: true, out var location);
        return location is not null && copy is not null ? (location, copy.DisplayVersion) : null;
    }

    internal static bool ValidMachineExeLocation(string? path)
    {
        if (!WinGetPortableRegistration.ValidLocation(path)) return false;
        var parent = Path.GetDirectoryName(path);
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Any(folder => WinGetPortableRegistration.Equal(parent, Environment.GetFolderPath(folder))) &&
            !new[] { "Common Files", "WindowsApps", "ModifiableWindowsApps" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
    }

    private static WinGetCopyEvidence? Read(string localId, bool locationOnly, out string? location)
    {
        location = null;
        var parts = localId.Split('\\');
        if (parts.Length != 4 || parts[0] != "ARP" || parts[1] is not ("User" or "Machine") ||
            parts[2] is not ("X64" or "X86" or "Arm64" or "Arm")) return null;
        try
        {
            using var root = RegistryKey.OpenBaseKey(parts[1] == "User" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                parts[2] is "X86" or "Arm" ? RegistryView.Registry32 : RegistryView.Registry64);
            using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + parts[3], false);
            var raw = entry?.GetValue("DisplayVersion") as string;
            if (!SoftwareVersionEvidence.IsValidVersion(raw)) return null;
            var basic = new WinGetCopyEvidence(raw!);
            if (entry?.GetValue("WindowsInstaller") is int msi && msi == 1)
            {
                var registration = MsiRegistrationReader.Read(localId, raw!);
                if (registration is null) return null;
                // Freeze the native registration alongside the ARP observation.
                // An HKLM uninstall key alone does not prove machine context.
                basic = basic with { MsiRegistration = registration };
            }
            var publisher = entry?.GetValue("Publisher") as string ?? "";
            var uninstall = entry?.GetValue("UninstallString") as string ?? "";
            // Only a quoted exact uninstall executable supplies a directory.
            // No shell parsing, PATH lookup, recursive search or installer API.
            if (!uninstall.StartsWith('"')) return basic;
            var end = uninstall.IndexOf('"', 1);
            if (end < 2) return basic;
            var uninstaller = uninstall[1..end];
            var directory = Path.GetDirectoryName(uninstaller);
            if (directory is null || !SafePath(uninstaller) || !Directory.Exists(directory)) return basic;
            var uninstallVersion = FileVersionInfo.GetVersionInfo(uninstaller);
            if (string.IsNullOrWhiteSpace(uninstallVersion.ProductName) || uninstallVersion.FileVersion != raw ||
                NormalizePublisher(uninstallVersion.CompanyName) != NormalizePublisher(publisher)) return basic;
            if (locationOnly)
            {
                if (parts[1] != "Machine" || basic.MsiRegistration is not null || NormalizePublisher(publisher).Length == 0 ||
                    entry?.GetValue("InstallLocation") is not string registered || !ValidMachineExeLocation(directory) ||
                    !WinGetPortableRegistration.Equal(Path.TrimEndingDirectorySeparator(registered), directory) ||
                    entry.GetValue("DisplayIcon") is not string displayIcon) return basic;
                // A locked application can stay at its old version after the uninstaller and ARP have advanced.
                var app = displayIcon.Trim('"');
                if (WinGetPortableRegistration.Equal(app, uninstaller) ||
                    !WinGetPortableRegistration.Equal(Path.GetDirectoryName(app), directory) || !SafePath(app)) return basic;
                var product = FileVersionInfo.GetVersionInfo(app);
                if (product.ProductName == uninstallVersion.ProductName && product.CompanyName == uninstallVersion.CompanyName &&
                    SoftwareVersionEvidence.Compare(product.ProductVersion, raw) == SoftwareVersionRelation.Equal)
                    location = directory;
                return basic;
            }
            var paths = Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly).Take(33).ToArray();
            if (paths.Length > 32) return basic;
            var candidates = new List<WinGetCopyEvidence>();
            foreach (var path in paths)
            {
                if (path.Equals(uninstaller, StringComparison.OrdinalIgnoreCase) || !SafePath(path)) continue;
                var version = FileVersionInfo.GetVersionInfo(path);
                if (version.FileVersion != raw || string.IsNullOrWhiteSpace(version.ProductName) ||
                    !Path.GetFileNameWithoutExtension(path).Equals(version.ProductName, StringComparison.OrdinalIgnoreCase) ||
                    version.ProductName != uninstallVersion.ProductName || version.CompanyName != uninstallVersion.CompanyName ||
                    !SoftwareVersionEvidence.IsValidVersion(version.ProductVersion) ||
                    NormalizePublisher(version.CompanyName) != NormalizePublisher(publisher) || NormalizePublisher(publisher).Length == 0) continue;
                using var file = File.OpenRead(path);
                candidates.Add(basic with { ExecutablePath = Path.GetFullPath(path), ProductName = version.ProductName,
                    CompanyName = version.CompanyName!, ProductVersion = version.ProductVersion!,
                    ExecutableSha256 = Convert.ToHexString(SHA256.HashData(file)) });
            }
            return candidates.Count == 1 ? candidates[0] : basic;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return null; }
    }

    // The ARP registry view is not the executable's architecture. If WinGet
    // omits it, inspect only the product executable beside the registered uninstaller.
    internal static string? ReadArchitecture(string localId, string name, string version)
    {
        var parts = localId.Split('\\');
        if (parts.Length != 4 || !WinGetScopeGuard.ValidLocalId(localId, parts[1] == "User" ? "user" : "machine")) return null;
        try
        {
            using var root = RegistryKey.OpenBaseKey(parts[1] == "User" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                parts[2] is "X86" or "Arm" ? RegistryView.Registry32 : RegistryView.Registry64);
            using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + parts[3], false);
            if (entry?.GetValue("DisplayName") as string != name || entry.GetValue("DisplayVersion") as string != version ||
                entry.GetValue("UninstallString") is not string uninstall || !uninstall.StartsWith('"')) return null;
            var end = uninstall.IndexOf('"', 1);
            if (end < 2 || !SafePath(uninstall[1..end])) return null;
            var product = name.EndsWith(" " + version, StringComparison.Ordinal) ? name[..^(version.Length + 1)] : name;
            if (product.Length == 0 || product.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            var path = Path.Combine(Path.GetDirectoryName(uninstall[1..end])!, product + ".exe");
            if (!SafePath(path)) return null;
            using var file = File.OpenRead(path);
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!product.Equals(info.ProductName, StringComparison.OrdinalIgnoreCase) ||
                SoftwareVersionEvidence.Compare(info.ProductVersion, version) != SoftwareVersionRelation.Equal) return null;
            using var image = new PEReader(file);
            return image.PEHeaders.CoffHeader.Machine switch
            {
                Machine.I386 => "x86", Machine.Amd64 => "x64", Machine.Arm64 => "arm64", Machine.ArmThumb2 => "arm", _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or BadImageFormatException or NotSupportedException)
        { return null; }
    }

    private static string NormalizePublisher(string? value) => new((value ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    internal static bool SafePath(string path)
    {
        return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) && NoReparsePoints(path);
    }

    internal static bool NoReparsePoints(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    internal static bool Valid(WinGetCopyEvidence evidence) => SoftwareVersionEvidence.IsValidVersion(evidence.DisplayVersion) &&
        (evidence.MsiRegistration is null || MsiRegistrationReader.Valid(evidence.MsiRegistration, evidence.DisplayVersion)) &&
        (evidence.ExecutablePath.Length == 0
            ? evidence.ProductName.Length == 0 && evidence.CompanyName.Length == 0 && evidence.ProductVersion.Length == 0 && evidence.ExecutableSha256.Length == 0
            : Path.IsPathFullyQualified(evidence.ExecutablePath) && evidence.ExecutablePath.Length <= 1024 &&
              !evidence.ExecutablePath.Any(char.IsControl) && Path.GetExtension(evidence.ExecutablePath).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
              !string.IsNullOrWhiteSpace(evidence.ProductName) && !string.IsNullOrWhiteSpace(evidence.CompanyName) &&
              (Path.GetFileNameWithoutExtension(evidence.ExecutablePath).Equals(evidence.ProductName, StringComparison.OrdinalIgnoreCase) ||
               WinGetScopeGuard.ReviewedCrystalExecutable(evidence)) &&
              SoftwareVersionEvidence.IsValidVersion(evidence.ProductVersion) &&
              System.Text.RegularExpressions.Regex.IsMatch(evidence.ExecutableSha256, "^[A-F0-9]{64}$"));

    internal static bool SameExecutable(WinGetCopyEvidence before, WinGetCopyEvidence after) =>
        before.ExecutablePath.Length > 0 && before.ExecutablePath.Equals(after.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
        before.CompanyName == after.CompanyName && before.ProductName == after.ProductName;
}
