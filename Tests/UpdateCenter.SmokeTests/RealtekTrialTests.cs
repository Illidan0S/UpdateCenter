using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using R = UpdateCenter.Services.RealtekEthernetProfile;

internal static class RealtekTrialTests
{
    private static void Check(bool state, string error)
    {
        if (!state) throw new InvalidOperationException(error);
    }

    private static DriverInventoryItem Adapter() => new()
    {
        DeviceName = R.Name + " #2", DeviceId = R.Hardware + @"\SYNTHETIC", Provider = "Realtek",
        HardwareIds = [R.Hardware, R.Hardware[..37], @"PCI\VEN_10EC&DEV_8125&CC_020000"],
        CompatibleIds = [@"PCI\VEN_10EC&DEV_8125&REV_05", @"PCI\VEN_10EC&CC_0200", @"PCI\CC_0200"],
        DeviceClass = "Net", DeviceErrorCode = 0, IsSigned = true,
        InstalledVersion = R.OriginalVersion, InfName = "oem216.inf"
    };

    private static OfficialDriverCatalog Catalog() => new()
    {
        CatalogVersion = R.Catalog, SchemaVersion = 1, Entries = [R.Entry()]
    };

    internal static async Task ProfileAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        var catalog = Catalog();
        var device = Adapter();
        string? digest = R.OriginalInfHash;
        IReadOnlyList<UpdateItem> Offers(int build = 26320, Architecture arch = Architecture.X64,
            DriverInventoryItem? other = null) =>
            OfficialDriverCatalogService.Evaluate(catalog, other == null ? [device] : [device, other],
                build, arch, default, _ => digest).Updates;
        Check(Offers() is [{ CanInstall:true, IsSelected:false }], "Missing exact Realtek trial offer");
        var offer = Offers().Single();
        var item = ElevatedUpdateRunner.ToPlanItem(offer);
        var conflict = Offers().Single();
        OfficialDriverPolicy.ResolveSources([conflict],
            [new UpdateItem { Id="wua-test", Name="WUA", Kind=UpdateKind.Driver, WindowsDriverClass="Net", WindowsDriverHardwareId=R.Hardware }],
            [device], true);
        var unknown = Offers().Single();
        OfficialDriverPolicy.ResolveSources([unknown], [], [device], false);
        Check(!conflict.CanInstall && !unknown.CanInstall, "Bypassed Windows Update veto");
        Console.WriteLine("PASS Windows Update conflict and incomplete scan both veto the Realtek offer");
        Check(R.Matches(item) && OfficialDriverCatalogService.IsAuthorized(catalog, item, 26320, Architecture.X64),
            "Exact plan not authorized");
        Check(!OfficialDriverCatalogService.ValidFeedEntry(R.Entry()) &&
            !OfficialDriverCatalogService.IsOfficialUri("Realtek", R.Download), "Generalized the production feed");
        Check(Offers(26100).Count == 0 && Offers(26320,Architecture.Arm64).Count == 0 &&
            Offers(other:Adapter()).Count == 0, "Architecture, build or ambiguity ignored");
        digest = null;
        Check(Offers().Count == 0, "Offered despite unreadable OEM INF");
        digest = R.InfHash;
        Check(Offers().Count == 0, "Different OEM package of same version");
        digest = R.OriginalInfHash;
        foreach (Action<DriverInventoryItem> change in new Action<DriverInventoryItem>[]
        {
            d=>d.DeviceId=d.DeviceId.Replace("REV_05","REV_04"),
            d=>d.HardwareIds=[R.Hardware[..37]], d=>d.CompatibleIds.Add(R.Hardware.Replace("REV_05","REV_01")),
            d=>d.HardwareIds=[R.Hardware.Replace("7E161462","00001462")],
            d=>d.DeviceId=d.DeviceId.Replace("7E161462","00001462"), d=>d.DeviceClass="Bluetooth",
            d=>d.IsSigned=false, d=>d.InstalledVersion=R.Version, d=>d.InstalledVersion="10.54.1111.2020",
            d=>d.Provider="Intel", d=>d.InfName="net.inf", d=>d.DeviceErrorCode=14, d=>d.Quantity=2
        })
        {
            device = Adapter();
            change(device);
            Check(Offers().Count == 0, "Offered on wrong device, provider or version");
        }
        device = Adapter();
        foreach (Action<OfficialDriverCatalogEntry> change in new Action<OfficialDriverCatalogEntry>[]
        {
            e=>e.HardwareIds=[R.Hardware[..37]], e=>e.SignerSubjects=["Realtek"],
            e=>e.ReleasePageUrl+="&x=1", e=>e.DownloadUrl+="?other", e=>e.Version="99.0.0.0",
            e=>e.Sha256=R.InfHash, e=>e.ActiveInfSha256=R.Digest, e=>e.MinimumWindowsBuild=17763,
            e=>e.PackageType="zip-inf", e=>e.SourceName="Other", e=>e.Vendor="Intel"
        })
        {
            catalog=Catalog();
            change(catalog.Entries.Single());
            Check(Offers().Count==0 && !OfficialDriverCatalogService.IsAuthorized(catalog,item,26320,Architecture.X64),
                "Mutated entry allowed");
        }
        catalog=Catalog();
        catalog.CatalogVersion="intel-trial-v1";
        Check(Offers().Count==0 && !OfficialDriverCatalogService.IsAuthorized(catalog,item,26320,Architecture.X64),
            "Trial namespace confusion");
        foreach (Action<PlanItem> change in new Action<PlanItem>[]
        {
            a=>a.Vendor="Intel", a=>a.DriverDeviceId=R.Hardware[..37]+@"\SYNTHETIC",
            a=>a.ExpectedSignerSubjects.Add("Other"), a=>a.InstalledVersion="10.55.1111.2021",
            a=>a.ExpectedSha256=R.InfHash, a=>a.OfficialDownloadUrl=R.Page, a=>a.Name+=" Other"
        })
        {
            var altered = new RunnerPlanItem(item).ToPlanItem();
            change(altered);
            Check(!OfficialDriverCatalogService.IsAuthorized(Catalog(), altered, 26320, Architecture.X64),
                "Mutated plan authorized");
        }
        Check(R.AllowsSize(3124804, R.InfHash) && R.AllowsSize(3124804, R.OriginalInfHash) &&
            !R.AllowsSize(3124804, R.Digest) && !R.AllowsSize(4194305, R.InfHash), "Broad INF exception");
        OfficialDriverPackageService.ValidateInstalledDevice(item,[device]);
        var active=Adapter();
        active.InstalledVersion=R.Version;
        active.InfName="oem9.inf";
        UpdateVerificationResult Proof(bool? up=true, bool reboot=false) =>
            IntelDriverReport.Evaluate(item,"oem9.inf",reboot,[active],_=>R.InfHash,_=>up);
        Check(Proof().Verified && !Proof(false).Verified && !Proof(null).Verified &&
            Proof(true,true).Status == UpdateVerificationStatuses.PendingRestart, "Binding confused with operation");
        active.Provider="Intel";
        Check(!Proof().Verified, "Wrong provider after binding");
        active.Provider=R.Provider;
        var history = new HistoryEntry
        {
            Name=item.Name, Kind=item.Kind, Timestamp=DateTime.UtcNow.AddMinutes(-10),
            FromVersion=item.InstalledVersion, ToVersion=item.AvailableVersion, Result="Completed · verify",
            PendingVerificationPlan=item
        };
        Check(await DeferredDriverVerification.ReconcileAsync([history],()=>null,
            _=>Task.FromResult<IReadOnlyList<DriverInventoryItem>>([active]),_=>R.InfHash,default,_=>false)
            && history.PendingVerificationPlan==null && history.VerifiedLaterUtc==null, "Unbounded or false verification");
        Console.WriteLine("PASS Realtek exact board, revision, OEM digest, provider, OS, ambiguity, mutations, isolated feed and bounded verification");
    }

    // Only public CAB extracts. Never export from the machine or call the native installer.
    internal static void Files(string previous, string current, string reference)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        var root = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "D11-files")).FullName;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException();
        var adapter = Adapter();
        var offer = OfficialDriverCatalogService.Evaluate(Catalog(), [adapter], 26320, Architecture.X64,
            default, _ => R.OriginalInfHash).Updates.Single();
        var item = ElevatedUpdateRunner.ToPlanItem(offer);
        int exports = 0, verifications = 0, calls = 0, boundaries = 0;
        string? Read(string name) => name == adapter.InfName ? R.OriginalInfHash : null;
        DriverBackupStore Store() => new(Path.Combine(root,"private"), owner, Read, (name, destination, ct) =>
        {
            Check(name == adapter.InfName && destination.StartsWith(root + "\\", StringComparison.Ordinal), "Invalid export");
            exports++;
            foreach (var file in new[] { "rt640x64.inf","rt640x64.sys","rt640x64.cat" })
                File.Copy(Path.Combine(previous, file), Path.Combine(destination, file));
        }, (cat, member) =>
        {
            var signer = DriverInfTrust.VerifiedSubject(cat, member);
            Check(signer == R.Signer,"Unverified previous package member");
            verifications++;
            return signer;
        });

        var backup = Store();
        var receipt = DriverExperiment.WithBackup(item, () => adapter, () => { },
            d => backup.Capture(item,d,default), Read, () => () => { }, () => boundaries++, recheck =>
            {
                recheck();
                calls++;
                return backup.List().Single();
            }, default);
        Check(receipt.MatchesRealtek && exports==1 && calls==1 && boundaries==3 && verifications==2,
            "Previous driver backup/preflight");
        using (var recovered = Store().Open(receipt.Id, default))
        {
            Check(recovered.Info == receipt && verifications == 4, "Reopen did not verify both members");
            var installed=Adapter();
            installed.InstalledVersion=R.Version;
            installed.InfName="oem9.inf";
            var restored=Adapter();
            restored.InfName="oem18.inf";
            int phase=0;
            var result=DriverRestoreEngine.Run(recovered.Info,R.Version,default, _ => phase==2 ? [restored] : [installed],
                name=>name==installed.InfName ? R.InfHash : name==restored.InfName ? R.OriginalInfHash : null,
                (staged,check) => { phase=1; staged(restored.InfName); check(); phase=2; return false; }, _=>{ }, _=>true);
            Check(result.Verified && phase == 2, "Simulated recovery did not use reopened metadata");
        }
        Console.WriteLine("PASS exact previous INF, WHCP INF and SYS, file backup, reopen and revalidation, simulated export, binding and network");
        // Verify the CAB under its own CAT separately in --realtek-cab. This
        // corroboration uses the Realtek-published reference, never an update source.
        using var sys = File.OpenRead(Path.Combine(current,"rt640x64.sys"));
        using var inf = File.OpenRead(Path.Combine(reference,"rt640x64.inf"));
        using var manufacturerSys = File.OpenRead(Path.Combine(reference,"rt640x64.sys"));
        var catalog=Path.Combine(reference,"rt640x64.cat");
        Check(DriverInfTrust.VerifiedSubject(catalog,inf)==R.Signer &&
            DriverInfTrust.VerifiedSubject(catalog,manufacturerSys)==R.Signer, "Reference catalog membership");
        Check(DriverInfTrust.VerifiedSubject(catalog,sys)==R.Signer, "No corroborating SYS catalog membership");
        Console.WriteLine("PASS selected SYS also verified against the Realtek reference CAT. This does not imply byte-identical packages.");
    }

    internal static Task ClickAsync(bool trial) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() && DriverCatalogFeed.Production==null,
            "Refusing production data or network feed");
        var app = VisualQaSafety.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var device=Adapter();
            var vm=new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware = _=>Task.FromResult(new QuickHardwareSnapshot(
                    new HardwareScanResult { Drivers=[device] }, new StorageHealthScanResult())),
                Catalog = new OfficialDriverCatalogService(_=>R.OriginalInfHash).ScanAsync
            });
            var panel=new DriverSafetyPanel { DataContext=vm };
            bool approve=false;
            panel.BindTrial(vm,()=>approve);
            void Click()=>panel.ExperimentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!vm.DriverTrial.Enabled && panel.ExperimentButton.IsEnabled==trial && panel.RecoveryButton.IsEnabled,
                "Unexpected trial defaults");
            if (!trial)
            {
                Check(!IntelTrialCatalog.Embedded && !IntelTrialCatalog.Configured,"Unexpected catalog key");
                approve=true;
                Click();
                await vm.ScanAsync();
                Check(!vm.DriverTrial.Enabled && vm.Updates.All(x=>!x.IsVendorDriver || !x.CanInstall),
                    "Ordinary WPF build offered a trial");
                var offerToReject=OfficialDriverCatalogService.Evaluate(Catalog(),[device],26320,Architecture.X64,
                    default, _=>R.OriginalInfHash).Updates.Single();
                bool denied=false;
                try { OfficialDriverPackageService.ConfirmDispatch(ElevatedUpdateRunner.ToPlanItem(offerToReject),default)(); }
                catch (InvalidOperationException) { denied=true; }
                Check(denied,"Ordinary build accepted a trial plan");
                Console.WriteLine("PASS ordinary WPF build disabled, recovery available, no offers and trial plan rejected");
                return;
            }
            Click();
            Check(!vm.DriverTrial.Enabled,"Denial ignored");
            approve=true;
            Click();
            await vm.ScanAsync();
            var offers=vm.Updates.Where(x=>x.IsVendorDriver && x.CanInstall).ToList();
            Check(offers is [{ IsSelected:false, DriverPackageType:R.Kind }], "Realtek missing from approved WPF scan");
            var offer=offers.Single();
            offer.IsSelected=true;
            Check(vm.DriverTrial.Allows([offer],true) && !vm.DriverTrial.Allows([offer],false), "Summary bypass");
            var plan=ElevatedUpdateRunner.ToPlanItem(offer);
            var frozen=RunnerPlanSnapshot.Create(new UpdatePlan { Items=[plan] },true).Items.Single();
            var row=InstallationSummaryRow.From(frozen,new InstallationSummaryHint(offer));
            Check(row.Warning.Contains("backup",StringComparison.OrdinalIgnoreCase) && row.Warning.Contains("Realtek"),
                "No specific backup or Realtek notice");
            var grant=new DriverSessionGrant(frozen);
            Check(grant.Take(plan) && !grant.Take(plan), "Consent replay");
            OfficialDriverPackageService.ConfirmDispatch(plan,default)();
            Click();
            Check(!offer.CanInstall && !vm.DriverTrial.Enabled, "Stale grant");
            device.HardwareIds=[R.Hardware[..37]];
            Click();
            await vm.ScanAsync();
            Check(vm.Updates.All(x=>!x.IsVendorDriver || !x.CanInstall), "Partial ID match");
            Console.WriteLine("PASS WPF off, denial, session, exact synthetic Realtek offer, frozen summary, one-use consent, signed recheck, revocation and partial ID veto");
        }
        finally { app.Shutdown(); }
    });
}
