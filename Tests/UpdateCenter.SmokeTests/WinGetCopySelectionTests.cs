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
        await CursorSelectionAsync("3.36.4",
            "https://downloads.cursor.com/production/5bc9968f8fd296fb222e9752a5194c9ae05aa76c/win32/x64/user-setup/CursorUserSetup-x64-3.36.4.exe",
            "358BFA0992D0E9E1A7AE93104BF9B71DB448EA0A2C4D0AACB4E47DFF4099745A");
        await CursorSelectionAsync("3.36.17",
            "https://downloads.cursor.com/production/5c09263f429eb7cf507fe340eafd085d06af34b3/win32/x64/user-setup/CursorUserSetup-x64-3.36.17.exe",
            "44FA4ACA191D75132460615DF81C6E34049F8F1D81B1E2B69718176FD5CBDE3B");
        await CursorSelectionAsync("3.36.19",
            "https://downloads.cursor.com/production/f95ea8356c851019b59cc1c68184dccdb45b10a9/win32/x64/user-setup/CursorUserSetup-x64-3.36.19.exe",
            "A9D30193EB430D3596629DBB3851DDAEA79F8450FFFE1096905BD901F080195F");
    }

    private static async Task CursorSelectionAsync(string target, string url, string hash)
    {
        const string id = "Anysphere.Cursor";
        const string local = @"ARP\User\X64\{DADADADA-ADAD-ADAD-ADAD-ADADADADADAD}}_is1";
        const string legacy = @"ARP\User\X64\62625861-8486-5be9-9e46-1da50df5f8ff";
        const string installed = "3.12.17";
        string Fixture(string version) => MachineInnoTests.Manifest(version == "3.36.4" ? id : id + "." + version);
        var manifest = Fixture(target);
        var other = target == "3.36.4" ? "3.36.17" : "3.36.4";
        var client = WinGetScopeGuard.ReviewedClient130310;
        var current = installed;
        var display = installed;
        var product = new WinGetCopyEvidence(installed, false, @"C:\Users\Tester\AppData\Local\Programs\cursor\Cursor.exe",
            "Cursor", "Anysphere", installed, new string('A', 64));
        var legacyHash = new string('B', 64);
        var catalogHash = hash;
        var currentManifest = manifest;
        var ambiguous = false;
        var changeLegacyAtRead = 0;
        var siblingOffer = target;
        var pins = "There are no pins configured.";
        var admin = false;
        var upgraded = new List<IReadOnlyList<string>>();
        string Details(bool first) => (first ? "Cursor (User)" : "Cursor 0.44.11") + $" [{id}]\n" +
            $"Version: {(first ? current : "0.44.11")}\nLocal Identifier: {(first ? local : legacy)}\n" +
            "Installer Category: exe\nInstalled Scope: User\nInstalled Architecture: X64\nOrigin Source: winget\n" +
            (first && current == target ? "" : $"Available Upgrades:\n  winget [{(first ? target : siblingOffer)}]\n");
        string Table() => $"{"Name",-20}{"Id",-24}{"Version",-13}{"Available",-13}Source\n" + new string('-', 78) +
            $"\n{"Cursor (User)",-20}{id,-24}{current,-13}{(current == target ? "" : target),-13}winget\n" +
            $"{"Cursor 0.44.11",-20}{id,-24}{"0.44.11",-13}{"",-13}winget\n";
        WinGetCommand command = (args, _, _) =>
        {
            string response;
            if (args[0] == "--version") response = client;
            else if (args[0] == "pin") response = pins;
            else if (args[0] == "show") response = $"Found Cursor [{id}]\nVersion: {target}\nInstaller:\n" +
                $"  Installer Type: inno\n  Installer Url: {url}\n  Installer SHA256: {catalogHash}";
            else if (args[0] == "upgrade") { upgraded.Add(args.ToArray()); response = ""; }
            else if (args[0] == "list" && !args.Contains("--details")) response = Table();
            else if (args.Contains(local) && !ambiguous && args.Contains("--exact") && args.Contains("user"))
            {
                if (changeLegacyAtRead > 0 && --changeLegacyAtRead == 0) legacyHash = new string('C', 64);
                response = Details(true);
            }
            else response = "(1/2) " + Details(true) + "(2/2) " + Details(false);
            return Task.FromResult(new ProcessResult(0, response, ""));
        };
        var guard = new WinGetScopeGuard(command, (_, _, _) => Task.FromResult<string?>(currentManifest),
            () => "S-1-5-21-1000", (_, _) => "ambiguous", "x64", isAdministrator: () => admin,
            readDisplayVersion: key => key == local ? display : "0.44.11", registrationExists: _ => true)
            { CursorProduct = () => product, CursorLegacyHash = () => legacyHash };
        var item = new UpdateItem { Id = id, Name = "Cursor (User)", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = installed, AvailableVersion = target, WinGetClientVersion = client, CanInstall = false };
        var choices = await guard.DescribeCopiesAsync(item, manifest, WinGetService.ParsePackageRows(Table()), default);
        Check(choices is [{ Eligible: true, LocalId: local }, { Eligible: false, LocalId: legacy }] && !item.CanInstall,
            "Only the active Cursor registration may be chosen explicitly. " + string.Join(", ", choices.Select(c => c.BlockReason)));
        var scanned = await ScanCopiesAsync(Table(), command, guard, _ => currentManifest);
        Check(scanned is { CanInstall: true, IsSelected: false, IsCopyAutoSelected: true, HasSharedExecutable: true,
                SelectedCopy.LocalId: local, WinGetBinding.LocalId: local } &&
            !scanned.NeedsCopyChoice && scanned.CopyChoices.Count == 2 && upgraded.Count == 0,
            "The complete local scan must resolve the unique active registration without an installer launch.");
        Check(!HeadlessScanService.Map(scanned, false).CanInstall &&
            !System.Text.Json.JsonSerializer.Serialize(scanned).Contains("IsCopyAutoSelected"),
            "The local convenience flag must neither authorize LAN installation nor enter the plan.");
        var autoPlan = ElevatedUpdateRunner.ToPlanItem(scanned);
        var autoArgs = WinGetService.BuildOperationArguments(autoPlan, true);
        Task<ProcessResult> DispatchAuto() => WinGetService.ExecutePinnedAsync(autoPlan, autoArgs, default,
            TimeSpan.FromSeconds(1), command, guard);
        Check(await guard.ValidateAsync(autoPlan, default, autoArgs) is null && (await DispatchAuto()).Success &&
            upgraded.Count == 1 && upgraded[0].Contains(local), "The unique reviewed target must pass both live checks.");
        upgraded.Clear();
        pins = $"{"Name",-12}{"Id",-24}{"Source",-12}Pin type\n" + new string('-', 60) +
            $"\n{"Cursor",-12}{id,-24}{"winget",-12}Blocking";
        Check(await guard.ValidateAsync(autoPlan, default, autoArgs) is not null && (await DispatchAuto()).PreflightRejected &&
            upgraded.Count == 0, "A new blocking pin must stop an automatic choice at preflight and dispatch.");
        pins = "There are no pins configured.";
        siblingOffer = other;
        Check(await guard.ValidateAsync(autoPlan, default, autoArgs) is not null && (await DispatchAuto()).PreflightRejected &&
            upgraded.Count == 0, "A changed sibling offer must invalidate automatic selection despite unchanged registrations.");
        siblingOffer = target;
        scanned.CanInstall = false;
        Check(!scanned.NeedsCopyChoice && !scanned.IsCopyAutoSelected,
            "A rejected target must not reopen an obsolete one-option selector.");
        Check(await ScanCopiesAsync(Table(), command, guard, _ => currentManifest, interactive: false) is
            { CanInstall: false, SelectedCopy: null }, "Non-interactive scans must keep the original local-only requirement.");
        foreach (var blocked in new[]
        {
            await ScanCopiesAsync(Table(), command, guard, _ => currentManifest, partial: true),
            await ScanCopiesAsync(Table(), command, guard, _ => currentManifest, source: false),
            await ScanCopiesAsync(Table(), command, guard, _ => currentManifest, pins: false)
        })
            Check(blocked is { CanInstall: false, IsSelected: false, NeedsCopyChoice: false, CanRecheckWinGet: true,
                IsCopyAutoSelected: false, WinGetBinding: null, SelectedCopy: null },
                "Incomplete scans, untrusted sources and unreadable pins must require a recheck, never an apparent single choice.");
        changeLegacyAtRead = 2;
        var stale = await ScanCopiesAsync(Table(), command, guard, _ => currentManifest);
        Check(changeLegacyAtRead == 0 && !stale.CanInstall && !stale.NeedsCopyChoice && stale.CanRecheckWinGet &&
            !stale.HasSharedExecutable && upgraded.Count == 0, "A changed sibling between the two observations must revoke the selection.");
        legacyHash = new string('B', 64);
        Task<UpdateItem?> Select(string? yaml = null) => guard.ResolveSelectedCopyAsync(item, local, yaml ?? manifest, null, default);
        Check(await guard.ResolveSelectedCopyAsync(item, legacy, manifest, null, default) is null &&
            await Select(Fixture(other)) is null &&
            await Select(manifest.Replace(target, "3.36.18")) is null &&
            await Select(manifest.Replace("!runcode", "!runcode\n  Upgrade: /DIR=other")) is null &&
            await Select(manifest.Replace(hash, new string('E', 64))) is null,
            "Neither the stale NSIS entry nor a changed installer may authorize this upgrade.");
        admin = true;
        Check(await Select() is null, "A user Cursor upgrade must not run from an elevated process.");
        admin = false;
        var prepared = await Select();
        Check(prepared is { IsSelected: false, WinGetBinding.CopySelection.UseLocalId: true },
            "The active copy needs explicit selection and a local identifier.");
        prepared!.SelectedCopy = choices[0];
        var plan = ElevatedUpdateRunner.ToPlanItem(prepared);
        plan.AvailableVersion = other;
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default),
            "Another reviewed target must not reuse the original consent.");
        plan.AvailableVersion = target;
        Check(await guard.SelectedDispatchStillCurrentAsync(plan, default) &&
            WinGetService.Upgrade(plan, false, command, guard).Success && upgraded.Count == 1 &&
            upgraded[0].Take(4).SequenceEqual(["upgrade", "--id", local, "--exact"]) && upgraded[0].Contains("--silent") &&
            !upgraded[0].Contains("--name") && !upgraded[0].Contains(legacy) && upgraded[0].Contains("user") &&
            upgraded[0].Contains("inno") && upgraded[0].Contains("x64"), "Dispatch must target only the approved user Inno copy.");
        legacyHash = new string('C', 64);
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default) &&
            WinGetService.Upgrade(plan, true, command, guard).PreflightRejected, "Changing the old uninstaller invalidates consent.");
        legacyHash = new string('B', 64);
        changeLegacyAtRead = 2;
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default) && changeLegacyAtRead == 0,
            "The sibling must still match after the last live read of the selected registration.");
        legacyHash = new string('B', 64);
        ambiguous = true;
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default) && await Select() is null,
            "A selector returning both entries cannot be dispatched.");
        ambiguous = false;
        currentManifest = manifest + "\n# changed";
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default),
            "The original manifest is still required immediately before dispatch.");
        currentManifest = manifest;
        admin = true;
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default), "Changing privileges must invalidate consent.");
        admin = false;
        catalogHash = new string('E', 64);
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default) &&
            WinGetService.Upgrade(plan, true, command, guard).PreflightRejected,
            "The selected catalog hash must be confirmed again both at preflight and at dispatch.");
        catalogHash = hash;
        product = product with { ExecutableSha256 = new string('D', 64) };
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default) &&
            WinGetService.Upgrade(plan, true, command, guard).PreflightRejected && upgraded.Count == 1,
            "Replacing the active executable must invalidate consent, even at the same version.");
        current = display = target;
        Check(!(await guard.VerifyAsync(plan)).Verified, "ARP and WinGet alone do not prove the executable was replaced.");
        product = product with { DisplayVersion = target, ProductVersion = target };
        Check((await guard.VerifyAsync(plan)).Verified, "WinGet, ARP and the signed executable must agree on the new version.");
        Check((await guard.VerifyAsync(autoPlan)).Verified, "Automatic selection must verify after the target offer disappears.");
        var originalBinding = plan.WinGetBinding!;
        plan.WinGetBinding = originalBinding with { ManifestSha256 = WinGetScopeGuard.Digest(Fixture(other)) };
        Check(!(await guard.VerifyAsync(plan)).Verified, "A different reviewed manifest must not verify this version.");
        plan.WinGetBinding = originalBinding;
        current = display = other;
        product = product with { DisplayVersion = other, ProductVersion = other };
        Check(!(await guard.VerifyAsync(plan)).Verified, "A different reviewed version must not verify this upgrade.");
        current = display = target;
        product = product with { DisplayVersion = target, ProductVersion = target };
        legacyHash = new string('C', 64);
        Check(!(await guard.VerifyAsync(plan)).Verified, "A modified old registration must prevent successful verification.");
        Check(!(await guard.VerifyAsync(autoPlan)).Verified, "Automatic selection must also preserve the old registration.");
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
        var otherOffer = true;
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
                $"Installed Scope: {scope}\nInstalled Architecture: x64\nSource: winget\n" +
                (first || otherOffer ? $"Available Upgrades:\n  winget [{target}]\n" : "");
        }
        string Table() => $"{"Name",-16}{"Id",-24}{"Version",-13}{"Available",-13}Source\n" + new string('-', 74) +
            $"\n{"Editor",-16}{id,-24}{userVersion,-13}{"2.0",-13}winget\n{"Editor",-16}{id,-24}{machineVersion,-13}{(otherOffer ? "3.0" : ""),-13}winget\n";
        WinGetCommand command = (args, _, _) =>
        {
            var a = args.ToList();
            string Value(string name) => a[a.IndexOf(name) + 1];
            if (args[0] == "upgrade") { upgrades.Add(args.ToArray()); return Task.FromResult(new ProcessResult(0, "", "")); }
            string response;
            if (args[0] == "--version") response = WinGetScopeGuard.ReviewedClient130310;
            else if (args[0] == "pin") response = "There are no pins configured.";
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
        string Offered() => string.Join("\n", Table().Split('\n').Take(3)) + "\n";
        Check(await ScanCopiesAsync(Offered(), command, guard, Manifest) is
            { NeedsCopyChoice: true, SelectedCopy: null, CanInstall: false }, "Two valid copies still require the user's decision.");
        otherOffer = false;
        Check(await ScanCopiesAsync(Offered(), command, guard, Manifest) is
            { NeedsCopyChoice: false, SelectedCopy: null, CanInstall: false, CanRecheckWinGet: true },
            "Absent upgrade metadata for an older sibling must not be interpreted as proof it cannot update.");
        machineVersion = "2.0";
        var genericAuto = await ScanCopiesAsync(Offered(), command, guard, Manifest);
        Check(genericAuto is
            { IsCopyAutoSelected: true, SelectedCopy.LocalId: user, CanInstall: true, IsSelected: false, HasSharedExecutable: false },
            "A different package with an independently current sibling should bind the sole eligible installation.");
        var genericPlan = ElevatedUpdateRunner.ToPlanItem(genericAuto);
        Check(await guard.ValidateAsync(genericPlan) is null && await guard.SelectedDispatchStillCurrentAsync(genericPlan, default),
            "The sole generic target must pass preflight and dispatch checks.");
        otherOffer = true;
        Check(await guard.ValidateAsync(genericPlan) is not null && !await guard.SelectedDispatchStillCurrentAsync(genericPlan, default)
            && upgrades.Count == 0, "An unchanged sibling with a new offer must force a new choice.");
        machineVersion = "1.2";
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
    internal static async Task<UpdateItem> ScanCopiesAsync(string table, WinGetCommand details, WinGetScopeGuard guard,
        Func<string, string?> manifest, bool interactive = true, bool partial = false, bool source = true, bool pins = true)
    {
        const string official = """
            {"Name":"winget","Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Arg":"https://cdn.winget.microsoft.com/cache","TrustLevel":["StoreOrigin","Trusted"]}
            """;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout) => args switch
        {
            ["source", "export", ..] => Task.FromResult(new ProcessResult(0, source ? official : "{}", "")),
            ["pin", "list", ..] => Task.FromResult(new ProcessResult(0, pins ? "There are no pins configured." : "unknown", "")),
            ["upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn"] =>
                Task.FromResult(new ProcessResult(partial ? 1 : 0, table, "")),
            ["list" or "show" or "--version", ..] => details(args, token, timeout),
            _ => throw new InvalidOperationException("Unexpected operation during scan " + string.Join(" ", args))
        };
        var safety = new WinGetManifestSafetyService((_, version, _) => Task.FromResult(
            new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.Safe, 0, "", manifest(version))),
            _ => guard, (_, _) => "ambiguous", "x64", () => false);
        return (await new WinGetService(Read, safety, resolveUniqueCopies: interactive).ScanAsync(false, true, default)).Single();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
