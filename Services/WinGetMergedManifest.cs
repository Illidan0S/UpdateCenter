using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

// The authenticated WinGet V2 source emits one merged, sorted mapping. The
// existing installer readers expect common fields before the installer list.
internal static class WinGetMergedManifest
{
    // Locale fields have no installer semantics. In particular, prose must not
    // reach the legacy line-based checks for switches, behavior and scope.
    private static readonly HashSet<string> LocaleFields = new(StringComparer.Ordinal)
    {
        "Author", "Copyright", "CopyrightUrl", "Description", "Documentations", "Icons", "License", "LicenseUrl",
        "InstallationNotes", "Localization", "Moniker", "PackageLocale", "PackageName", "PackageUrl", "PrivacyUrl", "Publisher",
        "PublisherSupportUrl", "PublisherUrl", "PurchaseUrl", "ReleaseNotes", "ReleaseNotesUrl", "ShortDescription", "Tags"
    };

    private static readonly Regex Field = new(@"\A([A-Za-z][A-Za-z0-9]*):(?: (.*)|$)\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex Reference = new(@"^ *(?:- +)?(?:<<:|[&*!]|[A-Za-z][A-Za-z0-9]*: +[&*!])",
        RegexOptions.CultureInvariant);
    // Property names, including nested maps, in Microsoft's manifest.installer.1.28.0.json.
    // Preserve the original values and let WinGet apply its installer-selection and execution rules.
    private static readonly HashSet<string> InstallerFields = new(StringComparer.Ordinal)
    {
        "AllowedMarkets", "AppsAndFeaturesEntries", "Architecture", "ArchiveBinariesDependOnPath", "Authentication",
        "AuthenticationType", "Capabilities", "Channel", "Commands", "Custom", "DefaultInstallLocation", "Dependencies",
        "DesiredStateConfiguration", "DisplayInstallWarnings", "DisplayName", "DisplayVersion", "DownloadCommandProhibited",
        "DSCv3", "ElevationRequirement", "ExcludedMarkets", "ExpectedReturnCodes", "ExternalDependencies", "FileExtensions",
        "Files", "FileSha256", "FileType", "InstallationMetadata", "InstallerAbortsTerminal", "InstallerLocale",
        "InstallerReturnCode", "InstallerSha256", "InstallerSuccessCodes", "InstallerSwitches", "InstallerType",
        "InstallerUrl", "Installers", "InstallLocation", "InstallLocationRequired", "InstallModes", "Interactive",
        "InvocationParameter", "Log", "ManifestType", "ManifestVersion", "Markets", "MicrosoftEntraIdAuthenticationInfo",
        "MinimumOSVersion", "MinimumVersion", "ModuleName", "Name", "NestedInstallerFiles", "NestedInstallerType",
        "PackageDependencies", "PackageFamilyName", "PackageIdentifier", "PackageVersion", "Platform", "PortableCommandAlias",
        "PowerShell", "ProductCode", "Protocols", "Publisher", "RelativeFilePath", "ReleaseDate", "Repair",
        "RepairBehavior", "RepositoryUrl", "RequireExplicitUpgrade", "Resource", "Resources", "RestrictedCapabilities",
        "ReturnResponse", "ReturnResponseUrl", "Scope", "SignatureSha256", "Silent", "SilentWithProgress", "Type",
        "UnsupportedArguments", "UnsupportedOSArchitectures", "Upgrade", "UpgradeBehavior", "UpgradeCode", "WindowsFeatures",
        "WindowsLibraries",
        // Legal notices are locale metadata, but preserve their text wherever the bounded reader can represent it.
        "Agreements", "Agreement", "AgreementLabel", "AgreementUrl"
    };

    internal static string? ForInspection(string merged, string requestedId, string version)
    {
        if (merged.Length is 0 or > 1024 * 1024 ||
            merged.Any(c => (char.IsControl(c) && c is not ('\r' or '\n')) || c is '\u2028' or '\u2029'))
            return null;
        var lines = merged.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var retained = new List<List<string>>();
        List<string>? current = null;
        foreach (var line in lines)
        {
            if (line.Contains('\r') || Reference.IsMatch(line)) return null;
            if (line.Length == 0) continue;
            if (line[0] != ' ' && !line.StartsWith("- ", StringComparison.Ordinal))
            {
                var match = Field.Match(line);
                if (!match.Success) return null;
                var key = match.Groups[1].Value;
                current = [];
                if (!sections.TryAdd(key, current)) return null;
                if (!LocaleFields.Contains(key) && key != "Installers") retained.Add(current);
            }
            if (current is null) return null;
            current.Add(line);
        }
        bool Exact(string key, string value) => sections.TryGetValue(key, out var block) && block.Count == 1 &&
            block[0].StartsWith(key + ": ", StringComparison.Ordinal) &&
            WinGetInstallerMetadata.ReadScalar(block[0][(key.Length + 2)..]) == value;
        if (!Exact("ManifestType", "merged") || !Exact("PackageIdentifier", requestedId) || !Exact("PackageVersion", version) ||
            !sections.TryGetValue("ManifestVersion", out var schema) || schema.Count != 1 ||
            !Regex.IsMatch(schema[0], @"\AManifestVersion: 1\.[0-9]+\.0\z") ||
            !sections.TryGetValue("Installers", out var installers) || installers[0] != "Installers:")
            return null;
        retained.Add(installers);
        var projected = new List<string>();
        foreach (var section in retained)
        {
            if (!ValidBlock(section)) return null;
            projected.AddRange(section);
        }
        var output = string.Join('\n', projected) + "\n";
        var parsed = WinGetInstallerMetadata.Parse(output);
        return parsed?.Id == requestedId && parsed.Version == version ? output : null;
    }

    // Accept the block maps, indentless lists and single-line scalars emitted
    // by this source. Keep every installer field, rejecting ambiguous YAML.
    private static bool ValidBlock(List<string> lines)
    {
        var tokens = new List<(int Depth, bool Entry, string Key, string Value)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var content = lines[i].TrimStart(' ');
            var depth = lines[i].Length - content.Length;
            if (depth > 40 || (depth & 1) != 0 || content.Length == 0) return false;
            bool entry = content.StartsWith("- ", StringComparison.Ordinal);
            if (entry) content = content[2..];
            var match = Field.Match(content);
            if (!match.Success && !entry) return false;
            if (entry)
            {
                tokens.Add((depth, true, "", match.Success ? "" : content));
                depth += 2;
            }
            if (match.Success)
            {
                var key = match.Groups[1].Value;
                if (!InstallerFields.Contains(key)) return false;
                tokens.Add((depth, false, key, match.Groups[2].Value));
            }
            var value = match.Success ? match.Groups[2].Value : content;
            if (value.Length != 0 && value != "[]" &&
                ("&*!|>[{?%@\u0060".Contains(value[0]) || value.Contains(" #", StringComparison.Ordinal) ||
                value.Contains(": ", StringComparison.Ordinal) || WinGetInstallerMetadata.ReadScalar(value) is null))
                return false;
        }
        int index = 0;
        if (!Map(0) || index != tokens.Count) return false;

        // In a two-field mapping the order of the keys is immaterial. Two
        // existing bounded readers expect the identifying field first.
        for (int i = 0; i + 2 < lines.Count; i++)
        {
            var parent = lines[i].TrimStart(' ');
            var pair = parent switch
            {
                "NestedInstallerFiles:" => (First: "PortableCommandAlias", Second: "RelativeFilePath"),
                "PackageDependencies:" => (First: "MinimumVersion", Second: "PackageIdentifier"),
                _ => default
            };
            if (pair.First is null) continue;
            var indent = lines[i][..(lines[i].Length - parent.Length)];
            for (int j = i + 1; j + 1 < lines.Count && lines[j].StartsWith(indent + "- " + pair.First + ": ", StringComparison.Ordinal); j += 2)
            {
                if (!lines[j + 1].StartsWith(indent + "  " + pair.Second + ": ", StringComparison.Ordinal)) break;
                var first = lines[j][(indent.Length + 2)..];
                lines[j] = indent + "- " + lines[j + 1][(indent.Length + 2)..];
                lines[j + 1] = indent + "  " + first;
            }
        }
        return true;

        bool Map(int depth)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (index < tokens.Count && tokens[index].Depth == depth && !tokens[index].Entry)
            {
                var token = tokens[index++];
                if (!keys.Add(token.Key)) return false;
                if (token.Value.Length != 0) continue;
                if (index == tokens.Count) return false;
                var child = tokens[index];
                if (child.Entry && (child.Depth == depth || child.Depth == depth + 2))
                {
                    if (!Sequence(child.Depth)) return false;
                }
                else if (child.Entry || child.Depth != depth + 2 || !Map(child.Depth)) return false;
            }
            return keys.Count != 0;
        }

        bool Sequence(int depth)
        {
            while (index < tokens.Count && tokens[index].Depth == depth && tokens[index].Entry)
            {
                var token = tokens[index++];
                if (token.Value.Length == 0 && !Map(depth + 2)) return false;
            }
            return true;
        }
    }
}
