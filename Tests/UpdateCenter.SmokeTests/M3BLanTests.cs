using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using UpdateCenter.Agent;
using UpdateCenter.Contracts;
using UpdateCenter.Core;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class M3BLanTests
{
    private static readonly string[] Stable = ["BoundExe", "UnboundBurn", "Runtime", "Custom", "VerificationExe"];
    private static readonly string[] Drift = ["LocalId", "Account", "Endpoint", "Payload"];
    private static readonly string[] Cases = [.. Stable, .. Drift];
    private static string PipeName(Guid id) => $"UpdateCenter.M3B.Tests.{id:N}";
    private static string Exe => Path.Combine(AppContext.BaseDirectory, "UpdateCenter.SmokeTests.exe");
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected invalid local evidence.");
    }

    internal static async Task RunAsync(string[] args, string root)
    {
        Require(AppPaths.DataDirectory == root && !root.Equals(AppPaths.ResolveDefaultRoot(), StringComparison.OrdinalIgnoreCase),
            "Root isolation failed");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        if (args is ["--m3b-helper", var id, var name] && Guid.TryParseExact(id, "N", out var pipeId) && Cases.Contains(name))
        {
            await HelperAsync(pipeId, name, limit.Token);
            return;
        }
        if (args is ["--m3b-restart"])
        {
            var op = JsonSerializer.Deserialize<AgentOperation>((await Console.In.ReadLineAsync(limit.Token))!, JsonSerializerOptions.Web)!;
            var registry = new AgentOperationRegistry();
            registry.Restore([op]);
            var selected = Select(registry.Get(op.Id)!);
            using var ticket = InteractiveSessionLauncher.Prepare(false);
            Reject(() => new ScanEvidenceStore().Take(op.Id, new(ticket.UserSid, ticket.SessionId), selected));
            return;
        }
        Require(args is ["--m3b-lan"], "Unknown M3-B mode");
        await M3BStoreTests.RunAsync();
        await ProjectionAsync();
        await InvalidProofsAsync(limit.Token);
        await WrongPeerAsync(limit.Token);
        foreach (var scenario in Cases) await AgentAsync(scenario, limit.Token);
        Require(Provider.Unexpected == 0, "Unexpected provider call");
        Console.WriteLine("PASS M3B stable=5/5 drift-blocked=4/4 legacy-dispatch=0/5 providers=fake");
    }

    private static async Task WrongPeerAsync(CancellationToken token)
    {
        using var ticket = InteractiveSessionLauncher.Prepare(false);
        var name = PipeName(Guid.NewGuid());
        await using var pipe = LocalPipeFactory.CreateHelperPipe(name, ticket.UserSid);
        // The expected child waits for input. A different process under the same SID connects instead.
        using var expected = Process.Start(new ProcessStartInfo(Exe, "--m3b-restart")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            await using var other = new NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            await other.ConnectAsync(token);
            try
            {
                await SessionHelperChannel.ConnectAsync(pipe, expected, token);
                throw new Exception("Unexpected peer accepted");
            }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS M3B.WrongPeerSameSid");
        }
        finally { if (!expected.HasExited) expected.Kill(); }
    }

    private static IReadOnlyList<RemoteUpdateItem> Select(AgentOperation operation)
    {
        var item = operation.ScanResult!.Updates.Single();
        var ui = new RemoteUpdateSelectionItem(item, Guid.NewGuid(), "fixture");
        Require(ui.CanInstall && ui.IsSelected, "Controller lost selectable item");
        var request = new RemoteUpdateRequest { ScanOperationId = operation.Id,
            Items = [new RemoteUpdateSelection { Id = item.Id, Kind = item.Kind }] };
        return RemoteUpdateSelectionValidator.Validate(operation, request, DateTime.UtcNow);
    }

    private static async Task AgentAsync(string scenario, CancellationToken token)
    {
        var store = new ScanEvidenceStore();
        var opId = Guid.NewGuid();
        using var ticket = InteractiveSessionLauncher.Prepare(false);
        var owner = new ApprovalIdentity(ticket.UserSid, ticket.SessionId);
        async Task<(T Result, int Pid)> Exchange<T>(Func<NamedPipeServerStream, Process, Task<T>> action)
        {
            var pipeId = Guid.NewGuid();
            await using var pipe = LocalPipeFactory.CreateHelperPipe(PipeName(pipeId), ticket.UserSid);
            using var child = ticket.Start(Exe, ["--m3b-helper", pipeId.ToString("N"), scenario], AppContext.BaseDirectory);
            try
            {
                var result = await action(pipe, child);
                await child.WaitForExitAsync(token);
                Require(child.ExitCode == 0, scenario + " child failed");
                return (result, child.Id);
            }
            finally { if (!child.HasExited) child.Kill(); }
        }

        var (scan, scanPid) = await Exchange((pipe, child) =>
            SessionHelperChannel.ScanAsync(pipe, child, store, opId, owner, new ScanRequest(), token));
        var op = new AgentOperation { Id = opId, Kind = "Scan", State = AgentOperationStates.Completed,
            ScanResult = scan, CreatedUtc = scan.CompletedUtc, UpdatedUtc = scan.CompletedUtc };
        var json = JsonSerializer.Serialize(op, JsonSerializerOptions.Web);
        foreach (var secret in new[] { "localId", "accountSid", "binding", "unbound", "evidence", "winGetSourceSha256", "S-1-5-", "ARP\\" })
            Require(!json.Contains(secret, StringComparison.OrdinalIgnoreCase), "Local proof on public operation: " + secret);
        var selected = Select(JsonSerializer.Deserialize<AgentOperation>(json, JsonSerializerOptions.Web)!);
        if (scenario == "BoundExe")
        {
            // A second Agent host receives exactly the persistable operation, while the first still has the proof.
            using var restart = Process.Start(new ProcessStartInfo(Exe, "--m3b-restart")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
            try
            {
                await restart.StandardInput.WriteLineAsync(json);
                restart.StandardInput.Close();
                await restart.WaitForExitAsync(token);
                Require(restart.ExitCode == 0, "Restart restored private state");
                Console.WriteLine($"PASS M3B.RestartPublicOperation agent={Environment.ProcessId} fresh={restart.Id}");
            }
            finally { if (!restart.HasExited) restart.Kill(); }
        }

        var (reply, installPid) = await Exchange(async (pipe, child) =>
        {
            await SessionHelperChannel.SendUpdatesAsync(pipe, child, store, opId, owner, selected, token);
            return await PipeJsonProtocol.ReadAsync<SessionHelperResponse>(pipe, token);
        });
        Require(reply.IsFinal && reply.Success && reply.Message.StartsWith(scenario + " ", StringComparison.Ordinal),
            scenario + " " + reply.Message);
        Reject(() => store.Take(opId, owner, selected));
        Console.WriteLine($"PASS M3B.{reply.Message} agent={Environment.ProcessId} scan={scanPid} install={installPid} replay=blocked");
    }

    private static async Task HelperAsync(Guid id, string scenario, CancellationToken token)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName(id), PipeAccessRights.ReadWrite,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        await pipe.ConnectAsync(token);
        var fake = new Provider(scenario switch { "Endpoint" or "Payload" => "Custom", "LocalId" or "Account" => "UnboundBurn", _ => scenario });
        try
        {
            var updates = await SessionUpdateBridge.ReceiveAsync(pipe, async (_, evidence, _) =>
            {
                var original = (await fake.Scan())!;
                var projected = SessionUpdateBridge.Project(original, evidence);
                Require(evidence.Count == 1 && Provider.Unexpected == 0, "Missing scan proof");
                return new ScanResult { CompletedUtc = DateTime.UtcNow, Updates = [projected] };
            }, token);
            if (updates is null) return;

            var report = await VerifyAsync(scenario, fake, updates.Single());
            Require(Provider.Unexpected == 0, "Unexpected provider call");
            await PipeJsonProtocol.WriteAsync(pipe,
                new SessionHelperResponse { IsFinal = true, Success = true, Message = scenario + " " + report }, token);
        }
        catch (Exception ex)
        {
            await PipeJsonProtocol.WriteAsync(pipe,
                new SessionHelperResponse { IsFinal = true, Message = ex.ToString() }, token);
            throw;
        }
    }

    private static RunnerPlanSnapshot Snapshot(UpdateItem item) =>
        RunnerPlanSnapshot.Create(new UpdatePlan { Items = [ElevatedUpdateRunner.ToPlanItem(item)] }, false);

    private static async Task<string> Boundary(Provider fake, RunnerPlanSnapshot snapshot)
    {
        var target = snapshot.Items.Single().ToPlanItem();
        var guard = fake.Guard();
        var argv = WinGetService.BuildOperationArguments(target, true);
        fake.Effects = 0;
        var preflight = await guard.ValidateAsync(target, default, argv);
        Require(fake.Effects == 0, "Preflight caused an effect");
        if (preflight != null) return "preflight-block";
        var cmd = await WinGetService.ExecuteWithClientAsync(target, argv, default, TimeSpan.FromSeconds(1), fake.Run, guard);
        Require(cmd.PreflightRejected ? fake.Effects == 0 : cmd.Success && fake.Effects == 1, "Effect mismatch");
        return cmd.PreflightRejected ? "dispatch-block" : "fake-command";
    }

    private static async Task<string> VerifyAsync(string scenario, Provider fake, UpdateItem restored)
    {
        // Independent expected plan from the fixed fixture. It never supplies fields to the restored item.
        var expected = (await fake.Scan())!;
        var wire = HeadlessScanService.Map(expected);
        var original = Snapshot(expected);
        var received = Snapshot(restored);
        Require(UnifiedConsentGate.Canonical(original) == UnifiedConsentGate.Canonical(received), "Original plan lost");
        var gate = new UnifiedConsentGate([original]);
        Require(gate.Confirm(_ => true, () => { }, () => true), "Consent control");
        if (Stable.Contains(scenario))
        {
            Require(scenario switch
            {
                "BoundExe" => restored.WinGetBinding != null,
                "VerificationExe" => restored.WinGetVerification != null,
                "Custom" => restored.WinGetSourceSha256 != null && restored.UnboundIdentitySha256 != null,
                _ => restored.UnboundManifestSha256 != null && restored.UnboundIdentitySha256 != null &&
                    (scenario == "Runtime") == (restored.Kind == UpdateKind.Runtime)
            }, "Changed proof family");
            var legacy = await Boundary(fake, Snapshot(SessionUpdateBridge.MapUpdate(wire)));
            Require(legacy == (scenario == "Custom" ? "preflight-block" : "dispatch-block"), "Bare proposal accepted");
            gate.Consume(0, received);
            try { gate.Consume(0, received); throw new Exception("Consent reused"); }
            catch (InvalidOperationException) { }
            var result = await Boundary(fake, received);
            Require(result == "fake-command", "Valid upgrade blocked");
            return $"legacy={legacy} consent=exact-once dispatch={result}";
        }

        switch (scenario)
        {
            case "LocalId": fake.Key = "Other"; break;
            case "Account": fake.Sid = "S-1-5-21-111-222-333-1002"; break;
            case "Endpoint": fake.Host = "other.example.invalid"; break;
            case "Payload": fake.Hash = new string('B', 64); break;
            default: throw new InvalidOperationException();
        }
        var substitute = (await fake.Scan())!;
        Require(SessionEvidence.Key(wire) == SessionEvidence.Key(HeadlessScanService.Map(substitute)),
            "Not a same-projection control");
        var changed = Snapshot(substitute);
        Require(UnifiedConsentGate.Canonical(received) != UnifiedConsentGate.Canonical(changed), "Identity did not change");
        try { gate.Consume(0, changed); throw new Exception("Substituted consent accepted"); }
        catch (InvalidOperationException) { }
        Require(await Boundary(fake, received) == "preflight-block" && fake.Effects == 0, "Original proof did not protect");
        return "projection=same consent-substitution=blocked preflight=blocked dispatch=0";
    }

    private static async Task ProjectionAsync()
    {
        var source = (await new Provider("BoundExe").Scan())!;
        var longItem = new UpdateItem
        {
            Id = source.Id, Kind = source.Kind, Name = new string('N', 513), Publisher = new string('P', 540),
            Source = source.Source, InstalledVersion = source.InstalledVersion, AvailableVersion = source.AvailableVersion,
            WinGetClientVersion = source.WinGetClientVersion, WinGetBinding = source.WinGetBinding
        };
        var proofs = new Dictionary<string, JsonElement>();
        var projected = SessionUpdateBridge.Project(longItem, proofs);
        Require(HeadlessScanService.LimitLabel(new string('N', 511) + "\U0001F4E6").Length == 511,
            "Truncated surrogate pair");
        var present = projected.CanInstall && projected.Name.Length == 512 && projected.Publisher.Length == 512 &&
            proofs.Count == 1 && UnifiedConsentGate.Canonical(Snapshot(longItem)) ==
            UnifiedConsentGate.Canonical(Snapshot(SessionUpdateBridge.Restore([projected], new(proofs)).Single()));
        proofs.Clear();
        source.WinGetBinding = null;
        var invalid = SessionUpdateBridge.Project(source, proofs);
        var blocked = !invalid.CanInstall && source.CanInstall && proofs.Count == 0;
        Require(present && blocked, $"Projection: longOriginalPreserved={present} missingProofBlocked={blocked}");
        Console.WriteLine("PASS M3B.LongOriginalPreserved MissingProofBlocked");
    }

    private static async Task InvalidProofsAsync(CancellationToken token)
    {
        var original = (await new Provider("BoundExe").Scan())!;
        var proofs = new Dictionary<string, JsonElement>();
        var item = SessionUpdateBridge.Project(original, proofs);
        var key = SessionEvidence.Key(item);
        Reject(() => SessionUpdateBridge.Restore([item], new()));
        Reject(() => SessionUpdateBridge.Restore([item], new() { [key] = JsonSerializer.SerializeToElement(
            new { Target = key, NameSuffix = "", PublisherSuffix = "" }) }));
        var runtime = SessionUpdateBridge.Project((await new Provider("Runtime").Scan())!, new());
        Reject(() => SessionUpdateBridge.Restore([runtime], new() { [SessionEvidence.Key(runtime)] = proofs[key] }));
        Reject(() => SessionUpdateBridge.Restore([item, item], new(proofs)));
        var driver = new RemoteUpdateItem { Kind = "Driver", Id = "Driver", CanInstall = true, WindowsUpdateRevision = 12 };
        var mixed = SessionUpdateBridge.Restore([driver, item], new(proofs));
        Require(mixed[0].WindowsUpdateRevision == 12 && mixed[1].WinGetBinding != null, "Mixed order");
        using var buffer = new MemoryStream();
        await PipeJsonProtocol.WriteAsync(buffer, new SessionHelperRequest
            { Command = SessionHelperCommands.Install, Updates = [item] }, token);
        buffer.Position = 0;
        try
        {
            await SessionUpdateBridge.ReceiveAsync(buffer, (_, _, _) => throw new Exception("Unexpected scan"), token);
            throw new Exception("Legacy install accepted");
        }
        catch (InvalidDataException) { }

        foreach (var name in new[] { "MissingDetails", "InventoryConflict", "DuplicateCopy", "BlockedVersion" })
        {
            var local = await new Provider(name).Scan();
            var excluded = new Dictionary<string, JsonElement>();
            Require(local == null ? name == "InventoryConflict" :
                !SessionUpdateBridge.Project(local, excluded).CanInstall && excluded.Count == 0, name + " promoted");
        }
        Console.WriteLine("PASS M3B.MissingEmptySwappedDuplicateLegacyMixed exclusions=4/4");
    }

    // Offline provider from the M3-A LAN comparison. Every command outside this fixture fails closed.
    private sealed class Provider(string name)
    {
        internal static int Unexpected;
        internal int Effects;
        internal string Sid = "S-1-5-21-111-222-333-1001", Key = "Fixture", Host = "packages.example.invalid", Hash = new('A', 64);
        private string Source => name == "Custom" ? "Private" : "winget";
        private string Id => name == "Runtime" ? "Microsoft.VCRedist.2015+.x64" : "Fixture.Tool";
        private string Target => name == "BlockedVersion" ? "0.9" : "2.0";
        private string Type => name is "UnboundBurn" or "Runtime" ? "burn" : name == "VerificationExe" ? "exe" : "nullsoft";
        private string Product => Type == "burn" ? "NewBundle" : Type == "exe" ? "'{11111111-2222-3333-4444-555555555555}'" : "Fixture";
        private string Manifest => $"PackageIdentifier: {Id}\nPackageVersion: {Target}\nInstallers:\n" +
            $"- Architecture: x64\n  Scope: machine\n  InstallerType: {Type}\n  ProductCode: {Product}\n" +
            $"  ElevationRequirement: elevatesSelf\n  UpgradeBehavior: install\n  InstallerUrl: https://example.invalid/tool.exe\n  InstallerSha256: {Hash}\n";
        internal WinGetScopeGuard Guard() => new(Run, (id, version, _) => id == Id && version == Target && Source == "winget"
                ? Task.FromResult<string?>(Manifest) : throw new InvalidOperationException("Unexpected manifest key"),
            () => Sid, (_, _) => "machine", "x64", isAdministrator: () => false,
            readDisplayVersion: _ => "1.0", readCopyEvidence: _ => new WinGetCopyEvidence("1.0"),
            registrationExists: id => id == @"ARP\Machine\X64\" + Key);
        internal async Task<UpdateItem?> Scan()
        {
            var safety = new WinGetManifestSafetyService((id, version, _) =>
            {
                if (id != Id || version != Target || Source != "winget") throw new InvalidOperationException("Unexpected metadata");
                return Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
                    WinGetManifestSafetyService.ParseUpgradeSafety(Manifest), 0,
                    WinGetManifestSafetyService.ParseInstallerScope(Manifest), Manifest));
            }, _ => Guard(), (_, _) => "machine", "x64", () => false);
            var items = await new WinGetService(Run, safety).ScanAsync(false, default);
            return items.SingleOrDefault();
        }

        private static Task<ProcessResult> Reply(string text) => Task.FromResult(new ProcessResult(0, text, ""));
        internal Task<ProcessResult> Run(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            if (args is ["--version"]) return Reply(WinGetScopeGuard.ReviewedClient);
            if (args is ["source", "export", "--name", var src, "--disable-interactivity", "--nowarn"] && src == Source)
                return Reply(src == "winget"
                    ? """{"Arg":"https://cdn.winget.microsoft.com/cache","Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Name":"winget","TrustLevel":["Trusted","StoreOrigin"],"Type":"Microsoft.PreIndexed.Package"}"""
                    : $$"""{"Name":"Private","Type":"Microsoft.Rest","Arg":"https://{{Host}}","Identifier":"private-id","Data":"","TrustLevel":[]}""");
            if (args is ["list" or "upgrade", "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
            {
                var origin = args[0] == "list" && name == "InventoryConflict" ? "Private" : Source;
                var row = $"{"Fixture",-20}{Id,-38}{"1.0",-14}{Target,-14}{origin}\n";
                return Reply($"{"Name",-20}{"Id",-38}{"Version",-14}{"Available",-14}Source\n" + new string('-', 96) + "\n" +
                    row + (args[0] == "list" && name == "DuplicateCopy" ? row : ""));
            }
            if (name == "DuplicateCopy" && args is ["list", "--name", "Fixture", "--exact", "--source", "winget", "--details", "--disable-interactivity", "--nowarn"])
                return Reply(""); // Two inventory rows, no unique local choice.
            if (args is ["list", "--id", var requested, "--exact", "--source", var originName, ..] &&
                requested == Id && originName == Source && args.Contains("--details"))
                return Reply(name == "MissingDetails" ? "" :
                    $"Fixture [{Id}]\nVersion: 1.0\nLocal Identifier: ARP\\Machine\\X64\\{Key}\n" +
                    $"Installed Scope: machine\nInstalled Architecture: x64\nInstaller Type: exe\nOrigin Source: {Source}");
            if (args is ["show", "--id", var key, "--exact", "--source", var source, "--version", var target, ..] &&
                key == Id && source == Source && target == Target)
                return Reply($"Found Fixture [{Id}]\nVersion: {Target}\nInstaller:\n  Installer Type: exe\n" +
                    $"  Installer Url: https://example.invalid/setup.exe\n  Installer SHA256: {Hash}");
            if (args is ["upgrade", "--id", var package, "--exact", "--version", var version, "--source", var approvedSource, ..] &&
                package == Id && version == Target && approvedSource == Source)
            {
                Effects++;
                return Reply("simulated only");
            }
            Unexpected++;
            Console.WriteLine("UNEXPECTED " + name + " " + string.Join(" ", args));
            throw new InvalidOperationException("Unexpected operation: " + string.Join(" ", args));
        }
    }
}
