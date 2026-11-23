using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace UpdateCenter.Services;

internal sealed record MsixPackageRegistration(string FullName, string FamilyName, string Version, string Architecture)
{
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
            return new(id.FullName, id.FamilyName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                id.Architecture.ToString().ToLowerInvariant());
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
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
                x.NestedType.Length != 0 || x.RestrictedCapabilities.Count != 0 || x.Behavior is not ("" or "install") ||
                x.HasVersionMapping || x.Custom.Length != 0 || x.InstallLocation.Length != 0)) return false;
        var variants = metadata.Installers.Where(x => x.Architecture == current.Architecture).ToArray();
        return variants is [var recipe] && Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) &&
            url.Scheme == Uri.UriSchemeHttps && url.UserInfo == "" &&
            url.AbsolutePath.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(recipe.Hash, @"\A[A-Fa-f0-9]{64}\z") &&
            !recipe.UnsupportedOSArchitectures.Contains(current.Architecture, StringComparer.OrdinalIgnoreCase) &&
            (recipe.MinimumOSVersion.Length == 0 || TryWindowsVersion(recipe.MinimumOSVersion, out var min) && min <= os);
    }

    private static bool MsixManifestAllowed(string manifest) =>
        !Regex.IsMatch(manifest,
            @"(?im)\b(?:localSystemServices|packagedServices|allowElevation|customInstallActions|unvirtualizedSelfElevation)\b|^ *(?:- +)?(?:InstallerSwitches|NestedInstallerFiles|InstallationMetadata) *:");

    private async Task<WinGetScopeBinding?> PrepareMsixAsync(UpdateItem item, string manifest, CancellationToken token)
    {
        if (readMsixPackage is null || !item.CanInstall || item.PackageOperation != PackageOperations.Upgrade ||
            !IsOfficialSource(item.Source) || !MsixManifestAllowed(manifest) || (isAdministrator ?? CurrentIsAdministrator)())
            return null;
        var sid = readSid();
        var client = item.WinGetClientVersion;
        var metadata = WinGetInstallerMetadata.Parse(manifest);
        if (!ValidSid(sid) || !IsSupportedClientVersion(client) || metadata is null ||
            metadata.Id != item.Id || metadata.Version != item.AvailableVersion ||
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
        if (manifest is null || Digest(manifest) != binding.ManifestSha256 || !MsixManifestAllowed(manifest) ||
            WinGetInstallerMetadata.Parse(manifest) is not { } metadata || metadata.Id != item.Id ||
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
