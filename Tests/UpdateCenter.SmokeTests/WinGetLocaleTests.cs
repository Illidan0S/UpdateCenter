using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetLocaleTests
{
    internal static async Task RunAsync()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Expected isolated test data.");
        Evidence();
        var f = new Fixture();
        var raw = f.Manifest;
        var merged = WinGetMergedManifest.ForInspection(raw + "ManifestType: merged\nManifestVersion: 1.10.0\nPackageLocale: it-IT\n",
            "RARLab.WinRAR", "7.30.0");
        Require(merged is not null && WinGetInstallerMetadata.Parse(merged)?.Installers is
            [{ InstallerLocale: "en" }, { InstallerLocale: "de" }], "Native manifest lost installer locales.");
        f.Manifest = merged!;
        var blocked = await f.Scan();
        Require(!blocked.CanInstall && !blocked.IsSelected && f.Incompatible == 1 &&
            blocked.ResultDetails.Contains("it-IT", StringComparison.OrdinalIgnoreCase),
            $"A localized-only update was not correctly excluded. CanInstall={blocked.CanInstall}, reason={blocked.ResultDetails}");
        // Languages published for the x64 7.30.0 offer. A single unrecognized tag
        // in a mixed catalog must not inadvertently make this regression invisible.
        const string languages = "en az-Latn ca zh-Hans zh-Hant da eu gl de el hu id ja ko mn-MN pt-PT pt-BR ru sk sl es es-MX sv th tr uk uz-Latn vi";
        f.Manifest = raw[..raw.IndexOf("- Architecture:", StringComparison.Ordinal)] +
            string.Concat(languages.Split(' ').Select(tag => $"- InstallerLocale: {tag}\n  Architecture: x64\n" +
                $"  InstallerUrl: https://example.invalid/{tag}.exe\n  InstallerSha256: {new string('A', 64)}\n"));
        Require(!(await f.Scan()).CanInstall, "Italian was incorrectly accepted against the full published locale list.");
        foreach (var (installed, offered) in new[] { ("zh-Hans", "zh-Hant"), ("sr-Latn", "sr-Cyrl"),
            ("zh-CN", "zh-Hant"), ("zh-TW", "zh-Hans") })
        {
            f.Locale = installed;
            f.Manifest = raw.Replace("InstallerLocale: de", "InstallerLocale: " + offered);
            Require(!(await f.Scan()).CanInstall, $"Incompatible script {offered} accepted for {installed}.");
        }
        f.Locale = "zh-TW";
        f.Manifest = raw.Replace("InstallerLocale: de", "InstallerLocale: zh-Hant");
        Require((await f.Scan()).CanInstall, "Traditional Chinese was not matched to the same script.");
        f.Manifest = merged!;
        f.Locale = "de-DE";
        var allowed = await f.Scan();
        Require(allowed.CanInstall && allowed.WinGetBinding is not null, "A matching language was rejected. " + allowed.ResultDetails);
        var plan = ElevatedUpdateRunner.ToPlanItem(allowed);
        string[]? dispatched = null;
        WinGetCommand fake = (args, _, _) =>
        {
            dispatched = args.ToArray();
            return Task.FromResult(new ProcessResult(0, "", ""));
        };
        var accepted = WinGetService.Upgrade(plan, true, fake, f.Guard());
        Require(accepted.Success && dispatched is not null && dispatched.Contains("--exact") &&
            dispatched.Contains("7.30.0") && !dispatched.Contains("--locale") && !dispatched.Contains("--force"),
            "The authorized language must still use WinGet's normal exact upgrade.");
        f.Locale = "it-IT";
        dispatched = null;
        Require(WinGetService.Upgrade(plan, true, fake, f.Guard()).PreflightRejected && dispatched is null,
            "An incompatible language reached the upgrade command.");
        var rejected = await f.Guard().ValidateAsync(plan);
        Require(rejected is not null && rejected.StandardError.Contains("it-IT"), "Locale drift bypassed preflight.");
        f.Manifest = raw.Replace("InstallerLocale: de", "InstallerLocale: it");
        Require((await f.Scan()).CanInstall, "A republished compatible manifest remained suppressed.");
        f.Manifest = raw.Replace("InstallerLocale: de", "InstallerLocale: it-IT\n  Scope: user");
        Require(!(await f.Scan()).CanInstall, "A different scope's locale authorized this copy.");
        f.Manifest = raw.Replace("x64\n  InstallerLocale: de", "x86\n  InstallerLocale: it");
        Require(!(await f.Scan()).CanInstall, "A different architecture's locale authorized this copy.");
        f.OmitArchitecture = true;
        var historical = f.Manifest.Replace("7.30.0", "7.23.0");
        var alternative = await f.Scan();
        f.Locale = "en-US";
        Require(await f.Guard().PrepareAlternativeAsync(alternative, f.Manifest, default, historical) is { IsAlternative: true },
            "A language-compatible exact alternative was lost.");
        f.Locale = "it-IT";
        Require(await f.Guard().PrepareAlternativeAsync(alternative, f.Manifest, default, historical) is null,
            "An x86 locale authorized an alternative after recovery of the installed x64 architecture.");
        f.OmitArchitecture = false;
        f.Manifest = raw.Replace("InstallerLocale: en\n", "");
        Require((await f.Scan()).CanInstall, "A language-neutral candidate was incorrectly excluded.");
        f.Manifest = raw.Replace("InstallerLocale: de", "InstallerLocale: not_a_tag");
        Require((await f.Scan()).CanInstall, "An invalid language tag was treated as positive evidence.");
        f.Manifest = raw;
        f.Locale = null;
        Require((await f.Scan()).CanInstall, "No evidence was replaced by the OS or UI language.");
        f.Locale = "en-GB";
        Require((await f.Scan()).CanInstall, "A compatible regional language was wrongly blocked.");

        var initial = LocalizationService.CurrentLanguage;
        try
        {
            LocalizationService.Initialize("en");
            var editor = new Fixture("Vendor.Editor", "Editor", "Editor");
            var english = await editor.Scan();
            Require(!english.CanInstall && english.ResultDetails.Contains("language") && english.ResultDetails.Contains("it-IT"),
                "Locale rejection must be localized and package independent.");
            editor.Manifest = editor.Manifest.Replace("ProductCode: Editor", "ProductCode: Other");
            editor.Locale = null;
            var unbound = await editor.Scan();
            Require(unbound.CanInstall && unbound.WinGetBinding is null, "Expected ordinary unbound test fixture.");
            editor.Locale = "it-IT";
            var validation = await editor.Guard().ValidateAsync(ElevatedUpdateRunner.ToPlanItem(unbound));
            Require(validation?.StandardError.Contains("it-IT") == true, "Unbound dispatch missed a locale mismatch.");
        }
        finally { LocalizationService.Initialize(initial); }
        Console.WriteLine("PASS WinGet locale evidence, projection, eligibility and preflight.");
    }

    private static void Evidence()
    {
        const string directory = @"C:\Program Files\WinRAR";
        const string exe = directory + @"\WinRAR.exe";
        const string name = "WinRAR 7.23 (64-bit)";
        Require(WinGetInstalledLocale.FromLanguageId(0) is null && WinGetInstalledLocale.FromLanguageId("0") is null &&
            WinGetInstalledLocale.FromLanguageId(0x400) is null && WinGetInstalledLocale.FromLanguageId(1040) == "it-IT" &&
            WinGetInstalledLocale.FromLanguageId("1033") == "en-US", "Invalid ARP language handling.");
        foreach (var icon in new[] { exe, $"\"{exe}\",0", exe + ",-1", null })
            Require(WinGetInstalledLocale.ProductPath(name, directory + "\\", icon) == exe, "Lost the registered executable.");
        foreach (var icon in new[] { @"\\server\share\WinRAR.exe", @"D:\Other\WinRAR.exe", directory + @"\..\WinRAR.exe",
            directory + @"\other.exe", exe + " --arg", exe + ":data.exe" })
            Require(WinGetInstalledLocale.ProductPath(name, directory, icon) is null, "Accepted an unrelated icon or unsafe path.");
        Require(WinGetInstalledLocale.ProductPath(name, @"\\server\share", @"\\server\share\WinRAR.exe") is null,
            "A network location was treated as a local product.");
        Require(WinGetInstalledLocale.MatchesProduct(exe, "7.23", "WinRAR.exe", "WinRAR", "7.23.0") &&
            !WinGetInstalledLocale.MatchesProduct(exe, "7.23", "uninstall.exe", "WinRAR", "7.23.0") &&
            !WinGetInstalledLocale.MatchesProduct(exe, "7.23", "WinRAR.exe", "Other", "7.23.0") &&
            !WinGetInstalledLocale.MatchesProduct(exe, "7.23", "WinRAR.exe", "WinRAR", "7.30.0"),
            "Unrelated or stale PE evidence was trusted.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(string id = "RARLab.WinRAR", string name = "WinRAR 7.23 (64-bit)", string product = "WinRAR archiver")
    {
        internal string? Locale = "it-IT";
        internal int Incompatible;
        internal bool OmitArchitecture;
        private readonly string Local = @"ARP\Machine\X64\" + product;
        private const string Version = "7.23.0";
        private const string Target = "7.30.0";
        internal string Manifest = $"PackageIdentifier: {id}\nPackageVersion: {Target}\nScope: machine\n" +
            $"InstallerType: exe\nUpgradeBehavior: install\nProductCode: {product}\nInstallerLocale: en\nInstallers:\n" +
            "- Architecture: x64\n  InstallerUrl: https://example.invalid/en.exe\n  InstallerSha256: " + new string('A', 64) + "\n" +
            "- Architecture: x64\n  InstallerLocale: de\n  InstallerUrl: https://example.invalid/de.exe\n  InstallerSha256: " + new string('B', 64) + "\n";

        internal WinGetScopeGuard Guard() => new(Execute, (_, _, _) => Task.FromResult<string?>(Manifest),
                () => "S-1-5-21-1000", (_, _) => "machine", "x64", isAdministrator: () => false,
                readDisplayVersion: _ => Version, readCopyEvidence: _ => new(Version), readCopyArchitecture: (_, _, _) => "x64",
                readInstalledLocale: identity => identity.LocalId == Local ? Locale : throw new InvalidOperationException("Wrong ARP key."));

        internal async Task<UpdateItem> Scan()
        {
            var item = new UpdateItem { Id = id, Name = name, Source = "winget", Kind = UpdateKind.Software,
                InstalledVersion = Version, AvailableVersion = Target, WinGetClientVersion = WinGetScopeGuard.ReviewedClient };
            var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                WinGetManifestSafetyService.ParseUpgradeSafety(Manifest, "x64"), 0,
                WinGetManifestSafetyService.ParseInstallerScope(Manifest), Manifest)),
                _ => Guard(), (_, _) => "machine", "x64", () => false);
            await safety.ApplyAsync([item], default, Execute, incompatibleTarget: _ => Incompatible++);
            return item;
        }

        private Task<ProcessResult> Execute(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            string output;
            if (args is ["--version"]) output = WinGetScopeGuard.ReviewedClient;
            else if (args[0] == "list" && args.Contains("--details"))
                output = $"{name} [{id}]\nVersion: {Version}\nLocal Identifier: {Local}\nInstalled Scope: machine\n" +
                    (OmitArchitecture ? "" : "Installed Architecture: x64\n") + "Installer Type: exe\n";
            else if (args[0] == "show" && args.Contains("--version"))
                output = $"Found {name} [{id}]\nVersion: {Target}\nInstaller:\n  Installer Type: exe\n" +
                    "  Installer Url: https://example.invalid/en.exe\n  Installer SHA256: " + new string('A', 64) + "\n";
            else throw new InvalidOperationException("Unexpected fixture call: " + string.Join(' ', args));
            return Task.FromResult(new ProcessResult(0, output, ""));
        }
    }
}
