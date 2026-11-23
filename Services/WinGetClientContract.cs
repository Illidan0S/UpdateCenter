using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

internal static class WinGetClientContract
{
    private static readonly (string Command, string[] Options)[] Operations =
    [
        ("list", ["--id", "--name", "--source", "--exact", "--scope", "--details",
            "--accept-source-agreements", "--disable-interactivity", "--nowarn"]),
        ("upgrade", ["--id", "--source", "--exact", "--version", "--scope", "--architecture", "--installer-type",
            "--skip-dependencies", "--custom", "--silent", "--interactive", "--include-unknown",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity", "--nowarn"]),
        ("install", ["--id", "--source", "--exact", "--version", "--silent", "--accept-package-agreements",
            "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
    ];

    internal static bool IsServicingCandidate(string? version)
    {
        if (version is null || !version.StartsWith('v') || !Version.TryParse(version.AsSpan(1), out var parsed) ||
            parsed.Revision != -1 || parsed.Major != 1 || parsed.Build > ushort.MaxValue ||
            version != "v" + parsed) return false;
        return parsed.Minor switch
        {
            29 => parsed.Build > 290,
            30 => parsed.Build > 310,
            _ => false
        };
    }

    // Share help during one scan or preflight. Version and installed-identity checks
    // stay fresh; the final dispatch independently probes its pinned executable.
    internal static WinGetCommand CacheHelp(WinGetCommand execute)
    {
        var help = new ConcurrentDictionary<string, Lazy<Task<ProcessResult>>>(StringComparer.Ordinal);
        return (args, token, timeout) => args is [var command, "--help"]
            ? help.GetOrAdd(command, key => new Lazy<Task<ProcessResult>>(
                () => execute([key, "--help"], token, timeout))).Value
            : execute(args, token, timeout);
    }

    internal static async Task<string?> RejectionAsync(string version, WinGetCommand execute, CancellationToken token)
    {
        if (WinGetScopeGuard.IsReviewedClient(version)) return null;
        if (!IsServicingCandidate(version))
            return LocalizationService.Text(
                $"WinGet {version} non è validato per gli aggiornamenti automatici. Verifica Installazione app di Microsoft.",
                $"WinGet {version} is not validated for automatic upgrades. Check Microsoft App Installer.");

        foreach (var (command, required) in Operations)
        {
            try
            {
                var help = await execute([command, "--help"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (help.Success && Advertises(help.StandardOutput, version, required)) continue;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                token.ThrowIfCancellationRequested();
            }
            return LocalizationService.Text(
                $"WinGet {version}: impossibile verificare le opzioni necessarie del comando {command}.",
                $"WinGet {version}: the required options of the {command} command could not be verified.");
        }
        return null;
    }

    internal static Task<bool> SupportsNamedUpgradeAsync(string version, WinGetCommand execute, CancellationToken token) =>
        UpgradeAdvertisesAsync(version, execute, token, ["--id", "--name", "--exact", "--scope"]);

    internal static Task<bool> SupportsInstallerOverrideAsync(string version, WinGetCommand execute, CancellationToken token) =>
        IsServicingCandidate(version) ? UpgradeAdvertisesAsync(version, execute, token, ["--override"]) :
            Task.FromResult(WinGetScopeGuard.IsReviewedClient(version));

    private static async Task<bool> UpgradeAdvertisesAsync(string version, WinGetCommand execute, CancellationToken token, string[] required)
    {
        try
        {
            var help = await execute(["upgrade", "--help"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return help.Success && Advertises(help.StandardOutput, version, required);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static bool Advertises(string output, string version, string[] required)
    {
        var lines = output.TrimStart().Split('\n');
        if (!lines[0].TrimEnd().EndsWith(" " + version, StringComparison.Ordinal)) return false;
        var options = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            // Only the option column is authoritative. Descriptions can mention other switches.
            var match = Regex.Match(line, @"^\s+(-[^\s]+)");
            if (match.Success) options.UnionWith(match.Groups[1].Value.Split(','));
        }
        return required.All(options.Contains);
    }
}
