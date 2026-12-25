using UpdateCenter.Models;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    internal async Task<WinGetScopeBinding?> PrepareAlternativeAsync(UpdateItem item, string targetManifest, CancellationToken token,
        string? installedManifestForScan = null)
    {
        if (SoftwareVersionEvidence.Compare(item.AvailableVersion, item.InstalledVersion) != SoftwareVersionRelation.Greater)
            return null;
        var installedManifest = installedManifestForScan ?? await WinGetCommunitySource.ReadHistoricalAsync(readManifest, item.Id, item.InstalledVersion, token).ConfigureAwait(false);
        var installed = installedManifest is null ? null : WinGetInstallerMetadata.Parse(installedManifest);
        var target = WinGetInstallerMetadata.Parse(targetManifest);
        if (installed?.Id != item.Id || installed.Version != item.InstalledVersion ||
            target?.Id != item.Id || target.Version != item.AvailableVersion || !HasAlternativeProduct(installed, target) ||
            DeclaredChannel(installedManifest!) is not { } channel ||
            !string.Equals(channel, DeclaredChannel(targetManifest), StringComparison.OrdinalIgnoreCase)) return null;
        InstalledIdentity? identity = null;
        var binding = await PrepareAsync(item, targetManifest, token, observed => identity = observed).ConfigureAwait(false);
        if (binding?.CopyEvidence is not { } copy || binding.Safety != "Safe" ||
            SoftwareVersionEvidence.Compare(copy.DisplayVersion, item.InstalledVersion) != SoftwareVersionRelation.Equal) return null;
        var installerArch = binding.Architecture.Length > 0 ? binding.Architecture :
            readCopyArchitecture?.Invoke(binding.LocalId, item.Name, item.InstalledVersion);
        if (installerArch is null || !WinGetInstallerMetadata.Compatible(installerArch, architecture)) return null;
        binding = binding with { IsAlternative = true, Architecture = installerArch };
        // Resolving a missing architecture can exclude the only matching locale.
        if (!ValidBinding(binding) || identity is null ||
            identity.Architecture != installerArch && LocaleRejection(target, identity with { Architecture = installerArch }) is not null)
            return null;

        var previous = ProductRecipe(installed);
        var next = ProductRecipe(target);
        if (previous is null || next is null || next.Behavior != "install" || previous.Custom != next.Custom ||
            !SameReleaseChannel(previous.MappingDisplayName, next.MappingDisplayName) ||
            !Uri.TryCreate(previous.Url, UriKind.Absolute, out var previousUri) || previousUri.Scheme != Uri.UriSchemeHttps ||
            !Uri.TryCreate(next.Url, UriKind.Absolute, out var nextUri) || nextUri.Scheme != Uri.UriSchemeHttps ||
            !SameReleaseChannel(Uri.UnescapeDataString(previousUri.Segments[^1]), Uri.UnescapeDataString(nextUri.Segments[^1])) ||
            next.OnlyNullsoftScopeSwitch && !await WinGetClientContract.SupportsInstallerOverrideAsync(
                binding.ClientVersion, execute, token).ConfigureAwait(false) ||
            !await CatalogPayloadMatchesAsync(item.Id, item.AvailableVersion, binding, target, token, item.Name).ConfigureAwait(false))
            return null;
        return binding with { UseNullsoftScopeSwitch = next.OnlyNullsoftScopeSwitch };

        WinGetInstallerVariant? ProductRecipe(WinGetInstallerMetadata metadata)
        {
            if (metadata.DispatchRecipes(binding.Scope, binding.InstallerType, installerArch) is not [var recipe] ||
                recipe.Type != binding.InstallerType || recipe.Architecture != installerArch ||
                recipe.Scope != binding.Scope ||
                !string.Equals(ProductKey(recipe), binding.LocalId.Split('\\')[3], StringComparison.OrdinalIgnoreCase) ||
                recipe.DisplayVersion.Length > 0 && SoftwareVersionEvidence.Compare(recipe.DisplayVersion, metadata.Version) != SoftwareVersionRelation.Equal)
                return null;
            if (metadata.Installers.Any(other => other.Scope != recipe.Scope &&
                string.Equals(other.Hash, recipe.Hash, StringComparison.OrdinalIgnoreCase) &&
                (!ValidScopeSwitch(recipe) || !ValidScopeSwitch(other)))) return null;
            return recipe;
        }
    }

    internal static bool HasAlternativeProduct(WinGetInstallerMetadata? installed, WinGetInstallerMetadata? target = null) =>
        installed is not null && installed.Installers.Any(old => ProductKey(old) is { } key &&
            (target is null || target.Installers.Any(next => next.Behavior == "install" &&
                next.Scope == old.Scope && next.Architecture == old.Architecture && next.Type == old.Type && next.Custom == old.Custom &&
                string.Equals(ProductKey(next), key, StringComparison.OrdinalIgnoreCase))));

    private static string? ProductKey(WinGetInstallerVariant recipe)
    {
        if (recipe.Scope is not ("user" or "machine") || recipe.Architecture is not ("x64" or "x86" or "arm64" or "arm") ||
            recipe.Type is not ("exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix")) return null;
        if ((recipe.HasExecutionSwitches || recipe.Custom.Length > 0) && !ValidScopeSwitch(recipe)) return null;
        if (recipe.ProductCode.Length == 0) return recipe.MappingProductCode.Length == 0 ? null : recipe.MappingProductCode;
        return recipe.MappingProductCode.Length == 0 || recipe.MappingProductCode.Equals(recipe.ProductCode, StringComparison.OrdinalIgnoreCase)
            ? recipe.ProductCode : null;
    }

    private static bool ValidScopeSwitch(WinGetInstallerVariant recipe) =>
        recipe.Type == "nullsoft" && recipe.OnlyNullsoftScopeSwitch &&
        (recipe.Scope, recipe.Custom) is ("user", "/currentuser") or ("machine", "/allusers");

    private static readonly Regex ChannelMarker = new(@"(?<![a-z0-9])(?:preview|beta|next|nightly|alpha|rc|canary|insider)(?=\d*(?:[^a-z0-9]|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool SameReleaseChannel(string before, string after) =>
        ChannelMarker.Matches(before).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(ChannelMarker.Matches(after).Select(m => m.Value));

    private static string? DeclaredChannel(string manifest)
    {
        var fields = Regex.Matches(manifest, @"(?im)^Channel[ \t]*:[ \t]*([^\r\n]*)");
        return fields.Count switch
        {
            0 => "",
            1 => WinGetInstallerMetadata.ReadScalar(fields[0].Groups[1].Value),
            _ => null
        };
    }

    internal async Task<bool> AlternativeDispatchStillCurrentAsync(PlanItem item, CancellationToken token)
    {
        if (item.WinGetBinding is not { IsAlternative: true } binding || !ValidBinding(binding) ||
            readSid() != binding.AccountSid) return false;
        var identity = await ReadIdentity(item.Id, item.Source, "", token).ConfigureAwait(false);
        return identity is not null && identity.LocalId == binding.LocalId && identity.Scope == binding.Scope &&
            identity.Name == item.Name && identity.Version == item.InstalledVersion &&
            MatchesRegisteredCategory(binding, identity.InstallerType) && ArchitectureMatches(binding, identity) &&
            await ReadIdentity(item.Id, item.Source, binding.Scope, token).ConfigureAwait(false) == identity &&
            readCopyEvidence?.Invoke(binding.LocalId) == binding.CopyEvidence && readSid() == binding.AccountSid;
    }

    private bool ArchitectureMatches(WinGetScopeBinding binding, InstalledIdentity identity) =>
        identity.Architecture == binding.Architecture ||
        binding.IsAlternative && identity.Architecture.Length == 0 &&
        readCopyArchitecture?.Invoke(identity.LocalId, identity.Name, identity.Version) == binding.Architecture;

    private static bool ValidAlternativeBinding(WinGetScopeBinding binding) =>
        binding.Architecture is "x64" or "x86" or "arm64" or "arm" &&
        binding.CopyEvidence is { UnspecifiedScope: false } && binding.Safety == "Safe" &&
        binding.RegisteredInstallerCategory is { Length: > 0 } && binding.CopySelection is null &&
        binding.MsiMajorUpgrade is null && binding.PythonBurnTransition is null;
}
