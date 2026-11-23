using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // The public manifest and the configured WinGet index can change independently.
    // Ask the same client for its actual installer under the approved selection filters.
    private async Task<bool> CatalogPayloadMatchesAsync(string id, string target, WinGetScopeBinding binding,
        WinGetInstallerMetadata metadata, CancellationToken token, string? installedName = null)
    {
        if (metadata.Id != id || metadata.Version != target ||
            metadata.DispatchRecipes(binding.Scope, binding.InstallerType, binding.Architecture) is not [var recipe] ||
            (recipe.Type != binding.InstallerType && !(binding.InstallerType == "portable" && recipe.Type == "zip" && recipe.NestedType == "portable")) ||
            recipe.Architecture != binding.Architecture ||
            !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !Regex.IsMatch(recipe.Hash, @"\A[0-9a-fA-F]{64}\z")) return false;

        var result = await execute(["show", "--id", id, "--exact", "--source", "winget", "--version", target,
            "--scope", binding.Scope, "--architecture", binding.Architecture, "--installer-type", binding.InstallerType,
            "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.StandardOutput.Length > 2 * 1024 * 1024) return false;

        var lines = result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Split('\n');
        if (lines.Length < 6 || !Regex.IsMatch(lines[0], @"^(?:Found|Trovato) .+ \[" + Regex.Escape(id) + @"\]\z") ||
            lines.Skip(1).Any(line => line.StartsWith("Found ", StringComparison.Ordinal) || line.StartsWith("Trovato ", StringComparison.Ordinal)) ||
            lines.Count(line => line.StartsWith("Version: ", StringComparison.Ordinal) || line.StartsWith("Versione: ", StringComparison.Ordinal)) != 1 ||
            (lines[1] != "Version: " + target && lines[1] != "Versione: " + target)) return false;
        if (installedName is not null && !SameReleaseChannel(installedName,
            lines[0][(lines[0].IndexOf(' ') + 1)..lines[0].LastIndexOf(" [", StringComparison.Ordinal)])) return false;
        var sections = lines.Index().Where(line => line.Item is "Installer:" or "Programma di installazione:").ToArray();
        if (sections is not [var installer]) return false;
        var fields = lines.Skip(installer.Index + 1).TakeWhile(line => line.StartsWith("  ", StringComparison.Ordinal)).ToArray();
        var displayedType = recipe.Type == "zip" ? recipe.NestedType + " (zip)" : recipe.Type;
        return Matches("Installer Type", "Tipo di programma di installazione", displayedType, StringComparison.OrdinalIgnoreCase) &&
            Matches("Installer Url", "URL del programma di installazione", recipe.Url, StringComparison.Ordinal) &&
            Matches("Installer SHA256", "SHA256 del programma di installazione", recipe.Hash, StringComparison.OrdinalIgnoreCase);

        bool Matches(string english, string italian, string expected, StringComparison comparison)
        {
            var matches = fields.Where(line => line.StartsWith("  " + english + ":", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("  " + italian + ":", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches is not [var match]) return false;
            return string.Equals(match[(match.IndexOf(':') + 1)..], " " + expected, comparison);
        }
    }
}
