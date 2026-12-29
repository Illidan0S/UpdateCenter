using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

internal sealed record UserMsiDatabase(MsiPackageFacts Facts, string Name, string Manufacturer,
    string RelativeDirectory, string LayoutDigest, string[] OtherFamilies, UserMsiFile[] Files);

internal sealed record UserMsiFile(string ComponentCode, string FileName, int Size, string Version, bool ExpectedOnX64);

internal static partial class MsiPackageReader
{
    // Both the signed installed database and the signed candidate must pass this
    // profile and have identical layouts. The caller holds their file locks.
    internal static UserMsiDatabase? ReadUserDatabase(string path)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64 ||
            ReadDatabase(path, true) is not { Architecture: "x86", AllUsers: "", SafeForSameProductCopies: false } facts ||
            MsiOpenDatabaseW(path, IntPtr.Zero, out var db) != 0) return null;
        try
        {
            if (!UserMsiSummary(db, facts) || !UserMsiRules(facts, out var others, out var downgrade)) return null;
            var tables = Rows(db, "SELECT `Name` FROM `_Tables`", 1).Select(r => r[0]!).ToHashSet(StringComparer.Ordinal);
            if (tables.Any(t => t is not ("_Validation" or "AdminExecuteSequence" or "AdminUISequence" or
                "AdvtExecuteSequence" or "AppSearch" or "CompLocator" or "Component" or "CustomAction" or
                "Directory" or "Environment" or "Feature" or "FeatureComponents" or "File" or "Icon" or
                "InstallExecuteSequence" or "InstallUISequence" or "LaunchCondition" or "Media" or
                "Property" or "Registry" or "Signature" or "Upgrade")) ||
                Rows(db, "SELECT `Name` FROM `_Storages`", 1).Count != 0) return null;

            // Include table schemas and every row of the deployment contract.
            // Binary streams are authenticated by the enclosing MSI signature.
            var layout = new List<string>();
            void Include(string table, string?[] row) => layout.Add(JsonSerializer.Serialize(new { table, row }));
            foreach (var column in Rows(db, "SELECT `Table`,`Number`,`Name`,`Type` FROM `_Columns`", 4))
                Include("_Columns", column);
            List<string?[]> Table(string table, string fields, bool optional = false)
            {
                if (optional && !tables.Contains(table)) return [];
                var names = fields.Split(',');
                var data = Rows(db, $"SELECT `{string.Join("`,`", names)}` FROM `{table}`", names.Length);
                foreach (var row in data)
                {
                    var copy = (string?[])row.Clone();
                    if (table == "File") copy[3] = copy[4] = null;
                    if (table == "Property" && copy[0] is "ProductCode" or "ProductVersion") copy[1] = null;
                    if (table == "Upgrade")
                        for (var i = 1; i <= 2; i++)
                            if (copy[i] == facts.ProductVersion) copy[i] = "<version>";
                    Include(table, copy);
                }
                return data;
            }

            var properties = Table("Property", "Property,Value").ToDictionary(r => r[0]!, r => r[1], StringComparer.Ordinal);
            if (properties.Keys.Any(p => p is not ("Manufacturer" or "ProductName" or "ProductCode" or "ProductVersion" or
                "ProductLanguage" or "UpgradeCode" or "SecureCustomProperties" or "ARPPRODUCTICON" or "ARPNOMODIFY" or
                "DISABLEADVTSHORTCUTS" or "Suppress_TARGETDIR_Check")) ||
                properties.GetValueOrDefault("ProductName") is not { Length: > 0 and <= 200 } name ||
                properties.GetValueOrDefault("Manufacturer") is not { Length: > 0 and <= 200 } manufacturer ||
                name.Any(char.IsControl) || manufacturer.Any(char.IsControl) ||
                Table("LaunchCondition", "Condition,Description") is not [[var condition, _]] ||
                condition != $"Installed OR NOT {downgrade}") return null;
            Table("Upgrade", "UpgradeCode,VersionMin,VersionMax,Language,Attributes,Remove,ActionProperty");
            Table("Icon", "Name", true);

            var directory = Table("Directory", "Directory,Directory_Parent,DefaultDir");
            var custom = Table("CustomAction", "Action,Type,Source,Target,ExtendedType");
            var execute = Table("InstallExecuteSequence", "Action,Condition,Sequence");
            var relative = UserMsiDestination(directory, custom, execute, out var folder);
            if (relative is null) return null;
            foreach (var table in new[] { "InstallUISequence", "AdminExecuteSequence", "AdminUISequence", "AdvtExecuteSequence" })
                if (Table(table, "Action,Condition,Sequence", true).Any(r => r[1] is not null || r[0] is not
                    ("AppSearch" or "CostInitialize" or "FileCost" or "CostFinalize" or "ExecuteAction" or
                    "FindRelatedProducts" or "LaunchConditions" or "ValidateProductID" or "InstallValidate" or
                    "InstallInitialize" or "InstallFinalize" or "InstallFiles" or "InstallAdminPackage" or
                    "PublishFeatures" or "PublishProduct"))) return null;

            var components = Table("Component", "Component,ComponentId,Directory_,Attributes,Condition,KeyPath");
            var features = Table("Feature", "Feature,Feature_Parent,Title,Description,Display,Level,Directory_,Attributes");
            var links = Table("FeatureComponents", "Feature_,Component_");
            var registry = Table("Registry", "Registry,Root,Key,Name,Value,Component_", true);
            var environment = Table("Environment", "Environment,Name,Value,Component_", true);
            var fileRows = Table("File", "File,Component_,FileName,FileSize,Version,Language,Attributes,Sequence");
            if (components.Count is 0 or > 64 || features.Count is 0 or > 16 ||
                components.Any(c => c[2] != folder || !MsiPackageFacts.IsCode(c[1]) || c[5] is null ||
                    !links.Any(l => l[1] == c[0] && features.Any(f => f[0] == l[0]))) ||
                components.Select(c => c[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != components.Count ||
                features.Any(f => f[1] is not null || f[5] != "1" || f[6] is not null || f[7] is not ("0" or "8")) ||
                !UserMsiSettings(folder, components, registry, environment, fileRows)) return null;

            var search = Table("AppSearch", "Property,Signature_", true);
            var locator = Table("CompLocator", "Signature_,ComponentId,Type", true);
            if (Table("Signature", "Signature", true).Count != 0) return null;
            var files = UserMsiFiles(facts, components, search, locator, fileRows);
            if (files is null || Table("Media", "DiskId,LastSequence,DiskPrompt,Cabinet,VolumeLabel,Source") is not
                [["1", var last, null, { } cabinet, null, null]] || last != files.Length.ToString(CultureInfo.InvariantCulture) ||
                !Regex.IsMatch(cabinet, @"\A#[A-Za-z0-9_-]+\.cab\z")) return null;

            layout.Sort(StringComparer.Ordinal);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', layout))));
            return new(facts, name, manufacturer, relative, digest, others, files);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or OverflowException)
        { return null; }
        finally { MsiCloseHandle(db); }
    }

    private static bool UserMsiSummary(uint db, MsiPackageFacts facts)
    {
        if (MsiGetSummaryInformationW(db, null, 0, out var summary) != 0) return false;
        try
        {
            // PID_WORDCOUNT: compressed, limited-privilege package. Reject
            // administrative images, short-name destinations and elevation.
            return UserSummaryInteger(summary, 15, out var type, out var flags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0 &&
                type == 3 && flags == 10 && Summary(summary, 7) == "Intel;" + facts.Language;
        }
        finally { MsiCloseHandle(summary); }
    }

    [DllImport("msi.dll", EntryPoint = "MsiSummaryInfoGetPropertyW", ExactSpelling = true)]
    private static extern uint UserSummaryInteger(uint summary, uint property, out uint type, out int integer,
        IntPtr filetime, IntPtr value, IntPtr size);

    private static bool UserMsiRules(MsiPackageFacts facts, out string[] others, out string downgrade)
    {
        others = [];
        downgrade = "";
        var rules = facts.Rules;
        if (!MsiPackageFacts.IsCode(facts.ProductCode) || !MsiPackageFacts.IsCode(facts.PackageCode) ||
            !MsiPackageFacts.IsCode(facts.UpgradeCode) || MsiUpgradeRule.VersionKey(facts.ProductVersion) is null ||
            !ushort.TryParse(facts.Language, out var lang) || lang == 0 || rules.Count is < 2 or > 6 ||
            rules.Any(r => !MsiPackageFacts.IsCode(r.Family) || r.Languages is not null || r.Remove is not null ||
                !Regex.IsMatch(r.ActionProperty, @"\A(?:WIX_)?(?:UPGRADE|DOWNGRADE|REMOVE_[A-Z0-9]+)[A-Z0-9_]*\z")) ||
            rules.Select(r => r.ActionProperty).Distinct().Count() != rules.Count ||
            !facts.SecureProperties.Split(';').ToHashSet().SetEquals(rules.Select(r => r.ActionProperty))) return false;
        var same = rules.Where(r => MsiPackageFacts.SameCode(r.Family, facts.UpgradeCode)).ToArray();
        if (same.Length != 2 || !same.Any(r => r is { Attributes: 256, Minimum: "0.0.0" or "0.0.0.0" } &&
            r.Maximum == facts.ProductVersion) ||
            same.FirstOrDefault(r => r is { Attributes: 2, Maximum: null } && r.Minimum == facts.ProductVersion)
                is not { } detect) return false;
        downgrade = detect.ActionProperty;
        var extra = rules.Except(same).ToArray();
        if (extra.Any(r => r is not { Attributes: 256, Minimum: "0.0.0" or "0.0.0.0", Maximum: null })) return false;
        others = extra.Select(r => r.Family.ToUpperInvariant()).Order(StringComparer.Ordinal).ToArray();
        return others.Distinct().Count() == others.Length;
    }

    private static string? UserMsiDestination(List<string?[]> directories, List<string?[]> custom,
        List<string?[]> execute, out string folder)
    {
        folder = "";
        const string prefix = @"[LocalAppDataFolder]Programs\";
        if (directories.Count != 2 || !directories.Any(r => r is ["TARGETDIR", null, "SourceDir"]) ||
            directories.FirstOrDefault(r => r is [_, "TARGETDIR", "."]) is not [{ } id, _, _] ||
            !Regex.IsMatch(id, @"\A[A-Za-z][A-Za-z0-9_]*Directory\z") ||
            custom.Count != 2 || custom.Any(c => c[1] != "51" || c[2] != id || c[4] is not null) ||
            custom.FirstOrDefault(c => c[3] == "[WindowsFolder]") is not [{ } machine, ..] ||
            custom.FirstOrDefault(c => c[3]?.StartsWith(prefix, StringComparison.Ordinal) == true)
                is not [{ } user, _, _, { } target, _]) return null;
        var relative = target["[LocalAppDataFolder]".Length..];
        if (relative.Length > 172 || relative.Split('\\').Any(part => !UserSegment(part))) return null;

        var steps = execute.ToDictionary(r => r[0]!, r => int.Parse(r[2]!, CultureInfo.InvariantCulture));
        if (steps.Values.Distinct().Count() != steps.Count || steps.Values.Any(n => n <= 0) ||
            execute.Any(r => r[0] == user ? r[1] != "NOT Installed AND NOT ALLUSERS=1" :
                r[0] == machine ? r[1] != "NOT Installed AND ALLUSERS=1" :
                r[0] == "RemoveExistingProducts" ? r[1] is null :
                r[1] is not null || r[0] is not ("AppSearch" or "CostInitialize" or "FileCost" or "CostFinalize" or
                    "InstallValidate" or "InstallInitialize" or "InstallFiles" or "InstallFinalize" or "PublishFeatures" or
                    "PublishProduct" or "FindRelatedProducts" or "LaunchConditions" or "ValidateProductID" or
                    "ProcessComponents" or "UnpublishFeatures" or "RemoveRegistryValues" or "RemoveEnvironmentStrings" or
                    "RemoveFiles" or "WriteRegistryValues" or "WriteEnvironmentStrings" or "RegisterUser" or "RegisterProduct")))
            return null;
        var previous = 0;
        foreach (var action in new[] { "FindRelatedProducts", "LaunchConditions", "CostInitialize", "FileCost",
            user, machine, "CostFinalize", "InstallValidate", "RemoveExistingProducts", "InstallInitialize",
            "ProcessComponents", "RemoveFiles", "InstallFiles", "RegisterProduct", "PublishProduct", "InstallFinalize" })
        {
            if (!steps.TryGetValue(action, out var sequence) || sequence <= previous) return null;
            previous = sequence;
        }
        folder = id;
        return relative;
    }

    private static bool UserSegment(string value) =>
        Regex.IsMatch(value, @"\A[A-Za-z0-9_](?:[A-Za-z0-9_ .-]{0,62}[A-Za-z0-9_-])?\z") &&
        !Regex.IsMatch(value, @"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool UserMsiSettings(string directory, List<string?[]> components,
        List<string?[]> registry, List<string?[]> environment, List<string?[]> files)
    {
        if (environment.Count > 1 || environment.Any(e => e[1] != "=-PATH" || e[2] != $"[{directory}];[~]" ||
            !components.Any(c => c[0] == e[3] && c[4] == "NOT ALLUSERS=1")) ||
            components.Any(c => c[3] == "4" && !registry.Any(r => r[0] == c[5] && r[5] == c[0]))) return false;
        var references = files.Select(f => $"[#{f[0]}]").ToHashSet(StringComparer.Ordinal);
        foreach (var row in registry)
        {
            if (row[2] is not { } key || row[3] is "+" or "-" or "*" || row[4] is not { } value ||
                !components.Any(c => c[0] == row[5])) return false;
            // -1 and 0 resolve to the user's registry and classes for this
            // per-user installation. Never accept a direct HKLM/HKU write.
            if (row[1] == "-1")
            {
                if (!Regex.IsMatch(key, @"\ASoftware\\[A-Za-z0-9 _-]+(?:\\[A-Za-z0-9 _-]+)+\z") ||
                    key.StartsWith(@"Software\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                    value != $"[{directory}]" && value != "#1" && !references.Contains(value))
                    return false;
            }
            else if (row[1] != "0" || !UserMsiClassValue(key, row[3], value, references))
                return false;
        }
        return true;
    }

    private static bool UserMsiClassValue(string key, string? name, string value, HashSet<string> files)
    {
        var parts = key.Split('\\');
        if (parts is ["CLSID", var type, "InprocServer32"] && MsiPackageFacts.IsCode(type))
            return name == "ThreadingModel" && value == "Apartment" || name is null && files.Contains(value);
        if (!Regex.IsMatch(parts[0], @"\A[.A-Za-z0-9_-]+\z")) return false;
        // Shell verbs can only reference files contained in this package.
        if (parts.Length == 1) return name is null or "Content Type" &&
            Regex.IsMatch(value, @"\A[.A-Za-z0-9_ ()/+-]+\z");
        if (name is not null) return false;
        return parts switch
        {
            [_, "shell", "open", "command"] => files.Any(file => value == $"\"{file}\" \"%L\" %*"),
            [_, "DefaultIcon"] => files.Any(file => value.StartsWith($"\"{file}\",", StringComparison.Ordinal) &&
                int.TryParse(value.AsSpan(file.Length + 3), NumberStyles.None, CultureInfo.InvariantCulture, out _)),
            [_, "shellex", "DropHandler"] => MsiPackageFacts.IsCode(value),
            _ => false
        };
    }

    private static UserMsiFile[]? UserMsiFiles(MsiPackageFacts facts, List<string?[]> components,
        List<string?[]> search, List<string?[]> locator, List<string?[]> files)
    {
        if (files.Count is 0 or > 32 || search.Count != locator.Count || search.Count > 1) return null;
        string? flag = null;
        if (search.Count == 1)
        {
            // Only a lookup of a mutually exclusive architecture variant
            // inside this very component set can influence file selection.
            if (search[0] is not [{ } property, { } signature] ||
                !Regex.IsMatch(property, @"\A[A-Z][A-Z0-9_]{1,60}_[A-Z0-9_]+\z") ||
                facts.SecureProperties.Split(';').Contains(property) ||
                locator[0] is not [var link, { } code, "1"] || link != signature ||
                !components.Any(c => c[1] == code && c[4] == property && c[3] == "256")) return null;
            var path = new StringBuilder(512);
            uint length = (uint)path.Capacity;
            if (MsiLocateComponentW(code, path, ref length) is not (-7 or -1) || length != 0 || path.Length != 0)
                return null;
            flag = property;
        }

        var result = new List<UserMsiFile>();
        foreach (var component in components)
        {
            if (component[3] == "4")
            {
                if (component[4] is not (null or "ALLUSERS=1" or "NOT ALLUSERS=1")) return null;
                continue;
            }
            var expected = true;
            if (component[4] is { } test)
            {
                if (flag is null) return null;
                if (test == flag && component[3] == "256" ||
                    test == $"NOT VersionNT64 AND NOT {flag}" && component[3] == "0") expected = false;
                else if (test != $"VersionNT64 AND NOT {flag}" || component[3] != "256") return null;
            }
            if (component[3] is not ("0" or "256") ||
                files.Where(f => f[1] == component[0]).ToArray() is not
                    [[var fileId, _, { } names, { } sizeText, { } version, "0", "512", _]] ||
                fileId != component[5] || !int.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
                size is <= 0 or > 64 * 1024 * 1024 ||
                MsiUpgradeRule.VersionKey(version) != MsiUpgradeRule.VersionKey(facts.ProductVersion)) return null;
            var parts = names.Split('|');
            if (parts.Length > 2 || parts.Any(part => !UserSegment(part) ||
                Path.GetExtension(part).ToLowerInvariant() is not (".dll" or ".exe"))) return null;
            result.Add(new(component[1]!, parts[^1], size, version, expected));
        }
        if (result.Count != files.Count || !result.Any(f => f.ExpectedOnX64 &&
                f.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ||
            result.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count) return null;
        return result.OrderBy(f => f.FileName, StringComparer.Ordinal).ToArray();
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MsiLocateComponentW(string component, StringBuilder path, ref uint length);
}
