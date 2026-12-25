using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class AlternativeVersionTests
{
    internal static async Task RunAsync()
    {
        CheckVersions("2.0.9", "2.0.24-next", ["2.0.24-next", "2.0.23-next", "2.0.18", "2.0.17", "2.0.9", "1.9"], ["2.0.18", "2.0.17"]);
        CheckVersions("3.7.8", "4.0.2", ["4.0.2", "4.0.1", "3.7.9", "3.7.8"], ["4.0.1", "3.7.9"]);
        CheckVersions("1.0", "2.0", ["3.0", "2.0", "1.9", "1.9", "1.0.0", "0.9"], ["1.9"]);
        CheckVersions("1.0", "2.0", ["1.9", "1.8"], []);
        CheckVersions("unavailable", "2.0", ["2.0", "1.9"], []);
        CheckVersions("1.0", "2.0", ["2.0", "1.3", "1.20", "1.12"], ["1.20", "1.12", "1.3"]);
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Expected isolated test data.");
        var dsh = new ScanFixture("AnywhereLabs.DSHDesktop", "DSH Desktop", "2.0.9", "2.0.24-next", "2.0.18", "user", "nullsoft");
        var audacity = new ScanFixture("Audacity.Audacity", "Audacity", "3.7.8", "4.0.2.263060742", "3.7.9", "machine", "inno");
        JsonStorage.WriteAtomic(AppPaths.WinGetApplicabilityFile, new[] { new WinGetApplicabilitySuppression
        {
            PackageId = audacity.Id, InstalledVersion = audacity.Installed, AvailableVersion = audacity.Latest,
            RecordedUtc = DateTime.UtcNow
        } });
        foreach (var fixture in new[] { dsh, audacity })
        {
            var row = await fixture.Scan();
            Require(row.CanInstall && row.AvailableVersion == fixture.Stable && row.WinGetBinding is { IsAlternative: true },
                $"Fallback failed for {fixture.Id}: {row.ResultDetails}");
            var plan = ElevatedUpdateRunner.ToPlanItem(row);
            Require(!HeadlessScanService.Map(row).CanInstall, "LAN plan discarded the local alternative proof.");
            Require(await fixture.Guard().ValidateAsync(plan) is null, "Alternative failed the exact plan preflight.");
            Require(fixture.VersionLists == 1 && row.ResultDetails.Contains(fixture.Latest), "Missing exclusion reason or repeated version lookup.");
            string[]? launched = null;
            var dispatch = WinGetService.Upgrade(plan, true, (args, _, _) =>
            {
                launched = args.ToArray();
                return Task.FromResult(new ProcessResult(0, "fixture", ""));
            }, fixture.Guard());
            Require(dispatch.Success && launched is not null && launched[0] == "upgrade" && launched.Contains("--exact") &&
                launched.Contains("--version") && launched[Array.IndexOf(launched, "--version") + 1] == fixture.Stable &&
                !launched.Contains("--force"), "Upgrade lost the approved exact target.");
            if (fixture == dsh)
            {
                Require(row.WinGetBinding!.UseNullsoftScopeSwitch && launched is not null && launched.Contains("--override") &&
                    launched[Array.IndexOf(launched, "--override") + 1] == "/S /currentuser",
                    "A shared NSIS binary was not explicitly constrained to the installed user's copy.");
                string[]? normal = null;
                var result = WinGetService.Upgrade(plan, false, (args, _, _) =>
                {
                    normal = args.ToArray();
                    return Task.FromResult(new ProcessResult(0, "fixture", ""));
                }, fixture.Guard());
                Require(result.Success && normal is not null && normal[Array.IndexOf(normal, "--override") + 1] == "/currentuser",
                    "Non-silent mode changed the installer experience or scope.");
                dsh.UnexpectedSwitch = true;
                Require(await fixture.Guard().ValidateAsync(plan) is not null && !(await dsh.Scan()).CanInstall,
                    "An additional upgrade switch was discarded during recipe selection.");
                dsh.UnexpectedSwitch = false;
                dsh.PreviewName = true;
                Require(!(await dsh.Scan()).CanInstall, "A numeric preview reused a stable registration.");
                dsh.PreviewName = false;
            }
            fixture.PinsAllow = false;
            var finalGate = await WinGetService.ExecutePinnedAsync(plan, launched!, default,
                TimeSpan.FromSeconds(1), fixture.Read);
            Require(finalGate.PreflightRejected, "A changed pin survived the final dispatch gate.");
            fixture.PinsAllow = true;
            fixture.CatalogMatches = false;
            Require(await fixture.Guard().ValidateAsync(plan) is not null, "A changed catalog hash survived preflight.");
            var blocked = await fixture.Scan();
            Require(!blocked.CanInstall && blocked.AvailableVersion == fixture.Latest && blocked.ResultDetails.Length > 0,
                "Unproven alternative changed the original blocked target.");
        }
        dsh.CatalogMatches = true;
        dsh.OfferCompatible = true;
        var latest = await dsh.Scan();
        Require(latest.CanInstall && latest.AvailableVersion == dsh.Stable && latest.WinGetBinding is { IsAlternative: false } &&
            dsh.VersionLists == 0 && dsh.PinReads == 0, "A compatible latest offer must keep its existing route.");
        dsh.OfferCompatible = false;
        dsh.Duplicate = true;
        var copies = await dsh.Scan();
        Require(!copies.CanInstall && copies.HasCopyChoices && dsh.VersionLists == 0, "Fallback selected a different installation.");
        Console.WriteLine("Alternative catalog order, DSH Stable, historical Audacity exclusion, catalog drift, latest route and duplicate copy checks passed.");
    }

    private static void CheckVersions(string installed, string offered, string[] catalog, string[] expected)
    {
        var output = "Found Fixture [Fixture.App]\nVersion\n-------\n" + string.Join('\n', catalog);
        var versions = WinGetService.AlternativeVersions(output, "Fixture.App", installed, offered);
        if (!versions.SequenceEqual(expected)) throw new InvalidOperationException("Unexpected compatible version order: " + string.Join(", ", versions));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal sealed class ScanFixture(string id, string name, string installed, string latest, string stable, string scope, string type)
    {
        internal string Id => id;
        internal string Installed => installed;
        internal string Latest => latest;
        internal string Stable => stable;
        internal bool CatalogMatches = true, PinsAllow = true, OfferCompatible, Duplicate, UnexpectedSwitch, PreviewName;
        internal int VersionLists, PinReads;
        private string Key => type == "inno" ? "Audacity_is1" : "DSHDesktop";
        private string Local => $@"ARP\{(scope == "user" ? "User" : "Machine")}\X64\{Key}";
        internal string Sha = new('A', 64);
        internal bool SameProduct;
        internal System.Net.Http.HttpClient? ReleaseClient;
        internal Func<string, string> Url = version => $"https://example.invalid/{version}.exe";

        internal WinGetScopeGuard Guard() => new(Read, (_, version, _) => Task.FromResult<string?>(Manifest(version)),
            () => "S-1-5-21-1000", (_, _) => scope, "x64", isAdministrator: () => false,
            readDisplayVersion: _ => installed, readCopyEvidence: _ => new(installed));

        private string Manifest(string version)
        {
            var changed = !SameProduct && version == latest;
            var technology = changed && type == "inno" ? "wix" : type;
            string Recipe(string s) => $"- Architecture: x64\n  InstallerType: {technology}\n  Scope: {s}\n  ProductCode: {(changed ? "NewProduct" : Key)}\n" +
                $"  UpgradeBehavior: install\n  InstallerUrl: {Url(version)}\n  InstallerSha256: {Sha}\n" +
                (type == "nullsoft" ? $"  InstallerSwitches:\n    Custom: {(s == "user" ? "/currentuser" : "/allusers")}\n" : "") +
                (type == "nullsoft" && version == stable && UnexpectedSwitch ? "    Upgrade: /allusers\n" : "");
            return $"PackageIdentifier: {id}\nPackageVersion: {version}\nInstallers:\n" + Recipe(scope) +
                (type == "nullsoft" ? Recipe("machine") : "");
        }

        internal async Task<UpdateItem> Scan()
        {
            VersionLists = PinReads = 0;
            var safety = new WinGetManifestSafetyService((_, version, _) =>
            {
                var manifest = Manifest(version);
                return Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                    WinGetManifestSafetyService.ParseUpgradeSafety(manifest, "x64"), 0,
                    WinGetManifestSafetyService.ParseInstallerScope(manifest), manifest));
            }, _ => Guard(), (_, _) => scope, "x64", () => false, releaseClient: ReleaseClient);
            var items = await new WinGetService(Read, safety).ScanAsync(false, default);
            return items.Single();
        }

        internal Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            var offered = OfferCompatible ? stable : latest;
            string output;
            if (args is ["--version"]) output = WinGetScopeGuard.ReviewedClient;
            else if (args is ["pin", "list", "--disable-interactivity", "--nowarn"])
            {
                PinReads++;
                output = PinsAllow ? "There are no pins configured." : "Pin list unavailable";
            }
            else if (args[0] == "show" && args.Contains("--versions"))
            {
                VersionLists++;
                output = $"Found {name} [{id}]\nVersion\n--------\n{offered}\n{stable}\n{installed}\n";
            }
            else if (args[0] == "show" && args.Contains("--version"))
            {
                Require(args.Contains(id) && args.Contains("--exact") && args.Contains(stable) && args.Contains(scope) &&
                    args.Contains("x64") && args.Contains(type), "Catalog request lost the exact target recipe.");
                output = $"Found {name}{(PreviewName ? " Preview" : "")} [{id}]\nVersion: {stable}\nInstaller:\n  Installer Type: {type}\n" +
                    $"  Installer Url: {Url(stable)}\n  Installer SHA256: {(CatalogMatches ? Sha : new string('B', 64))}\n";
            }
            else if (args[0] == "list" && args.Contains("--details"))
                output = $"{name} [{id}]\nVersion: {installed}\nLocal Identifier: {Local}\nInstalled Scope: {scope}\n" +
                    "Installed Architecture: x64\nInstaller Type: exe\n";
            else if (args[0] is "list" or "upgrade" && !args.Contains("--version"))
            {
                string Row() => $"{name,-24}{id,-32}{installed,-14}{offered,-22}winget\n";
                output = $"{"Name",-24}{"Id",-32}{"Version",-14}{"Available",-22}Source\n" +
                    new string('-', 99) + "\n" + Row() + (Duplicate && args[0] == "list" ? Row() : "");
            }
            else throw new InvalidOperationException("Unexpected fixture call: " + string.Join(' ', args));
            return Task.FromResult(new ProcessResult(0, output, ""));
        }
    }
}
