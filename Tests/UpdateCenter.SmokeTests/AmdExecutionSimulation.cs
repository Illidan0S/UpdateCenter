using UpdateCenter.Services;
using static RunnerWaitTests;

// Test-only protocol. No AMD command line or interpretation of vendor exit codes.
internal static class AmdExecutionSimulation
{
    private const string Package = @"C:\QA\AMD\amd_chipset_software_8.11.26.148.exe";
    private const string Sha256 = "0283908061C66544757E3D395AB6BE1A4509DEF6529BD28DDBE79430D5DFEE65";
    private static readonly AmdReadiness Ready = new(Package, Package, Sha256,
        SignatureValid: true, CatalogsValid: true, Consent: true, EulaAccepted: true,
        BackupVerified: true, RestorePointVerified: true, RebootPending: false,
        AcPower: true, UacGranted: true, OtherComponentsExcluded: true, IdentityRechecked: true);

    private enum Outcome { Blocked, Timeout, Failed, AwaitingReboot, Unverified, Partial, SimulatedOnly }
    private sealed record FakeExit(int? Code = 0, bool RequestsReboot = false);

    private sealed class FakeSession(AmdBundlePlan approved)
    {
        private readonly AmdBundleTarget[] accepted = approved.Targets.ToArray();
        private bool consumed;
        public int Calls { get; private set; }
        public int Reads { get; private set; }

        public Outcome Dispatch(AmdBundlePlan plan, AmdReadiness lastCheck, FakeExit exit,
            IReadOnlyList<AmdReadback> rows, IReadOnlyList<AmdBundleTarget>? backup = null)
        {
            if (consumed) return Outcome.Blocked;
            consumed = true;
            bool sameScope = plan.Revision == approved.Revision && plan.Source == approved.Source
                && plan.CheckedAt == approved.CheckedAt && accepted.SequenceEqual(plan.Targets)
                && lastCheck.ApprovedPath == Package;
            var evidence = lastCheck with
            {
                Consent = lastCheck.Consent && sameScope,
                BackupVerified = lastCheck.BackupVerified && (backup ?? accepted).SequenceEqual(plan.Targets)
            };
            // Only here can a deliberately missing vendor contract feed a synthetic result.
            if (plan.CanInstall || AmdBundleGate.Blockers(plan, evidence, approved.CheckedAt) != AmdBlocker.Contract)
                return Outcome.Blocked;

            Calls++;
            if (exit.Code is null) return Outcome.Timeout;
            if (exit.RequestsReboot) return Outcome.AwaitingReboot;
            if (exit.Code != 0) return Outcome.Failed;
            Reads++;
            return AmdBundleGate.Readback(plan, rows) switch
            {
                AmdReadbackState.Verified => Outcome.SimulatedOnly,
                AmdReadbackState.Partial => Outcome.Partial,
                _ => Outcome.Unverified
            };
        }
    }

    internal static void Run()
    {
        var plan = AmdBundleTests.PrePlan();
        Check(!plan.CanInstall && AmdBundleGate.Blockers(plan, Ready, plan.CheckedAt) == AmdBlocker.Contract,
            "D20 complete fixture must still leave the physical contract blocked");
        var psp = plan.Targets.Single(t => t.Target == "5.53.0.0");
        var ppm = plan.Targets.Single(t => t.Target == "8.0.0.66");
        Check(AmdBundleGate.Blockers(plan,Ready,plan.CheckedAt.AddMinutes(15)).HasFlag(AmdBlocker.Stale) &&
            AmdBundleGate.Blockers(plan with { Targets=[psp,psp] },Ready,plan.CheckedAt).HasFlag(AmdBlocker.Scope) &&
            AmdBundleGate.Blockers(plan with { Targets=[psp,ppm with { TargetInfHash=psp.TargetInfHash }] },
                Ready,plan.CheckedAt).HasFlag(AmdBlocker.Scope),"Expired or substituted target");
        foreach (var invalid in new[]{@"\\server\share\"+AmdBundleGate.FileName,
            @"C:\a\..\"+AmdBundleGate.FileName, Package+":hidden", @"C:\QA\AMD\other.exe"})
            Check(AmdBundleGate.Blockers(plan,Ready with { ApprovedPath=invalid,CurrentPath=invalid },
                plan.CheckedAt).HasFlag(AmdBlocker.Image),"Invalid approved path");
        var security = new AmdReadback(psp.Key, psp.DeviceId, psp.HardwareId, "5.53.0.0",
            "30694ABABEEFCA3C55F7FB3188E9FCBE86B5A88C52ECC2568FAB2CE47F04CA49", true, true, true, true);
        var provisioning = new AmdReadback(ppm.Key, ppm.DeviceId, ppm.HardwareId, "8.0.0.66",
            "F67CB6C7580E86228C77D4E1A5C9105D1A3F7E7C36688122763B6661B80B3096", true, true, true, true);
        AmdReadback[] post = [provisioning, security];

        void Reject(string reason, AmdReadiness final, AmdBundlePlan? changed = null,
            IReadOnlyList<AmdBundleTarget>? backup = null)
        {
            var fake = new FakeSession(plan);
            Check(fake.Dispatch(changed ?? plan, final, new(), post, backup) == Outcome.Blocked
                && fake.Calls == 0 && fake.Reads == 0, "D20 must stop before simulated dispatch for " + reason);
        }

        Reject("consent", Ready with { Consent = false });
        Reject("another revision", Ready, plan with { Revision = "8.11.26.149" });
        Reject("different targets", Ready, plan with { Targets = [psp] }, [psp]);
        Reject("different instance", Ready, plan with { Targets = [psp, ppm with { DeviceId = @"ACPI\AMDI0052\OTHER" }] });
        Reject("EULA", Ready with { EulaAccepted = false });
        Reject("additional components", Ready with { OtherComponentsExcluded = false });
        Reject("denied elevation", Ready with { UacGranted = false });
        Reject("unverified backup", Ready with { BackupVerified = false });
        Reject("missing PPM backup", Ready, backup: [psp]);
        Reject("wrong original INF in backup", Ready, backup: plan.Targets.Select(t => t with { InfHash = t.TargetInfHash }).ToArray());
        Reject("restore point", Ready with { RestorePointVerified = false });
        Reject("power", Ready with { AcPower = false });
        Reject("pending reboot", Ready with { RebootPending = true });
        Reject("changed package path", Ready with { CurrentPath = Package.Replace("QA", "Other") });
        Reject("changed package bytes", Ready with { Sha256 = new string('A', 64) });
        Reject("lost signature", Ready with { SignatureValid = false });
        Reject("untrusted catalog", Ready with { CatalogsValid = false });
        Reject("stale identity", Ready with { IdentityRechecked = false });

        void Simulate(FakeExit exit, IReadOnlyList<AmdReadback> rows, Outcome expected, int reads)
        {
            var fake = new FakeSession(plan);
            Check(fake.Dispatch(plan, Ready, exit, rows) == expected && fake.Calls == 1 && fake.Reads == reads,
                "D20 simulated outcome " + expected);
            Check(fake.Dispatch(plan, Ready, new(), post) == Outcome.Blocked && fake.Calls == 1 && fake.Reads == reads,
                "D20 no automatic retry or reuse of consent after " + expected);
        }

        Simulate(new(Code: null), post, Outcome.Timeout, 0);
        Simulate(new(71), post, Outcome.Failed, 0);
        Simulate(new(RequestsReboot: true), post, Outcome.AwaitingReboot, 0);
        Simulate(new(17, true), post, Outcome.AwaitingReboot, 0);
        Simulate(new(), [], Outcome.Unverified, 1);
        var oldPsp = security with { Version = "5.44.0.0", InfHash = psp.InfHash };
        var oldPpm = provisioning with { Version = "8.0.0.62", InfHash = ppm.InfHash };
        Simulate(new(), [oldPsp, oldPpm], Outcome.Unverified, 1);
        Simulate(new(), [security, oldPpm], Outcome.Partial, 1);
        Simulate(new(), post, Outcome.SimulatedOnly, 1);

        void Incomplete(string reason, params AmdReadback[] rows) =>
            Check(AmdBundleGate.Readback(plan, rows) != AmdReadbackState.Verified, "D20 invalid readback " + reason);

        Incomplete("missing target", security);
        Incomplete("duplicate instead of PPM", security, security);
        Incomplete("instance", provisioning, security with { DeviceId = security.DeviceId + "2" });
        Incomplete("hardware", provisioning, security with { HardwareId = ppm.HardwareId });
        Incomplete("version", provisioning, security with { Version = "5.53.0.1" });
        Incomplete("INF", provisioning, security with { InfHash = psp.InfHash });
        Incomplete("signature", provisioning, security with { Signed = false });
        Incomplete("PnP health", provisioning, security with { Healthy = false });
        Incomplete("catalog", provisioning, security with { CatalogValid = false });
        Incomplete("PPKG despite correct INF", security, provisioning with { ProvisioningVerified = false });
        Console.WriteLine("PASS simulation only · contract OFF, scope/consent/backup, restore, UAC, power, reboot, timeouts, failure, partial readback and PPKG");
    }
}
