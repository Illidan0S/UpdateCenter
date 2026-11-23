using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

// WinGet exposes a command per nested portable executable. Bind a single declared command
// and its target, retaining the version-specific subdirectory inside an archive.
internal sealed record WinGetPortableRecipe(string RelativePath, string Alias)
{
    internal static WinGetPortableRecipe? Parse(string type, string nested, string url, string[] header,
        string[] trailer, string[] block, int indent)
    {
        var archive = type.Equals("zip", StringComparison.OrdinalIgnoreCase) && nested.Equals("portable", StringComparison.OrdinalIgnoreCase);
        if (!archive && (!type.Equals("portable", StringComparison.OrdinalIgnoreCase) || nested.Length != 0)) return null;
        var field = archive ? "NestedInstallerFiles" : "Commands";
        var common = Field([.. header, .. trailer], 0, field);
        var local = Field(block, indent, field);
        if (common is [] || local is []) return null;
        var values = local ?? common;
        string? relative;
        string? alias;
        if (archive)
        {
            if (values is null || values.Length is < 1 or > 2) return null;
            var row = Regex.Match(values[0], @"^(?<indent> *)- RelativeFilePath: *(?<value>.+)$");
            if (!row.Success) return null;
            relative = WinGetInstallerMetadata.ReadScalar(row.Groups["value"].Value)?.Replace('/', '\\');
            alias = relative is null ? null : Path.GetFileName(relative);
            if (values.Length == 2)
            {
                var prefix = row.Groups["indent"].Value + "  PortableCommandAlias:";
                if (!values[1].StartsWith(prefix, StringComparison.Ordinal)) return null;
                alias = WinGetInstallerMetadata.ReadScalar(values[1][prefix.Length..]);
            }
        }
        else
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
            relative = Uri.UnescapeDataString(uri.Segments[^1]);
            if (values is null) alias = relative;
            else if (values is [var command] && command.TrimStart().StartsWith("- ", StringComparison.Ordinal))
                alias = WinGetInstallerMetadata.ReadScalar(command.TrimStart()[2..]);
            else return null;
        }
        if (!ValidRelative(relative) || string.IsNullOrEmpty(alias)) return null;
        if (!alias.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) alias += ".exe";
        return ValidAlias(alias) ? new(relative!, alias) : null;
    }

    // Null means absent/inherited. An empty array marks an ambiguous or unsupported declaration.
    private static string[]? Field(string[] lines, int indent, string name)
    {
        List<string>? values = null;
        bool collecting = false;
        foreach (var line in lines)
        {
            var content = line.Trim();
            if (content.Length == 0 || content.StartsWith('#')) continue;
            int depth = line.Length - line.TrimStart(' ').Length;
            if (depth == indent && content.StartsWith(name, StringComparison.Ordinal) &&
                Regex.IsMatch(content, "^" + name + @"\s*:"))
            {
                if (values is not null || !Regex.IsMatch(content, "^" + name + @":\s*(?:#.*)?$")) return [];
                values = [];
                collecting = true;
            }
            else if (collecting && (depth > indent || depth == indent && content.StartsWith("- ", StringComparison.Ordinal)))
                values!.Add(line);
            else collecting = false;
        }
        return values?.ToArray();
    }

    internal static bool ValidRelative(string? value) =>
        value is { Length: > 0 and <= 500 } && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        value.Split('\\').All(SafeComponent);

    internal static bool ValidAlias(string? value) =>
        value is not null && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && SafeComponent(value);

    private static bool SafeComponent(string value) =>
        value.Length is > 0 and <= 200 && Regex.IsMatch(value, @"\A[A-Za-z0-9_+.-][A-Za-z0-9_+ .-]*\z") &&
        !value.EndsWith('.') && !value.EndsWith(' ') && value is not ("." or "..") &&
        !Regex.IsMatch(value, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase);
}
