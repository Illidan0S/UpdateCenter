using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetCopySelectionTests
{
    internal static async Task RunAsync()
    {
        const string block = """
            (1/2) Editor [Vendor.Editor]
            Versione: 1.0
            Identificatore locale: ARP\User\X64\Editor
            Categoria programma di installazione: exe
            Ambito installazione: User
            Architettura installata: X64
            Origine: winget
            Aggiornamenti disponibili:
              winget [2.0]
            (2/2) Editor [Vendor.Editor]
            Version: 1.2
            Local Identifier: ARP\Machine\X64\Editor
            Installer Category: exe
            Installed Scope: Machine
            Installed Architecture: X64
            Origin Source: winget
            Available Upgrades:
              winget [2.0]
            """;
        var copies = WinGetScopeGuard.ParseCopyDetails(block, "Vendor.Editor");
        Check(copies.Count == 2 && copies.All(x => x.Identity.Name == "Editor") &&
            copies[0].Identity.Scope == "user" && copies[1].Identity.Scope == "machine",
            "Italian and English numbered identities must retain both copies.");
        Check(WinGetScopeGuard.ParseCopyDetails(block.Replace("(2/2)", "(1/2)"), "Vendor.Editor").Count == 0,
            "A missing or repeated numbered member must invalidate the inventory.");
        Check(WinGetScopeGuard.ParseCopyDetails(block.Replace("Origin Source: winget", "Origin Source: other"), "Vendor.Editor").Count == 0,
            "A copy from an unexpected source cannot complete the inventory.");
        await DispatchAndVerifyAsync();
    }

    private static async Task DispatchAndVerifyAsync()
    {
        const string id = "Vendor.Editor";
        const string user = @"ARP\User\X64\Editor.User";
        const string machine = @"ARP\Machine\X64\Editor.Machine";
        var sid = "S-1-5-21-1000";
        var userVersion = "1.0";
        var machineVersion = "1.2";
        var sameScope = false;
        var localProbe = false;
        var sameProductMsi = false;
        const string product = "{11111111-1111-1111-1111-111111111111}";
        const string siblingProduct = "{22222222-2222-2222-2222-222222222222}";
        const string oldPackage = "{33333333-3333-3333-3333-333333333333}";
        const string newPackage = "{44444444-4444-4444-4444-444444444444}";
        var payloadProduct = product;
        var payloadSafe = true;
        var upgrades = new List<IReadOnlyList<string>>();
        const string manifest = """
            PackageIdentifier: Vendor.Editor
            PackageVersion: 2.0
            InstallerType: exe
            UpgradeBehavior: install
            Installers:
            - Architecture: x64
              Scope: user
              InstallerUrl: https://example.test/user.exe
              InstallerSha256: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
              ProductCode: Editor.User
            - Architecture: x64
              Scope: machine
              InstallerUrl: https://example.test/machine.exe
              InstallerSha256: BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB
              ProductCode: Editor.Machine
            """;
        string Manifest(string version)
        {
            var text = manifest.Replace("PackageVersion: 2.0", "PackageVersion: " + version);
            return sameProductMsi ? text.Replace("InstallerType: exe", "InstallerType: msi")
                .Replace("ProductCode: Editor.Machine", "ProductCode: '" + product + "'") : text;
        }
        string Key(bool first) => sameProductMsi ? @"ARP\Machine\X64\" + (first ? product : siblingProduct) :
            !first ? machine : sameScope ? @"ARP\Machine\X64\Editor.User" : user;
        string Details(bool first, string prefix)
        {
            var scope = first && !sameScope ? "User" : "Machine";
            var version = first ? userVersion : machineVersion;
            var target = first ? "2.0" : "3.0";
            return $"{prefix}Editor [{id}]\nVersion: {version}\nLocal Identifier: {Key(first)}\nInstaller Category: {(sameProductMsi ? "msi" : "exe")}\n" +
                $"Installed Scope: {scope}\nInstalled Architecture: x64\nSource: winget\nAvailable Upgrades:\n  winget [{target}]\n";
        }
        string Table() => $"{"Name",-16}{"Id",-24}{"Version",-13}{"Available",-13}Source\n" + new string('-', 74) +
            $"\n{"Editor",-16}{id,-24}{userVersion,-13}{"2.0",-13}winget\n{"Editor",-16}{id,-24}{machineVersion,-13}{"3.0",-13}winget\n";
        WinGetCommand command = (args, _, _) =>
        {
            var a = args.ToList();
            string Value(string name) => a[a.IndexOf(name) + 1];
            if (args[0] == "upgrade") { upgrades.Add(args.ToArray()); return Task.FromResult(new ProcessResult(0, "", "")); }
            string response;
            if (args[0] == "--version") response = WinGetScopeGuard.ReviewedClient130310;
            else if (args[0] == "show") response = $"Found Editor [{id}]\nVersion: {Value("--version")}\nInstaller:\n" +
                "  Installer Type: msi\n  Installer Url: https://example.test/machine.exe\n  Installer SHA256: " + new string('B', 64);
            else if (!a.Contains("--details")) response = Table();
            else if (!a.Contains("--scope")) response = Details(true, "(1/2) ") + Details(false, "(2/2) ");
            else if (Value("--id").StartsWith(@"ARP\"))
            {
                localProbe = true;
                response = Details(Value("--id") == Key(true), "");
            }
            else response = Details(Value("--scope") == "user", "");
            return Task.FromResult(new ProcessResult(0, response, ""));
        };
        var guard = new WinGetScopeGuard(command, (_, version, _) => Task.FromResult<string?>(Manifest(version)),
            () => sid, (_, _) => "ambiguous", "x64", isAdministrator: () => false,
            readDisplayVersion: key => key == Key(true) ? userVersion : machineVersion,
            readCopyEvidence: key =>
            {
                var v = key == Key(true) ? userVersion : machineVersion;
                return new(v, MsiRegistration: sameProductMsi ?
                    new(key == Key(true) ? product : siblingProduct, 4, "", v, "1033", oldPackage, "x64") : null);
            }, registrationExists: _ => true, readMsiPackage: (_, _, _) => Task.FromResult<MsiPackageFacts?>(new(
                payloadProduct, newPackage, "{55555555-5555-5555-5555-555555555555}", "2.0", "1033", "x64", "1", "", [], payloadSafe)));
        var item = new UpdateItem { Id = id, Kind = UpdateKind.Software, Name = "Editor", Source = "winget",
            InstalledVersion = userVersion, AvailableVersion = "2.0", WinGetClientVersion = WinGetScopeGuard.ReviewedClient130310 };
        var rows = WinGetService.ParsePackageRows(Table());
        var choices = await guard.DescribeCopiesAsync(item, manifest, rows, default);
        Check(choices.Count == 2 && choices.All(c => c.Eligible) && choices[1].AvailableVersion == "3.0",
            "Both separate targets should be selectable: " + string.Join(", ", choices.Select(x => x.BlockReason)));
        var prepared = await guard.ResolveSelectedCopyAsync(item, user, manifest, null, default);
        Check(prepared?.WinGetBinding?.CopySelection is { CopyCount: 2 }, "The choice must bind all siblings.");
        prepared!.SelectedCopy = choices[0];
        var plan = ElevatedUpdateRunner.ToPlanItem(prepared);
        Check(await guard.ValidateAsync(plan) is null, "A selected copy should pass preflight.");
        Check(WinGetService.Upgrade(plan, true, command, guard).Success && upgrades.Count == 1 &&
            upgrades[0].Contains("user") && upgrades[0].Contains(id), "Only the chosen user copy can be dispatched.");
        machineVersion = "1.3";
        Check(WinGetService.Upgrade(plan, true, command, guard).PreflightRejected && upgrades.Count == 1,
            "A changed sibling must prevent every additional installer dispatch.");
        userVersion = "2.0";
        Check(!(await guard.VerifyAsync(plan)).Verified, "A changed sibling must prevent positive verification.");
        machineVersion = "1.2";
        Check((await guard.VerifyAsync(plan)).Verified, "The chosen target and unchanged siblings should verify.");
        plan.WinGetBinding = null;
        Check(WinGetService.Upgrade(plan, true, command, guard).PreflightRejected && upgrades.Count == 1,
            "Removing the binding must not downgrade to an unbound upgrade.");
        sameScope = true;
        userVersion = "1.0";
        var ambiguous = await guard.DescribeCopiesAsync(item, manifest, rows, default);
        Check(localProbe && ambiguous.Count == 2 && ambiguous.All(x => !x.Eligible) && upgrades.Count == 1,
            "A unique ARP selector must not authorize an EXE to update a same-scope sibling.");
        sameProductMsi = true;
        var selectedMsi = await guard.ResolveSelectedCopyAsync(item, Key(true), Manifest("2.0"), rows, default);
        Check(selectedMsi?.WinGetBinding?.CopySelection is { UseLocalId: true, TargetMsiPackageCode: newPackage },
            "A recipe verified inside the actual MSI should select its exact same-scope registration.");
        var msiPlan = ElevatedUpdateRunner.ToPlanItem(selectedMsi!);
        Check(WinGetService.Upgrade(msiPlan, false, command, guard).Success && upgrades.Count == 2 &&
            upgrades[1].Contains(Key(true)) && !upgrades[1].Contains(Key(false)) && upgrades[1].Contains("--silent"),
            "The MSI command must dispatch only the exact chosen ARP registration with fixed installer options.");
        payloadProduct = siblingProduct;
        Check(WinGetService.Upgrade(msiPlan, true, command, guard).PreflightRejected && upgrades.Count == 2,
            "A catalog claim cannot substitute for the ProductCode read from the MSI.");
        payloadProduct = product;
        payloadSafe = false;
        Check(WinGetService.Upgrade(msiPlan, true, command, guard).PreflightRejected && upgrades.Count == 2,
            "Unproven MSI maintenance or removal behavior must never dispatch.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
