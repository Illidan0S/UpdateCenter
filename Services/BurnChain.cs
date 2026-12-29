using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record BurnChainPart(string Code, string Family, string Name, string Language);

// A bundle's registration and its actual packages have independent contexts.
// Admit only a full, paired MSI chain with an explicit all-users branch. The
// native reader must account for *every* selected and excluded package.
internal sealed record BurnChain(string Product, string Upgrade, string Provider, string Name, string Publisher,
    string Version, string FileName, string Directory, string FeatureKey, string LocationKey, string Features,
    BurnChainPart[] Parts, string[] Absent, string Layout, string LauncherFamily, string LauncherVersion, string Signer,
    string[]? ExcludedFamilies = null)
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/wix/2008/Burn";
    private static string A(XElement e, string key) => (string?)e.Attribute(key) ?? throw new InvalidDataException();
    private static string Code(XElement e, string key) =>
        MsiPackageFacts.IsCode(A(e, key)) ? A(e, key).ToUpperInvariant() : throw new InvalidDataException();
    private static XElement One(XElement e, string tag) => e.Elements(Ns + tag).Single();

    internal static BurnChain? Parse(XElement xml, WinGetInstallerVariant recipe, string version, string signer)
    {
        try
        {
            if (xml.Name != Ns + "BurnManifest" || xml.Descendants().Any(x => x.Name.Namespace != Ns) ||
                xml.Elements().Any(x => x.Name.LocalName is not ("Log" or "RelatedBundle" or "Variable" or
                    "UX" or "Container" or "Payload" or "RollbackBoundary" or "Registration" or "Chain"))) return null;
            var reg = One(xml, "Registration");
            var arp = One(reg, "Arp");
            var related = One(xml, "RelatedBundle");
            var product = Code(reg, "Id");
            var family = Code(related, "Id");
            var publisher = A(arp, "Publisher");
            var raw = A(reg, "Version");
            var exe = A(reg, "ExecutableName");
            if (A(reg, "PerMachine") != "no" || A(arp, "Register") != "yes" ||
                product != recipe.ProductCode.ToUpperInvariant() || family != recipe.MappingUpgradeCode.ToUpperInvariant() ||
                A(related, "Action") != "Upgrade" || raw != recipe.DisplayVersion || raw != A(arp, "DisplayVersion") ||
                A(arp, "DisplayName") != recipe.MappingDisplayName || !OfficialExeTrust.FullSubject(signer) ||
                !new X500DistinguishedName(signer).EnumerateRelativeDistinguishedNames().Any(r =>
                    !r.HasMultipleElements && r.GetSingleElementType().Value == "2.5.4.10" && r.GetSingleElementValue() == publisher) ||
                !Regex.IsMatch(exe, @"\A[A-Za-z0-9._-]+\.exe\z") || !recipe.Url.EndsWith("/" + exe, StringComparison.Ordinal) ||
                A(One(xml, "Container"), "FilePath") != exe || !Regex.IsMatch(A(reg, "ProviderKey"), @"\A[A-Za-z0-9._-]{1,100}\z"))
                return null;

            var vars = xml.Elements(Ns + "Variable").ToDictionary(e => A(e, "Id"), e =>
                A(e, "Persisted") == "no" ? A(e, "Value") : "<persisted>", StringComparer.OrdinalIgnoreCase);
            var line = vars["WinVer"];
            if (!Regex.IsMatch(line, @"\A[0-9]{1,3}\.[0-9]{1,3}\z") || !version.StartsWith(line + ".", StringComparison.Ordinal) ||
                !raw.StartsWith(line + ".", StringComparison.Ordinal) || vars["WinVerNoDot"] != line.Replace(".", "") ||
                vars["TargetPlatform"] != "x64" || vars["TargetDir"] != "" || vars["InstallAllUsers"] != "0" ||
                vars["LauncherOnly"] != "0" || vars["Include_symbols"] != "0" || vars["Include_debug"] != "0" ||
                vars["Shortcuts"] != "1" || vars["CompileAll"] != "0" || vars["PrependPath"] != "0") return null;
            const string root = "[ProgramFiles64Folder]";
            var path = vars["DefaultAllUsersTargetDir"].Replace("[WinVerNoDot]", vars["WinVerNoDot"]);
            var feature = vars["OptionalFeaturesRegistryKey"].Replace("[WinVer]", line);
            var location = vars["TargetDirRegistryKey"].Replace("[WinVer]", line);
            if (!path.StartsWith(root, StringComparison.Ordinal) || !Regex.IsMatch(path[root.Length..], @"\A[A-Za-z][A-Za-z0-9_-]{1,70}\z") ||
                !Regex.IsMatch(feature, @"\ASoftware\\[A-Za-z0-9_-]+\\[A-Za-z0-9_-]+\\" + Regex.Escape(line) + @"\\InstalledFeatures\z") ||
                location != feature[..^"InstalledFeatures".Length] + "InstallPath") return null;
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), path[root.Length..]);

            var payloads = xml.Elements(Ns + "Payload").ToDictionary(e => A(e, "Id"), StringComparer.OrdinalIgnoreCase);
            var chain = One(xml, "Chain");
            var packages = chain.Elements().ToDictionary(e => A(e, "Id"), StringComparer.OrdinalIgnoreCase);
            if (packages.Count is < 4 or > 96 || packages.Count != payloads.Count ||
                packages.Values.Any(p => p.Name.LocalName is not ("MsiPackage" or "ExePackage") ||
                    A(p, "PerMachine") is not ("yes" or "no") || A(p, "Id") != A(One(p, "PayloadRef"), "Id"))) return null;
            var parts = new List<BurnChainPart>();
            var absent = new List<string>();
            var excluded = new List<string>();
            var codes = new HashSet<string>();
            var features = new SortedSet<string>(StringComparer.Ordinal) { "Shortcuts" };
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var compile = new HashSet<string>();
            string? launcher = null;
            foreach (var (id, m) in packages.Where(x => A(x.Value, "PerMachine") == "yes"))
            {
                var twin = id.Replace("_AllUsers", "_JustForMe");
                var u = packages[twin];
                var payload = payloads[id];
                var other = payloads[twin];
                var condition = A(m, "InstallCondition");
                if (!used.Add(id) || !used.Add(twin) || m.Name != u.Name || A(u, "PerMachine") != "no" ||
                    A(u, "InstallCondition") != "not " + condition ||
                    A(payload, "FilePath") != A(other, "FilePath") || A(payload, "Hash") != A(other, "Hash") ||
                    A(payload, "Packaging") != A(other, "Packaging") || A(payload, "FileSize") != A(other, "FileSize") ||
                    A(payload, "FileSize") != A(m, "Size") || A(other, "FileSize") != A(u, "Size")) return null;
                if (m.Name == Ns + "ExePackage")
                {
                    if (!CompileStep(m, u, payload, other) || !compile.Add(A(m, "InstallArguments"))) return null;
                    continue;
                }

                var code = Code(m, "ProductCode");
                var provides = One(m, "Provides");
                // A separately serviced, permanent launcher may lag the bundle.
                var partVersion = A(m, "Version");
                if (partVersion != raw && (id != "launcher_AllUsers" ||
                    !partVersion.StartsWith(line + ".", StringComparison.Ordinal) ||
                    SoftwareVersionEvidence.Compare(partVersion, raw) != SoftwareVersionRelation.Less)) return null;
                if (!codes.Add(code) || Code(u, "ProductCode") != code || Code(provides, "Key") != code ||
                    A(provides, "Version") != partVersion || A(u, "Version") != partVersion ||
                    A(m, "Vital") != "yes" || A(m, "Language") != A(u, "Language") ||
                    m.Elements().Concat(u.Elements()).Any(x => x.Name.LocalName is not
                        ("MsiFeature" or "MsiProperty" or "Provides" or "RelatedPackage" or "PayloadRef"))) return null;
                var rules = m.Elements(Ns + "RelatedPackage").Where(e => A(e, "OnlyDetect") == "no").ToArray();
                var rule = rules.Single(e => A(e, "MinVersion") != partVersion && (string?)e.Attribute("MaxVersion") == partVersion);
                var upgrade = Code(rule, "Id");
                if (A(rule, "MinInclusive") != "yes" || A(rule, "MaxInclusive") != "no" || upgrade == family) return null;
                if (id == "launcher_AllUsers")
                {
                    if (condition != "(InstallAllUsers or InstallLauncherAllUsers) and Include_launcher and not DetectedLauncher" ||
                        A(m, "Permanent") != "yes" || A(u, "Permanent") != "yes" || launcher != null) return null;
                    launcher = upgrade;
                    excluded.AddRange(rules.Where(x => x != rule).Select(x => Code(x, "Id")));
                    absent.Add(code);
                    continue;
                }
                if (A(m, "Permanent") != "no" || A(u, "Permanent") != "no" ||
                    !Properties(m, true) || !Properties(u, false) || rules.Length != 2 ||
                    !rules.Any(x => Code(x, "Id") == family && A(x, "MinVersion") == raw && A(x, "MaxVersion") == raw) ||
                    A(rule, "MinVersion") != line + ".0.0") return null;
                var key = id.Split("_AllUsers")[0];
                if (!Regex.IsMatch(key, @"\A[a-z][a-z0-9]{0,31}\z")) return null;
                var flag = key switch
                {
                    "core" => "(Include_core or Include_exe or Include_launcher or Include_pip)",
                    "exe" => "(Include_exe or Include_launcher or Include_pip)",
                    "path" => "PrependPath",
                    "ucrt" => "not CRTInstalled and (Include_core or Include_exe or Include_pip)",
                    _ => "Include_" + key
                };
                var extra = id[(key.Length + "_AllUsers".Length)..] switch
                {
                    "" => "", "_pdb" => " and Include_symbols", "_d" => " and Include_debug",
                    _ => throw new InvalidDataException()
                };
                if (condition != $"InstallAllUsers and {flag}{extra} and not LauncherOnly") return null;
                if (key == "ucrt" || extra.Length > 0) { absent.Add(code); excluded.Add(upgrade); continue; }
                if (!Embedded(payload) || !Embedded(other) || key != "path" && vars["Include_" + key] != "1") return null;
                if (key != "core") features.Add(key);
                if (key == "doc") features.Add("doc_shortcut");
                parts.Add(new(code, upgrade, A(provides, "DisplayName"), A(m, "Language")));
            }
            // An embedded py.exe with an explicit major.minor resolves this
            // particular registry contract. A different key cannot prove it.
            if (compile.Count != 0 && location != $@"Software\Python\PythonCore\{line}\InstallPath") return null;
            if (used.Count != packages.Count || launcher is null || compile.Count is not (0 or 3) ||
                !features.IsSupersetOf(["exe", "lib", "path"]) || parts.Select(x => x.Family).Distinct().Count() != parts.Count ||
                !packages.ContainsKey("core_AllUsers")) return null;
            return new(product, family, A(reg, "ProviderKey"), recipe.MappingDisplayName, publisher, raw, exe, path,
                feature, location, string.Join('|', features), parts.ToArray(), absent.ToArray(),
                LayoutHash(xml, version), launcher, raw, signer, excluded.ToArray());
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or
            KeyNotFoundException or CryptographicException) { return null; }
    }

    private static bool Embedded(XElement payload) => A(payload, "Packaging") == "embedded" &&
        A(payload, "Container") == "WixAttachedContainer" && payload.Attribute("DownloadUrl") is null;

    private static bool Properties(XElement package, bool machine)
    {
        var properties = package.Elements(Ns + "MsiProperty").ToDictionary(e => A(e, "Id"), e => A(e, "Value"));
        return properties.Count == (machine ? 5 : 4) - (A(package, "Id").StartsWith("ucrt_", StringComparison.Ordinal) ? 1 : 0) &&
            (!machine || properties["ALLUSERS"] == "1") && properties["ARPSYSTEMCOMPONENT"] == "1" &&
            properties["MSIFASTINSTALL"] == "7" && properties["TARGETDIR"] == "[TargetDir]" &&
            (A(package, "Id").StartsWith("ucrt_", StringComparison.Ordinal) || properties["OPTIONALFEATURESREGISTRYKEY"] == "[OptionalFeaturesRegistryKey]");
    }

    // Accept only the embedded, version-qualified standard library compilation
    // passes. No shell, external payloads, unqualified launch or custom scripts.
    private static bool CompileStep(XElement m, XElement u, XElement payload, XElement other)
    {
        const string suffix = """-E -s -Wi "[TargetDir]\Lib\compileall.py" -f -x "bad_coding|badsyntax|site-packages|py2_|lib2to3\\tests|venv\\scripts" "[TargetDir]\Lib""" + "\"";
        var args = A(m, "InstallArguments");
        return Embedded(payload) && Embedded(other) && A(payload, "FilePath") == "py.exe" &&
            A(m, "InstallCondition") == "InstallAllUsers and CompileAll and not LauncherOnly" &&
            new[] { "", "-O ", "-OO " }.Any(flag => args == "-[WinVer] " + flag + suffix) &&
            new[] { m, u }.All(x => A(x, "Permanent") == "yes" && A(x, "Vital") == "no" &&
                A(x, "InstallArguments") == args && A(x, "RepairArguments") == args &&
                A(x, "DetectCondition") == "" && A(x, "UninstallArguments") == "" &&
                x.Elements().Count() == 1 && x.Attribute("Protocol") is null);
    }

    private static string LayoutHash(XElement xml, string version)
    {
        // Compare structure including all install conditions, commands, names,
        // paths and feature switches. Release-specific fields are checked above
        // or authenticated in their own right by WinGet SHA-256 + Authenticode.
        var copy = new XElement(xml);
        // Keep the original parent version until each child range has been checked.
        foreach (var e in copy.Descendants().Reverse())
        foreach (var attr in e.Attributes())
        {
            var key = attr.Name.LocalName;
            attr.Value = (e.Name.LocalName, key) switch
            {
                ("Payload" or "Container", "Hash" or "FileSize") or
                ("ExePackage" or "MsiPackage", "Size" or "InstallSize" or "CacheId") or
                ("MsiPackage", "ProductCode") or ("Provides", "Key") or ("Registration", "Id") => "*",
                ("Registration" or "MsiPackage" or "Provides", "Version") or ("Arp", "DisplayVersion") => "#",
                ("RelatedPackage", "MinVersion" or "MaxVersion") when attr.Value == (string?)e.Parent?.Attribute("Version") => "#",
                ("Payload", "DownloadUrl") or ("Log", "Prefix") or ("Arp" or "Provides", "DisplayName")
                    or ("Container", "FilePath") or ("Registration", "ExecutableName") => attr.Value.Replace(version, "#"),
                _ => attr.Value
            };
        }
        return WinGetScopeGuard.Digest(copy.ToString(SaveOptions.DisableFormatting));
    }
}
