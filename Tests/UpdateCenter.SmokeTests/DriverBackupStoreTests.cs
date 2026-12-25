using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverBackupStoreTests
{
    private const string Hardware = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
    private const string PreviousInf = """
        [Version]
        Signature="$Windows NT$"
        Class=Net
        ClassGUID={4d36e972-e325-11ce-bfc1-08002be10318}
        CatalogFile=adapter.cat
        DriverVer=07/01/2026,24.80.0.2
        [SourceDisksFiles]
        adapter.sys=1
        helper.dll=1
        [Model.NTamd64]
        %name%=install,PCI\VEN_8086&DEV_2725&SUBSYS_00208086
        """;
    private static readonly string Active = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(PreviousInf)));

    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Isolated data required");
        string scratch = Path.Combine(AppPaths.DataDirectory, "D9-store", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new Exception("Test SID unavailable");
        var device = new DriverInventoryItem
        {
            DeviceName = "QA Intel", Provider = "Intel", DeviceId = Hardware + @"\INSTANCE", HardwareIds = [Hardware],
            DeviceClass = "Net", DeviceErrorCode = 0, IsSigned = true, InstalledVersion = "24.80.0.2", InfName = "oem8.inf"
        };
        var plan = new PlanItem
        {
            Kind = "Driver", Vendor = "Intel", DriverInstallMode = DriverInstallModes.OfficialInfPackage,
            DriverPackageType = IntelWifiProfile.Kind, DriverDeviceId = device.DeviceId, CompatibleHardwareIds = [Hardware],
            InstalledVersion = device.InstalledVersion, AvailableVersion = "24.90.0.3"
        };

        int exports = 0, memberships = 0;
        Action<string>? change = null;
        string? active = Active, fail = null;
        DriverBackupStore Store(string folder) => new(Path.Combine(scratch, folder), owner,
            name => name == "oem8.inf" ? active : null,
            (name, destination, token) =>
            {
                Check(name == "oem8.inf" && Path.GetFullPath(destination).StartsWith(scratch + "\\", StringComparison.Ordinal),
                    "Export of an unexpected driver or to a non-isolated directory");
                exports++;
                var package = Directory.CreateDirectory(Path.Combine(destination, "adapter.inf_amd64_qa")).FullName;
                File.WriteAllText(Path.Combine(package, "adapter.inf"), PreviousInf);
                File.WriteAllText(Path.Combine(package, "adapter.cat"), "fake catalog");
                File.WriteAllText(Path.Combine(package, "adapter.sys"), "fake binary");
                File.WriteAllText(Path.Combine(package, "helper.dll"), "fake helper");
                change?.Invoke(package);
            },
            (catalog, member) =>
            {
                Check(Path.GetFileName(catalog) == "adapter.cat", "Wrong CAT");
                memberships++;
                return Path.GetFileName(member.Name) == fail ? null : "QA signer";
            });

        var store = Store("private");
        DriverBackupLease Capture() => store.Capture(plan, device, default);
        Check(store.List().Count == 0, "Empty store");
        DriverBackupInfo saved;
        string inf;
        using (var lease = Capture())
        {
            saved = lease.Info;
            inf = lease.InfPath;
            Check(exports == 1 && memberships == 3 && saved.InfSha256 == Active &&
                saved.InfName == device.InfName && saved.Version == plan.InstalledVersion && saved.DeviceId == device.DeviceId &&
                saved.TargetVersion == plan.AvailableVersion && saved.HardwareId == Hardware && saved.CreatedUtc.Kind == DateTimeKind.Utc &&
                Path.GetFileName(inf) == "adapter.inf", "Export metadata or verification incomplete");
            Reject(() => File.AppendAllText(inf, "modified"));
            Reject(() => File.Delete(Path.ChangeExtension(inf, ".cat")));
        }
        active = null; // An update may have replaced the active INF before recovery.
        using (var lease = Store("private").Open(saved.Id, default))
        {
            Check(memberships == 6 && lease.Info == saved && lease.InfPath == inf, "Persisted backup did not revalidate");
            Reject(() => File.AppendAllText(Path.ChangeExtension(inf, ".sys"), "modified"));
        }
        Check(store.List().Single() == saved, "Backup index");
        Reject(() => Capture().Dispose());
        Check(exports == 1, "Export attempted with no active hash");
        active = Active;
        using (var second = Capture()) Check(second.Info.Id != saved.Id && second.InfPath != inf, "Overwrote first export");
        Check(store.List().Count == 2, "Distinct backups required");
        string folder = Path.Combine(scratch, "private", saved.Id.ToString("N"));
        var immutable = Directory.GetFiles(folder, "manifest-*.json").Single();
        Reject(() => File.AppendAllText(immutable, "modified"));
        fail = "helper.dll";
        Reject(() => store.Open(saved.Id, default).Dispose());
        fail = null;
        File.AppendAllText(Path.ChangeExtension(inf, ".sys"), "modified");
        Reject(() => store.Open(saved.Id, default).Dispose());
        Reject(() => store.Open(Guid.Empty, default).Dispose());
        Reject(() => store.Open(Guid.NewGuid(), default).Dispose());
        var otherFolder = Path.Combine(scratch, "private", store.List().Single(b => b.Id != saved.Id).Id.ToString("N"));
        string other = Directory.GetFiles(otherFolder, "manifest-*.json").Single();
        File.Delete(other);
        File.Copy(immutable, Path.Combine(otherFolder, Path.GetFileName(immutable)));
        Check(store.List().Single() == saved, "A foreign manifest was listed");
        Console.WriteLine("PASS D9 private export, retained file locks, unique GUID, persistent verified reopen, revoked or modified members");

        store = Store("rejected");
        int before = exports;
        device.InfName = @"..\oem8.inf";
        Reject(() => Capture().Dispose());
        device.InfName = "netwtw6e.inf";
        Reject(() => Capture().Dispose());
        device.InfName = "oem8.inf";
        plan.DriverPackageType = IntelConnectivity.Bluetooth;
        Reject(() => Capture().Dispose());
        plan.DriverPackageType = IntelWifiProfile.Kind;
        plan.DriverDeviceId += "x";
        Reject(() => Capture().Dispose());
        plan.DriverDeviceId = device.DeviceId;
        try { store.Capture(plan, device, new(true)).Dispose(); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Check(exports == before, "Invalid identity or cancellation reached export");
        Directory.CreateDirectory(Path.Combine(scratch, "untrusted"));
        Reject(() => Store("untrusted").Capture(plan, device, default).Dispose());
        Check(exports == before, "Precreated permissive root was used");

        change = _ => throw new IOException("Synthetic failed export");
        Reject(() => Capture().Dispose());
        Check(!Directory.EnumerateFileSystemEntries(Path.Combine(scratch, "rejected")).Any(), "Discard failed for interrupted export");

        foreach (var mutate in new Action<string>[]
        {
            p => File.WriteAllText(Path.Combine(p,"other.inf"), PreviousInf),
            p => File.WriteAllText(Path.Combine(p,"other.cat"), "other"),
            p => File.WriteAllText(Path.Combine(p,"helper.exe"), "not permitted"),
            p => File.Delete(Path.Combine(p,"adapter.sys")),
            p => File.Delete(Path.Combine(p,"helper.dll")),
            p => File.Move(Path.Combine(p,"adapter.cat"), Path.Combine(p,"wrong.cat")),
            p => File.AppendAllText(Path.Combine(p,"adapter.inf"), "different"),
            p => Directory.CreateDirectory(Path.Combine(p,"a","b","c","d","e","f","g")),
            p => { if (!CreateHardLink(Path.Combine(p, "link.sys"), Path.Combine(p, "adapter.sys"), 0))
                       throw new Exception("Could not create isolated hard link fixture"); },
            p => File.WriteAllText(Path.Combine(p,"adapter.sys:extra.exe"), "unexpected alternate data"),
            _ => active = new string('B',64)
        })
        {
            change = mutate;
            active = Active;
            Reject(() => Capture().Dispose());
            Check(store.List().Count == 0, "A failed capture was published");
        }
        change = null;
        foreach (var member in new[] { "adapter.inf", "adapter.sys", "helper.dll" })
        {
            fail = member;
            Reject(() => Capture().Dispose());
            Check(store.List().Count == 0, "Unsigned backup was published");
        }
        fail = null;
        active = Active;
        const string wired = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086";
        plan.DriverPackageType = IntelConnectivity.Ethernet;
        plan.DriverDeviceId = device.DeviceId = wired + @"\INSTANCE";
        plan.CompatibleHardwareIds = device.HardwareIds = [wired];
        plan.AvailableVersion = IntelWiredRelease.Version;
        plan.InstalledVersion = device.InstalledVersion = "1.0.0.1";
        change = p =>
        {
            string body = PreviousInf.Replace("24.80.0.2", device.InstalledVersion).Replace(Hardware, wired);
            File.WriteAllText(Path.Combine(p, "adapter.inf"), body);
        };
        active = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            PreviousInf.Replace("24.80.0.2", device.InstalledVersion).Replace(Hardware, wired))));
        // Exercise the full hand-off with real isolated storage, simulated export,
        // signer, inventory and native effects. The new store only has the on-disk files.
        var sent = DriverExperiment.WithBackup(plan, () => device, () => {}, _ => Capture(), _ => active,
            () => () => {}, () => {}, recheck =>
            {
                recheck();
                device.InstalledVersion = plan.AvailableVersion;
                device.InfName = "oem9.inf";
                return true;
            }, default);
        var reopened = Store("rejected");
        using var wiredBackup = reopened.Open(reopened.List().Single().Id, default);
        var info = wiredBackup.Info;
        string? ReadInf(string name) => name == "oem9.inf" ? IntelWiredRelease.InfHash : active;
        var observed = DriverRestoreEngine.Observe(info, [device], ReadInf);
        int binds = 0;
        var result = DriverRecovery.Authorize(info, observed, _ => true, () => true,
            () => DriverRestoreEngine.Run(info, observed, default, _ => [device], ReadInf, (staged, check) =>
            {
                staged("oem11.inf");
                check();
                binds++;
                device.InstalledVersion = info.Version;
                device.InfName = "oem11.inf";
                return false;
            }, _ => {}, _ => true));
        Check(sent && info.HardwareId == wired && result?.Verified == true && binds == 1,
            "Ethernet backup and recovery hand-off");
        Console.WriteLine("PASS D9 simulated Ethernet update, persistent backup reopen and one verified simulated restore");
        Console.WriteLine("PASS D9 Ethernet, failed export cleanup, immutable manifest, alternate data streams");
        Console.WriteLine("PASS D9 pre-export guards, unsafe root, cancellation, incomplete export, CAT binding, hard links and no partial publication");

        // The OEM bytes are not test inputs. A simulated exporter must be reached
        // only for the pinned original and must never publish a substituted INF.
        store = Store("realtek");
        plan.Vendor = device.Provider = RealtekEthernetProfile.Provider;
        plan.DriverPackageType = RealtekEthernetProfile.Kind;
        plan.DriverDeviceId = device.DeviceId = RealtekEthernetProfile.Hardware + @"\INSTANCE";
        plan.CompatibleHardwareIds = device.HardwareIds = [RealtekEthernetProfile.Hardware];
        plan.InstalledVersion = device.InstalledVersion = RealtekEthernetProfile.OriginalVersion;
        plan.AvailableVersion = RealtekEthernetProfile.Version;
        device.DeviceName = "Realtek Gaming 2.5GbE Family Controller";
        device.InfName = "oem8.inf";
        change = null;
        before = exports;
        active = Active;
        Reject(() => Capture().Dispose());
        active = RealtekEthernetProfile.OriginalInfHash;
        device.Provider = "Intel";
        Reject(() => Capture().Dispose());
        device.Provider = RealtekEthernetProfile.Provider;
        plan.DriverPackageType = IntelConnectivity.Ethernet;
        Reject(() => Capture().Dispose());
        plan.DriverPackageType = RealtekEthernetProfile.Kind;
        plan.InstalledVersion = device.InstalledVersion = "10.53.1111.2021";
        Reject(() => Capture().Dispose());
        plan.InstalledVersion = device.InstalledVersion = RealtekEthernetProfile.OriginalVersion;
        Check(exports == before, "Wrong Realtek provider, package, version or hash reached export");
        Reject(() => Capture().Dispose());
        Check(exports == before + 1 && store.List().Count == 0, "Pinned Realtek backup blocked before export or accepted switched INF");
        // Exercise the OEM completeness parser separately, without relaxing the
        // exact source digest or claiming this synthetic INF can be restored.
        var synthetic = Path.Combine(scratch, "rt640x64.inf");
        File.WriteAllText(synthetic, PreviousInf.Replace("24.80.0.2", "10.054.1111.2021")
            .Replace(Hardware, RealtekEthernetProfile.Hardware).Replace("adapter.sys=1", "adapter.sys=1,,"));
        using var sample = File.OpenRead(synthetic);
        using var sys = File.Create(Path.Combine(scratch, "adapter.sys"));
        using var helper = File.Create(Path.Combine(scratch, "helper.dll"));
        DriverBackupStore.CheckInf(sample, plan.InstalledVersion, "adapter.cat", [sys, helper], true);
        sample.Position = 0;
        Reject(() => DriverBackupStore.CheckInf(sample, plan.InstalledVersion, "adapter.cat", [sys, helper], false));
        sample.Position = 0;
        Reject(() => DriverBackupStore.CheckInf(sample, "10.55.1111.2021", "adapter.cat", [sys, helper], true));
        Console.WriteLine("PASS D11 exact Realtek source required, simulated export rejects substitute, padded version parser");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { return; }
        throw new Exception("Unsafe backup accepted");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}
