using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // Arduino publishes portable, MSI and per-user NSIS builds together. The
    // NSIS entry has no Scope, so --scope user excludes the correct payload.
    // Only the registered per-user product may use the fixed /currentuser mode.
    private const string ArduinoId = "ArduinoSA.IDE.stable";
    private const string ArduinoProduct = "459fc68c-eb53-59f8-8957-9913bc627af3";
    private const string ArduinoLocal = @"ARP\User\X64\" + ArduinoProduct;

    internal static bool IsArduinoUser(string id, InstalledIdentity? identity) =>
        id == ArduinoId && identity?.LocalId == ArduinoLocal;

    private static bool IsArduinoBinding(WinGetScopeBinding b) =>
        b is { UseNullsoftScopeSwitch: true, IsAlternative: false, CopySelection: null, Scope: "user",
            LocalId: ArduinoLocal, Architecture: "x64", InstallerType: "nullsoft", RegisteredInstallerCategory: "exe",
            InstalledType: "", ElevationRequirement: "", Safety: "Safe", DependencySnapshot: "",
            CopyEvidence: { UnspecifiedScope: true, MsiRegistration: null, ExecutablePath.Length: > 0,
                ProductName: "Arduino IDE", CompanyName: "Arduino SA" } };

    private static bool ArduinoRegistrationMatches(string path)
    {
        try
        {
            using var arp = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + ArduinoProduct);
            using var product = Registry.CurrentUser.OpenSubKey(@"Software\" + ArduinoProduct);
            var directory = Path.GetDirectoryName(path);
            return directory is not null && arp?.GetValue("Publisher") as string == "Arduino SA" &&
                arp.GetValue("UninstallString") as string == $"\"{directory}\\Uninstall Arduino IDE.exe\" /currentuser" &&
                product?.GetValue("InstallLocation") as string == directory;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { return false; }
    }

    private bool ArduinoCopyMatches(InstalledIdentity identity, WinGetCopyEvidence? copy) =>
        identity is { Scope: "user", LocalId: ArduinoLocal, InstallerType: "exe", Architecture: "" or "x64" } &&
        identity.Name == "Arduino IDE " + identity.Version && architecture == "x64" &&
        !(isAdministrator ?? CurrentIsAdministrator)() &&
        copy is { MsiRegistration: null, ProductName: "Arduino IDE", CompanyName: "Arduino SA" } &&
        WinGetCopyEvidenceReader.Valid(copy) && copy.DisplayVersion == identity.Version &&
        SoftwareVersionEvidence.Compare(copy.ProductVersion, identity.Version) == SoftwareVersionRelation.Equal &&
        Path.GetFileName(copy.ExecutablePath) == "Arduino IDE.exe" &&
        (arduinoRegistrationMatches ?? ArduinoRegistrationMatches)(copy.ExecutablePath) &&
        readCopyArchitecture?.Invoke(identity.LocalId, identity.Name, identity.Version) == "x64";

    private async Task<WinGetScopeBinding?> PrepareArduinoAsync(UpdateItem item, string manifest,
        WinGetInstallerMetadata metadata, InstalledIdentity identity, WinGetCopyEvidence copy, string sid,
        string clientVersion, CancellationToken token)
    {
        var target = item.AvailableVersion;
        if (metadata.Id != ArduinoId || metadata.Version != target ||
            !Version.TryParse(target, out var version) || version.Major != 2 || version.Build < 0 ||
            version.Revision != -1 || version.ToString() != target ||
            SoftwareVersionEvidence.Compare(target, identity.Version) != SoftwareVersionRelation.Greater ||
            !ArduinoCopyMatches(identity, copy) ||
            // Without a scope filter *all* scopes, including nested installers, compete.
            metadata.Installers.Where(x => x.Type == "nullsoft" || x.Type == "zip" &&
                x.NestedType is "" or "nullsoft").ToArray() is not [var recipe] ||
            recipe is not { Type: "nullsoft", Architecture: "x64", Scope: "", NestedType: "", Behavior: "install",
                HasDependencies: false, HasExecutionSwitches: false, Custom: "", Elevation: "", InstallLocation: "",
                ProductCode: ArduinoProduct, MappingProductCode: ArduinoProduct, MappingUpgradeCode: "",
                RestrictedCapabilities.Count: 0 } ||
            recipe.DisplayVersion.Length > 0 && recipe.DisplayVersion != target ||
            recipe.Url != $"https://github.com/arduino/arduino-ide/releases/download/{target}/arduino-ide_{target}_Windows_64bit.exe" ||
            !await WinGetClientContract.SupportsInstallerOverrideAsync(clientVersion, execute, token).ConfigureAwait(false))
            return null;
        var binding = new WinGetScopeBinding("user", ArduinoLocal, sid, clientVersion, Digest(manifest),
            "nullsoft", "x64", "Safe", CopyEvidence: copy with { UnspecifiedScope = true },
            RegisteredInstallerCategory: "exe", UseNullsoftScopeSwitch: true);
        if (!ValidBinding(binding) ||
            !AssessRequirements(metadata, item.Id, target, architecture, "user", binding, windowsVersion).CanContinue ||
            !await CatalogPayloadMatchesAsync(item.Id, target, binding, metadata, token).ConfigureAwait(false) ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            await ReadIdentity(item.Id, item.Source, "user", token).ConfigureAwait(false) != identity ||
            readCopyEvidence?.Invoke(ArduinoLocal) != copy || !ArduinoCopyMatches(identity, copy) || readSid() != sid ||
            !await ClientMatches(clientVersion, token).ConfigureAwait(false)) return null;
        return binding;
    }
}
