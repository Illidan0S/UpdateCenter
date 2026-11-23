using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class WinGetClientContract
{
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

    internal static string? VersionRejection(string? version) =>
        WinGetScopeGuard.IsSupportedClientVersion(version) ? null : LocalizationService.Text(
            $"WinGet {version} non è validato per gli aggiornamenti automatici. Verifica Installazione app di Microsoft.",
            $"WinGet {version} is not validated for automatic upgrades. Check Microsoft App Installer.");

    internal static async Task<string?> PlanRejectionAsync(PlanItem plan, IReadOnlyList<string> arguments,
        WinGetCommand execute, CancellationToken token)
    {
        var version = plan.WinGetBinding?.ClientVersion ?? plan.WinGetClientVersion;
        var rejection = await RejectionAsync(version, arguments, execute, token).ConfigureAwait(false);
        if (rejection is not null || plan.PackageOperation != PackageOperations.Upgrade ||
            !WinGetScopeGuard.IsOfficialSource(plan.Source)) return rejection;
        // Official upgrades reidentify the installation in its scope. The scope
        // of a legacy plan is obtained during preflight; only its flag matters here.
        var identity = WinGetScopeGuard.IdentityArguments(plan.Id, plan.Source, plan.WinGetBinding?.Scope ?? "<scope>");
        if (plan.WinGetBinding?.CopySelection is not null) identity.AddRange(["--name", plan.Name]);
        return await RejectionAsync(version, identity, execute, token).ConfigureAwait(false);
    }

    internal static async Task<string?> RejectionAsync(string version, IReadOnlyList<string> arguments,
        WinGetCommand execute, CancellationToken token)
    {
        if (VersionRejection(version) is { } rejection) return rejection;
        var command = arguments[0];
        var reviewed = WinGetScopeGuard.IsReviewedClient(version);
        var required = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal)) continue;
            // Reviewed versions already support the original recipes. Named copy
            // selection and a bound portable location require explicit evidence.
            if (!reviewed || command == "upgrade" && arg is ("--name" or "--location")) required.Add(arg);
            // Values can resemble switches, especially an exact display name or installer arguments.
            if (arg is "--id" or "--source" or "--version" or "--name" or "--scope" or "--architecture" or
                "--installer-type" or "--location" or "--custom" or "--override") i++;
        }
        if (reviewed && required.Count == 0) return null;
        HashSet<string>? advertised = null;
        try
        {
            var help = await execute([command, "--help"], token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (help.Success) advertised = AdvertisedOptions(help.StandardOutput, version);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
        }
        if (advertised is null) return LocalizationService.Text(
            $"Impossibile verificare le opzioni del comando {command} in WinGet {version}.",
            $"Could not verify the options of the {command} command in WinGet {version}.");
        required.ExceptWith(advertised);
        if (required.Count == 0) return null;
        var missing = string.Join(", ", required.Order(StringComparer.Ordinal));
        return LocalizationService.Text(
            $"WinGet {version} non dichiara {missing} tra le opzioni del comando {command}.",
            $"WinGet {version} does not advertise {missing} for the {command} command.");
    }

    internal static async Task<bool> SupportsNamedUpgradeAsync(string version, WinGetCommand execute, CancellationToken token) =>
        await RejectionAsync(version, ["upgrade", "--id", "", "--name", "", "--exact", "--scope", ""], execute, token)
            .ConfigureAwait(false) is null;

    internal static async Task<bool> SupportsInstallerOverrideAsync(string version, WinGetCommand execute, CancellationToken token) =>
        await RejectionAsync(version, ["upgrade", "--override", ""], execute, token).ConfigureAwait(false) is null;

    private static HashSet<string>? AdvertisedOptions(string output, string version)
    {
        var lines = output.TrimStart().Split('\n');
        if (!lines[0].TrimEnd().EndsWith(" " + version, StringComparison.Ordinal)) return null;
        var options = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            // Only the option column is authoritative. Descriptions can mention other switches.
            var match = Regex.Match(line, @"^\s+(-[^\s]+)");
            if (match.Success) options.UnionWith(match.Groups[1].Value.Split(','));
        }
        return options;
    }
}
