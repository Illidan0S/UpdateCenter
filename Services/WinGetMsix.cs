using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UpdateCenter.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace UpdateCenter.Services;

internal sealed record MsixPackageRegistration(string FullName, string FamilyName, string Version, string Architecture)
{
    internal const string OutlookFamily = "Microsoft.OutlookForWindows_8wekyb3d8bbwe";
    private const string OutlookPublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private static readonly string[] OutlookRestricted = ["packageManagement", "runFullTrust", "unvirtualizedResources"];

    internal static bool ReviewedOutlookCapabilities(IReadOnlyCollection<string> names) =>
        names.Count == OutlookRestricted.Length && OutlookRestricted.All(names.Contains);

    internal static MsixPackageRegistration? ReadCurrentUser(string family)
    {
        try
        {
            // Empty user SID queries the caller. A second registration is ambiguity,
            // including an unhealthy old copy alongside the requested version.
            var packages = new PackageManager().FindPackagesForUserWithPackageTypes("", family, PackageTypes.Main)
                .Take(2).ToArray();
            if (packages is not [var package] || package.IsDevelopmentMode || package.IsFramework ||
                package.IsResourcePackage || !package.Status.VerifyIsOK() ||
                package.SignatureKind is not (PackageSignatureKind.Store or PackageSignatureKind.Developer or PackageSignatureKind.Enterprise))
                return null;
            var id = package.Id;
            var v = id.Version;
            var registered = new MsixPackageRegistration(id.FullName, id.FamilyName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                id.Architecture.ToString().ToLowerInvariant());
            if (id.FamilyName != family) return null;
            if (family != OutlookFamily) return registered;

            // Repeat this check on every read, including the last dispatch gate and post-install verification.
            if (id.Publisher != OutlookPublisher || id.Name != "Microsoft.OutlookForWindows" ||
                package.SignatureKind is not (PackageSignatureKind.Store or PackageSignatureKind.Developer)) return null;
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            var directory = Path.Combine(apps, registered.FullName);
            var path = Path.Combine(directory, "AppxManifest.xml");
            if (!directory.Equals(package.InstalledLocation.Path, StringComparison.OrdinalIgnoreCase) ||
                ((File.GetAttributes(apps) | File.GetAttributes(directory) | File.GetAttributes(path)) & FileAttributes.ReparsePoint) != 0)
                return null;
            using var input = File.OpenRead(path);
            return registered.MatchesOutlookManifest(input) ? registered : null;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or IOException)
        {
            return null;
        }
    }

    internal bool MatchesOutlookManifest(Stream input)
    {
        const string foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace appx = foundation, restricted = foundation + "/restrictedcapabilities";
        try
        {
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256 * 1024
            });
            var root = XDocument.Load(reader).Root;
            if (FamilyName != OutlookFamily || FullName != $"Microsoft.OutlookForWindows_{Version}_{Architecture}__8wekyb3d8bbwe" ||
                root is null || root.Name != appx + "Package" ||
                root.Elements(appx + "Identity").ToArray() is not [var id] ||
                (string?)id.Attribute("Name") != "Microsoft.OutlookForWindows" || (string?)id.Attribute("Publisher") != OutlookPublisher ||
                (string?)id.Attribute("ProcessorArchitecture") != Architecture || (string?)id.Attribute("Version") != Version ||
                root.Elements(appx + "Capabilities").ToArray() is not [var capabilities]) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var capability in capabilities.Elements())
            {
                if (capability.HasElements || capability.Attribute("Name")?.Value is not { } name || !seen.Add(name)) return false;
                // The installed Outlook manifest can put internetClient in the rescap namespace.
                if (name == "internetClient" && capability.Name == restricted + "Capability") continue;
                var ns = name is "internetClient" or "systemAIModels" ? appx : restricted;
                if (capability.Name != ns + "Capability") return false;
            }
            seen.Remove("systemAIModels");
            return seen.Remove("internetClient") && ReviewedOutlookCapabilities(seen);
        }
        catch (XmlException) { return false; }
    }
}

internal sealed partial class WinGetScopeGuard
{
    private static readonly Regex MsixLocalId = new(
        @"\AMSIX\\(?<name>[A-Za-z0-9][A-Za-z0-9.-]{2,49})_(?<version>[0-9.]{7,23})_(?<arch>x64|x86|arm64)__(?<publisher>[a-z0-9]{13})\z",
        RegexOptions.CultureInvariant);

    internal static bool CanBindMsix(WinGetInstallerMetadata? metadata) =>
        metadata is { Installers.Count: > 0 } && metadata.Installers.All(x => x.Type == "msix");

    private static MsixPackageRegistration? RegistrationFromLocalId(string? local)
    {
        if (local is null || local.Length > 128) return null;
        var match = MsixLocalId.Match(local);
        if (!match.Success || !MsixVersion(match.Groups["version"].Value, out _)) return null;
        return new(local[5..], match.Groups["name"].Value + "_" + match.Groups["publisher"].Value,
            match.Groups["version"].Value, match.Groups["arch"].Value);
    }

    private static bool MsixVersion(string text, out Version? version) =>
        Version.TryParse(text, out version) && version.Revision >= 0 && version.Major <= ushort.MaxValue &&
        version.Minor <= ushort.MaxValue && version.Build <= ushort.MaxValue && version.Revision <= ushort.MaxValue &&
        version.ToString() == text;

    private static InstalledIdentity? ParseMsixIdentity(string name, string? version, string local, string? scope,
        string? arch, string? type, string? family)
    {
        var registered = RegistrationFromLocalId(local);
        if (registered is null || scope?.ToLowerInvariant() is not ("" or "user") || arch != registered.Architecture ||
            !string.Equals(type, "msix", StringComparison.OrdinalIgnoreCase) || registered.Version != version ||
            !string.Equals(family, registered.FamilyName, StringComparison.OrdinalIgnoreCase)) return null;
        return new(name, registered.Version, local, "user", registered.Architecture, "msix");
    }

    internal static bool ValidMsixBinding(WinGetScopeBinding binding) =>
        binding is { Scope: "user", InstallerType: "msix", RegisteredInstallerCategory: "msix", Safety: "Safe",
            ElevationRequirement: "", CopyEvidence: null, PythonBurnTransition: null, DependencySnapshot: "", InstalledType: "" } &&
        RegistrationFromLocalId(binding.LocalId) is { } registered && registered.Architecture == binding.Architecture &&
        ValidSid(binding.AccountSid) && IsSupportedClientVersion(binding.ClientVersion) &&
        Regex.IsMatch(binding.ManifestSha256 ?? "", @"\A[A-F0-9]{64}\z");

    internal static bool MsixRequirementsMatch(WinGetInstallerMetadata metadata, WinGetScopeBinding binding, Version os)
    {
        if (!CanBindMsix(metadata) || !ValidMsixBinding(binding) || RegistrationFromLocalId(binding.LocalId) is not { } current ||
            !MsixVersion(metadata.Version, out var target) || !MsixVersion(current.Version, out var before) || target <= before)
            return false;
        // Even an alternate installer of the same architecture must not let the
        // package manager choose a different family, a bundle or an EXE recipe.
        if (metadata.Installers.Any(x => x.Architecture is not ("x64" or "x86" or "arm64") ||
                !string.Equals(x.PackageFamilyName, current.FamilyName, StringComparison.OrdinalIgnoreCase) ||
                x.Scope is not ("" or "user") || x.Elevation.Length != 0 || x.HasDependencies ||
                x.NestedType.Length != 0 || x.Behavior is not ("" or "install") ||
                x.HasVersionMapping || x.Custom.Length != 0 || x.InstallLocation.Length != 0)) return false;
        if (metadata.Id == "Microsoft.Outlook" || current.FamilyName == MsixPackageRegistration.OutlookFamily)
        {
            if (metadata.Id != "Microsoft.Outlook" || current.FamilyName != MsixPackageRegistration.OutlookFamily ||
                metadata.Installers.Any(x => x.PackageFamilyName != MsixPackageRegistration.OutlookFamily ||
                    !MsixPackageRegistration.ReviewedOutlookCapabilities(x.RestrictedCapabilities) ||
                    x.Url != $"https://res.cdn.office.net/nativehost/5mttl/installer/v2/{metadata.Version}/Microsoft.OutlookForWindows_{x.Architecture}.msix"))
                return false;
        }
        else if (metadata.Installers.Any(x => x.RestrictedCapabilities.Count != 0)) return false;
        var variants = metadata.Installers.Where(x => x.Architecture == current.Architecture).ToArray();
        return variants is [var recipe] && Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) &&
            url.Scheme == Uri.UriSchemeHttps && url.UserInfo == "" &&
            url.AbsolutePath.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(recipe.Hash, @"\A[A-Fa-f0-9]{64}\z") &&
            !recipe.UnsupportedOSArchitectures.Contains(current.Architecture, StringComparer.OrdinalIgnoreCase) &&
            (recipe.MinimumOSVersion.Length == 0 || TryWindowsVersion(recipe.MinimumOSVersion, out var min) && min <= os);
    }

    private static bool MsixManifestAllowed(string manifest, WinGetInstallerMetadata metadata)
    {
        if (Regex.IsMatch(manifest,
            @"(?im)\b(?:localSystemServices|packagedServices|allowElevation|customInstallActions|unvirtualizedSelfElevation)\b|^ *(?:- +)?(?:InstallerSwitches|NestedInstallerFiles) *:"))
            return false;
        if (metadata.Id != "Microsoft.Outlook") return !Regex.IsMatch(manifest, @"(?im)^ *(?:- +)?InstallationMetadata *:");

        // The metadata reader already checks the effective restricted list per installer.
        // Accept only the reviewed common capability lists and the matching WindowsApps path.
        var lines = manifest.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(x => !string.IsNullOrWhiteSpace(x) && !x.TrimStart().StartsWith('#')).ToArray();
        var regular = false;
        var restricted = false;
        var location = false;
        string? arch = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("- Architecture: ", StringComparison.Ordinal))
            {
                arch = line["- Architecture: ".Length..];
                location = false;
            }
            if (line == "Capabilities:" && !regular)
            {
                regular = true;
                if (++i >= lines.Length || lines[i] != "- internetClient") return false;
                if (i + 1 < lines.Length && lines[i + 1] == "- systemAIModels") i++;
                if (i + 1 < lines.Length && lines[i + 1][0] is '-' or ' ') return false;
            }
            else if (line == "RestrictedCapabilities:" && !restricted) restricted = true;
            else if (line == "  InstallationMetadata:" && !location && arch is "x64" or "x86" or "arm64")
            {
                location = true;
                const string key = "    DefaultInstallLocation: ";
                if (++i >= lines.Length || !lines[i].StartsWith(key, StringComparison.Ordinal) ||
                    WinGetInstallerMetadata.ReadScalar(lines[i][key.Length..]) !=
                        $@"%ProgramFiles%\WindowsApps\Microsoft.OutlookForWindows_{metadata.Version}_{arch}__8wekyb3d8bbwe" ||
                    i + 1 < lines.Length && lines[i + 1].StartsWith("   ", StringComparison.Ordinal)) return false;
            }
            else if (Regex.IsMatch(line, @"(?i)^ *(?:- +)?(?:InstallationMetadata|DefaultInstallLocation|Capabilities|RestrictedCapabilities) *:"))
                return false;
        }
        return regular && restricted;
    }

    private async Task<WinGetScopeBinding?> PrepareMsixAsync(UpdateItem item, string manifest, CancellationToken token)
    {
        if (readMsixPackage is null || !item.CanInstall || item.PackageOperation != PackageOperations.Upgrade ||
            !IsOfficialSource(item.Source) || (isAdministrator ?? CurrentIsAdministrator)())
            return null;
        var sid = readSid();
        var client = item.WinGetClientVersion;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (!ValidSid(sid) || !IsSupportedClientVersion(client) || metadata is null ||
            metadata.Id != item.Id || metadata.Version != item.AvailableVersion || !MsixManifestAllowed(manifest, metadata) ||
            await ReadClientVersionAsync(IdentityArguments(item.Id, item.Source, "user"), token).ConfigureAwait(false) != client) return null;
        var identity = await ReadIdentity(item.Id, item.Source, "", token, allowMsix: true).ConfigureAwait(false);
        if (identity is null || identity.InstallerType != "msix" || identity.Name != item.Name || identity.Version != item.InstalledVersion ||
            RegistrationFromLocalId(identity.LocalId) is not { } registered || registered.Architecture != architecture)
            return null;
        var binding = new WinGetScopeBinding("user", identity.LocalId, sid, client, Digest(manifest),
            "msix", identity.Architecture, "Safe", RegisteredInstallerCategory: "msix");
        if (!MsixRequirementsMatch(metadata, binding, windowsVersion ?? Environment.OSVersion.Version) ||
            readMsixPackage(registered.FamilyName) != registered ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false) ||
            await ReadIdentity(item.Id, item.Source, "user", token, allowMsix: true).ConfigureAwait(false) != identity ||
            !await ClientMatches(client, token).ConfigureAwait(false) || readSid() != sid ||
            readMsixPackage(registered.FamilyName) != registered) return null;
        return binding;
    }

    private async Task<ProcessResult?> ValidateMsixAsync(PlanItem item, string manifest, CancellationToken token)
    {
        if (item.WinGetBinding is not { } approved || !ValidMsixBinding(approved) || Digest(manifest) != approved.ManifestSha256)
            return Failure();
        var fresh = await PrepareMsixAsync(new RunnerPlanItem(item).ToUpdateItem(), manifest, token).ConfigureAwait(false);
        return fresh == approved ? null : Failure();
    }

    private async Task<UpdateVerificationResult> VerifyMsixAsync(PlanItem item, CancellationToken token)
    {
        if (readMsixPackage is null || item.WinGetBinding is not { } binding || !ValidMsixBinding(binding) ||
            (isAdministrator ?? CurrentIsAdministrator)() || readSid() != binding.AccountSid ||
            RegistrationFromLocalId(binding.LocalId) is not { } previous || previous.Version != item.InstalledVersion)
            return Unavailable();
        var manifest = await readManifest(item.Id, item.AvailableVersion, token).ConfigureAwait(false);
        if (manifest is null || Digest(manifest) != binding.ManifestSha256 ||
            WinGetInstallerMetadata.Parse(manifest) is not { } metadata || metadata.Id != item.Id || !MsixManifestAllowed(manifest, metadata) ||
            metadata.Version != item.AvailableVersion || !MsixRequirementsMatch(metadata, binding, windowsVersion ?? Environment.OSVersion.Version))
            return Unavailable();
        var identity = await ReadIdentity(item.Id, item.Source, "", token, allowMsix: true).ConfigureAwait(false);
        if (identity is null || identity.InstallerType != "msix" || RegistrationFromLocalId(identity.LocalId) is not { } target ||
            target.Architecture != previous.Architecture || target.Version != item.AvailableVersion || target.FamilyName != previous.FamilyName ||
            readMsixPackage(previous.FamilyName) != target ||
            await ReadIdentity(item.Id, item.Source, "user", token, allowMsix: true).ConfigureAwait(false) != identity ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false) ||
            readSid() != binding.AccountSid || readMsixPackage(previous.FamilyName) != target) return Unavailable();
        return new() { Verified = true, IsDefinitive = true, Status = UpdateVerificationStatuses.Verified,
            VersionRelation = SoftwareVersionRelation.Equal, Message = LocalizationService.Text(
                "Versione MSIX verificata per la stessa famiglia e lo stesso utente.",
                "MSIX version verified for the same package family and user.") };
    }
}
