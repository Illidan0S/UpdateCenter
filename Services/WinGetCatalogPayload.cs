using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // The public manifest and the configured WinGet index can change independently.
    // Ask the same client for its actual installer under the approved selection filters.
    private async Task<bool> CatalogPayloadMatchesAsync(string id, string target, WinGetScopeBinding binding,
        WinGetInstallerMetadata metadata, CancellationToken token, string? installedName = null, bool linkedMsi = false)
    {
        if (metadata.Id != id || metadata.Version != target ||
            metadata.DispatchRecipes(binding.Scope, binding.InstallerType, binding.Architecture) is not [var recipe] ||
            (recipe.Type != binding.InstallerType && !(binding.InstallerType == "portable" && recipe.Type == "zip" && recipe.NestedType == "portable")
                && !IsGameInputArchive(metadata, binding)) ||
            recipe.Architecture != binding.Architecture ||
            !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !Regex.IsMatch(recipe.Hash, @"\A[0-9a-fA-F]{64}\z")) return false;

        var arguments = new List<string> { "show", "--id", id, "--exact", "--source", "winget", "--version", target };
        if (!IsArduinoBinding(binding) && !linkedMsi) arguments.AddRange(["--scope", binding.Scope]);
        arguments.AddRange(["--architecture", binding.Architecture, "--installer-type", binding.InstallerType,
            "--disable-interactivity", "--nowarn"]);
        var result = await execute(arguments, token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var displayedType = recipe.Type == "zip" ? recipe.NestedType + " (zip)" : recipe.Type;
        return CatalogPayload(result, id, target, installedName) is { } payload &&
            payload.Type.Equals(displayedType, StringComparison.OrdinalIgnoreCase) && payload.Url == recipe.Url &&
            payload.Hash.Equals(recipe.Hash, StringComparison.OrdinalIgnoreCase);
    }

    // A private catalog has no community manifest. Compare the selected payload
    // and the local registration under the exact same source, ID and version.
    internal async Task<string?> CustomUpgradeDigestAsync(PlanItem item, CancellationToken token)
    {
        if (item.PackageOperation != PackageOperations.Upgrade || IsOfficialSource(item.Source) ||
            !WinGetService.IsSafePackageId(item.Id) || !WinGetService.IsExactPackageVersion(item.AvailableVersion)) return null;
        try
        {
            var sid = readSid();
            if (!ValidSid(sid)) return null;
            var result = await execute(["show", "--id", item.Id, "--exact", "--source", item.Source,
                "--version", item.AvailableVersion, "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            if (CatalogPayload(result, item.Id, item.AvailableVersion) is not { } payload) return null;
            var local = await ReadIdentity(item.Id, item.Source, "", token, allowMsix: true).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (local is null || local.Name != item.Name || local.Version != item.InstalledVersion || readSid() != sid) return null;
            return Digest(System.Text.Json.JsonSerializer.Serialize(new { sid, local, item.Id, item.AvailableVersion,
                payload.Type, payload.Url, payload.Hash }));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static (string Type, string Url, string Hash)? CatalogPayload(ProcessResult result, string id,
        string target, string? installedName = null)
    {
        if (!result.Success || result.StandardOutput.Length > 2 * 1024 * 1024) return null;
        var lines = result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Split('\n');
        if (lines.Length < 6 || !Regex.IsMatch(lines[0], @"^(?:Found|Trovato) .+ \[" + Regex.Escape(id) + @"\]\z") ||
            lines.Skip(1).Any(line => line.StartsWith("Found ", StringComparison.Ordinal) || line.StartsWith("Trovato ", StringComparison.Ordinal)) ||
            lines.Count(line => line.StartsWith("Version: ", StringComparison.Ordinal) || line.StartsWith("Versione: ", StringComparison.Ordinal)) != 1 ||
            (lines[1] != "Version: " + target && lines[1] != "Versione: " + target)) return null;
        if (installedName is not null && !SameReleaseChannel(installedName,
            lines[0][(lines[0].IndexOf(' ') + 1)..lines[0].LastIndexOf(" [", StringComparison.Ordinal)])) return null;
        var sections = lines.Index().Where(line => line.Item is "Installer:" or "Programma di installazione:").ToArray();
        if (sections is not [var installer]) return null;
        var fields = lines.Skip(installer.Index + 1).TakeWhile(line => line.StartsWith("  ", StringComparison.Ordinal)).ToArray();
        var type = Field("Installer Type", "Tipo di programma di installazione");
        var url = Field("Installer Url", "URL del programma di installazione");
        var hash = Field("Installer SHA256", "SHA256 del programma di installazione");
        if (string.IsNullOrWhiteSpace(type) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit)) return null;
        return (type, url, hash.ToUpperInvariant());

        string? Field(string english, string italian)
        {
            var matches = fields.Where(line => line.StartsWith("  " + english + ":", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("  " + italian + ":", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches is not [var match]) return null;
            var value = match[(match.IndexOf(':') + 1)..];
            return value.StartsWith(' ') ? value[1..] : null;
        }
    }
}
