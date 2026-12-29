using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private const string CursorId = "Anysphere.Cursor";
    private const string CursorKey = "{DADADADA-ADAD-ADAD-ADAD-ADADADADADAD}}_is1";
    private const string CursorLocal = @"ARP\User\X64\" + CursorKey;
    private const string CursorLegacyKey = "62625861-8486-5be9-9e46-1da50df5f8ff";
    private const string CursorLegacyLocal = @"ARP\User\X64\" + CursorLegacyKey;
    private const string CursorLegacyName = "Cursor 0.44.11";
    private const string CursorInstalled = "3.12.17";
    private const string CursorPublisher = "CN=\"Anysphere, Inc.\", O=\"Anysphere, Inc.\", L=San Francisco, S=California, C=US";
    private static readonly ReviewedInnoCopies CursorReleases = new(CursorInstalled,
        new CopyRelease("3.36.4", "575EC8C48809E182160C5D9C0F54DBB0E3628A862561E3228868E558C29C072B",
            "https://downloads.cursor.com/production/5bc9968f8fd296fb222e9752a5194c9ae05aa76c/win32/x64/user-setup/CursorUserSetup-x64-3.36.4.exe",
            "358BFA0992D0E9E1A7AE93104BF9B71DB448EA0A2C4D0AACB4E47DFF4099745A"),
        new CopyRelease("3.36.17", "5242C29725A0F0EB2C6A01E21847FEBE9C75008B845E6C2EE57A3C44D1B24528",
            "https://downloads.cursor.com/production/5c09263f429eb7cf507fe340eafd085d06af34b3/win32/x64/user-setup/CursorUserSetup-x64-3.36.17.exe",
            "44FA4ACA191D75132460615DF81C6E34049F8F1D81B1E2B69718176FD5CBDE3B"),
        new CopyRelease("3.36.19", "85939186873A28C6D51415F879CBA796583184E138ED242470A9F5D90A46BD0E",
            "https://downloads.cursor.com/production/f95ea8356c851019b59cc1c68184dccdb45b10a9/win32/x64/user-setup/CursorUserSetup-x64-3.36.19.exe",
            "A9D30193EB430D3596629DBB3851DDAEA79F8450FFFE1096905BD901F080195F"));

    internal Func<WinGetCopyEvidence?> CursorProduct { get; init; } = () => ReadCursorRegistration(false);
    internal Func<string?> CursorLegacyHash { get; init; } = () => ReadCursorRegistration(true)?.ExecutableSha256;

    private static bool CursorPair(CopyDetail[] pair) => pair.Length == 2 &&
        pair.Any(x => x.Identity is { Name: "Cursor (User)", LocalId: CursorLocal, Scope: "user", Architecture: "x64",
            InstallerType: "exe" } && CursorReleases.KnownVersion(x.Identity.Version)) &&
        pair.Any(x => x.Identity is { Name: CursorLegacyName, Version: "0.44.11", LocalId: CursorLegacyLocal,
            Scope: "user", Architecture: "x64", InstallerType: "exe" });

    private static bool CursorBinding(WinGetScopeBinding binding) => binding is
    {
        Scope: "user", Architecture: "x64", InstallerType: "inno", LocalId: CursorLocal,
        RegisteredInstallerCategory: "exe", InstalledType: "", ElevationRequirement: "",
        CopySelection: { CopyCount: 2, ExactName: null, UseLocalId: true, TargetMsiPackageCode: null },
        CopyEvidence: { DisplayVersion: CursorInstalled, ProductVersion: CursorInstalled,
            CompanyName: "Anysphere", ProductName: "Cursor", ExecutablePath.Length: > 0, MsiRegistration: null }
    } && CursorReleases.KnownManifest(binding);

    private bool CursorRecipe(UpdateItem item, WinGetScopeBinding binding, CopyDetail detail, string manifest,
        WinGetInstallerVariant[] recipes) =>
        architecture == "x64" && !(isAdministrator ?? CurrentIsAdministrator)() && CursorBinding(binding) &&
        item.Id == CursorId && CursorReleases.Matches(item, binding, detail, manifest, recipes) &&
        recipes is [{ ProductCode: CursorKey, Custom: "/mergetasks=!runcode",
            NestedType: "", HasVersionMapping: false, InstallLocation: "", RestrictedCapabilities.Count: 0 }];

    private static bool CursorVerificationMatches(PlanItem item, WinGetScopeBinding binding, InstalledIdentity identity,
        WinGetCopyEvidence? copy, bool providerMatches, bool mappedMatches) =>
        binding.CopySelection is null || item.Id != CursorId && binding.LocalId != CursorLocal ||
        item.Id == CursorId && CursorReleases.Matches(item, binding, identity) &&
        CursorBinding(binding) && providerMatches && mappedMatches && identity.Name == "Cursor (User)" &&
        copy is not null && copy.DisplayVersion == item.AvailableVersion && copy.ProductVersion == item.AvailableVersion &&
        copy.ExecutableSha256 != binding.CopyEvidence!.ExecutableSha256;

    // Both ARP entries must name the same standard executable. The NSIS entry
    // has its own old uninstaller, which must not change during the Inno upgrade.
    private static WinGetCopyEvidence? ReadCursorRegistration(bool legacy)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "cursor");
            if (!WinGetPortableRegistration.ValidLocation(directory) ||
                new DriveInfo(Path.GetPathRoot(directory)!).DriveType != DriveType.Fixed) return null;
            var app = Path.Combine(directory, "Cursor.exe");
            var uninstall = Path.Combine(directory, legacy ? "Uninstall Cursor.exe" : "unins000.exe");
            if (!WinGetCopyEvidenceReader.SafePath(app) || !WinGetCopyEvidenceReader.SafePath(uninstall)) return null;
            var productKey = legacy ? CursorLegacyKey : CursorKey;
            if (WinGetInstalledScopeService.RegistrationExists(@"ARP\Machine\X64\" + productKey) != false ||
                WinGetInstalledScopeService.RegistrationExists(@"ARP\Machine\X86\" + productKey) != false) return null;
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = user.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + productKey, false);
            if (key is null || key.GetValue("WindowsInstaller") is not null) return null;
            string? Field(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            var publisher = legacy ? "Cursor AI, Inc." : "Anysphere";
            var version = Field("DisplayVersion");
            if (version is null || (legacy ? version != "0.44.11" : !CursorReleases.KnownVersion(version)) ||
                Field("DisplayName") != (legacy ? CursorLegacyName : "Cursor (User)") || Field("Publisher") != publisher ||
                Field("DisplayIcon") != app + (legacy ? ",0" : "") ||
                Field("UninstallString") != "\"" + uninstall + "\"" + (legacy ? " /currentuser" : "") ||
                (legacy ? key.GetValue("InstallLocation") is not null || key.GetValue("Inno Setup: App Path") is not null :
                    Field("InstallLocation") != directory + "\\" || Field("Inno Setup: App Path") != directory)) return null;
            using var setup = File.OpenRead(uninstall);
            var info = FileVersionInfo.GetVersionInfo(uninstall);
            if (info.ProductName?.Trim() != "Cursor" || info.ProductVersion?.Trim() != version ||
                info.CompanyName?.Trim() != publisher) return null;
            if (legacy) return new(version, ExecutableSha256: Convert.ToHexString(SHA256.HashData(setup)));
            using var file = File.OpenRead(app);
            var product = FileVersionInfo.GetVersionInfo(app);
            if (product.CompanyName != publisher || product.ProductName != "Cursor" || product.OriginalFilename != "Cursor.exe" ||
                product.ProductVersion != version || product.FileVersion != version) return null;
            using (var image = new PEReader(file, PEStreamOptions.LeaveOpen))
                if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64) return null;
            file.Position = 0;
            if (OfficialExeTrust.VerifiedSubject(file) != CursorPublisher) return null;
            file.Position = 0;
            return new(version, ExecutablePath: app, ProductName: "Cursor", CompanyName: publisher, ProductVersion: version,
                ExecutableSha256: Convert.ToHexString(SHA256.HashData(file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or BadImageFormatException or NotSupportedException or CryptographicException or System.ComponentModel.Win32Exception)
        { return null; }
    }
}
