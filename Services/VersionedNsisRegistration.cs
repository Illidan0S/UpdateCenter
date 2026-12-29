using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Only a single, signed machine installation below Program Files. No registry
// command or executable path is passed through to the installer.
internal static class VersionedNsisRegistration
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    internal static string RemovalNotice => LocalizationService.Text(
        "WinGet avvierà la rimozione della vecchia versione. Completa l’eventuale finestra di rimozione prima di accettare la richiesta UAC del nuovo installer. In caso di errore o annullamento potresti dover reinstallare il programma.",
        "WinGet will start removing the old version. Finish any uninstall prompt before accepting the new installer's UAC prompt. Failure or cancellation may require reinstalling the application.");
    private static string Programs => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    internal static bool SafeName(string? name) => name is { Length: > 0 and <= 80 } &&
        Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_.+ -]*\z") && !name.EndsWith('.') && !name.EndsWith(' ') &&
        !Regex.IsMatch(name, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Destination(VersionedNsisBinding binding) =>
        Path.Combine(Programs, binding.Installed.VendorDirectory, binding.Product + " " + binding.TargetVersion);

    internal static SignedNsisCopy? Read(string product, string version, string display, string vacantVersion)
    {
        var name = product + " " + version;
        if (!SafeName(product) || !Version.TryParse(version, out _) ||
            !Version.TryParse(vacantVersion, out _) ||
            !Path.IsPathFullyQualified(Programs) || !Regex.IsMatch(Programs, @"\A[A-Za-z]:\\[A-Za-z0-9 _.-]+\z")) return null;
        try
        {
            // Count all sibling keys before filtering by version or visibility.
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var entries = root.OpenSubKey(Uninstall);
                if (entries is null) return null;
                var matching = entries.GetSubKeyNames().Where(k => k.Equals(product, StringComparison.OrdinalIgnoreCase) ||
                    k.StartsWith(product + " ", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry64
                    ? matching is not [var only] || only != name : matching.Length != 0) return null;
            }

            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(Uninstall + "\\" + name);
            if (key is null) return null;
            string? Field(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s &&
                key.GetValueKind(field) == RegistryValueKind.String ? s : null;
            if (Field("DisplayName") != name || Field("DisplayVersion") != display || Field("Publisher") is not { } publisher ||
                Field("InstallLocation") is not { } folder || Field("DisplayIcon") is not { } icon ||
                Field("UninstallString") is not { } command ||
                key.GetValue("InstallType") is not (null or "HKLM") || key.GetValue("QuietUninstallString") is not null ||
                key.GetValue("WindowsInstaller") is not null || key.GetValue("SystemComponent") is not null) return null;
            var parent = Path.GetDirectoryName(folder);
            if (parent is null || Path.GetFileName(parent) is not { } vendor || !SafeName(vendor) ||
                folder != Path.Combine(Programs, vendor, name) ||
                new[] { "Common Files", "WindowsApps", "ModifiableWindowsApps" }.Contains(vendor, StringComparer.OrdinalIgnoreCase))
                return null;
            var bin = Path.GetDirectoryName(icon);
            if (bin is null || bin != folder && bin != Path.Combine(folder, "bin")) return null;
            var uninstall = Path.Combine(bin, "Uninstall.exe");
            var file = Path.GetFileName(icon);
            if (icon != Path.Combine(bin, file) || icon.Equals(uninstall, StringComparison.OrdinalIgnoreCase) ||
                command != uninstall && command != "\"" + uninstall + "\"" ||
                !WinGetCopyEvidenceReader.SafePath(icon) || !WinGetCopyEvidenceReader.SafePath(uninstall) ||
                !ResolvesExactly(command, uninstall)) return null;
            // Enumeration also finds broken junctions and files at the destination.
            if (Directory.EnumerateFileSystemEntries(parent, product + " " + vacantVersion).Any()) return null;
            using var app = File.OpenRead(icon);
            using var remover = File.OpenRead(uninstall);
            var signer = OfficialExeTrust.VerifiedSubject(app);
            if (signer is null || OfficialExeTrust.VerifiedSubject(remover) != signer || !SignerMatches(signer, publisher)) return null;
            using var image = new PEReader(app, PEStreamOptions.LeaveOpen);
            var main = FileVersionInfo.GetVersionInfo(icon);
            var remove = FileVersionInfo.GetVersionInfo(uninstall);
            if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64 || main.ProductName != product ||
                main.CompanyName != publisher || main.OriginalFilename != file || !MatchesBuild(main.ProductVersion, display) ||
                remove.CompanyName != publisher || remove.ProductName != product ||
                remove.FileVersion != display || remove.ProductVersion != version) return null;
            app.Position = remover.Position = 0;
            return new(vendor, Path.GetRelativePath(folder, icon), publisher, WinGetScopeGuard.Digest(signer),
                Convert.ToHexString(SHA256.HashData(app)), Convert.ToHexString(SHA256.HashData(remover)));
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or CryptographicException or NotSupportedException or
            System.ComponentModel.Win32Exception or EntryPointNotFoundException) { return null; }
    }

    private static bool SignerMatches(string subject, string publisher) =>
        OfficialExeTrust.FullSubject(subject) && new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames()
            .Any(name => !name.HasMultipleElements && name.GetSingleElementType().Value == "2.5.4.10" &&
                name.GetSingleElementValue() == publisher);

    internal static bool MatchesBuild(string? fileVersion, string build) =>
        fileVersion is { Length: < 128 } && Regex.IsMatch(fileVersion,
            @"\A" + Regex.Escape(build) + @"(?:\.0)?(?:-[A-Z0-9]{1,12})?\z", RegexOptions.CultureInvariant);

    // WinGet resolves the registered command with this API. Reject unexpected
    // arguments, alternate executable paths and ambiguous unquoted paths.
    private static bool ResolvesExactly(string command, string expected)
    {
        int hr = SHEvaluateSystemCommandTemplate(command, out var exe, IntPtr.Zero, out var args);
        try { return hr == 0 && Marshal.PtrToStringUni(exe) == expected && string.IsNullOrEmpty(Marshal.PtrToStringUni(args)); }
        finally { Marshal.FreeCoTaskMem(exe); Marshal.FreeCoTaskMem(args); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHEvaluateSystemCommandTemplate(string command, out nint executable, nint line, out nint arguments);
}
