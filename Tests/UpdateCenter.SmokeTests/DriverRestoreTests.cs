using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverRestoreTests
{
    private const string Hardware = @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086";
    private const string Instance = Hardware + @"&REV_1A\TEST";
    private const string Old = "23.60.0.10", Current = "24.90.0.3";
    private static readonly string Hash = new('A', 64);
    private static readonly DriverBackupInfo Backup = new(Guid.NewGuid(), DateTime.UtcNow, Instance, Hardware,
        "Intel Wi-Fi", Old, "oem1.inf", Hash, Current);

    private static DriverInventoryItem Device(string version = Current) => new()
    {
        DeviceId = Instance, HardwareIds = [Hardware], DeviceClass = "Net", DeviceName = Backup.DeviceName, Provider = "Intel",
        InstalledVersion = version, InfName = version == Old ? "oem77.inf" : "oem2.inf",
        IsSigned = true, DeviceErrorCode = version == Old ? 0 : 10
    };

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private sealed class Simulation
    {
        internal IReadOnlyList<DriverInventoryItem> Before = [Device()];
        internal IReadOnlyList<DriverInventoryItem>? AtBind;
        internal IReadOnlyList<DriverInventoryItem> After = [Device(Old)];
        internal Func<string, string?> ReadHash = name => name switch
        {
            "oem77.inf" => Hash, "oem2.inf" => IntelWifiProfile.ActiveInfHash, _ => null
        };
        internal bool Reboot, FailBind, FailReadback, OemConflict, LinkDown;
        internal int Scans, Stages, Binds;
        internal Action? WhileStaging, AfterBind;

        internal DriverRestoreResult Run(DriverBackupInfo? info = null, string observed = Current, CancellationToken token = default)
        {
            return DriverRestoreEngine.Run(info ?? Backup, observed, token, ct =>
            {
                ct.ThrowIfCancellationRequested();
                Scans++;
                if (Binds == 0) return Stages == 0 ? Before : AtBind ?? Before;
                if (FailReadback) throw new IOException("Simulated unavailable inventory");
                return After;
            }, name => ReadHash(name), (staged, beforeBind) =>
            {
                Stages++;
                staged("oem77.inf");
                WhileStaging?.Invoke();
                beforeBind();
                Binds++;
                if (FailBind) throw new InvalidOperationException("Simulated Windows rejection");
                AfterBind?.Invoke();
                return Reboot;
            }, _ => { if (OemConflict) throw new InvalidOperationException("OEM conflict"); }, _ => !LinkDown);
        }
    }

    private static void Realtek()
    {
        const string hw = RealtekEthernetProfile.Hardware;
        const string from = RealtekEthernetProfile.OriginalVersion, to = RealtekEthernetProfile.Version;
        const string original = RealtekEthernetProfile.OriginalInfHash, target = RealtekEthernetProfile.InfHash;
        var info = new DriverBackupInfo(Guid.NewGuid(), DateTime.UtcNow, hw + @"\QA", hw,
            "Realtek Gaming 2.5GbE Family Controller", from, "oem216.inf", original, to);
        DriverInventoryItem Adapter(bool restored) => new()
        {
            DeviceId = info.DeviceId, HardwareIds = [hw], DeviceClass = "Net", DeviceName = info.DeviceName,
            Provider = RealtekEthernetProfile.Provider, InstalledVersion = restored ? from : to,
            InfName = restored ? "oem77.inf" : "oem12.inf", IsSigned = true, DeviceErrorCode = 0
        };
        Simulation Setup() => new()
        {
            Before = [Adapter(false)], After = [Adapter(true)],
            ReadHash = name => name switch { "oem12.inf" => target, "oem77.inf" => original, _ => null }
        };
        Check(DriverRestoreNative.RealtekPair(info.DeviceId, from, original) &&
            DriverRestoreNative.RealtekPair(info.DeviceId, to, target) &&
            !DriverRestoreNative.RealtekPair(info.DeviceId, from, target) &&
            !DriverRestoreNative.RealtekPair(info.DeviceId, to, original) &&
            !DriverRestoreNative.RealtekPair(hw[..^1] + @"4\QA", to, target), "Native Realtek pair mismatch");
        var s = Setup();
        Check(s.Run(info, to).Verified && s is { Binds: 1, Stages: 1 }, "Exact Realtek rollback not recognized");
        Check(DriverRestoreEngine.Observe(info, s.Before, s.ReadHash) == to &&
            DriverRestoreEngine.Observe(info, s.After, s.ReadHash) == from, "Wrong Realtek confirmation identity");
        s = Setup();
        s.Before = s.After;
        Check(s.Run(info, from).Verified && s.Stages == 0, "Already-active original reinstalled");
        foreach (var changed in new[]
        {
            info with { Version = "10.53.1111.2021" }, info with { InfSha256 = Hash },
            info with { TargetVersion = IntelWiredRelease.Version }, info with { HardwareId = hw[..^7] },
            info with { DeviceId = info.DeviceId + "other" }
        })
        {
            s = Setup();
            Check(!s.Run(changed, to).Verified && s.Stages == 0, "Wrong Realtek metadata reached staging");
        }
        foreach (var mutate in new Action<DriverInventoryItem>[]
        {
            d => d.Provider = "Intel", d => d.InstalledVersion = from, d => d.IsSigned = false,
            d => d.HardwareIds = [hw[..^1] + "4"], d => d.DeviceId += "other", d => d.InfName = "oem92.inf"
        })
        {
            s = Setup();
            mutate(s.Before.Single());
            Check(!s.Run(info, to).Verified && s.Stages == 0, "Wrong Realtek driver reached staging");
            s = Setup();
            var changed = Adapter(false);
            mutate(changed);
            s.AtBind = [changed];
            Check(!s.Run(info, to).Verified && s is { Stages: 1, Binds: 0 }, "Realtek drift reached binding");
        }
        s = Setup();
        var second = Adapter(false);
        second.HardwareIds = [hw.Replace("8125", "8168")];
        second.DeviceId = second.HardwareIds.Single() + @"\B";
        s.Before = [Adapter(false), second];
        Check(!s.Run(info, to).Verified && s.Stages == 0, "Another Realtek controller may be affected");
        s = Setup();
        s.After.Single().Provider = "Intel";
        Check(!s.Run(info, to).Verified, "Wrong Realtek postcheck provider");
        s = Setup();
        s.LinkDown = true;
        Check(!s.Run(info, to).Verified, "Realtek association mistaken for configured link");
        s = Setup();
        s.Reboot = true;
        Check(s.Run(info, to) is { Verified:false, RestartRequired:true }, "Realtek reboot signal lost");
        Console.WriteLine("PASS D11 simulated Realtek restore, paired digests, provider, second adapter veto, drift, link and restart");
    }

    internal static void Run()
    {
        Realtek();
        Check(DriverRecovery.ValidArgs([DriverRecovery.Mode, "it", "Chiaro", "Media"]) &&
            !DriverRecovery.ValidArgs([DriverRecovery.Mode, "it", "Chiaro", "Media", Backup.Id.ToString()]) &&
            !DriverRecovery.ValidArgs([DriverRecovery.Mode, "en", "../backup", "Grande"]), "Recovery arguments");
        bool substituted = false;
        try { DriverRestoreEngine.Observe(Backup, [Device()], _ => Hash); }
        catch (InvalidOperationException) { substituted = true; }
        Check(substituted, "Wrong target INF with the same version was accepted before consent");
        Check(DriverRestoreEngine.Observe(Backup, [Device()], _ => IntelWifiProfile.ActiveInfHash) == Current,
            "Expected device and INF not recognized");
        var calls = 0;
        DriverRestoreResult Attempt() { calls++; return new(true, false, "simulated"); }
        var active = true;
        Check(DriverRecovery.Authorize(Backup, Current, _ => false, () => true, Attempt) == null &&
            DriverRecovery.Authorize(Backup, Current, _ => { active = false; return true; }, () => active, Attempt) == null &&
            DriverRecovery.Authorize(Backup, Old, _ => throw new Exception(), () => true, Attempt) == null &&
            calls == 0, "Cancellation, disconnected session or original driver triggered a change");
        Check(DriverRecovery.Authorize(Backup, Current, _ => true, () => true, Attempt)?.Verified == true &&
            calls == 1, "Explicit recovery confirmation");
        var needsRestartDevice = Device();
        needsRestartDevice.DeviceErrorCode = 14;
        var needsRestart = new Simulation { Before = [needsRestartDevice] };
        Check(needsRestart.Run() is { Verified: false, RestartRequired: true } && needsRestart.Stages == 0,
            "Restart pending reached restore staging");
        needsRestart = new Simulation { AtBind = [needsRestartDevice] };
        Check(needsRestart.Run() is { Verified: false, RestartRequired: true } && needsRestart.Stages == 1 && needsRestart.Binds == 0,
            "Restart pending reached restore binding");
        var offline = new Simulation { LinkDown = true };
        Check(!offline.Run().Verified && offline.Binds == 1, "Disconnected restored adapter promoted");
        var extension = new Simulation { OemConflict = true };
        Check(!extension.Run().Verified && extension.Stages == 0, "Extension reached staging");
        extension.OemConflict = false;
        extension.WhileStaging = () => extension.OemConflict = true;
        Check(!extension.Run().Verified && extension.Binds == 0, "Extension changed before binding");
        var wrongHash = new Simulation { ReadHash = _ => Hash };
        Check(!wrongHash.Run().Verified && wrongHash.Stages == 0, "Wrong target before staging");
        var drift = new Simulation();
        drift.WhileStaging = () => drift.ReadHash = _ => Hash;
        Check(!drift.Run().Verified && drift.Binds == 0, "Target changed before binding");
        var sim = new Simulation();
        var result = sim.Run();
        Check(result is { Verified: true, RestartRequired: false } && sim is { Stages: 1, Binds: 1, Scans: 3 },
            "A malfunctioning adapter should recover once and its active signed INF should be verified, even if Windows renumbers it.");

        foreach (Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[]
        {
            d => d.Provider = "Other", d => d.DeviceId = Hardware + @"\DIFFERENT", d => d.HardwareIds = [],
            d => d.DeviceClass = "Firmware", d => d.DeviceClass = "Bluetooth", d => d.DeviceName = "Network BIOS",
            d => d.Quantity = 2, d => d.InstalledVersion = "26.0.0.1", d => d.IsSigned = false,
            d => d.InfName = "../other.inf", d => d.DeviceErrorCode = 45, d => d.DeviceErrorCode = null
        })
        {
            var device = Device();
            change(device);
            sim = new() { Before = [device] };
            Check(!sim.Run(observed: device.InstalledVersion).Verified && sim.Stages == 0, "Unsafe restore reached staging.");
            sim = new() { AtBind = [device] };
            Check(!sim.Run().Verified && sim is { Stages: 1, Binds: 0 }, "Device drift reached binding.");
        }
        foreach (var devices in new DriverInventoryItem[][] { [], [Device(), Device()] })
        {
            sim = new() { Before = devices };
            Check(!sim.Run().Verified && sim.Stages == 0, "Ambiguous or missing instance accepted.");
        }
        foreach (var info in new[]
        {
            Backup with { DeviceName = "Firmware" }, Backup with { Version = "99.0.0.0" },
            Backup with { InfSha256 = "bad" }, Backup with { TargetVersion = "24.90" }
        })
        {
            sim = new();
            Check(!sim.Run(info).Verified && sim.Stages == 0, "Invalid recovery metadata accepted.");
        }
        sim = new();
        Check(!sim.Run(observed: "23.90.0.4").Verified && sim.Stages == 0, "Operator did not confirm the observed version.");
        sim = new() { Before = [Device(Old)] };
        Check(sim.Run(observed: Old).Verified && sim.Stages == 0, "Healthy original driver should not be reinstalled.");
        sim.ReadHash = _ => null;
        Check(!sim.Run(observed: Old).Verified && sim.Stages == 0, "Unidentified original must not be overwritten.");

        using var early = new CancellationTokenSource();
        early.Cancel();
        sim = new();
        Check(!sim.Run(token: early.Token).Verified && sim.Scans == 0 && sim.Stages == 0, "Cancelled restore started.");
        using var pending = new CancellationTokenSource();
        sim = new() { WhileStaging = pending.Cancel };
        Check(!sim.Run(token: pending.Token).Verified && sim.Binds == 0, "Cancelled restore bound the driver.");
        using var late = new CancellationTokenSource();
        sim = new() { AfterBind = late.Cancel };
        Check(sim.Run(token: late.Token).Verified && sim.Binds == 1, "Late cancellation obscured the outcome.");

        foreach (Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[]
        {
            d => d.Provider = "Other", d => d.DeviceId = Hardware + @"\OTHER", d => d.Quantity = 2, d => d.IsSigned = false,
            d => d.InstalledVersion = Current, d => d.DeviceErrorCode = 10, d => d.DeviceErrorCode = null,
            d => d.HardwareIds = [], d => d.DeviceClass = "Firmware", d => d.InfName = "oem99.inf"
        })
        {
            var after = Device(Old);
            change(after);
            sim = new() { After = [after] };
            Check(sim.Run() is { Verified: false, RestartRequired: false } && sim.Binds == 1,
                "Unverified active driver reported as restored.");
        }
        sim = new() { ReadHash = _ => new string('B', 64) };
        Check(!sim.Run().Verified, "Wrong INF digest accepted.");
        sim = new() { Reboot = true, FailReadback = true };
        Check(sim.Run() is { Verified: false, RestartRequired: true } && sim.Binds == 1, "Reboot signal lost.");
        sim = new() { Reboot = true };
        Check(sim.Run() is { Verified: false, RestartRequired: true }, "Premature success before reboot.");
        var restarting = Device(Old);
        restarting.DeviceErrorCode = 14;
        sim = new() { After = [restarting] };
        Check(sim.Run() is { Verified: false, RestartRequired: true }, "PnP restart code ignored.");
        sim = new() { FailBind = true };
        var failed = sim.Run();
        sim = new() { FailReadback = true };
        var unknown = sim.Run();
        Check(!failed.Verified && !unknown.Verified && failed.Message != unknown.Message && sim.Binds == 1,
            "Native rejection and inconclusive readback must be distinct, with no automatic retry.");

        const string inf = @"C:\Windows\INF\oem77.inf";
        const ulong version = (23ul << 48) | (60ul << 32) | 10ul;
        Check(DriverRestoreNative.MatchesCandidate(inf, inf, Old, version, false) &&
            !DriverRestoreNative.MatchesCandidate(inf, inf, Old, version, true) &&
            !DriverRestoreNative.MatchesCandidate(inf, inf, Old, version + 1, false) &&
            !DriverRestoreNative.MatchesCandidate(inf, @"D:\oem77.inf", Old, version, false),
            "Only one compatible node from the exact published INF and saved version may be bound.");
        Console.WriteLine("PASS recovery consent, instance and digest, staging vetoes, one simulated binding, verified/pending/unconfirmed outcomes");
    }
}
