using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.ViewModels;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static RunnerWaitTests;

internal static class AmdBundleTests
{
    internal static HardwareScanResult Fixture(bool aligned = false, int build = 26320,
        Architecture arch = Architecture.X64, Func<string,string?>? digest = null)
    {
        var scan = aligned ? AmdChipsetTests.AlignedFixture() : AmdChipsetTests.Fixture();
        scan.Drivers[1].DriverService = "amdpsp";
        scan.Drivers[3].DriverService = "AmdPpkg";
        const string vendor = "Advanced Micro Devices, Inc.";
        foreach (var suffix in new[] {"0","1"})
        {
            var gpio = AmdChipsetTests.Device(@"ACPI\AMDIF031","AMD GPIO Controller","3.0.5.0","oem158.inf",vendor);
            gpio.DeviceId += suffix;
            scan.Drivers.Add(gpio);
        }
        scan.Drivers.Add(AmdChipsetTests.Device(@"ACPI\AMDI0101","AMD 3D V-Cache Performance Optimizer",
            "1.0.0.12","oem118.inf",vendor));
        scan.Chipset = AmdChipsetProfile.Inspect(scan,AmdChipsetTests.Board,build,arch,true,
            digest ?? AmdChipsetTests.Read, () => aligned ? "8.11.26.148" : "8.05.04.516");
        scan.BoardProduct = "X670E GAMING PLUS WIFI (MS-7E16)";
        var page = ChipsetDiscoveryTests.BoardPage.Replace("B550","X670E")
            .Replace("9.2.3.400","8.11.26.148").Replace("2026-11-07","2026-12-03")
            .Replace("9-2-3-400","8-11-26-148");
        var notes = ChipsetDiscoveryTests.Notes.Replace("B550","X670E").Replace("5000 Series","7000 Series")
            .Replace("9.2.3.400","8.11.26.148").Replace("8.0.0.71","8.0.0.66").Replace("5.69.0.3","5.53.0.0");
        Task<string> Fetch(string url,CancellationToken _) => Task.FromResult(url switch
        {
            "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am5/x670e.html" => page,
            AmdBundleGate.Notes => notes,
            _ => throw new InvalidOperationException("Unexpected URL")
        });
        scan.Online = ChipsetDiscovery.ScanAsync(scan,new OnlineContext(build,arch==Architecture.X64,Fetch),
            default,inf=>inf switch
            {
                "oem120.inf" or "oem45.inf" => "amdpsp.inf",
                "oem209.inf" or "oem58.inf" => "amdppkg.inf",
                _ => null
            }).GetAwaiter().GetResult();
        DriverEvidence.Apply(scan, new DriverScanResult { SourcesChecked = ["Windows Update"] },null,DateTimeOffset.UtcNow);
        return scan;
    }

    private static AmdBundlePlan? Plan(HardwareScanResult scan) => AmdBundleGate.Prepare(scan,DateTimeOffset.UtcNow);
    internal static AmdBundlePlan PrePlan() => Plan(Fixture()) ??
        throw new InvalidOperationException("Expected one AMD package for both pre-upgrade candidates");

    internal static void Run()
    {
        var plan = PrePlan();
        Check(!plan.CanInstall && plan.Targets.Count==2 && plan.Targets.Select(t=>t.Key).Distinct().Count()==2 &&
            plan.Targets.All(t=>t.InfHash==AmdChipsetTests.Read(t.InfName) && t.InfHash!=t.TargetInfHash),
            "Only two informational targets in one immutable plan");
        Check(Plan(Fixture(true))==null && Plan(Fixture(build:26200))==null &&
            Plan(Fixture(arch:Architecture.Arm64))==null && Plan(Fixture(digest:_=>null))==null,
            "No equality, wrong OS/arch or untrusted INF");
        void Reject(Action<HardwareScanResult> change)
        {
            var scan = Fixture();
            change(scan);
            Check(Plan(scan)==null,"Incomplete or conflicting AMD evidence");
        }
        void Invalid(Func<OnlineFinding, OnlineFinding> change) =>
            Reject(scan => scan.Online = [change(scan.Online[0]),scan.Online[1]]);
        Invalid(x=>x with { Url="https://example.org/" });
        Invalid(x=>x with { Version="8.11.26.148" });
        Invalid(x=>x with { State=OnlineState.Failed });
        Invalid(x=>x with { Released=null });
        Invalid(x=>x with { ChipsetRelease=null });
        Invalid(x=>x with { ChipsetRelease=x.ChipsetRelease! with { Platform="B650" } });
        Invalid(x=>x with { ChipsetRelease=x.ChipsetRelease! with { Revision="8.11.26.149" } });
        Reject(s=>s.Online=s.Online.Select(x=>x with { ChipsetRelease=x.ChipsetRelease! with
            { CheckedAt=DateTimeOffset.UtcNow.AddMinutes(-20) } }).ToArray());
        var old = Fixture();
        Check(AmdBundleGate.Prepare(old,DateTimeOffset.UtcNow.AddMinutes(16))==null &&
            AmdBundleGate.Prepare(old,DateTimeOffset.UtcNow.AddMinutes(-1))==null,"Stale / future response");
        Reject(s=>s.Online=[]);
        Reject(s=>s.Online=[..s.Online,s.Online[0]]);
        Reject(s=>s.Online=[s.Online[0]]);
        Reject(s=>s.Drivers.Single(d=>d.InfName=="oem120.inf").HardwareIds=[@"PCI\VEN_1022&DEV_1649&SUBSYS_00000000"]);
        Reject(s=>s.Drivers.Single(d=>d.InfName=="oem120.inf").IsSigned=false);
        Reject(s=>s.Drivers.Single(d=>d.InfName=="oem209.inf").DriverService="Other");
        Reject(s=>s.Drivers.Single(d=>d.InfName=="oem209.inf").InstalledVersion="8.0.0.67");
        Reject(s=>s.Drivers.Single(d=>d.InfName=="oem209.inf").DeviceErrorCode=14);
        Console.WriteLine("PASS one AMD bundle, two informational targets, no execution, aligned/identity/version/source/expiry guard");
    }

    internal static Task VerifyImage(string path) => InitialSelectionTests.OnDispatcherAsync(async () =>
    {
        Check(AmdBundleGate.CheckImage(path,default),"Read-only AMD signed image check failed");
        Check(!AmdBundleGate.CheckImage(path+".other",default) &&
            !AmdBundleGate.CheckImage(path+":stream",default),"Invalid file name or alternate stream");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { AmdBundleGate.CheckImage(path,cancel.Token); throw new InvalidOperationException("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS read-only AMD EXE, fixed digest, PE, Windows Authenticode signer, path and cancellation. No launch.");
        var app = VisualQaSafety.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            LocalizationService.Initialize("it");
            var scan = Fixture();
            var observations = scan.Online;
            var vm = new MainViewModel(InitialSelectionTests.Sources([]) with
            {
                QuickHardware = _=>Task.FromResult(new QuickHardwareSnapshot(scan,null)),
                Hardware = _=>Task.FromResult(scan),
                Drivers = (_,_)=>Task.FromResult(new DriverScanResult { SourcesChecked=["Windows Update"] }),
                Discovery = (_,_)=>Task.FromResult(observations)
            }, DialogUiFixture.RejectingAppService());
            var panel = new AmdChipsetPanel { DataContext=vm };
            int calls = 0;
            var opened = new List<string>();
            panel.Bind(vm, (_,_)=>{ Interlocked.Increment(ref calls); return true; }, opened.Add);
            await vm.ScanAsync();
            Check(calls==0 && opened.Count==0 && vm.ChipsetPlan is { CanInstall:false },
                "Unexpected automatic AMD action");
            foreach (var language in new[] {"it","en"})
            {
                LocalizationService.Initialize(language);
                panel.Refresh();
                panel.Details.IsExpanded=true;
                var controls = ((Panel)panel.Details.Content).Children.OfType<WrapPanel>()
                    .SelectMany(p=>p.Children.OfType<Button>()).ToArray();
                Check(panel.FindName("ImageCheck")==null && panel.FindName("ImageOutcome")==null &&
                    controls.SequenceEqual(new[]{panel.Verify,panel.Source}) && controls.All(x=>x.IsEnabled) &&
                    Equals(panel.Verify.Content,language=="it" ? "Verifica file locali" : "Check local files") &&
                    Equals(panel.Source.Content,language=="it" ? "Apri note AMD" : "Open AMD notes") &&
                    panel.Preflight.Text.Contains(language=="it" ? "Installazione diretta disabilitata" : "Direct installation disabled") &&
                    !string.Join(" ",panel.Limits.Text,panel.Preflight.Text,panel.Bundle.Text,panel.Summary.Text,
                        panel.Outcome.Text).Contains("EXE",StringComparison.OrdinalIgnoreCase),
                    "Manual AMD executable UI or missing local file check, notes or preflight");
                panel.Source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Check(opened.SequenceEqual(new[]{AmdBundleGate.Notes,AmdBundleGate.Notes}) && calls==0,
                "AMD notes and installed-driver verification must stay independent");
            panel.Verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await panel.Pending;
            Check(calls>0 && panel.Outcome.Text.Contains("Files verified") && vm.Updates.Count==0,
                "Installed driver checks unavailable");
            await vm.ScanAsync();
            Check(panel.Outcome.Text.Length==0 && vm.Updates.Count==0,"Stale local status after scan");
            Console.WriteLine("PASS AmdBundleTests.VerifyImage · IT/EN no EXE UI, installed file checks and release notes retained, rescan, no install");
        }
        finally { app.Shutdown(); }
    });
}
