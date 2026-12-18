using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M1IdentityTests
{
    internal static async Task RunAsync()
    {
        await PortableScanRejectsIdentityChangedDuringBinding();
        Console.WriteLine("PASS PortableScanRejectsIdentityChangedDuringBinding");
        await PortableConsentRejectsRescannedLocation();
        Console.WriteLine("PASS PortableConsentRejectsRescannedLocation");
        await PortablePreflightRejectsChangedInstalledVersion();
        Console.WriteLine("PASS PortablePreflightRejectsChangedInstalledVersion");
        await PortableDispatchRejectsChangedFileAfterPreflight();
        Console.WriteLine("PASS PortableDispatchRejectsChangedFileAfterPreflight");
    }

    private static async Task PortableScanRejectsIdentityChangedDuringBinding()
    {
        var fixture = new WinGetPortableTests.Fixture(zip: false);
        var stable = await fixture.PrepareAsync();
        Check(stable?.Portable is not null, "The unchanged scan identity did not bind.");

        var observations = 0;
        var changed = await fixture.PrepareAsync(identity =>
        {
            observations++;
            Check(identity.LocalId == stable!.LocalId && identity.Version == fixture.ScanItem.InstalledVersion,
                "The scan did not initially observe the same registration and version.");
            fixture.CliOrigin = "\nOrigin Source: another-source";
        });
        Check(observations == 1 && changed is null && fixture.Dispatches.Count == 0,
            "The scan bound an installation whose origin changed during the same observation.");
    }

    private static async Task PortableConsentRejectsRescannedLocation()
    {
        var fixture = new WinGetPortableTests.Fixture(zip: false);
        var approved = await ScanSnapshotAsync(fixture);
        var canonical = UnifiedConsentGate.Canonical(approved);
        var gate = Approve(approved);
        var original = approved.Items.Single().ToPlanItem().WinGetBinding!;

        fixture.Location += "Moved";
        var rescan = await ScanSnapshotAsync(fixture);
        var moved = rescan.Items.Single().ToPlanItem().WinGetBinding!;
        Check(moved == (original with { Portable = original.Portable! with { InstallLocation = fixture.Location } }),
            "The rescan must offer the same package and registration with a different Portable location.");
        Check(UnifiedConsentGate.Canonical(approved) == canonical &&
            approved.Items.Single().ToPlanItem().WinGetBinding == original,
            "Changing the scan item also changed the approved snapshot.");
        ExpectConsentRejection(gate, rescan);
        ExpectConsentRejection(gate, approved);
        Approve(rescan).Consume(0, rescan);
        Check(fixture.Dispatches.Count == 0, "Comparing consent snapshots reached the command boundary.");
    }

    private static async Task PortablePreflightRejectsChangedInstalledVersion()
    {
        var fixture = new WinGetPortableTests.Fixture(zip: false);
        var approved = await ScanSnapshotAsync(fixture);
        Approve(approved).Consume(0, approved);
        var plan = approved.Items.Single().ToPlanItem();
        Check(await fixture.Guard.ValidateAsync(plan) is null, "The exact approved installation failed preflight.");

        fixture.InstalledVersion = "1.1";
        var phases = new List<string>();
        var rejected = fixture.Upgrade(plan, phases.Add);
        Check(!rejected.Success && rejected.PreflightRejected && fixture.Dispatches.Count == 0 &&
            phases.SequenceEqual(new[] { "winget-preflight" }),
            "A changed installed version passed preflight or reached the installer phase.");
        Check(plan.InstalledVersion == "1.0" && plan.AvailableVersion == "2.0",
            "Preflight changed the approved version pair.");
    }

    private static async Task PortableDispatchRejectsChangedFileAfterPreflight()
    {
        var fixture = new WinGetPortableTests.Fixture(zip: true);
        var approved = await ScanSnapshotAsync(fixture);
        Approve(approved).Consume(0, approved);
        var plan = approved.Items.Single().ToPlanItem();
        var phases = new List<string>();
        var stable = fixture.Upgrade(plan, phases.Add);
        Check(stable.Success && !stable.PreflightRejected &&
            phases.SequenceEqual(new[] { "winget-preflight", "winget-installer" }) && fixture.Dispatches.Count == 1,
            "The unchanged approved Portable did not reach exactly one simulated dispatch.");
        Check(fixture.Dispatches.Single().SequenceEqual(WinGetService.BuildOperationArguments(plan, silent: true)),
            "The simulated dispatch did not receive the approved constrained arguments.");

        phases.Clear();
        fixture.Dispatches.Clear();
        Approve(approved).Consume(0, approved);
        var rejected = fixture.Upgrade(plan, phase =>
        {
            phases.Add(phase);
            if (phase == "winget-installer") fixture.FileHash = new string('B', 64);
        });
        Check(phases.SequenceEqual(new[] { "winget-preflight", "winget-installer" }) &&
            fixture.FileHash != plan.WinGetBinding!.Portable!.InstalledFileSha256,
            "The ZIP executable replacement did not occur after successful preflight.");
        Check(!rejected.Success && rejected.PreflightRejected && fixture.Dispatches.Count == 0,
            "Replacing the Portable file after preflight reached the simulated installer command.");
    }

    private static async Task<RunnerPlanSnapshot> ScanSnapshotAsync(WinGetPortableTests.Fixture fixture)
    {
        var binding = await fixture.PrepareAsync();
        Check(binding?.Portable is not null, "The synthetic scan did not bind the Portable installation.");
        fixture.ScanItem.WinGetBinding = binding;
        return RunnerPlanSnapshot.Create(new UpdatePlan
        {
            SilentSoftwareInstall = true,
            Items = [ElevatedUpdateRunner.ToPlanItem(fixture.ScanItem)]
        }, requireAdministrator: false);
    }

    private static UnifiedConsentGate Approve(RunnerPlanSnapshot snapshot)
    {
        var gate = new UnifiedConsentGate([snapshot]);
        var progress = 0;
        Check(gate.Confirm(plans => UnifiedConsentGate.Canonical(plans.Single()) == UnifiedConsentGate.Canonical(snapshot),
            () => progress++, () => true) && progress == 1,
            "The unchanged snapshot did not pass the consent gate.");
        return gate;
    }

    private static void ExpectConsentRejection(UnifiedConsentGate gate, RunnerPlanSnapshot candidate)
    {
        try { gate.Consume(0, candidate); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Consent was used after the installation snapshot changed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
