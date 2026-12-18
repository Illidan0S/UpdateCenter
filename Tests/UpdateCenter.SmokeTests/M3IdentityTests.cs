using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M3IdentityTests
{
    internal static async Task RunAsync()
    {
        Func<Task>[] cases = [OfferWithoutOrigin, OfferInventoryConflict, ConflictingOffers, AgreeingOffersAndCopies,
            UnsafeId, CatalogIdentity, ConsentIsSingleUse, SingleInventoryDrift, SingleInventoryAgrees,
            OfficialInstallSourceDrift, OfficialDispatch, CustomSourceReplacement, CustomSourceStable,
            CustomExportIdentity, PortableChangeDuringInventory, CustomCopyAndPayloadDrift, UpgradeWithoutReceipt,
            FreshInstallManifestDrift];
        foreach (var test in cases)
        {
            try { await test(); Console.WriteLine("PASS " + test.Method.Name); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {test.Method.Name} {ex.Message}");
                Environment.ExitCode = 1;
            }
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    internal static string Table(string source, string version = "1.0", string target = "2.0",
        string id = "Fixture.Tool", string name = "Fixture") =>
        $"{"Name",-18}{"Id",-26}{"Version",-12}{"Available",-12}Source\n" + new string('-', 80) +
        $"\n{name,-18}{id,-26}{version,-12}{target,-12}{source}\n";

    private static UpdateItem Offer(string source = "winget", string version = "1.0", string target = "2.0") =>
        WinGetService.ParseUpgradeTable(Table(source, version, target)).Single();

    private static List<UpdateItem> Filter(UpdateItem[] offers, string inventory) =>
        WinGetService.FilterVerifiedInstalledCandidates(offers, WinGetService.ParsePackageRows(inventory));

    private static Task OfferWithoutOrigin()
    {
        var offer = Offer("");
        Check(offer.Source == "" && !Filter([offer], Table("winget")).Any(x => x.CanInstall),
            $"Missing source promoted to '{offer.Source}'");
        return Task.CompletedTask;
    }

    private static Task OfferInventoryConflict()
    {
        var leaks = new List<string>();
        foreach (var (test, inventory) in new[] {
            ("origin", Table("another")), ("version", Table("winget", "1.1")),
            ("name", Table("winget", name: "Unrelated")), ("missing", Table("", id: "Unrelated.Tool")) })
            if (Filter([Offer()], inventory).Any(x => x.CanInstall)) leaks.Add(test);
        Check(leaks.Count == 0, "Inventory conflict admitted: " + string.Join(", ", leaks));
        return Task.CompletedTask;
    }

    private static Task ConflictingOffers()
    {
        foreach (var other in new[] { Offer("other"), Offer(target: "3.0"), Offer(version: "0.9") })
        foreach (var group in new[] { new[] { Offer(), other }, new[] { other, Offer() } })
            Check(!Filter(group, Table("winget")).Any(x => x.CanInstall),
                $"Arbitrary offer selected from {other.Source}/{other.InstalledVersion}/{other.AvailableVersion}");
        return Task.CompletedTask;
    }

    private static Task AgreeingOffersAndCopies()
    {
        Check(Filter([Offer(), Offer("WinGet")], Table("winget", target: "2.1")).Single().CanInstall,
            "Equivalent duplicate lost or list.Available overruled exact offer");
        var copies = Table("winget") + Table("winget", "0.9").Split('\n')[2] + "\n";
        var choice = Filter([Offer(), Offer(version: "0.9")], copies).Single();
        Check(!choice.CanInstall && !choice.IsSelected && choice.CopyChoices.Count == 2,
            "Two distinct installations were lost or auto-selected");
        return Task.CompletedTask;
    }

    private static Task UnsafeId()
    {
        Check(WinGetService.IsSafePackageId("Microsoft.VCRedist.2015+.x64"), "Valid runtime ID lost");
        var item = Plan();
        item.Id = "--force";
        var calls = 0;
        var result = WinGetService.Upgrade(item, true, (_, _, _) => { calls++; return Reply(""); });
        Check(calls == 0 && result.PreflightRejected, $"Option-shaped ID reached {calls} commands");
        return Task.CompletedTask;
    }

    private static Task CatalogIdentity()
    {
        const string id = "Fixture.Tool";
        Check(WinGetService.ParsePackageAvailability(id, "Trovato Fixture [Fixture.Tool]\nVersione: 2.0")?.Version == "2.0",
            "Legitimate exact match rejected");
        foreach (var raw in new[] { "Found Fixture [Other.Tool]\nVersion: 2.0",
            "Found Fixture [Fixture.Tool]\nVersion: 2.0\nVersion: 3.0",
            "Found Fixture [Fixture.Tool]\nFound Another [Other.Tool]\nVersion: 2.0" })
            Check(WinGetService.ParsePackageAvailability(id, raw) is null, "Catalog response rebound to requested package: " + raw.Replace('\n',' '));
        return Task.CompletedTask;
    }

    private static PlanItem Plan() => new()
    {
        Id = "Fixture.Tool", Name = "Fixture", Kind = "Software", Source = "winget",
        InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = WinGetScopeGuard.ReviewedClient
    };
    private static Task<ProcessResult> Reply(string text) => Task.FromResult(new ProcessResult(0, text, ""));

    private static Task ConsentIsSingleUse()
    {
        static RunnerPlanSnapshot Snapshot(PlanItem target) => RunnerPlanSnapshot.Create(new UpdatePlan { Items = [target] }, false);
        foreach (var edit in new Action<PlanItem>[] { x => x.Source = "other", x => x.Id = "Other.Tool",
            x => x.AvailableVersion = "3.0", x => x.InstalledVersion = "1.1", x => x.PackageOperation = PackageOperations.Install })
        {
            var original = Snapshot(Plan());
            var gate = new UnifiedConsentGate([original]);
            Check(gate.Confirm(_ => true, () => { }, () => true), "Consent failed");
            var changed = Plan();
            edit(changed);
            var revised = Snapshot(changed);
            foreach (var candidate in new[] { revised, original })
            {
                try { gate.Consume(0, candidate); }
                catch (InvalidOperationException) { continue; }
                throw new InvalidOperationException("Reused approval after changing the plan");
            }
        }
        return Task.CompletedTask;
    }

    private static Task<bool> Single(string inventory) =>
        WinGetService.HasSingleInventoryRowAsync(Plan(), (args, _, _) =>
            args[0] == "list" ? Reply(inventory) : throw new InvalidOperationException("Unexpected operation"), default);

    private static async Task SingleInventoryDrift()
    {
        var leaks = new List<string>();
        foreach (var (key, inventory) in new[] { ("source", Table("another")), ("version", Table("winget", "1.1")),
            ("name", Table("winget", name: "Unrelated")), ("multiplicity", Table("winget") + Table("winget").Split('\n')[2] + "\n") })
            if (await Single(inventory)) leaks.Add(key);
        Check(leaks.Count == 0, "Last inventory accepted drift: " + string.Join(", ", leaks));
    }

    private static async Task SingleInventoryAgrees() =>
        Check(await Single(Table("WinGet", target: "2.1")), "Single matching installed identity lost");

    private static async Task FreshInstallManifestDrift()
    {
        var fake = new Client();
        var plan = await fake.ApproveInstall();
        Check(await fake.Guard.ValidateAsync(plan) is null, "Stable install did not pass preflight");
        fake.Payload = new string('C', 64);
        var rejected = await fake.Guard.ValidateAsync(plan) is not null;
        var result = await fake.Execute(plan, false);
        Check(rejected && result.PreflightRejected && fake.Effects.Count == 0,
            $"Installer changed under the same ID/version, preflightRejected={rejected}, effects={fake.Effects.Count}");
    }

    private static async Task OfficialInstallSourceDrift()
    {
        foreach (var interactive in new[] { false, true })
        {
            var fake = new Client();
            var item = await fake.ApproveInstall();
            fake.Export = WinGetCommunitySourceTests.Official.Replace("cdn.winget.microsoft.com", "example.invalid");
            var result = await fake.Execute(item, interactive);
            Check(result.PreflightRejected && fake.Effects.Count == 0 && fake.Exports == 1,
                $"Replaced community source, interactive={interactive}, exports={fake.Exports}, effects={fake.Effects.Count}");
        }
    }

    private static async Task OfficialDispatch()
    {
        foreach (var install in new[] { false, true })
        {
            var fake = new Client();
            var item = install ? await fake.ApproveInstall() : Plan();
            if (!install)
            {
                item.UnboundManifestSha256 = WinGetScopeGuard.Digest("fixture manifest");
                item.UnboundIdentitySha256 = fake.Guard.UnboundIdentityDigest(
                    new("Fixture", "1.0", @"ARP\Machine\X64\Fixture", "machine", "x64", "exe"));
            }
            var result = await fake.Execute(item, false);
            Check(result.Success && fake.Effects.Count == 1 && fake.Exports == 1 &&
                fake.Effects.Single().SequenceEqual(WinGetService.BuildOperationArguments(item, true)),
                $"Expected only the approved target, install={install}, exports={fake.Exports}, effects={fake.Effects.Count}");
        }
    }

    private static async Task UpgradeWithoutReceipt()
    {
        var fake = new Client();
        var result = await fake.Execute(Plan(), false);
        Check(result.PreflightRejected && fake.Effects.Count == 0, "A bare upgrade plan reached dispatch without any local receipt");
    }

    private static async Task CustomSourceReplacement()
    {
        var fake = Client.Private();
        var plan = await fake.ScanAndApprove();
        Check(await fake.Guard.ValidateAsync(plan) is null, "Valid custom source blocked before drift");
        fake.Export = fake.Export.Replace("packages.example.invalid", "changed.example.invalid");
        var refused = await fake.Guard.ValidateAsync(plan);
        var result = await fake.Execute(plan, true);
        Check(refused is not null && result.PreflightRejected && fake.Effects.Count == 0,
            $"Same alias, changed endpoint: preflightRejected={refused is not null}, effects={fake.Effects.Count}");
    }

    private static async Task CustomSourceStable()
    {
        var fake = Client.Private();
        var plan = await fake.ScanAndApprove();
        Check(await fake.Guard.ValidateAsync(plan) is null, "Valid custom source refused at preflight");
        var result = await fake.Execute(plan, false);
        Check(result.Success && fake.Effects.Count == 1 && fake.Effects.Single().Contains("Private"),
            "A stable custom source was lost or redirected");
    }

    private static async Task CustomCopyAndPayloadDrift()
    {
        var failures = new List<string>();
        foreach (var change in new[] { "local", "origin", "installer", "no-hash", "package" })
        {
            var fake = Client.Private();
            var plan = await fake.ScanAndApprove();
            switch (change)
            {
                case "local": fake.LocalKey = "Other"; break;
                case "origin": fake.Origin = "Another"; break;
                case "installer": fake.Payload = new string('B', 64); break;
                case "no-hash": fake.Payload = ""; break;
                case "package": fake.OfferedId = "Other.Tool"; break;
            }
            var refused = await fake.Guard.ValidateAsync(plan);
            var result = await fake.Execute(plan, false);
            if (refused is null || !result.PreflightRejected || fake.Effects.Count != 0) failures.Add(change);
        }
        Check(failures.Count == 0, "Change under stable custom endpoint reached execution: " + string.Join(", ", failures));
    }

    private static async Task CustomExportIdentity()
    {
        var fake = Client.Private();
        fake.Export = fake.Export.Replace("[]", """["Trusted","StoreOrigin"]""");
        var approved = await fake.ScanAndApprove();
        var hash = approved.WinGetSourceSha256;
        Check(hash?.Length == 64 && new RunnerPlanItem(approved).ToUpdateItem().WinGetSourceSha256 == hash,
            "Source proof lost on the way back to the UI");
        var stable = fake.Export;
        fake.Export = """{"TrustLevel":["StoreOrigin","Trusted"],"Data":"","Identifier":"private-id","Arg":"https://packages.example.invalid","Type":"Microsoft.Rest","Name":"private"}""";
        Check(await fake.Guard.ValidateAsync(approved) is null, "Reordered export lost approval");
        foreach (var invalid in new[] { stable + stable, "{}", stable.Replace("private-id", "changed-id"),
            stable.Replace("Trusted", "Unknown"), stable.Replace("\"Name\":", "\"name\":\"Private\",\"Name\":"),
            stable.Replace("Microsoft.Rest", "Microsoft.PreIndexed.Package") })
        {
            fake.Export = invalid;
            Check(await fake.Guard.ValidateAsync(approved) is not null, "Ambiguous or changed export accepted");
        }
        fake.Export = stable;
        approved.WinGetSourceSha256 = null;
        Check((await fake.Execute(approved, false)).PreflightRejected && fake.Effects.Count == 0,
            "Missing approval became permission");
    }

    private static async Task PortableChangeDuringInventory()
    {
        var f = new WinGetPortableTests.Fixture(zip: true);
        f.ScanItem.WinGetBinding = await f.PrepareAsync() ?? throw new InvalidOperationException("Missing portable fixture");
        var item = ElevatedUpdateRunner.ToPlanItem(f.ScanItem);
        Check(await f.Guard.ValidateAsync(item) is null, "Portable preflight unexpectedly failed");
        Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken ct, TimeSpan timeout)
        {
            if (args is ["list", "--accept-source-agreements", ..])
            {
                f.DestinationFree = false;
                return Reply(Table("winget", id: item.Id));
            }
            if (args is ["source", "export", ..]) return Reply(WinGetCommunitySourceTests.Official);
            return f.Read(args, ct, timeout);
        }
        var result = await WinGetService.ExecuteWithClientAsync(item, WinGetService.BuildOperationArguments(item, true),
            default, TimeSpan.FromSeconds(1), Run, f.Guard);
        Check(result.PreflightRejected && f.Dispatches.Count == 0, "Portable destination changed during inventory but dispatch escaped");
    }

    private sealed class Client
    {
        internal string Source = "winget", Export = WinGetCommunitySourceTests.Official;
        internal string LocalKey = "Fixture", Origin = "Private", OfferedId = "Fixture.Tool", Payload = new('A', 64);
        internal int Exports;
        internal List<string[]> Effects = [];
        internal static Client Private() => new()
        {
            Source = "Private",
            Export = """{"Name":"Private","Type":"Microsoft.Rest","Arg":"https://packages.example.invalid","Identifier":"private-id","Data":"","TrustLevel":[]}"""
        };
        private string Manifest => "PackageIdentifier: Fixture.Tool\nPackageVersion: 2.0\nInstallerType: exe\n" +
            "UpgradeBehavior: install\nInstallers:\n- Architecture: x64\n  InstallerUrl: https://example.invalid/setup.exe\n  InstallerSha256: " + Payload;
        internal WinGetScopeGuard Guard => new(Run, (_, _, _) => Source == "winget"
            ? Task.FromResult<string?>(Manifest) : throw new InvalidOperationException("Unexpected manifest"),
            () => "S-1-5-21-111-222-333-1001", (_, _) => "machine", "x64", isAdministrator: () => false);
        internal async Task<PlanItem> ApproveInstall()
        {
            var item = new UpdateItem { Id = "Fixture.Tool", Name = "Fixture", Source = Source, Kind = UpdateKind.Software,
                AvailableVersion = "2.0", PackageOperation = PackageOperations.Install, WinGetClientVersion = WinGetScopeGuard.ReviewedClient };
            var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(
                new WinGetManifestSafetyService.ManifestInspection(WinGetUpgradeSafety.Safe, 0, "", Manifest)),
                _ => Guard, (_, _) => "", "x64", () => false);
            await new WinGetService(Run, safety).PreparePackageMetadataAsync([item], default);
            Check(item.CanInstall, "Expected eligible installation: " + item.ResultDetails);
            return Approve(item);
        }
        internal async Task<PlanItem> ScanAndApprove()
        {
            var safety = new WinGetManifestSafetyService(createGuard: _ => Guard);
            var target = (await new WinGetService(Run, safety).ScanAsync(false, default)).Single();
            Check(target.CanInstall && target.Source == Source, "Custom offer missing");
            return Approve(target);
        }
        private static PlanItem Approve(UpdateItem target)
        {
            var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [ElevatedUpdateRunner.ToPlanItem(target)] }, false);
            var gate = new UnifiedConsentGate([snapshot]);
            Check(gate.Confirm(_ => true, () => { }, () => true), "Cannot approve test plan");
            gate.Consume(0, snapshot);
            return snapshot.Items[0].ToPlanItem();
        }

        internal Task<ProcessResult> Execute(PlanItem item, bool interactive) =>
            WinGetService.ExecuteWithClientAsync(item, interactive ? WinGetService.BuildInteractiveArguments(item) :
                WinGetService.BuildOperationArguments(item, true), default, TimeSpan.FromSeconds(1), Run, Guard);

        private Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            if (args is ["--version"]) return Reply(WinGetScopeGuard.ReviewedClient);
            if (args is ["source", "export", "--name", var name, "--disable-interactivity", "--nowarn"] && name == Source)
            {
                Exports++;
                return Reply(Export);
            }
            if (args is ["list" or "upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
                return Reply(Table(Source));
            if (args is ["list", "--id", "Fixture.Tool", "--exact", "--source", "winget", "--details", ..])
                return Reply("Fixture [Fixture.Tool]\nVersion: 1.0\nLocal Identifier: ARP\\Machine\\X64\\Fixture\n" +
                    "Installed Scope: machine\nInstalled Architecture: x64\nInstaller Type: exe\nOrigin Source: winget");
            if (args is ["list", "--id", "Fixture.Tool", "--exact", "--source", "Private", "--details", ..])
                return Reply($"Fixture [Fixture.Tool]\nVersion: 1.0\nLocal Identifier: ARP\\Machine\\X64\\{LocalKey}\n" +
                    $"Installed Scope: machine\nInstalled Architecture: x64\nInstaller Type: exe\nOrigin Source: {Origin}");
            if (args is ["show", "--id", "Fixture.Tool", "--exact", "--source", "Private", "--version", "2.0", ..])
                return Reply($"Found Fixture [{OfferedId}]\nVersion: 2.0\nInstaller:\n  Installer Type: exe\n" +
                    $"  Installer Url: https://example.invalid/setup.exe\n  Installer SHA256: {Payload}");
            if (args[0] is "install" or "upgrade" && args.Contains("--exact"))
            {
                Effects.Add(args.ToArray());
                return Reply("simulated");
            }
            throw new InvalidOperationException("Unexpected command: " + string.Join(" ", args));
        }
    }
}
