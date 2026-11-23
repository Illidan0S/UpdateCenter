using System.Globalization;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record MsiUpgradeRule(string Family, string? Minimum, string? Maximum,
    string? Languages, int Attributes, string? Remove, string ActionProperty)
{
    // Windows Installer ignores the fourth version field in its Upgrade table.
    internal static Version? VersionKey(string value)
    {
        if (!Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+){1,3}\z") ||
            !Version.TryParse(value, out var version) || version.Major > 255 ||
            version.Minor > 255 || version.Build > 65535) return null;
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    internal bool Removes(MsiRegistrationEvidence installed)
    {
        if ((Attributes & ~(1 | 256 | 512 | 1024)) != 0 || Remove is not (null or "ALL") ||
            Minimum is null && Maximum is null || VersionKey(installed.ProductVersion) is not { } version) return false;
        if (Minimum is not null && (Bound(Minimum) is not { } min || version < min || version == min && (Attributes & 256) == 0)) return false;
        if (Maximum is not null && (Bound(Maximum) is not { } max || version > max || version == max && (Attributes & 512) == 0)) return false;
        if (string.IsNullOrEmpty(Languages)) return true;
        var languages = Languages.Split(',');
        if (languages.Any(x => !ushort.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return false;
        var matches = languages.Any(x => ushort.Parse(x, CultureInfo.InvariantCulture) == ushort.Parse(installed.Language, CultureInfo.InvariantCulture));
        return matches == ((Attributes & 1024) == 0);
    }

    private static Version? Bound(string value) => value.Length == 0 ? new Version(0, 0, 0) : VersionKey(value);
}

internal sealed record MsiPackageFacts(string ProductCode, string PackageCode, string UpgradeCode,
    string ProductVersion, string Language, string Architecture, string AllUsers,
    string SecureProperties, IReadOnlyList<MsiUpgradeRule> Rules, bool SafeForSameProductCopies = false)
{
    internal static bool IsCode(string? value) => Guid.TryParseExact(value, "B", out var guid) && guid != Guid.Empty;
    internal static bool SameCode(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesAdvertisedVersion(WinGetInstallerVariant recipe, string advertised, string product, string registered)
    {
        if (recipe.DisplayVersion.Length == 0)
            return SoftwareVersionEvidence.Compare(registered, advertised) == SoftwareVersionRelation.Equal;
        return recipe.HasVersionMapping && (SameCode(recipe.MappingProductCode, product) || SameCode(recipe.ProductCode, product)) &&
            (recipe.MappingProductCode.Length == 0 || SameCode(recipe.MappingProductCode, product)) &&
            (recipe.ProductCode.Length == 0 || SameCode(recipe.ProductCode, product)) &&
            SoftwareVersionEvidence.Compare(registered, recipe.DisplayVersion) == SoftwareVersionRelation.Equal;
    }

    internal MsiMajorUpgradeBinding? Transition(WinGetInstallerVariant recipe, string targetVersion, MsiRegistrationEvidence installed)
    {
        if (installed.Context != 4 || AllUsers is not ("1" or "2") || recipe.Scope is not ("machine" or "") ||
            !IsCode(PackageCode) || !IsCode(ProductCode) || !IsCode(UpgradeCode) || SameCode(ProductCode, installed.ProductCode) ||
            recipe.Architecture != Architecture || !ushort.TryParse(Language, out var language) || language == 0 ||
            (recipe.ProductCode.Length > 0 && !SameCode(recipe.ProductCode, ProductCode)) ||
            (recipe.MappingProductCode.Length > 0 && !SameCode(recipe.MappingProductCode, ProductCode)) ||
            (recipe.MappingUpgradeCode.Length > 0 && !SameCode(recipe.MappingUpgradeCode, UpgradeCode)) ||
            !MatchesAdvertisedVersion(recipe, targetVersion, ProductCode, ProductVersion) ||
            MsiUpgradeRule.VersionKey(installed.ProductVersion) is not { } previous ||
            MsiUpgradeRule.VersionKey(ProductVersion) is not { } next || previous >= next) return null;

        var properties = SecureProperties.Split(';').ToHashSet(StringComparer.Ordinal);
        if (SafeForSameProductCopies || Rules.Count == 0 || Rules.Any(x => !IsCode(x.Family) || !Regex.IsMatch(x.ActionProperty, @"\A[A-Z_][A-Z_0-9]*\z") ||
                !properties.Contains(x.ActionProperty)) || Rules.Select(x => x.ActionProperty).Distinct().Count() != Rules.Count) return null;
        var removing = Rules.Where(x => (x.Attributes & 2) == 0).ToArray();
        if (!removing.Any(x => SameCode(x.Family, UpgradeCode) && x.Removes(installed))) return null;
        var others = removing.Select(x => x.Family.ToUpperInvariant()).Where(x => !SameCode(x, UpgradeCode)).Distinct().ToArray();
        if (others.Length > 1) return null;
        return new(recipe.Hash.ToUpperInvariant(), ProductCode.ToUpperInvariant(), UpgradeCode.ToUpperInvariant(),
            PackageCode.ToUpperInvariant(), Language, others.SingleOrDefault() ?? "", AllUsers == "2");
    }
}
