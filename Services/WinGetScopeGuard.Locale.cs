using System.Globalization;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // Negative evidence only. Never narrow the set used to prove an installer recipe,
    // override WinGet's locale selection, or infer the product's language from Windows.
    private string? LocaleRejection(WinGetInstallerMetadata metadata, InstalledIdentity identity)
    {
        if (readInstalledLocale is null || identity.InstallerType == "portable") return null;
        var candidates = metadata.Installers.Where(r =>
            (r.Scope.Length == 0 || r.Scope == identity.Scope) &&
            (r.Architecture is "" or "neutral" || (identity.Architecture is "" or "neutral"
                ? WinGetInstallerMetadata.Compatible(r.Architecture, architecture)
                : r.Architecture == identity.Architecture)) &&
            InstalledTechnologyMatches(identity.InstallerType, r.Type == "zip" ? r.NestedType : r.Type));
        var languages = new HashSet<(string Code, string? Script)>();
        foreach (var recipe in candidates)
        {
            // A language-neutral or unrecognized recipe prevents a definite mismatch.
            if (Language(recipe.InstallerLocale) is not { } language) return null;
            languages.Add(language);
        }
        if (languages.Count == 0 || readInstalledLocale(identity) is not { } locale ||
            Language(locale) is not { } installed || languages.Any(candidate => candidate.Code == installed.Code &&
                (candidate.Script is null || installed.Script is null || candidate.Script == installed.Script))) return null;
        return LocalizationService.Text(
            $"Per la versione {metadata.Version} WinGet non offre un installer nella lingua della copia installata ({locale}). Ripeti la scansione quando sarà disponibile.",
            $"WinGet does not offer a version {metadata.Version} installer in the language of the installed copy ({locale}). Scan again when it becomes available.");
    }

    private static (string Code, string? Script)? Language(string value)
    {
        if (value.Length is < 2 or > 35 || !Regex.IsMatch(value, @"\A[A-Za-z]{2,3}(?:-[A-Za-z]{4})?(?:-[A-Za-z]{2}|-[0-9]{3})?\z"))
            return null;
        try
        {
            var culture = CultureInfo.GetCultureInfo(value);
            if (culture.LCID is 0x1000 or 0x7f) return null;
            // Windows can supply a script via the parent of a regional tag, e.g.
            // zh-TW -> zh-Hant. Do not equate different known writing systems.
            for (var current = culture; current.Name.Length != 0; current = current.Parent)
            {
                var parts = current.Name.Split('-');
                if (parts.Length >= 2 && parts[1].Length == 4)
                    return (culture.TwoLetterISOLanguageName, parts[1]);
            }
            return (culture.TwoLetterISOLanguageName, null);
        }
        catch (CultureNotFoundException) { return null; }
    }
}
