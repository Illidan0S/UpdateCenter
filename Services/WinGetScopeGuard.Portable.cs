using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private static WinGetInstallerVariant? PortableCandidate(WinGetInstallerMetadata metadata, string scope, string installedArchitecture,
        string osArchitecture, Version? osVersion, bool administrator)
    {
        if (scope is not ("user" or "machine") || installedArchitecture is not ("x64" or "x86" or "arm64" or "arm") ||
            (scope == "machine") != administrator ||
            metadata.DispatchRecipes(scope, "portable", installedArchitecture) is not [var recipe] ||
            recipe.Portable is null || recipe.Architecture != installedArchitecture ||
            !PlatformCandidates(metadata, osArchitecture, osVersion).Contains(recipe) ||
            recipe.Behavior is not ("" or "install") || recipe.HasDependencies || recipe.HasExecutionSwitches ||
            recipe.Custom.Length != 0 || recipe.HasVersionMapping || recipe.RestrictedCapabilities.Count != 0 ||
            recipe.Elevation != "" && !(scope == "user" && recipe.Elevation == "elevationProhibited")) return null;
        return recipe;
    }

    private async Task<WinGetScopeBinding?> PreparePortableAsync(UpdateItem item, string manifest, WinGetInstallerMetadata? target,
        InstalledIdentity identity, string sid, string client, CancellationToken token)
    {
        if (readPortableFile is null || target?.Id != item.Id || target.Version != item.AvailableVersion ||
            !WinGetPortableRegistration.OwnsLocalId(identity.LocalId, item.Id, identity.Scope) || !PortableOriginAgrees(identity) ||
            SoftwareVersionEvidence.Compare(item.AvailableVersion, item.InstalledVersion) != SoftwareVersionRelation.Greater)
            return null;
        bool administrator = (isAdministrator ?? CurrentIsAdministrator)();
        var next = PortableCandidate(target, identity.Scope, identity.Architecture, architecture, windowsVersion, administrator);
        if (next?.Portable is not { } nextFile) return null;
        var installedManifest = await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token).ConfigureAwait(false);
        var installed = installedManifest is null ? null : WinGetInstallerMetadata.Parse(installedManifest);
        if (installed?.Id != item.Id || installed.Version != item.InstalledVersion ||
            DeclaredChannel(installedManifest!) is not { } channel || !WinGetPortableRegistration.Equal(channel, DeclaredChannel(manifest)) ||
            installed.DispatchRecipes(identity.Scope, "portable", identity.Architecture) is not [var previous] ||
            previous.Portable is not { } previousFile || previous.Architecture != identity.Architecture ||
            !WinGetPortableRegistration.Equal(previousFile.Alias, nextFile.Alias)) return null;
        bool installedArchive = previous.Type == "zip";
        var file = readPortableFile(identity.LocalId, item.Id, item.InstalledVersion, previousFile.RelativePath, previousFile.Alias, installedArchive);
        if (file is null || previous.Type == "portable" && !WinGetPortableRegistration.Equal(previous.Hash, file.Sha256)) return null;

        var portable = new WinGetPortableBinding(file.InstallLocation, previousFile.Alias, previousFile.RelativePath,
            nextFile.RelativePath, file.Sha256, Digest(installedManifest!), next.Type == "portable" ? next.Hash.ToUpperInvariant() : "", installedArchive);
        var binding = new WinGetScopeBinding(identity.Scope, identity.LocalId, sid, client, Digest(manifest), "portable",
            identity.Architecture, "Safe", RegisteredInstallerCategory: "portable", Portable: portable);
        if (!ValidBinding(binding) || portableDestinationAvailable?.Invoke(binding.LocalId, portable) != true ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, target, token).ConfigureAwait(false) ||
            !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, binding.LocalId, execute, token).ConfigureAwait(false) ||
            await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false) != identity ||
            await ReadIdentity(item.Id, item.Source, identity.Scope, token).ConfigureAwait(false) != identity ||
            readPortableFile(identity.LocalId, item.Id, item.InstalledVersion, previousFile.RelativePath, previousFile.Alias, installedArchive) != file ||
            readSid() != sid || !await ClientMatches(client, token).ConfigureAwait(false)) return null;
        return binding;
    }

    private static bool ValidPortableBinding(WinGetScopeBinding binding) =>
        binding.Portable is { } portable && WinGetPortableRegistration.ValidLocation(portable.InstallLocation) &&
        WinGetPortableRecipe.ValidAlias(portable.CommandAlias) && WinGetPortableRecipe.ValidRelative(portable.InstalledRelativePath) &&
        WinGetPortableRecipe.ValidRelative(portable.TargetRelativePath) && IsHash(portable.InstalledFileSha256) &&
        IsHash(portable.InstalledManifestSha256) && (portable.TargetFileSha256 == "" || IsHash(portable.TargetFileSha256)) &&
        IsHash(binding.ManifestSha256) && ValidLocalId(binding.LocalId, binding.Scope) &&
        binding.LocalId.EndsWith("_" + WinGetPortableRegistration.SourceId, StringComparison.OrdinalIgnoreCase) &&
        binding.Architecture is "x86" or "x64" or "arm" or "arm64" && ValidSid(binding.AccountSid) &&
        IsSupportedClientVersion(binding.ClientVersion) && binding.Safety == "Safe" && binding.RegisteredInstallerCategory == "portable" &&
        !binding.IsAlternative && !binding.UseNullsoftScopeSwitch && binding.ElevationRequirement == "" && binding.InstalledType == "" &&
        binding.CopyEvidence is null && binding.MsiMajorUpgrade is null && binding.PythonBurnTransition is null &&
        binding.CopySelection is null && binding.DependencySnapshot == "";

    private static bool IsHash(string? value) => value is not null && Regex.IsMatch(value, @"\A[A-F0-9]{64}\z");

    internal async Task<bool> PortableDispatchStillCurrentAsync(PlanItem item, CancellationToken token)
    {
        if (item.WinGetBinding is not { InstallerType: "portable", Portable: { } portable } binding || !ValidBinding(binding) ||
            !IsOfficialSource(item.Source) || !WinGetPortableRegistration.OwnsLocalId(binding.LocalId, item.Id, binding.Scope) ||
            !await WinGetAlternativePins.AllowsAsync(item.Id, item.Source, item.AvailableVersion, binding.LocalId, execute, token).ConfigureAwait(false))
            return false;
        var file = await ReadBoundPortableFileAsync(item, binding, item.InstalledVersion, portable.InstalledRelativePath, portable.InstalledArchive, token).ConfigureAwait(false);
        return file is not null && file.Sha256 == portable.InstalledFileSha256 &&
            portableDestinationAvailable?.Invoke(binding.LocalId, portable) == true;
    }

    private async Task<UpdateVerificationResult> VerifyPortableAsync(PlanItem item, WinGetScopeBinding binding, CancellationToken token)
    {
        var portable = binding.Portable!;
        var file = await ReadBoundPortableFileAsync(item, binding, item.AvailableVersion, portable.TargetRelativePath,
            portable.TargetFileSha256 == "", token).ConfigureAwait(false);
        if (file is null || portable.TargetFileSha256 != "" && file.Sha256 != portable.TargetFileSha256 ||
            portable.TargetFileSha256 == "" && file.Sha256 == portable.InstalledFileSha256 ||
            !await ClientMatches(binding.ClientVersion, token).ConfigureAwait(false)) return Unavailable();
        return new() { Verified = true, IsDefinitive = true, Status = UpdateVerificationStatuses.Verified,
            VersionRelation = SoftwareVersionRelation.Equal,
            Message = LocalizationService.Text("Versione Portable verificata nella stessa registrazione, con percorso e comando confermati.",
                "Portable version verified on the same registration, with its location and command confirmed.") };
    }

    private async Task<WinGetPortableFile?> ReadBoundPortableFileAsync(PlanItem item, WinGetScopeBinding binding, string version,
        string relative, bool archive, CancellationToken token)
    {
        var identity = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        if (identity is null || identity.LocalId != binding.LocalId || identity.Scope != binding.Scope || identity.Name != item.Name ||
            identity.Version != version || identity.Architecture != binding.Architecture || identity.InstallerType != "portable" ||
            !PortableOriginAgrees(identity) || !WinGetPortableRegistration.OwnsLocalId(binding.LocalId, item.Id, binding.Scope) ||
            await ReadIdentity(item.Id, item.Source, binding.Scope, token).ConfigureAwait(false) != identity ||
            (isAdministrator ?? CurrentIsAdministrator)() != (binding.Scope == "machine")) return null;
        var file = readPortableFile?.Invoke(binding.LocalId, item.Id, version, relative, binding.Portable!.CommandAlias, archive);
        return file is not null && WinGetPortableRegistration.Equal(file.InstallLocation, binding.Portable!.InstallLocation) &&
            readSid() == binding.AccountSid ? file : null;
    }

    // Older list --details omits Origin Source. In both formats Read still requires
    // WinGet's registered source identifier in ARP and a source-filtered exact lookup.
    private static bool PortableOriginAgrees(InstalledIdentity identity) =>
        identity.PortableSource == "" || IsOfficialSource(identity.PortableSource);
}
