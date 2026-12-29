using UpdateCenter.Models;
using UpdateCenter.Services;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows.Data;
using UpdateCenter.Core;
using UpdateCenter.Contracts;
using UpdateCenter.RemoteClient;
using UpdateCenter.ViewModels;

if (args.Length > 0 && args[0].StartsWith("--m2", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        if (args[0] == "--m2-storage-child")
            await M2ProcessTests.ChildAsync(args);
        else
        {
            AppPaths.InitializeRoot(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests", Guid.NewGuid().ToString("N")));
            if (args is ["--m2-storage"]) M2StorageTests.Run();
            else if (args is ["--m2-process"]) await M2ProcessTests.RunAsync();
            else if (args is ["--m2-storage-vm"]) await M2StorageTests.ViewModelAsync();
            else throw new ArgumentException("Unknown offline M2 mode.");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL {ex}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Length == 3 && args[0] == "--self-update-startup-child")
{
    await SelfUpdateMigrationTests.ChildAsync(args[1], args[2]);
    return;
}

if (args.Length == 8 && args[0] == "--cancel-child")
{
    UnifiedConsentTests.Child(args, path => new CancelRemainingTests.Effects(path));
    return;
}

if (args.Length == 8 && args[0] == "--pause-child")
{
    UnifiedConsentTests.Child(args, path => new PauseSafetyTests.Effects(path));
    return;
}

if (args.Length == 8 && args[0] == "--unified-consent-child")
{
    UnifiedConsentTests.Child(args);
    return;
}

// The restart QA child may only reuse a validated temporary GUID test root.
if (args.Length == 2 && args[0] == "--title-settings-reopen")
{
    TitleSettingsUiTests.Reopen(args[1]);
    return;
}

// Initialize once, before any branch can log or trigger application-data cleanup.
var isolatedDataRoot = Path.GetFullPath(Path.Combine(
    Path.GetTempPath(), "UpdateCenter.SmokeTests", Guid.NewGuid().ToString("N")));
AppPaths.InitializeRoot(isolatedDataRoot);

if (args is ["--scan-and-risk-ui"])
{
    await ScanAndRiskUiTests.RunAsync();
    return;
}

if (args is ["--scan-213"] or ["--ui-213"] or ["--features-213"])
{
    if (args[0] == "--scan-213") await Scan213Tests.RunAsync();
    else if (args[0] == "--ui-213") await UI213Tests.RunAsync();
    else await Features213Tests.RunAsync();
    return;
}

if (args.Length != 0 && args[0].StartsWith("--inventory-", StringComparison.Ordinal))
{
    try
    {
        if (args is ["--inventory-baseline"]) DriverInventoryBaselineTests.Run();
        else if (args is ["--inventory-support"]) await DriverSupportTests.RunAsync();
        else if (args is ["--inventory-vendor-actions"]) VendorApplicationsTests.Run();
        else if (args is ["--inventory-vendor-detect"]) VendorApplicationsTests.DetectOnly();
        else if (args is ["--inventory-vendor-ui"]) await VendorActionUiTests.RunAsync();
        else if (args is ["--inventory-vendor-screens"]) await DriverInventoryUiTests.RunAsync(live:true,vendors:true);
        else if (args is ["--inventory-vendor-open-nvidia"]) await DriverInventoryUiTests.RunAsync(live:true,vendors:true,openNvidia:true);
        else if (args is ["--inventory-live-pages"]) await DriverSupportTests.LivePagesAsync();
        else if (args is ["--inventory-support-ui"]) await DriverSupportUiTests.RunAsync();
        else if (args is ["--inventory-wua-readback"]) WuaReadbackTests.Run();
        else if (args is ["--inventory-amd-bundle"]) AmdBundleTests.Run();
        else if (args is ["--inventory-amd-simulation"]) AmdExecutionSimulation.Run();
        else if (args is ["--inventory-amd-image",var imagePath]) await AmdBundleTests.VerifyImage(imagePath);
        else if (args is ["--inventory-amd-preview"]) await DriverInventoryUiTests.RunAsync(preview:true);
        else if (args is ["--inventory-amd-post"]) await DriverInventoryUiTests.RunAsync(live:true,post:true);
        else if (args is ["--inventory-online"]) await OnlineDiscoveryTests.RunAsync();
        else if (args is ["--inventory-adapters"])
        {
            ChipsetDiscoveryTests.Run();
            BoardDiscoveryTests.Run();
            Console.WriteLine("PASS Realtek PCIe, Lenovo OEM, MSI manual, wrong ID, XML, branch, failure and cancellation.");
        }
        else if (args is ["--inventory-engine"]) await DriverInventoryEngineTests.RunAsync();
        else if (args is ["--inventory-ui"]) await DriverInventoryUiTests.RunAsync();
        else if (args is ["--inventory-live-ui"]) await DriverInventoryUiTests.RunAsync(live:true);
        else throw new ArgumentException("Expected an isolated driver inventory test.");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--board-", StringComparison.Ordinal))
{
    try
    {
        if (args is ["--board-profile"]) BoardDeviceTests.Profile();
        else if (args is ["--board-bluetooth", var bluetoothRoot]) BoardDeviceTests.BluetoothFiles(bluetoothRoot);
        else if (args is ["--board-ui"]) await BoardDeviceTests.PanelAsync();
        else if (args is ["--board-files", var boardFiles]) BoardDevicePackageTests.Run(boardFiles);
        else if (args is ["--board-replay", var boardRow, var localBoard])
            await BoardDeviceTests.ReplayAsync(boardRow,localBoard);
        else throw new ArgumentException("Unknown offline board test or missing argument.");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--chipset-", StringComparison.Ordinal))
{
    try
    {
        if (args is ["--chipset-profile"]) AmdChipsetTests.Profile();
        else if (args is ["--chipset-binding"]) AmdChipsetTests.Binding();
        else if (args is ["--chipset-ui"]) await AmdChipsetTests.PanelAsync();
        else if (args is ["--chipset-files", var chipsetFiles]) AmdChipsetPackageTests.Run(chipsetFiles);
        else if (args is ["--chipset-replay", var chipsetRows, var suite, var localChipset])
            await AmdChipsetTests.ReplayAsync(chipsetRows,suite,localChipset);
        else throw new ArgumentException("Unknown offline chipset test or missing argument.");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--radeon-", StringComparison.Ordinal))
{
    try
    {
        if (args is ["--radeon-profile"]) AmdDisplayTests.Profile();
        else if (args is ["--radeon-binding"]) AmdDisplayTests.Binding();
        else if (args is ["--radeon-ui"]) await AmdDisplayTests.PanelAsync();
        else if (args is ["--radeon-files", var radeonFiles]) AmdDisplayPackageTests.Run(radeonFiles);
        else if (args is ["--radeon-replay", var radeonRow, var localFiles])
            await AmdDisplayTests.ReplayAsync(radeonRow,localFiles);
        else throw new ArgumentException("Unknown offline Radeon test or missing argument.");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--nvidia-", StringComparison.Ordinal))
{
    try
    {
        if (args is ["--nvidia-profile"]) NvidiaDisplayTests.Profile();
        else if (args is ["--nvidia-ui"]) await NvidiaDisplayTests.ClickAsync();
        else if (args is ["--nvidia-files", var exeFile, var extracted]) NvidiaDisplayPackageTests.Run(exeFile, extracted);
        else if (args is ["--nvidia-replay", var recordPath, var listing, var localExe])
            await NvidiaDisplayTests.ReplayAsync(recordPath, listing, localExe);
        else if (args is ["--nvidia-source", var response]) await NvidiaGameReadySourceTests.RunAsync(response);
        else throw new ArgumentException("Unknown offline NVIDIA test or missing argument.");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--realtek-backup-files", var sourceFiles, var targetFiles, var referenceFiles])
{
    try { RealtekTrialTests.Files(sourceFiles, targetFiles, referenceFiles); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--realtek-cab", var cabPath])
{
    try { RealtekCabinetTests.Run(cabPath); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--realtek-trial" or "--realtek-unconfigured" or "--realtek-profile"])
{
    try
    {
        if (args[0] != "--realtek-profile") await RealtekTrialTests.ClickAsync(args[0] == "--realtek-trial");
        else await RealtekTrialTests.ProfileAsync();
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-trial" or "--intel-outcomes" or "--intel-unconfigured" or "--driver-binding" or "--driver-extensions"])
{
    try
    {
        if (args[0] == "--intel-outcomes") IntelTrialTests.Outcomes();
        else if (args[0] == "--driver-binding") DriverBindingTests.Run();
        else if (args[0] == "--driver-extensions") DriverExtensionTests.Run();
        else await IntelTrialTests.EntryAsync(args[0] == "--intel-trial");
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-experimental" or "--driver-network-guard" or "--driver-backup" or "--driver-restore" or "--driver-safety-layout"])
{
    try
    {
        if (args[0] == "--driver-network-guard") DriverNetworkGuardTests.Run();
        else if (args[0] == "--driver-backup") DriverBackupStoreTests.Run();
        else if (args[0] == "--driver-restore") DriverRestoreTests.Run();
        else if (args[0] == "--driver-safety-layout") DriverSafetyLayoutTests.Run();
        else DriverExperimentalTests.Run();
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length == 1 && args[0] is "--driver-feed" or "--driver-exe" or "--driver-feed-recovery")
{
    try
    {
        if (args[0] == "--driver-feed") await DriverUpdateIntegrationTests.FeedAsync();
        else if (args[0] == "--driver-feed-recovery") await DriverUpdateIntegrationTests.RecoveryAsync();
        else DriverUpdateIntegrationTests.Exe();
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length == 1 && args[0] is "--driver-signature" or "--driver-stage")
{
    try
    {
        if (args[0] == "--driver-signature") SignedDriverCatalogTests.Run();
        else OfficialExeStageTests.Run();
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-ethernet-inf"])
{
    try { IntelEthernetInfTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-bluetooth-real", var bluetoothExe, var bluetoothFiles])
{
    try { IntelBluetoothRealTests.Run(bluetoothExe, bluetoothFiles); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-wired-real", var wiredArchive])
{
    try { IntelWiredRealTests.Run(wiredArchive); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-wifi-synthetic"])
{
    try { IntelWifiD8Tests.RunSynthetic(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-connectivity"])
{
    try { IntelConnectivityTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--deferred-driver"])
{
    try { await DeferredDriverTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--intel-provisioned", var intelFixture])
{
    try { await IntelConnectivityTests.ProvisionedAsync(intelFixture); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-provisioned", var fixture])
{
    try { await DriverUpdateIntegrationTests.ProvisionedAsync(fixture); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--confirmation-layout"])
{
    try { ConfirmationLayoutTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args.Length != 0 && args[0] == "--intel-wifi")
{
    try
    {
        if (args.Length != 2) throw new ArgumentException("Expected a local Intel 24.90.0 archive path");
        IntelWifiTests.Run(args[1]);
    }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-inf"])
{
    try { DriverInfTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-archive"])
{
    try { DriverArchiveTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-guides"])
{
    try { await DriverGuideTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--driver-policy"])
{
    try { await DriverPolicyTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--winget-rejections"])
{
    try { await WinGetRejectionTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--winget-locale"])
{
    try { await WinGetLocaleTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--release-integrity"])
{
    try { await ReleaseIntegrityTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--home-layout"])
{
    try { HomeLayoutTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--progress-layout"])
{
    try { ProgressLayoutTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--cancel-input"])
{
    try { CancelInputTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--cancel-recovery"])
{
    try { await CancelRemainingTests.RecoveryAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--cancel-safety"])
{
    try { await CancelRemainingTests.RunAsync(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--pause-input"])
{
    try { PauseInputTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--pause-safety"] or ["--pause-owner"])
{
    try { await PauseSafetyTests.RunAsync(args[0] == "--pause-owner"); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--m8e-result" or "--m8e-wpf" or "--m8e-consent" or "--m8e-owner-child" or "--m8e-wpf-mixed"])
{
    try
    {
        if (args[0] == "--m8e-result") M8ELanResultTests.Run();
        else if (args[0] == "--m8e-wpf") M8EWpfTests.Run();
        else if (args[0] == "--m8e-owner-child") await M8EConsentTests.Scenario("exit-owner");
        else if (args[0] == "--m8e-wpf-mixed") await M8EConsentTests.Scenario("wpf-mixed");
        else await M8EConsentTests.RunAsync();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL {ex}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--migration-", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        AppPathsHardeningTests.Run(isolatedDataRoot);
        if (args[0] is "--migration-notes-213" or "--migration-notes-214" or "--migration-contract-213" or "--migration-contract-214"
            or "--migration-offline-contract-213" or "--migration-offline-contract-214" or "--migration-offline-213" or "--migration-offline-214"
            or "--migration-profile-213" or "--migration-profile-214")
        {
            var code = args[0][^3..];
            var destination = code == "214" ? "2.1.4" : "2.1.3";
            switch (args)
            {
                case [var cmd, var currentNotes] when cmd == $"--migration-notes-{code}":
                    MigrationReceiverTests.CheckReleaseNotes(File.ReadAllText(currentNotes), destination);
                    Console.WriteLine($"PASS MigrationNotes{code}");
                    break;
                case [var cmd] when cmd == $"--migration-contract-{code}":
                    MigrationReceiverTests.CheckContract(destination);
                    Console.WriteLine($"PASS MigrationContract{code}");
                    break;
                case [var cmd] when cmd == $"--migration-offline-contract-{code}":
                    MigrationReceiverTests.CheckOfflineContract(destination);
                    Console.WriteLine($"PASS MigrationOfflineContract{code}");
                    break;
                case [var cmd, var publicDir, var fixtureDir, var sourceVersion] when cmd == $"--migration-offline-{code}":
                    var profile = MigrationReceiverTests.Predecessor(sourceVersion, destination);
                    MigrationDataTests.Run(profile, () => MigrationReceiverTests.RunOffline(publicDir, fixtureDir, profile, destination));
                    Console.WriteLine($"PASS MigrationOfflineReceiver{code} {sourceVersion}");
                    break;
                case [var cmd, var predecessor] when cmd == $"--migration-profile-{code}":
                    MigrationDataTests.Run(MigrationReceiverTests.Predecessor(predecessor, destination), () => { });
                    Console.WriteLine($"PASS MigrationProfile{code} {predecessor}");
                    break;
                default:
                    throw new ArgumentException("Unexpected arguments for migration test.");
            }
        }
        else if (args is ["--migration-notes-212", var notes])
        {
            MigrationReceiverTests.CheckReleaseNotes(File.ReadAllText(notes), "2.1.2");
            Console.WriteLine("PASS MigrationNotes212");
        }
        else if (args is ["--migration-contract-212"])
        {
            MigrationReceiverTests.CheckContract("2.1.2");
            Console.WriteLine("PASS MigrationContract212");
        }
        else if (args is ["--migration-profile-212", var version])
        {
            var profile = MigrationReceiverTests.Predecessor(version, "2.1.2");
            MigrationDataTests.Run(profile, () => { });
            Console.WriteLine($"PASS MigrationProfile212 {version}");
        }
        else
        {
            var (from, to, previous, target) = args switch
            {
                ["--migration-210", var src, var dst] => (src, dst, "2.0.2", "2.1.0"),
                ["--migration-214", var src, var dst, var v] => (src, dst, v, "2.1.4"),
                ["--migration-213", var src, var dst, var v] => (src, dst, v, "2.1.3"),
                ["--migration-212", var src, var dst, var v] => (src, dst, v, "2.1.2"),
                ["--migration-211", var src, var dst, var v] => (src, dst, v, "2.1.1"),
                _ => throw new ArgumentException("Expected a migration command with public and candidate directories.")
            };
            if (!Path.IsPathFullyQualified(from) || !Path.IsPathFullyQualified(to))
                throw new ArgumentException("Migration directories must be absolute.");
            var profile = MigrationReceiverTests.Predecessor(previous, target);
            MigrationDataTests.Run(profile, () => MigrationReceiverTests.Run(from, to, profile, target));
            Console.WriteLine($"PASS Migration{target.Replace(".", "")}");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL Migration {ex}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Length != 0 && args[0].StartsWith("--m3b-", StringComparison.Ordinal))
{
    try { await M3BLanTests.RunAsync(args, isolatedDataRoot); }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL M3B {ex}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--m3-details" or "--m3-identity"])
{
    AppPathsHardeningTests.Run(isolatedDataRoot);
    if (args[0] == "--m3-details") await ScopeRecipeTests.RunM3Async();
    else await M3IdentityTests.RunAsync();
    return;
}

if (args.Length != 0 && args[0].StartsWith("--m1", StringComparison.OrdinalIgnoreCase))
{
    try { await M1OfflineTests.RunAsync(args); }
    catch (Exception ex) when (args[0] == "--m1-history" && ex is FileNotFoundException or DirectoryNotFoundException)
    {
        Console.Error.WriteLine("BLOCKED Missing original history input. No live fallback.");
        Environment.ExitCode = 2;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL {ex}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--app-update-detection"])
{
    await AppUpdateDetectionTests.RunAsync();
    return;
}

if (args is ["--winget-portable"])
{
    await WinGetPortableTests.RunAsync();
    return;
}

if (args.Length is 2 or 3 && args[0] == "--coverage-offers-readonly")
{
    await CoverageInventory.RunAsync(args[1], args.ElementAtOrDefault(2));
    return;
}

if (args is ["--coverage-native-readonly"])
{
    await CoverageInventory.RunAsync();
    return;
}

if (args is ["--copy-selection"])
{
    await WinGetCopySelectionTests.RunAsync();
    return;
}

if (args is ["--alternative-versions"])
{
    await WinGetAlternativePinTests.RunAsync();
    await AlternativeVersionTests.RunAsync();
    return;
}

if (args is ["--applicability-suppressions"])
{
    WinGetSuppressionTests.Run();
    return;
}

if (args is ["--copy-removal"])
{
    await CopyRemovalTests.RunAsync();
    return;
}

if (args is ["--copy-choice-ui"])
{
    CopyChoiceUiTests.Run();
    return;
}

if (args.Length is 1 or 2 && args[0] == "--unsigned-update-authorization")
{
    if (args.Length == 2) await UnsignedUpdateAuthorizationTests.RunGeneratedAsync(args[1]);
    else await UnsignedUpdateAuthorizationTests.RunAsync();
    return;
}

if (args.Length is 1 or 2 && args[0] == "--future-unsigned-update")
{
    await FutureUnsignedUpdateTests.RunAsync(args.Length == 2 ? args[1] : null);
    return;
}

if (args.Length == 3 && args[0] == "--unsigned-release-200")
{
    await UnsignedReleaseTests.RunAsync(args[1], args[2]);
    return;
}

if (args is ["--legacy-portable-202", var legacyPortable, var rcDirectory])
{
    await LegacyPortable202Tests.RunAsync(legacyPortable, rcDirectory);
    return;
}

if (args.Length == 2 && args[0] == "--self-update-migration")
{
    SelfUpdateMigrationTests.Run(args[1]);
    return;
}

if (args.Length == 1 && args[0] == "--scope-recipe")
{
    await ScopeRecipeTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--scope-recipe-native-readonly")
{
    await ScopeRecipeTests.NativeAsync();
    return;
}

if (args.Length == 1 && args[0] == "--obs-native-readonly")
{
    await ScopeRecipeTests.NativeAsync(obsOnly: true);
    return;
}

if (args.Length == 1 && args[0] == "--msi-native-readonly")
{
    MsiIdentityTests.NativeReadOnly();
    return;
}

if (args.Length == 1 && args[0] == "--msi-identity")
{
    MsiManifestSwitchTests.Run();
    await MsiIdentityTests.RunAsync();
    return;
}

if (args is ["--msix-upgrades"])
{
    await MsixUpgradeTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--dependency-coverage")
{
    await DependencyCoverageTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--dependency-native-readonly")
{
    await DependencyCoverageTests.RunNativeReadOnlyAsync();
    return;
}

if (args.Length == 1 && args[0] == "--incident-native-readonly")
{
    await IncidentReadOnlyTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--incident-engine")
{
    await IncidentEngineTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--automatic-verification")
{
    await AutomaticVerificationTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--winget-client-compatibility")
{
    await WinGetClientCompatibilityTests.RunAsync();
    return;
}
if (args.Length == 1 && args[0] == "--winget130-native-readonly")
{
    await ScopeRecipeTests.NativeAsync(microsoftOnly: true);
    return;
}

if (args.Length == 1 && args[0] == "--r3-b1-replay")
{
    await R3BurnTests.RunScanAsync(expectRecovered: true);
    return;
}

if (args.Length == 1 && args[0] == "--r3-b1")
{
    await R3BurnTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--r3-b1-preflight")
{
    await R3BurnTests.RunNativePreflightAsync();
    return;
}

if (args.Length == 1 && args[0] == "--r3-versions")
{
    await R3VersionTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--r3-scope")
{
    R3VersionTests.RunScope();
    return;
}

if (args.Length == 1 && args[0] == "--r3-drivers")
{
    R3DriverTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--r2-engine")
{
    R2EngineTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--r2-dialogs")
{
    R2DialogTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--r1-engine")
{
    R1EngineTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--r1-dialog-scroll")
{
    R1DialogScrollTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--installation-outcomes")
{
    InstallationOutcomeTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--runner-output-helper")
{
    Console.WriteLine("OUTPUT-END"); Console.Error.WriteLine("ERROR-END"); return;
}
if (args.Length == 1 && args[0] == "--runner-delay-helper")
{
    await Task.Delay(10000); return;
}

if (args.Length == 1 && args[0] == "--runner-waits")
{
    RunnerWaitTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--runner-waits-ui")
{
    RunnerWaitUiTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--unified-consent-idle")
{
    await Task.Delay(3000);
    return;
}

if (args.Length == 1 && args[0] is "--unified-consent-ui" or "--removal-consent-labels" or "--review-window-ui")
{
    UnifiedConsentUiTests.Run(labelsOnly: args[0] == "--removal-consent-labels", reviewOnly: args[0] == "--review-window-ui");
    return;
}

if (args.Length == 1 && args[0] == "--unified-consent")
{
    await UnifiedConsentTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--title-settings-ui")
{
    TitleSettingsUiTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--update-experience-ui")
{
    UpdateExperienceUiTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--update-experience")
{
    UpdateExperienceTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--scan-m7-head")
{
    await ScanM7Tests.RunHeadOnlyAsync();
    return;
}

if (args.Length == 1 && args[0] is "--scan-m7-native" or "--scan-m7-offline" or "--scan-m7-cancel")
{
    await ScanM7Tests.RunAsync(args[0] != "--scan-m7-offline", args[0] == "--scan-m7-cancel");
    return;
}

if (args.Length == 2 && args[0] == "--m7-wait-helper")
{
    // Publish only after closing the writer, so the parent never opens a partial PID.
    var pending = args[1] + ".tmp";
    File.WriteAllText(pending, Environment.ProcessId.ToString());
    File.Move(pending, args[1]);
    await Task.Delay(Timeout.Infinite);
    return;
}

if (args.Length == 1 && args[0] is "--driver-page-ui" or "--history-details-ui")
{
    DriverHistoryUiTests.Run(args[0] == "--driver-page-ui");
    return;
}

if (args.Length == 1 && args[0] is "--update-status-ui" or "--update-status-ui-preview")
{
    UpdateStatusFlyoutTests.Run(args[0] == "--update-status-ui-preview");
    return;
}

if (args.Length == 1 && args[0] is "--updates-grid" or "--updates-grid-preview")
{
    UpdatesGridTests.Run(args[0] == "--updates-grid-preview");
    return;
}

if (args.Length == 1 && args[0] == "--initial-selection")
{
    await InitialSelectionTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] == "--update-eligibility")
{
    UpdateEligibilityTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--scan-progress")
{
    await ScanProgressTests.RunAsync();
    await ScanHardeningTests.RunAsync();
    Console.WriteLine("PASS existing scan orchestration regressions (simulated providers).");
    return;
}

if (args.Length == 1 && args[0] == "--runner-consent")
{
    RunnerConsentTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--consent-integrity")
{
    ConsentIntegrityEvidenceTests.Run();
    return;
}

if (args.Length == 1 && args[0] == "--install-safety")
{
    await InstallationSafetyTests.RunAsync();
    return;
}

if (args.Length == 1 && args[0] is "--wua-coverage" or "--wua-coverage-measure")
{
    WindowsUpdateCoverageTests.Run(args[0] == "--wua-coverage-measure");
    if (args[0] == "--wua-coverage")
    {
        await ScanHardeningTests.RunAsync();
        Console.WriteLine("PASS scan orchestration regressions: fake providers, isolated persistence and cancellation.");
    }
    return;
}

if (args is ["--scan-aggregation" or "--scan-aggregation-functional" or "--scan-aggregation-cost"])
{
    await ScanAggregationTests.RunAsync(
        measureCost: args[0] != "--scan-aggregation-functional",
        checkCorrectness: args[0] != "--scan-aggregation-cost");
    return;
}

if (args.Length == 1 && args[0] == "--scan-baseline")
{
    await ScanBaselineTests.RunAsync();
    return;
}

if (args is ["--app-updater-ui"])
{
    DialogUiTests.Run(appOnly: true);
    return;
}

if (args is ["--progress-window-ui"])
{
    DialogUiTests.Run(progressOnly: true);
    return;
}

if (args.Contains("--dialogs-ui", StringComparer.Ordinal))
{
    DialogUiTests.Run();
    return;
}

if (args.Contains("--hardware-network-ui", StringComparer.Ordinal))
{
    await QuickHardwareHardeningTests.RunAsync();
    HardwareNetworkUiTests.Run();
    return;
}

if (args.Contains("--operations-ui", StringComparer.Ordinal))
{
    OperationsUiTests.Run();
    return;
}

if (args.Contains("--home-shell-ui", StringComparer.Ordinal))
{
    LanguageUiTests.Run(verifySettings: true, verifyHomeShell: true);
    return;
}

if (args.Contains("--settings-ui", StringComparer.Ordinal))
{
    LanguageUiTests.Run(verifySettings: true);
    return;
}

if (args.Contains("--language-ui", StringComparer.Ordinal))
{
    LanguageUiTests.Run();
    return;
}

if (args.Contains("--release-audit", StringComparer.Ordinal))
{
    await ReleaseAuditTests.RunAsync();
    return;
}

if (args.Length == 2 && args[0].Equals("--hold-restart-manager-file", StringComparison.Ordinal))
{
    using var heldFile = new FileStream(args[1], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    Console.WriteLine("READY");
    await Console.Out.FlushAsync();
    await Console.In.ReadLineAsync();
    return;
}

async Task RunQualityHardeningAsync()
{
    AppPathsHardeningTests.Run(isolatedDataRoot);
    JsonStorageHardeningTests.Run();
    StatusWatchdogHardeningTests.Run();
    await ScanHardeningTests.RunAsync();
    await QuickHardwareHardeningTests.RunAsync();
    Console.WriteLine("PASS quality hardening: isolated data, JSON, watchdog, fresh scans and cancellation.");
}

if (args.Contains("--quality-hardening", StringComparer.Ordinal))
{
    await RunQualityHardeningAsync();
    return;
}
if (args.Contains("--firmware-hardening", StringComparer.Ordinal))
{
    WindowsUpdateSafetyTests.Run();
    Console.WriteLine("PASS firmware safety boundaries.");
    return;
}
if (args.Contains("--release-authenticity", StringComparer.Ordinal))
{
    ReleaseAuthenticityTests.Run();
    return;
}
if (args.Contains("--winget-hardening", StringComparer.Ordinal))
{
    WinGetExecutionTests.Run();
    Console.WriteLine("PASS WinGet identity, exact target and bounded execution paths.");
    return;
}
if (args.Contains("--lan-authorization", StringComparer.Ordinal))
{
    try { await AgentAuthorizationTests.RunAsync(isolatedDataRoot); }
    catch (Exception ex)
    {
        Console.Error.WriteLine("FAIL LAN authorization: " + ex.Message);
        Environment.ExitCode = 1;
    }
    return;
}
if (args.Contains("--lan-hardening", StringComparer.Ordinal))
{
    await LanSecurityHardeningTests.RunAsync(isolatedDataRoot);
    await AgentAuthorizationTests.RunAsync(isolatedDataRoot);
    Console.WriteLine("PASS LAN hardening.");
    return;
}

// A mistyped/new QA flag must never fall through into hardware or socket smoke tests.
if (args.Length > 0 && !(args.Length == 1 && args[0] == "--hardening"))
{
    Console.Error.WriteLine("Unknown smoke mode; no tests or operations were started.");
    Environment.ExitCode = 2;
    return;
}

await RunQualityHardeningAsync();
RunnerWaitTests.Run();
WindowsUpdateSafetyTests.Run();
WinGetExecutionTests.Run();
await LanSecurityHardeningTests.RunAsync(isolatedDataRoot);
await AgentAuthorizationTests.RunAsync(isolatedDataRoot);
ReleaseAuthenticityTests.Run();
if (args.Contains("--hardening", StringComparer.Ordinal)) return;

var parsingCases = new Dictionary<string, SemanticVersion>
{
    ["1.0.0"] = new(1, 0, 0),
    ["v1.0.1"] = new(1, 0, 1),
    ["1.1.0"] = new(1, 1, 0)
};

foreach (var (text, expected) in parsingCases)
{
    if (!SemanticVersion.TryParse(text, out var parsed) || parsed != expected)
        throw new InvalidOperationException($"Parsing semantico non riuscito per {text}.");
}

foreach (var invalid in new[] { "", "1.0", "1.0.0.0", "v1.1.0-beta", "release-1.0.0" })
{
    if (SemanticVersion.TryParse(invalid, out _))
        throw new InvalidOperationException($"Versione non valida accettata: {invalid}.");
}

var v100 = new SemanticVersion(1, 0, 0);
var v101 = new SemanticVersion(1, 0, 1);
var v110 = new SemanticVersion(1, 1, 0);
if (!(v100 < v101 && v101 < v110 && v110 > v100))
    throw new InvalidOperationException("Ordinamento semantico non valido.");
var projectXml = System.Xml.Linq.XDocument.Load(Path.Combine(Directory.GetCurrentDirectory(), "UpdateCenter.csproj"));
var projectVersion = projectXml.Root!.Elements("PropertyGroup").SelectMany(group => group.Elements("Version")).Single().Value;
if (!SemanticVersion.TryParse(projectVersion, out var intendedVersion) || intendedVersion.ToString() != projectVersion ||
    typeof(AppSettings).Assembly.GetName().Version?.ToString() != projectVersion + ".0")
    throw new InvalidOperationException("La versione dell'assembly non corrisponde alla versione del progetto.");
var applicationVersionInfo = FileVersionInfo.GetVersionInfo(typeof(AppSettings).Assembly.Location);
if (applicationVersionInfo.FileVersion != projectVersion + ".0" || applicationVersionInfo.ProductVersion != projectVersion)
    throw new InvalidOperationException("FileVersion/ProductVersion non corrispondono alla versione del progetto.");

var defaultVerification = new UpdateVerificationResult();
if (defaultVerification.Verified || defaultVerification.IsDefinitive ||
    defaultVerification.Status != UpdateVerificationStatuses.NotRun)
    throw new InvalidOperationException("Lo stato iniziale della verifica post-installazione non è sicuro.");

var watchdogNow = new DateTime(2026, 8, 24, 20, 0, 0, DateTimeKind.Utc);
var silentInstallerStatus = new UpdateRunStatus
{
    State = "Running",
    CurrentItemStartedUtc = watchdogNow - TimeSpan.FromMinutes(20),
    LastProgressUtc = watchdogNow - TimeSpan.FromMinutes(13),
    LastHeartbeatUtc = watchdogNow - TimeSpan.FromSeconds(5)
};
var silentDecision = UpdateWatchdogPolicy.Evaluate(
    silentInstallerStatus, watchdogNow, UpdateWatchdogThresholds.Default);
if (silentDecision.ShouldTerminate || !silentDecision.ShouldWarnProgress)
    throw new InvalidOperationException("Un installer silenzioso con heartbeat vivo viene terminato erroneamente.");

silentInstallerStatus.LastHeartbeatUtc = watchdogNow - TimeSpan.FromSeconds(80);
var staleHeartbeatDecision = UpdateWatchdogPolicy.Evaluate(
    silentInstallerStatus, watchdogNow, UpdateWatchdogThresholds.Default);
if (!staleHeartbeatDecision.ShouldTerminate ||
    staleHeartbeatDecision.TerminationReason != "runner-heartbeat-timeout")
    throw new InvalidOperationException("Il watchdog non rileva un heartbeat runner fermo.");

silentInstallerStatus.LastHeartbeatUtc = watchdogNow;
silentInstallerStatus.LastProgressUtc = watchdogNow;
silentInstallerStatus.CurrentItemStartedUtc = watchdogNow - TimeSpan.FromMinutes(91);
var absoluteTimeoutDecision = UpdateWatchdogPolicy.Evaluate(
    silentInstallerStatus, watchdogNow, UpdateWatchdogThresholds.Default);
if (!absoluteTimeoutDecision.ShouldTerminate ||
    absoluteTimeoutDecision.TerminationReason != "absolute-item-timeout")
    throw new InvalidOperationException("Il timeout massimo assoluto non viene applicato.");

var heartbeatStatusPath = Path.Combine(
    Path.GetTempPath(), $"updatecenter-heartbeat-smoke-{Guid.NewGuid():N}.json");
var fixedProgressUtc = watchdogNow - TimeSpan.FromMinutes(13);
try
{
    var heartbeatStatus = new UpdateRunStatus
    {
        State = "Running",
        LastHeartbeatUtc = watchdogNow,
        LastProgressUtc = fixedProgressUtc
    };
    using (var publisher = new ElevatedUpdateRunner.RunnerStatusPublisher(
               heartbeatStatusPath, heartbeatStatus, TimeSpan.FromMilliseconds(15)))
    {
        var initialHeartbeat = JsonStorage.Read<UpdateRunStatus>(heartbeatStatusPath)?.LastHeartbeatUtc
            ?? throw new InvalidOperationException("Heartbeat iniziale non pubblicato.");
        UpdateRunStatus? refreshedHeartbeat = null;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(2))
        {
            Thread.Sleep(25);
            refreshedHeartbeat = JsonStorage.Read<UpdateRunStatus>(heartbeatStatusPath);
            if (refreshedHeartbeat != null && refreshedHeartbeat.LastHeartbeatUtc > initialHeartbeat)
                break;
        }

        if (refreshedHeartbeat == null)
            throw new InvalidOperationException("Heartbeat periodico non pubblicato entro il timeout.");

        if (refreshedHeartbeat.LastHeartbeatUtc <= initialHeartbeat)
            throw new InvalidOperationException($"Heartbeat periodico non aggiornato entro il timeout (iniziale: {initialHeartbeat:o}, attuale: {refreshedHeartbeat.LastHeartbeatUtc:o}).");

        if (refreshedHeartbeat.LastProgressUtc != fixedProgressUtc)
            throw new InvalidOperationException("Heartbeat e progresso non sono mantenuti separati.");
    }
}
finally
{
    try { File.Delete(heartbeatStatusPath); } catch { }
}

var atomicRetryPath = Path.Combine(
    Path.GetTempPath(), $"updatecenter-atomic-retry-{Guid.NewGuid():N}.json");
try
{
    var atomicTransientOperations = new FakeAtomicFileOperations(
        failuresBeforeSuccess: 1,
        new IOException("Sharing violation simulata.", unchecked((int)0x80070020)));
    JsonStorage.WriteAtomic(
        atomicRetryPath,
        new UpdateRunStatus { State = "Completed", Message = "retry-ok" },
        "status-final",
        atomicTransientOperations,
        _ => { });
    var atomicallyWritten = JsonStorage.Read<UpdateRunStatus>(atomicRetryPath);
    if (atomicTransientOperations.MoveCalls != 2 || atomicallyWritten?.Message != "retry-ok")
        throw new InvalidOperationException("La pubblicazione atomica non recupera una sharing violation transitoria.");
}
finally
{
    try { File.Delete(atomicRetryPath); } catch { }
}

var persistentWriteCalls = 0;
using (var persistentPublisher = new ElevatedUpdateRunner.RunnerStatusPublisher(
           Path.Combine(Path.GetTempPath(), $"updatecenter-status-persistent-{Guid.NewGuid():N}.json"),
           new UpdateRunStatus { State = "Running" },
           TimeSpan.FromHours(1),
           (_, _, _) =>
           {
               persistentWriteCalls++;
               if (persistentWriteCalls > 1)
                   throw new UnauthorizedAccessException("Access denied simulato.");
           }))
{
    persistentPublisher.ReportProgress(25, "progress simulato");
    try
    {
        persistentPublisher.Complete(status => status.State = "Completed");
        throw new InvalidOperationException("L'errore persistente del canale status non è stato segnalato.");
    }
    catch (UpdateStatusChannelException ex) when (
        ex.Stage == "final" && ex.InnerException is UnauthorizedAccessException &&
        (ex.HResult & 0xFFFF) == 5)
    {
    }
}

var concurrentStatusPath = Path.Combine(
    Path.GetTempPath(), $"updatecenter-status-concurrent-{Guid.NewGuid():N}.json");
try
{
    JsonStorage.WriteAtomic(concurrentStatusPath, new UpdateRunStatus { State = "Running", CurrentIndex = 0 });
    var invalidReads = 0;
    var reader = Task.Run(() =>
    {
        for (var index = 0; index < 300; index++)
        {
            if (JsonStorage.Read<UpdateRunStatus>(concurrentStatusPath) is null)
                Interlocked.Increment(ref invalidReads);
        }
    });
    for (var index = 1; index <= 100; index++)
        JsonStorage.WriteAtomic(concurrentStatusPath, new UpdateRunStatus { State = "Running", CurrentIndex = index });
    await reader;
    var concurrentFinal = JsonStorage.Read<UpdateRunStatus>(concurrentStatusPath);
    if (invalidReads != 0 || concurrentFinal?.CurrentIndex != 100)
        throw new InvalidOperationException(
            $"Il reader concorrente ha osservato JSON parziale o corrotto: invalidReads={invalidReads}; final={concurrentFinal?.CurrentIndex}.");
}
finally
{
    try { File.Delete(concurrentStatusPath); } catch { }
}

AppPaths.EnsureCreated();
var localAppData = Path.GetFullPath(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) + Path.DirectorySeparatorChar;
// Assert the default production path independently of the isolated active fixture.
var statusRoot = Path.GetFullPath(AppPaths.ResolveDefaultRoot()) + Path.DirectorySeparatorChar;
if (!statusRoot.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase) ||
    statusRoot.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Il canale status usa una directory world-writable o fuori dal profilo chiamante.");
if (!string.Equals(Path.GetFullPath(AppPaths.DataDirectory), isolatedDataRoot, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Lo smoke test ha abbandonato la directory dati isolata.");

var unavailableDecision = UpdateResultPolicy.Resolve(
    installerSucceeded: true,
    restartRequired: false,
    new UpdateVerificationResult
    {
        IsDefinitive = false,
        Status = UpdateVerificationStatuses.Unavailable
    });
var oldVersionDecision = UpdateResultPolicy.Resolve(
    installerSucceeded: true,
    restartRequired: false,
    new UpdateVerificationResult
    {
        IsDefinitive = true,
        Status = UpdateVerificationStatuses.Failed
    });
var rebootDecision = UpdateResultPolicy.Resolve(
    installerSucceeded: true,
    restartRequired: true,
    new UpdateVerificationResult
    {
        IsDefinitive = false,
        Status = UpdateVerificationStatuses.PendingRestart
    });
var verifiedAfterInstallerError = UpdateResultPolicy.Resolve(
    installerSucceeded: false,
    restartRequired: false,
    new UpdateVerificationResult
    {
        IsDefinitive = true,
        Verified = true,
        Status = UpdateVerificationStatuses.Verified
    });
if (!unavailableDecision.Success || unavailableDecision.Verified ||
    oldVersionDecision.Success ||
    !rebootDecision.Success || rebootDecision.Verified ||
    rebootDecision.VerificationStatus != UpdateVerificationStatuses.PendingRestart ||
    !verifiedAfterInstallerError.Success || !verifiedAfterInstallerError.Verified)
    throw new InvalidOperationException("La semantica finale installer/verifica/riavvio non è coerente.");

var verifiedRun = new ItemRunResult
{
    Success = true,
    InstallerSucceeded = true,
    Verified = true,
    Outcome = UpdateOutcomes.Completed,
    ExecutionState = ItemExecutionState.Terminal,
    TerminalDisposition = ItemTerminalDisposition.Succeeded
};
var unverifiedRun = new ItemRunResult
{
    Success = true,
    InstallerSucceeded = true,
    Verified = false,
    VerificationStatus = UpdateVerificationStatuses.Unavailable,
    Outcome = UpdateOutcomes.Completed,
    ExecutionState = ItemExecutionState.Terminal,
    TerminalDisposition = ItemTerminalDisposition.Succeeded
};
if (!MainViewModel.ShouldRemoveCompletedUpdate(verifiedRun) ||
    MainViewModel.ShouldRemoveCompletedUpdate(unverifiedRun))
    throw new InvalidOperationException("Gli aggiornamenti vengono rimossi senza una verifica positiva.");

var editableItems = new ArrayList { new EditableSmokeItem() };
var editableView = new ListCollectionView(editableItems);
((IEditableCollectionViewAddNewItem)editableView).AddNewItem(new object());
if (MainViewModel.TryRefreshCollectionView(editableView, "smoke-add-new"))
    throw new InvalidOperationException("Refresh WPF eseguito durante AddNew.");
editableView.CancelNew();
if (!MainViewModel.TryRefreshCollectionView(editableView, "smoke-after-add-new"))
    throw new InvalidOperationException("Refresh WPF non ripristinato dopo AddNew.");
editableView.EditItem(editableItems[0]!);
if (MainViewModel.TryRefreshCollectionView(editableView, "smoke-edit-item"))
    throw new InvalidOperationException("Refresh WPF eseguito durante EditItem.");
editableView.CancelEdit();
if (!MainViewModel.TryRefreshCollectionView(editableView, "smoke-after-edit-item"))
    throw new InvalidOperationException("Refresh WPF non ripristinato dopo EditItem.");

var supportedUpdateTargetMethod = typeof(AppUpdateService).GetMethod(
    "IsSupportedUpdateTargetName", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Validazione del nome dell'eseguibile da aggiornare non trovata.");
bool IsSupportedUpdateTarget(string name) =>
    Convert.ToBoolean(supportedUpdateTargetMethod.Invoke(null, [name]));
if (!IsSupportedUpdateTarget("UpdateCenter.exe") ||
    !IsSupportedUpdateTarget("UpdateCenter-v1.0.7.exe") ||
    !IsSupportedUpdateTarget("UpdateCenter-v1.0.7-Portable.exe") ||
    !IsSupportedUpdateTarget("UpdateCenter-Portable.exe") ||
    IsSupportedUpdateTarget("AltroProgramma.exe"))
    throw new InvalidOperationException("La selezione degli eseguibili aggiornabili non è sicura o non supporta standard e portable.");

var setupSelfUpdateStartInfoMethod = typeof(AppUpdateService).GetMethod(
    "CreateSetupSelfUpdateStartInfo", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Preparazione del self-update Setup non trovata.");
var setupSelfUpdateStartInfo = (ProcessStartInfo?)setupSelfUpdateStartInfoMethod.Invoke(null, [@"C:\Temp\UpdateCenter-Setup-v1.1.4.exe"])
    ?? throw new InvalidOperationException("Preparazione del self-update Setup non disponibile.");
var expectedSetupArguments = new[] { "/VERYSILENT", "/NORESTART", "/CLOSEAPPLICATIONS", "/SUPPRESSMSGBOXES", "/SELFUPDATE" };
if (!setupSelfUpdateStartInfo.UseShellExecute ||
    !string.IsNullOrEmpty(setupSelfUpdateStartInfo.Verb) ||
    setupSelfUpdateStartInfo.FileName != @"C:\Temp\UpdateCenter-Setup-v1.1.4.exe" ||
    setupSelfUpdateStartInfo.WorkingDirectory != AppPaths.UpdatesDirectory ||
    !setupSelfUpdateStartInfo.ArgumentList.SequenceEqual(expectedSetupArguments, StringComparer.Ordinal))
    throw new InvalidOperationException("Il self-update Setup deve conservare percorso e argomenti senza richiedere elevazione.");

if (!UpdateCenter.App.CanStartAfterSetup([UpdateCenter.App.AfterSetupMode], () => (0u, 1u)) ||
    UpdateCenter.App.CanStartAfterSetup([UpdateCenter.App.AfterSetupMode], () => (1u, 1u)) ||
    UpdateCenter.App.CanStartAfterSetup([UpdateCenter.App.AfterSetupMode], () => (0u, 0u)) ||
    UpdateCenter.App.CanStartAfterSetup([UpdateCenter.App.AfterSetupMode], () => null) ||
    UpdateCenter.App.CanStartAfterSetup([UpdateCenter.App.AfterSetupMode, "--apply-update"],
        () => throw new InvalidOperationException("Gli argomenti non validi vanno respinti prima di leggere il token.")))
    throw new InvalidOperationException("Il riavvio dopo il Setup ha convalidato argomenti o token non ammessi.");

var installerScriptPath = Path.Combine(Directory.GetCurrentDirectory(), "installer.iss");
if (!File.Exists(installerScriptPath))
    throw new InvalidOperationException("Script Inno Setup non trovato per il controllo self-update.");
var installerScript = File.ReadAllText(installerScriptPath);
var runEntries = System.Text.RegularExpressions.Regex.Match(installerScript, @"(?ms)^\[Run\]\s*$(.*?)(?=^\[)")
    .Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries);
if (!installerScript.Contains("function IsSelfUpdate: Boolean;", StringComparison.Ordinal) ||
    !installerScript.Contains("ParamCount", StringComparison.Ordinal) ||
    !installerScript.Contains("ParamStr(Index)", StringComparison.Ordinal) ||
    !installerScript.Contains("'/SELFUPDATE'", StringComparison.Ordinal) ||
    !System.Text.RegularExpressions.Regex.IsMatch(installerScript,
        @"(?s)\bif\s+CurStep\s*=\s*ssDone\s+then\s+begin\s+RestartAfterSelfUpdate\s*;"))
    throw new InvalidOperationException("Il rilancio Inno Setup non è limitato a un solo self-update riuscito.");
if (runEntries.Count(line => line.Contains("Filename: \"{app}\\{#MyAppExeName}\"", StringComparison.Ordinal)) != 1 ||
    !runEntries.Any(line => line.Contains("Parameters: \"--after-setup\"", StringComparison.Ordinal) &&
        line.Contains("Description: \"{cm:LaunchUpdateCenter}\"", StringComparison.Ordinal) &&
        line.Contains("WorkingDir: \"{app}\"", StringComparison.Ordinal) &&
        line.Contains("nowait postinstall skipifsilent", StringComparison.Ordinal) &&
        line.Contains("Check: CanLaunchAfterInteractiveSetup", StringComparison.Ordinal)) ||
    !IsSupportedUpdateTarget("UpdateCenter-v1.1.4-Portable.exe"))
    throw new InvalidOperationException("Il comportamento del Setup manuale o del percorso Portable è regredito.");

var settings = new AppSettings();
if (!settings.CheckAppUpdatesAutomatically)
    throw new InvalidOperationException("Il controllo automatico deve essere attivo per impostazione predefinita.");
if (!settings.NotifyWhenUpdatesAreAvailable || settings.LanguageMode != "it" || settings.AutomaticScanInterval != "Off")
    throw new InvalidOperationException("Le nuove preferenze predefinite non sono valide.");
var legacyIntervalSettings = new AppSettings { AutomaticScanInterval = "Ogni giorno" };
if (!legacyIntervalSettings.ApplyMigrations() || legacyIntervalSettings.AutomaticScanInterval != "Daily" ||
    AppSettings.NormalizeAutomaticScanInterval("Weekly") != "Weekly")
    throw new InvalidOperationException("La frequenza delle scansioni automatiche non viene normalizzata correttamente.");

var smallScale = TypographyOptions.ScaleFor("Piccola");
var mediumScale = TypographyOptions.ScaleFor("Media");
var largeScale = TypographyOptions.ScaleFor("Grande");
if (smallScale != 1.10 || !(smallScale < mediumScale && mediumScale < largeScale))
    throw new InvalidOperationException("La progressione delle dimensioni del testo non è valida.");

var legacyMediumSettings = new AppSettings { DefaultsRevision = 1, FontSizeMode = "Media" };
if (!legacyMediumSettings.ApplyMigrations() || legacyMediumSettings.FontSizeMode != "Piccola")
    throw new InvalidOperationException("La vecchia dimensione Media non è stata migrata a Piccola.");
var legacyLargeSettings = new AppSettings { DefaultsRevision = 1, FontSizeMode = "Grande" };
legacyLargeSettings.ApplyMigrations();
if (legacyLargeSettings.FontSizeMode != "Grande")
    throw new InvalidOperationException("La preferenza Grande non deve essere ridotta durante la migrazione.");

if (DriverVersionComparer.Compare("32.0.21043.19003", "32.0.21043.1000") <= 0 ||
    DriverVersionComparer.Compare("6.0.9954.1", "6.0.9954.1") != 0 ||
    DriverVersionComparer.Compare("25.040.2.218", "25.40.2.217") <= 0)
    throw new InvalidOperationException("Confronto delle versioni driver non valido.");

var wingetItalian = string.Join('\n',
    $"{"Nome",-24}{"Id",-25}{"Versione",-16}{"Disponibile",-16}Origine",
    new string('-', 90),
    $"{"Opera GX Stable",-24}{"Opera.OperaGX",-25}{"133.0.5932.39",-16}{"133.0.5932.56",-16}winget");
var wingetEnglish = string.Join('\n',
    $"{"Name",-24}{"Id",-25}{"Version",-16}{"Available",-16}Source",
    new string('-', 90),
    $"{"PowerToys (Preview)",-24}{"Microsoft.PowerToys",-25}{"0.90.0",-16}{"0.91.0",-16}winget");
var parsedItalian = WinGetService.ParseUpgradeTable(wingetItalian);
var parsedEnglish = WinGetService.ParseUpgradeTable(wingetEnglish);
var wingetRuntime = string.Join('\n',
    $"{"Name",-28}{"Id",-38}{"Version",-16}{"Available",-16}Source",
    new string('-', 104),
    $"{"Microsoft Visual C++",-28}{"Microsoft.VCRedist.2015+.x64",-38}{"14.40.1",-16}{"14.42.2",-16}winget");
var parsedRuntime = WinGetService.ParseUpgradeTable(wingetRuntime);
if (parsedItalian.Count != 1 || parsedItalian[0].Id != "Opera.OperaGX" ||
    parsedItalian[0].AvailableVersion != "133.0.5932.56")
    throw new InvalidOperationException("Parsing della tabella WinGet italiana non riuscito.");
if (parsedEnglish.Count != 1 || parsedEnglish[0].Id != "Microsoft.PowerToys")
    throw new InvalidOperationException("Parsing della tabella WinGet inglese non riuscito.");
if (parsedRuntime.Count != 1 || parsedRuntime[0].Kind != UpdateKind.Runtime)
    throw new InvalidOperationException("Un pacchetto runtime WinGet non è stato classificato correttamente.");

var installedInventory = string.Join('\n',
    $"{"Nome",-24}{"Id",-25}{"Versione",-16}{"Disponibile",-16}Origine",
    new string('-', 90),
    $"{"Opera GX Stable",-24}{"Opera.OperaGX",-25}{"133.0.5932.39",-16}{"",-16}winget");
var installedRows = WinGetService.ParsePackageRows(installedInventory);
var verificationAttempt = 0;
var delayedWinGetVerification = WinGetService.VerifyInstallation(
    new PlanItem
    {
        Id = "Example.DelayedInventory",
        Name = "Delayed Inventory",
        Source = "winget",
        InstalledVersion = "1.0.0",
        AvailableVersion = "2.0.0"
    },
    (selector, value) =>
    {
        if (selector != "--id" || value != "Example.DelayedInventory")
            throw new InvalidOperationException("La verifica WinGet non usa l'ID esatto.");
        verificationAttempt++;
        var version = verificationAttempt == 1 ? "1.0.0" : "2.0.0";
        return (
            new ProcessResult(0, "", "", "winget list --id Example.DelayedInventory --exact"),
            new List<WinGetPackageRow>
            {
                new("Delayed Inventory", "Example.DelayedInventory", version, "", "winget")
            });
    },
    maxAttempts: 3,
    waitBeforeRetry: _ => { });
if (!delayedWinGetVerification.Verified || verificationAttempt != 2)
    throw new InvalidOperationException("La verifica WinGet non accetta l'inventario aggiornato a un retry successivo.");

var uninstalledCandidate = new UpdateItem
{
    Id = "Example.NotInstalled",
    Name = "Programma non installato",
    Kind = UpdateKind.Software,
    InstalledVersion = "1.0",
    AvailableVersion = "2.0"
};
var filterInstalledMethod = typeof(WinGetService).GetMethod(
    "FilterVerifiedInstalledCandidates", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Filtro delle installazioni WinGet verificate non trovato.");
var verifiedCandidates = ((IEnumerable<UpdateItem>?)filterInstalledMethod.Invoke(
    null, [parsedItalian.Concat([uninstalledCandidate]).ToList(), installedRows]))?.ToList()
    ?? throw new InvalidOperationException("Filtro delle installazioni WinGet non eseguibile.");
if (verifiedCandidates.Count != 1 || verifiedCandidates[0].Id != "Opera.OperaGX")
    throw new InvalidOperationException("Un software non installato è stato incluso negli aggiornamenti WinGet.");

if (WinGetService.ClassifyOutcome(new ProcessResult(unchecked((int)0x8A15002B), "", "")) != UpdateOutcomes.NotApplicable ||
    WinGetService.ClassifyOutcome(new ProcessResult(unchecked((int)0x8A15008E), "", "")) != UpdateOutcomes.ManualRequired ||
    WinGetService.ClassifyOutcome(new ProcessResult(unchecked((int)0x8A150114), "", "")) != UpdateOutcomes.ManualRequired ||
    WinGetService.ClassifyOutcome(new ProcessResult(0, "", "")) != UpdateOutcomes.Completed)
    throw new InvalidOperationException("Classificazione degli esiti WinGet non valida.");

var fileInUseResult = new ProcessResult(
    1,
    "",
    "OBS Studio is already running. Please close the application before continuing.");
var realItalianFileInUseResult = new ProcessResult(
    6,
    "I file modificati dal programma di installazione sono attualmente utilizzati da un'applicazione diversa.\n" +
    "Chiudere le applicazioni, quindi riprovare.\n" +
    "Programma di installazione non riuscito con codice di uscita: '6'",
    "");
var definitiveOldTargetDecision = UpdateResultPolicy.Resolve(
    installerSucceeded: false,
    restartRequired: false,
    new UpdateVerificationResult
    {
        IsDefinitive = true,
        Verified = false,
        Status = UpdateVerificationStatuses.Failed,
        Message = "La versione installata è ancora quella precedente."
    });
var realItalianFailureReason = WinGetService.ClassifyFailureReason(
    realItalianFileInUseResult,
    definitiveOldTargetDecision.Success);
if (!WinGetService.IsFileInUseFailure(fileInUseResult) ||
    realItalianFailureReason != UpdateFailureReasons.FilesInUse ||
    WinGetService.ClassifyFailureReason(
        new ProcessResult(6, "Errore generico dell'installer.", ""),
        finalSuccess: false) != UpdateFailureReasons.None)
    throw new InvalidOperationException("La classificazione conservativa dei file in uso non è valida.");

var obsRoot = @"C:\Program Files\obs-studio";
var obsPath = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";
if (!WinGetProcessOperations.IsAttributedProcess("obs64", obsPath, [obsRoot], []) ||
    WinGetProcessOperations.IsAttributedProcess("obs64", @"C:\Tools\obs64.exe", [obsRoot], []) ||
    WinGetProcessOperations.IsAttributedProcess("explorer", obsPath, [obsRoot], [obsPath]) ||
    WinGetProcessOperations.RegistrationNameMatches("OBS Studio Beta", "OBS Studio"))
    throw new InvalidOperationException("L'attribuzione conservativa dei processi WinGet non è valida.");

var blockedItem = new UpdateItem
{
    Id = "OBSProject.OBSStudio",
    Name = "OBS Studio",
    Kind = UpdateKind.Software,
    Source = "winget", // M5 requires an explicit source; no implicit source fallback.
    InstalledVersion = "31.0",
    AvailableVersion = "31.1"
};
var blockedResult = new ItemRunResult
{
    Id = blockedItem.Id,
    Name = blockedItem.Name,
    Success = false,
    ResultCode = 1,
    FailureReason = UpdateFailureReasons.FilesInUse,
    Diagnostics = "Codice di uscita: 1\nOBS Studio is already running."
};
var expectedObsSharedRoot = Path.GetFullPath(Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "obs-studio-hook"));
var obsHint = PackageRecoveryHints.Get("OBSProject.OBSStudio");
if (obsHint.SharedResourceRoots.Count != 1 ||
    !obsHint.SharedResourceRoots[0].Equals(expectedObsSharedRoot, StringComparison.OrdinalIgnoreCase) ||
    PackageRecoveryHints.Get("OBSProject.Other").SharedResourceRoots.Count != 0 ||
    PackageRecoveryHints.Get("obsproject.obsstudio").SharedResourceRoots.Count != 0)
    throw new InvalidOperationException("Gli hint shared-resource OBS non usano il package ID esatto.");

var interactivePlanItem = ElevatedUpdateRunner.ToPlanItem(blockedItem);
var interactiveArguments = WinGetService.BuildInteractiveArguments(interactivePlanItem);
var interactiveArgumentList = interactiveArguments.ToList();
var interactiveIdIndex = interactiveArgumentList.IndexOf("--id");
var interactiveSourceIndex = interactiveArgumentList.IndexOf("--source");
if (interactiveArguments.Contains("--silent", StringComparer.OrdinalIgnoreCase) ||
    interactiveArguments.Contains("--disable-interactivity", StringComparer.OrdinalIgnoreCase) ||
    !interactiveArguments.Contains("--interactive", StringComparer.OrdinalIgnoreCase) ||
    !interactiveArguments.Contains("--exact", StringComparer.OrdinalIgnoreCase) ||
    !interactiveArguments.Contains("--id", StringComparer.OrdinalIgnoreCase) ||
    !interactiveArguments.Contains("--source", StringComparer.OrdinalIgnoreCase) ||
    !interactiveArguments.Contains("winget", StringComparer.OrdinalIgnoreCase) ||
    interactiveIdIndex < 0 || interactiveIdIndex + 1 >= interactiveArgumentList.Count ||
    interactiveArgumentList[interactiveIdIndex + 1] != blockedItem.Id ||
    interactiveSourceIndex < 0 || interactiveSourceIndex + 1 >= interactiveArgumentList.Count ||
    interactiveArgumentList[interactiveSourceIndex + 1] != "winget")
    throw new InvalidOperationException("Il comando WinGet interattivo non mantiene i vincoli richiesti.");

var interactiveVerificationCalls = 0;
var evaluatedInteractiveResult = ElevatedUpdateRunner.EvaluateInteractiveResultForTest(
    interactivePlanItem,
    new ProcessResult(6, "Installer interattivo terminato.", "", "winget interactive"),
    _ =>
    {
        interactiveVerificationCalls++;
        return new UpdateVerificationResult
        {
            IsDefinitive = true,
            Verified = true,
            Status = UpdateVerificationStatuses.Verified,
            Message = "Versione target installata.",
            Diagnostics = "QueryInstalled exact ID: target confermato."
        };
    });
if (interactiveVerificationCalls != 1 || !evaluatedInteractiveResult.Success ||
    !evaluatedInteractiveResult.Verified || evaluatedInteractiveResult.ResultCode != 6 ||
    evaluatedInteractiveResult.Phase != "winget-interactive")
    throw new InvalidOperationException("L'installer interattivo non applica sempre la verifica post-installazione.");

var obsHookPath = Path.Combine(expectedObsSharedRoot, "obs-hook.dll");
var obsCandidate = new WinGetProcessCandidate(1234, "obs64", obsPath);
var recoveryContext = new WinGetRecoveryContext(
    blockedItem.Id,
    [obsRoot],
    [obsPath],
    [expectedObsSharedRoot],
    [obsHookPath],
    [obsPath, obsHookPath],
    [obsCandidate]);
var packageBlocker = new RestartManagerBlocker(
    obsCandidate.ProcessId,
    "OBS Studio",
    "",
    RestartManagerApplicationType.MainWindow,
    0,
    true,
    RestartManagerRebootReason.None,
    obsPath,
    [obsPath],
    Liveness: RestartManagerProcessLiveness.Live);
var externalBlocker = new RestartManagerBlocker(
    4321,
    "Plugin host esterno",
    "",
    RestartManagerApplicationType.OtherWindow,
    0,
    false,
    RestartManagerRebootReason.None,
    @"C:\Tools\plugin-host.exe",
    [obsHookPath],
    Liveness: RestartManagerProcessLiveness.Live);
var unknownBlocker = new RestartManagerBlocker(
    5432,
    "Processo senza evidenza",
    "",
    RestartManagerApplicationType.OtherWindow,
    0,
    false,
    RestartManagerRebootReason.None,
    @"C:\Tools\unknown.exe",
    [],
    Liveness: RestartManagerProcessLiveness.Live);
var serviceBlocker = new RestartManagerBlocker(
    888,
    "Servizio condiviso",
    "SharedService",
    RestartManagerApplicationType.Service,
    0,
    false,
    RestartManagerRebootReason.None,
    @"C:\Windows\System32\svchost.exe",
    [obsHookPath],
    ServiceMappings:
    [
        new WindowsServiceProcessSnapshot(
            "SharedService", "Servizio condiviso", 888,
            WindowsServiceControl.ServiceWin32ShareProcess,
            WindowsServiceControl.ServiceRunning,
            @"C:\Windows\System32\svchost.exe", 3)
    ],
    Liveness: RestartManagerProcessLiveness.Live);

var packageDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath, packageBlocker), recoveryContext);
var externalDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath, externalBlocker), recoveryContext);
var unknownDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath, unknownBlocker), recoveryContext);
var serviceDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath, serviceBlocker), recoveryContext);
var noBlockerDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath), recoveryContext);
if (packageDecision.Action != WinGetRecoveryAction.CloseConfirmedBlockers ||
    packageDecision.Blockers.Single().Classification != WinGetBlockerClassification.PackageOwned ||
    externalDecision.Action != WinGetRecoveryAction.CloseConfirmedBlockers ||
    externalDecision.Blockers.Single().Classification != WinGetBlockerClassification.ExternalConfirmed ||
    unknownDecision.Action != WinGetRecoveryAction.ManualIntervention ||
    unknownDecision.Blockers.Single().Classification != WinGetBlockerClassification.Unknown ||
    serviceDecision.Action != WinGetRecoveryAction.ManualIntervention ||
    serviceDecision.Blockers.Single().Classification != WinGetBlockerClassification.SystemOrShared ||
    noBlockerDecision.Action != WinGetRecoveryAction.Retry)
    throw new InvalidOperationException("La policy Restart Manager dei blocker non è conservativa.");

var noBlockerOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var noBlockerPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: false);
var noBlockerService = new WinGetProcessRecoveryService(
    noBlockerOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath),
        SuccessfulRestartManagerQuery(obsPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var noBlockerPreparation = noBlockerService.PrepareRetry(blockedItem, blockedResult, noBlockerPrompt);
if (!noBlockerPreparation.ShouldRetry || noBlockerOperations.CloseCalls != 0)
    throw new InvalidOperationException("L'assenza di blocker Restart Manager non autorizza il retry diretto.");

var gracefulOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var gracefulPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: false);
var gracefulService = new WinGetProcessRecoveryService(
    gracefulOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath),
        SuccessfulRestartManagerQuery(obsPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var gracefulPreparation = gracefulService.PrepareRetry(blockedItem, blockedResult, gracefulPrompt);
if (!gracefulPreparation.ShouldRetry || gracefulOperations.CloseCalls != 1 ||
    gracefulOperations.KillCalls != 0)
    throw new InvalidOperationException("La chiusura pulita non viene verificata nuovamente con Restart Manager.");

var residualOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var residualPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: false);
var residualService = new WinGetProcessRecoveryService(
    residualOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker)),
    pollingDelay: new FakeRecoveryPollingDelay());
var residualPreparation = residualService.PrepareRetry(blockedItem, blockedResult, residualPrompt);
if (residualPreparation.ShouldRetry || residualOperations.CloseCalls != 1 ||
    residualOperations.KillCalls != 0 || residualPrompt.KillPrompts != 1)
    throw new InvalidOperationException("Un blocker residuo deve impedire il retry senza kill esplicito.");

var forcedOperations = new FakeWinGetProcessOperations(recoveryContext, [obsCandidate], []);
var forcedPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: true);
var forcedService = new WinGetProcessRecoveryService(
    forcedOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath),
        SuccessfulRestartManagerQuery(obsPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var forcedPreparation = forcedService.PrepareRetry(blockedItem, blockedResult, forcedPrompt);
if (!forcedPreparation.ShouldRetry || forcedOperations.CloseCalls != 1 ||
    forcedOperations.KillCalls != 1 || forcedPrompt.KillPrompts != 1)
    throw new InvalidOperationException("La terminazione forzata confermata non viene riverificata con Restart Manager.");

var externalOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var externalPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: true);
var externalService = new WinGetProcessRecoveryService(
    externalOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsHookPath, externalBlocker),
        SuccessfulRestartManagerQuery(obsHookPath, externalBlocker),
        SuccessfulRestartManagerQuery(obsHookPath),
        SuccessfulRestartManagerQuery(obsHookPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var externalPreparation = externalService.PrepareRetry(blockedItem, blockedResult, externalPrompt);
if (!externalPreparation.ShouldRetry || externalOperations.CloseCalls != 1 ||
    externalOperations.KillCalls != 0 || externalPrompt.ManualPrompts != 0)
    throw new InvalidOperationException("Un blocker esterno confermato non segue la chiusura controllata.");

var unknownOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var unknownPrompt = new FakeWinGetRecoveryPrompt(confirmClose: true, confirmKill: true);
var unknownService = new WinGetProcessRecoveryService(
    unknownOperations,
    new FakeRestartManagerService(SuccessfulRestartManagerQuery(obsHookPath, unknownBlocker)),
    pollingDelay: new FakeRecoveryPollingDelay());
var unknownPreparation = unknownService.PrepareRetry(blockedItem, blockedResult, unknownPrompt);
if (unknownPreparation.ShouldRetry || unknownOperations.CloseCalls != 0 ||
    unknownOperations.KillCalls != 0 || unknownPrompt.ManualPrompts != 1)
    throw new InvalidOperationException("Un blocker senza evidenza RM non deve essere terminato.");

var unavailableContext = recoveryContext with { FallbackCandidates = [] };
var unavailableOperations = new FakeWinGetProcessOperations(unavailableContext, [], []);
var unavailablePrompt = new FakeWinGetRecoveryPrompt(
    confirmClose: true, confirmKill: true, confirmInteractive: true);
var unavailableService = new WinGetProcessRecoveryService(
    unavailableOperations,
    new FakeRestartManagerService(new RestartManagerQueryResult(
        Available: false,
        Succeeded: false,
        Resources: [obsPath],
        Blockers: [],
        RebootReason: RestartManagerRebootReason.None,
        ErrorCode: 1,
        Diagnostics: "Restart Manager non disponibile.")),
    pollingDelay: new FakeRecoveryPollingDelay());
var unavailablePreparation = unavailableService.PrepareRetry(blockedItem, blockedResult, unavailablePrompt);
if (unavailablePreparation.ShouldRetry || !unavailablePreparation.ShouldRunInteractive ||
    unavailableOperations.CloseCalls != 0 || unavailableOperations.KillCalls != 0 ||
    unavailablePrompt.InteractivePrompts != 1)
    throw new InvalidOperationException("Il fallback interattivo non è disponibile senza blocker identificabili.");

var fixedOptionsPrompt = new FakeWinGetRecoveryPrompt(true, true, confirmInteractive: true);
blockedItem.WinGetBinding = new("user", "MSIX\\fixture", "S-1-5-21-1000", "v1.30.310", "", "msix", "x64", "Safe");
var fixedOptionsRecovery = unavailableService.PrepareRetry(blockedItem, blockedResult, fixedOptionsPrompt);
blockedItem.WinGetBinding = null;
if (fixedOptionsRecovery.ShouldRunInteractive || fixedOptionsPrompt.InteractivePrompts != 0 || fixedOptionsPrompt.ManualPrompts != 1)
    throw new InvalidOperationException("Fixed installer options must offer manual file closure without an interactive installer prompt.");

// A: un blocker transitorio deve risultare pulito solo dopo due scansioni consecutive.
var transientOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var transientService = new WinGetProcessRecoveryService(
    transientOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath),
        SuccessfulRestartManagerQuery(obsPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var transientPreparation = transientService.PrepareRetry(
    blockedItem, blockedResult, new FakeWinGetRecoveryPrompt(true, false));
if (!transientPreparation.ShouldRetry || transientOperations.CloseCalls != 0 ||
    !transientPreparation.Diagnostics.Contains("Due query consecutive", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Un blocker transitorio non viene stabilizzato su due scansioni pulite.");

// B/C: il path esatto è identità stabile; il solo display name non lo è.
var recurringPidBlocker = packageBlocker with { ProcessId = 200 };
var firstClassified = WinGetRecoveryDecisionPolicy.ClassifyBlocker(packageBlocker with { ProcessId = 100 }, recoveryContext);
var recurringClassified = WinGetRecoveryDecisionPolicy.MarkRecurring(
    WinGetRecoveryDecisionPolicy.ClassifyBlocker(recurringPidBlocker, recoveryContext),
    [firstClassified]);
if (recurringClassified.Classification != WinGetBlockerClassification.RecurringProcess ||
    !recurringClassified.Recreated)
    throw new InvalidOperationException("Due PID con lo stesso executable path non sono correlati come recurring process.");
var unknownSameNameFirst = unknownBlocker with { ProcessId = 100, ExecutablePath = "", EvidenceResources = [obsHookPath] };
var unknownSameNameSecond = unknownSameNameFirst with { ProcessId = 200 };
var unknownNameClassified = WinGetRecoveryDecisionPolicy.MarkRecurring(
    WinGetRecoveryDecisionPolicy.ClassifyBlocker(unknownSameNameSecond, recoveryContext),
    [WinGetRecoveryDecisionPolicy.ClassifyBlocker(unknownSameNameFirst, recoveryContext)]);
if (unknownNameClassified.Classification != WinGetBlockerClassification.Unknown || unknownNameClassified.Recreated)
    throw new InvalidOperationException("Il solo display name è stato usato come identità stabile.");

// RM stale/dead: un record residuo verificato morto non è un blocker vivo.
var livePid100 = packageBlocker with { ProcessId = 100 };
var deadGhostPid100 = livePid100 with
{
    ExecutablePath = "",
    Liveness = RestartManagerProcessLiveness.DeadOrStale,
    LivenessDiagnostics = "OpenProcess conferma che PID 100 non esiste più."
};
var staleOperations = new FakeWinGetProcessOperations(
    recoveryContext,
    [new WinGetProcessCandidate(100, "obs64", obsPath)],
    []);
var staleService = new WinGetProcessRecoveryService(
    staleOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, deadGhostPid100),
        SuccessfulRestartManagerQuery(obsPath, deadGhostPid100)),
    pollingDelay: new FakeRecoveryPollingDelay());
var stalePreparation = staleService.PrepareRetry(
    blockedItem, blockedResult, new FakeWinGetRecoveryPrompt(true, true));
if (!stalePreparation.ShouldRetry || staleOperations.KillCalls != 1 ||
    !stalePreparation.Diagnostics.Contains("DeadOrStale", StringComparison.Ordinal))
    throw new InvalidOperationException("Un PID RM dead/stale causa ancora ManualIntervention prima delle due scansioni clean.");

var recurringPid200 = livePid100 with { ProcessId = 200 };
var recurringOperations = new FakeWinGetProcessOperations(
    recoveryContext,
    [new WinGetProcessCandidate(100, "obs64", obsPath)],
    []);
var recurringService = new WinGetProcessRecoveryService(
    recurringOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, livePid100),
        SuccessfulRestartManagerQuery(obsPath, recurringPid200),
        SuccessfulRestartManagerQuery(obsPath, recurringPid200)),
    pollingDelay: new FakeRecoveryPollingDelay());
var recurringPreparation = recurringService.PrepareRetry(
    blockedItem, blockedResult, new FakeWinGetRecoveryPrompt(true, true));
if (recurringPreparation.ShouldRetry ||
    !recurringPreparation.Diagnostics.Contains(nameof(WinGetBlockerClassification.RecurringProcess), StringComparison.Ordinal))
    throw new InvalidOperationException("Un nuovo PID vivo con executable path identico non viene classificato RECURRING_PROCESS.");

var liveWithoutPath = unknownBlocker with
{
    ProcessId = 100,
    ExecutablePath = "",
    EvidenceResources = [obsHookPath],
    Liveness = RestartManagerProcessLiveness.Live
};
var liveWithoutPathDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsHookPath, liveWithoutPath), recoveryContext);
if (liveWithoutPathDecision.Action != WinGetRecoveryAction.ManualIntervention ||
    liveWithoutPathDecision.Blockers.Single().Classification != WinGetBlockerClassification.Unknown)
    throw new InvalidOperationException("Un PID vivo senza path risolvibile non resta UNKNOWN/conservativo.");

var unknownLiveness = packageBlocker with
{
    ProcessId = 100,
    Liveness = RestartManagerProcessLiveness.Unknown,
    LivenessDiagnostics = "Access denied simulato."
};
var unknownLivenessDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsPath, unknownLiveness), recoveryContext);
if (unknownLivenessDecision.Action != WinGetRecoveryAction.ManualIntervention)
    throw new InvalidOperationException("LivenessUnknown non impedisce la remediation automatica.");

var ghostAndLiveDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsHookPath, deadGhostPid100, externalBlocker), recoveryContext);
if (ghostAndLiveDecision.Action == WinGetRecoveryAction.Retry)
    throw new InvalidOperationException("Un dead RM ghost ha nascosto un blocker vivo differente.");

var rebootDecisionRm = WinGetRecoveryDecisionPolicy.Evaluate(
    new RestartManagerQueryResult(
        Available: true,
        Succeeded: true,
        Resources: [obsPath],
        Blockers: [deadGhostPid100],
        RebootReason: RestartManagerRebootReason.PermissionDenied,
        ErrorCode: 0,
        Diagnostics: "Reboot reason simulata."),
    recoveryContext);
if (rebootDecisionRm.Action != WinGetRecoveryAction.RestartRequired)
    throw new InvalidOperationException("Una reboot reason RM non impedisce il retry.");

var thirdPartyServiceSnapshot = new WindowsServiceProcessSnapshot(
    "VendorAgent", "Vendor Background Agent", 700,
    WindowsServiceControl.ServiceWin32OwnProcess,
    WindowsServiceControl.ServiceRunning,
    @"C:\Vendor\Agent.exe", 1);
var dedicatedServiceBlocker = new RestartManagerBlocker(
    700, "Vendor Background Agent", "VendorAgent",
    RestartManagerApplicationType.Service, 0, false,
    RestartManagerRebootReason.None, @"C:\Vendor\Agent.exe", [obsHookPath],
    ServiceMappings: [thirdPartyServiceSnapshot],
    Liveness: RestartManagerProcessLiveness.Live);
var directServiceDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsHookPath, dedicatedServiceBlocker), recoveryContext);
if (directServiceDecision.Action != WinGetRecoveryAction.StopConfirmedService ||
    directServiceDecision.Blockers.Single().Classification != WinGetBlockerClassification.ThirdPartyService)
    throw new InvalidOperationException("Il service short name verificato non classifica un servizio dedicato third-party.");

// E: una catena parent conduce a un servizio solo quando il mapping PID/service è univoco.
var parentServiceBlocker = externalBlocker with
{
    ProcessId = 701,
    ParentProcessId = 700,
    ParentChain =
    [
        new RestartManagerParentSnapshot(
            700, 4, @"C:\Vendor\Agent.exe", [thirdPartyServiceSnapshot])
    ]
};
var parentServiceDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsHookPath, parentServiceBlocker), recoveryContext);
if (parentServiceDecision.Action != WinGetRecoveryAction.StopConfirmedService ||
    parentServiceDecision.Blockers.Single().Identity.Kind != WinGetStableIdentityKind.ParentService)
    throw new InvalidOperationException("La parent chain univoca non viene correlata al servizio dedicato.");

// F/K: mapping condiviso, sistema e unknown non autorizzano stop o kill.
var ambiguousService = thirdPartyServiceSnapshot with
{
    ServiceType = WindowsServiceControl.ServiceWin32ShareProcess,
    ServicesInProcess = 2
};
var ambiguousBlocker = dedicatedServiceBlocker with { ServiceMappings = [ambiguousService] };
var ambiguousDecision = WinGetRecoveryDecisionPolicy.Evaluate(
    SuccessfulRestartManagerQuery(obsHookPath, ambiguousBlocker), recoveryContext);
if (ambiguousDecision.Action != WinGetRecoveryAction.ManualIntervention ||
    ambiguousDecision.Blockers.Single().Classification != WinGetBlockerClassification.SystemOrShared)
    throw new InvalidOperationException("Un mapping service shared/ambiguo ha autorizzato una remediation automatica.");

// G/H: un servizio fermato viene sempre riportato a Running, anche se WinGet fallisce.
foreach (var retrySucceeds in new[] { true, false })
{
    var lifecycleControl = new FakeWindowsServiceControl(thirdPartyServiceSnapshot);
    var lifecycleRecovery = new WinGetProcessRecoveryService(
        new FakeWinGetProcessOperations(recoveryContext, [], []),
        new FakeRestartManagerService(
            SuccessfulRestartManagerQuery(obsHookPath, dedicatedServiceBlocker),
            SuccessfulRestartManagerQuery(obsHookPath, dedicatedServiceBlocker),
            SuccessfulRestartManagerQuery(obsHookPath),
            SuccessfulRestartManagerQuery(obsHookPath)),
        lifecycleControl,
        new FakeRecoveryPollingDelay());
    var lifecyclePrompt = new FakeWinGetRecoveryPrompt(
        confirmClose: false, confirmKill: false, confirmServiceStop: true);
    var lifecycleResult = await WinGetSingleRetryPolicy.ExecuteAsync(
        blockedItem,
        CloneBlockedResult(blockedResult),
        () => lifecycleRecovery.PrepareRetry(blockedItem, blockedResult, lifecyclePrompt),
        () => Task.FromResult(new ItemRunResult
        {
            Id = blockedItem.Id,
            Success = retrySucceeds,
            FailureReason = retrySucceeds ? UpdateFailureReasons.None : "GenericFailure",
            Diagnostics = retrySucceeds ? "Retry riuscito." : "WinGet fallito dopo lo stop."
        }));
    if (lifecycleControl.StopCalls != 1 || lifecycleControl.StartCalls != 1 ||
        !lifecycleResult.Diagnostics.Contains("Ripristino servizio", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Il servizio non viene sempre ripristinato nel finally del retry.");
}
var exceptionLifecycleControl = new FakeWindowsServiceControl(thirdPartyServiceSnapshot);
var exceptionObserved = false;
try
{
    await WinGetSingleRetryPolicy.ExecuteAsync(
        blockedItem,
        CloneBlockedResult(blockedResult),
        () => new WinGetRecoveryPreparation(
            true,
            "Servizio già fermato per il test.",
            recoveryContext,
            Lease: new WinGetServiceRecoveryLease(
                exceptionLifecycleControl, "VendorAgent", true, TimeSpan.FromSeconds(1))),
        () => Task.FromException<ItemRunResult>(new InvalidOperationException("Errore simulato.")));
}
catch (InvalidOperationException ex) when (ex.Message == "Errore simulato.")
{
    exceptionObserved = true;
}
if (!exceptionObserved || exceptionLifecycleControl.StartCalls != 1)
    throw new InvalidOperationException("Un'eccezione durante WinGet lascia il servizio fermo.");

// I/J: un blocker rimosso consente un solo retry; se resta si usa il fallback senza retry inutile.
var singleRetryOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var singleRetryRecovery = new WinGetProcessRecoveryService(
    singleRetryOperations,
    new FakeRestartManagerService(
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath, packageBlocker),
        SuccessfulRestartManagerQuery(obsPath),
        SuccessfulRestartManagerQuery(obsPath)),
    pollingDelay: new FakeRecoveryPollingDelay());
var automaticRetryCount = 0;
await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    CloneBlockedResult(blockedResult),
    () => singleRetryRecovery.PrepareRetry(
        blockedItem, blockedResult, new FakeWinGetRecoveryPrompt(true, false)),
    () =>
    {
        automaticRetryCount++;
        return Task.FromResult(new ItemRunResult { Id = blockedItem.Id, Success = true });
    });
if (automaticRetryCount != 1)
    throw new InvalidOperationException("La remediation pulita non rispetta il limite di un retry WinGet.");

var persistentOperations = new FakeWinGetProcessOperations(recoveryContext, [obsCandidate], [obsCandidate]);
var persistentPrompt = new FakeWinGetRecoveryPrompt(
    confirmClose: true, confirmKill: false, confirmInteractive: true);
var persistentRecovery = new WinGetProcessRecoveryService(
    persistentOperations,
    new FakeRestartManagerService(SuccessfulRestartManagerQuery(obsPath, packageBlocker)),
    pollingDelay: new FakeRecoveryPollingDelay());
var persistentPreparation = persistentRecovery.PrepareRetry(blockedItem, blockedResult, persistentPrompt);
if (persistentPreparation.ShouldRetry || !persistentPreparation.ShouldRunInteractive ||
    persistentOperations.KillCalls != 0 || persistentPrompt.InteractivePrompts != 1)
    throw new InvalidOperationException("Un blocker persistente non passa al fallback sicuro.");

var protectedOperations = new FakeWinGetProcessOperations(recoveryContext, [], []);
var protectedPrompt = new FakeWinGetRecoveryPrompt(false, false, confirmInteractive: true);
var protectedRecovery = new WinGetProcessRecoveryService(
    protectedOperations,
    new FakeRestartManagerService(SuccessfulRestartManagerQuery(obsHookPath, serviceBlocker)),
    pollingDelay: new FakeRecoveryPollingDelay());
_ = protectedRecovery.PrepareRetry(blockedItem, blockedResult, protectedPrompt);
if (protectedOperations.CloseCalls != 0 || protectedOperations.KillCalls != 0)
    throw new InvalidOperationException("SYSTEM_OR_SHARED ha autorizzato close/kill.");

var realItalianBlockedResult = new ItemRunResult
{
    Id = blockedItem.Id,
    Name = blockedItem.Name,
    Success = definitiveOldTargetDecision.Success,
    InstallerSucceeded = false,
    Verified = definitiveOldTargetDecision.Verified,
    VerificationStatus = definitiveOldTargetDecision.VerificationStatus,
    ResultCode = realItalianFileInUseResult.ExitCode,
    FailureReason = realItalianFailureReason,
    Diagnostics = realItalianFileInUseResult.StandardOutput
};
var recoveryRequestCount = 0;
var recoveryRetryCount = 0;
var recoveryRequestedResult = await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    realItalianBlockedResult,
    () =>
    {
        recoveryRequestCount++;
        return new WinGetRecoveryPreparation(false, "Chiusura manuale richiesta.");
    },
    () =>
    {
        recoveryRetryCount++;
        return Task.FromResult(new ItemRunResult { Id = blockedItem.Id, Success = true });
    });
if (recoveryRequestCount != 1 || recoveryRetryCount != 0 ||
    recoveryRequestedResult.FailureReason != UpdateFailureReasons.FilesInUse)
    throw new InvalidOperationException("Il fallimento WinGet italiano per file in uso non richiede la recovery.");

var genericRecoveryRequestCount = 0;
var genericFailedResult = CloneBlockedResult(realItalianBlockedResult);
genericFailedResult.FailureReason = UpdateFailureReasons.None;
await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    genericFailedResult,
    () =>
    {
        genericRecoveryRequestCount++;
        return new WinGetRecoveryPreparation(true, "Non deve essere raggiunto.");
    },
    () => Task.FromResult(new ItemRunResult { Id = blockedItem.Id, Success = true }));
if (genericRecoveryRequestCount != 0)
    throw new InvalidOperationException("Un fallimento WinGet generico ha attivato la recovery processi.");

var failedRetryCount = 0;
var failedRetryDiagnosisCount = 0;
var failedRetryResult = await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    CloneBlockedResult(blockedResult),
    () => new WinGetRecoveryPreparation(true, "Processo chiuso."),
    () =>
    {
        failedRetryCount++;
        return Task.FromResult(new ItemRunResult
        {
            Id = blockedItem.Id,
            Success = false,
            ResultCode = 2,
            FailureReason = UpdateFailureReasons.FilesInUse,
            Diagnostics = "Retry fallito."
        });
    },
    (_, _) =>
    {
        failedRetryDiagnosisCount++;
        return new WinGetPostRetryDiagnosis(
            "Blocker residuo diagnosticato; nessun secondo retry.",
            ShouldRunInteractive: false);
    });
if (failedRetryResult.Success || failedRetryCount != 1 ||
    failedRetryDiagnosisCount != 1 ||
    !failedRetryResult.Diagnostics.Contains("nessun", StringComparison.OrdinalIgnoreCase) &&
    !failedRetryResult.Diagnostics.Contains("Retry unico", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Un retry fallito non deve generare ulteriori tentativi.");

var interactiveRetryCount = 0;
var interactiveFallbackCount = 0;
var interactiveDiagnosisCount = 0;
var postRetryInteractiveResult = await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    CloneBlockedResult(blockedResult),
    () => new WinGetRecoveryPreparation(true, "Risorse verificate prima del retry."),
    () =>
    {
        interactiveRetryCount++;
        return Task.FromResult(new ItemRunResult
        {
            Id = blockedItem.Id,
            Success = false,
            ResultCode = 6,
            FailureReason = UpdateFailureReasons.FilesInUse,
            Diagnostics = "Retry silent ancora FilesInUse."
        });
    },
    (_, _) =>
    {
        interactiveDiagnosisCount++;
        return new WinGetPostRetryDiagnosis(
            "Restart Manager non identifica blocker.",
            ShouldRunInteractive: true);
    },
    () =>
    {
        interactiveFallbackCount++;
        return Task.FromResult(evaluatedInteractiveResult);
    });
if (postRetryInteractiveResult.Success ||
    interactiveRetryCount != 1 || interactiveDiagnosisCount != 1 || interactiveFallbackCount != 0 ||
    !postRetryInteractiveResult.Diagnostics.Contains("Retry unico", StringComparison.Ordinal))
    throw new InvalidOperationException("È stato eseguito più di un tentativo WinGet dopo il fallimento iniziale.");

var verifiedRetryCount = 0;
var verifiedRetryResult = await WinGetSingleRetryPolicy.ExecuteAsync(
    blockedItem,
    CloneBlockedResult(blockedResult),
    () => new WinGetRecoveryPreparation(true, "Processo chiuso."),
    () =>
    {
        verifiedRetryCount++;
        return Task.FromResult(new ItemRunResult
        {
            Id = blockedItem.Id,
            Success = true,
            Verified = true,
            VerificationStatus = UpdateVerificationStatuses.Verified,
            ResultCode = 1,
            Diagnostics = "Target verificato nonostante l'exit code anomalo."
        });
    });
if (!verifiedRetryResult.Success || !verifiedRetryResult.Verified || verifiedRetryCount != 1 ||
    !verifiedRetryResult.Diagnostics.Contains("ResultCode=1", StringComparison.Ordinal))
    throw new InvalidOperationException("Il target verificato dopo retry non prevale sull'exit code anomalo.");

var failedStateMachine = new ItemExecutionStateMachine();
failedStateMachine.BeginInitialAttempt();
var terminalFailed = failedStateMachine.Complete(new ItemRunResult
{
    Id = "Example.Failed",
    Name = "Installer fallito",
    Kind = nameof(UpdateKind.Software),
    Success = false,
    InstallerSucceeded = false,
    Outcome = UpdateOutcomes.Failed
});
var failedSummary = UpdateSessionSummary.From([terminalFailed]);
if (failedSummary.ProcessedTerminalCount != 1 || failedSummary.FailedCount != 1 ||
    failedSummary.SucceededCount != 0 ||
    MainViewModel.GetHistoryResultLabel(terminalFailed) != "Non riuscito" ||
    MainViewModel.ShouldRemoveCompletedUpdate(terminalFailed))
    throw new InvalidOperationException("Un installer fallito non produce un unico terminal Failed coerente con History e summary.");

var recoveredStateMachine = new ItemExecutionStateMachine();
recoveredStateMachine.BeginInitialAttempt();
recoveredStateMachine.BeginRecovery();
recoveredStateMachine.BeginRetry();
var terminalRecovered = recoveredStateMachine.Complete(new ItemRunResult
{
    Id = "Example.Recovered",
    Name = "Recovery riuscita",
    Kind = nameof(UpdateKind.Software),
    Success = true,
    InstallerSucceeded = true,
    Verified = true,
    VerificationStatus = UpdateVerificationStatuses.Verified,
    Outcome = UpdateOutcomes.Completed,
    Diagnostics = "Tentativo iniziale fallito conservato solo in diagnostica."
});
var recoveredLedger = new UpdateSessionResultLedger();
recoveredLedger.Record(terminalRecovered);
var recoveredSummary = UpdateSessionSummary.From(recoveredLedger.Results);
if (recoveredSummary.ProcessedTerminalCount != 1 || recoveredSummary.SucceededCount != 1 ||
    MainViewModel.GetHistoryResultLabel(terminalRecovered) != "Riuscito" ||
    recoveredLedger.Results.Count != 1)
    throw new InvalidOperationException("Initial failure + recovery/retry success non converge a un solo terminal Succeeded.");

var notApplicableStateMachine = new ItemExecutionStateMachine();
notApplicableStateMachine.BeginInitialAttempt();
var terminalNotApplicable = notApplicableStateMachine.Complete(new ItemRunResult
{
    Id = "Example.NotApplicable",
    Name = "Non applicabile",
    Kind = nameof(UpdateKind.Software),
    Success = false,
    Outcome = UpdateOutcomes.NotApplicable
});
var mixedSummary = UpdateSessionSummary.From([terminalRecovered, terminalFailed, terminalNotApplicable]);
if (mixedSummary.ProcessedTerminalCount != 3 || mixedSummary.SucceededCount != 1 ||
    mixedSummary.FailedCount != 1 || mixedSummary.NotAutomaticallyApplicableCount != 1 ||
    !mixedSummary.HasProblems)
    throw new InvalidOperationException("Il riepilogo terminale misto non mantiene i contatori 1/1/1.");

var failedStillVisible = new UpdateItem
{
    Id = terminalFailed.Id,
    Name = terminalFailed.Name,
    Kind = UpdateKind.Software
};
if (MainViewModel.ShouldRemoveCompletedUpdate(terminalFailed) || failedStillVisible.Id != terminalFailed.Id)
    throw new InvalidOperationException("Un item Failed non resta disponibile senza perdere il risultato della sessione.");

var partialChild = UpdateCoordinator.BuildControlledBatchFailure(
    [failedStillVisible],
    new UpdateRunStatus
    {
        State = "Failed",
        CurrentItemId = failedStillVisible.Id,
        CurrentName = failedStillVisible.Name,
        CurrentItemStartedUtc = DateTime.UtcNow,
        Results = []
    },
    "Status publisher persistente simulato.");
var partialStateMachine = new ItemExecutionStateMachine();
partialStateMachine.BeginInitialAttempt();
var partialTerminal = partialStateMachine.Complete(partialChild.Results.Single());
var partialSummary = UpdateSessionSummary.From([partialTerminal]);
if (partialSummary.ProcessedTerminalCount != 1 || partialSummary.FailedCount != 1)
    throw new InvalidOperationException("Un child Failed parziale può ancora produrre un riepilogo 0/0/0.");

await VerifyRestartManagerIntegrationAsync();

var suppressedHytale = new WinGetApplicabilitySuppression
{
    PackageId = "HypixelStudios.Hytale",
    InstalledVersion = "2026.01.13-e6eb932",
    AvailableVersion = "2026.07.29-8228f98",
    RecordedUtc = DateTime.UtcNow
};
var sameHytaleUpdate = new UpdateItem
{
    Id = "HypixelStudios.Hytale",
    Name = "Hytale Launcher",
    Kind = UpdateKind.Software,
    InstalledVersion = "2026.01.13-e6eb932",
    AvailableVersion = "2026.07.29-8228f98"
};
var futureHytaleUpdate = new UpdateItem
{
    Id = "HypixelStudios.Hytale",
    Name = "Hytale Launcher",
    Kind = UpdateKind.Software,
    InstalledVersion = "2026.01.13-e6eb932",
    AvailableVersion = "2026.08.15-future"
};
if (WinGetApplicabilityStore.Matches(suppressedHytale, sameHytaleUpdate) ||
    WinGetApplicabilityStore.Matches(suppressedHytale, futureHytaleUpdate))
    throw new InvalidOperationException("Un’esclusione senza identificativo della copia deve permettere una nuova valutazione.");
var userScopeManifest = "InstallerType: nullsoft\nScope: user\nInstallers:\n- Architecture: x64\n";
if (WinGetManifestSafetyService.ParseInstallerScope(userScopeManifest) != "user")
    throw new InvalidOperationException("L'ambito dell'installer WinGet non viene letto correttamente.");
WinGetManifestSafetyService.ApplyScopeCompatibility(sameHytaleUpdate, "machine", "user");
if (sameHytaleUpdate.CanInstall || sameHytaleUpdate.IsSelected ||
    !sameHytaleUpdate.Status.Contains("manuale", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Il cambio di ambito WinGet non viene bloccato in modo sicuro.");

var safeManifest = "PackageIdentifier: Example.Safe\nInstallers:\n- Architecture: x64\n  UpgradeBehavior: install";
var destructiveManifest = "PackageIdentifier: Example.Risky\nInstallers:\n- Architecture: x64\n  UpgradeBehavior: uninstallPrevious";
var deniedManifest = "PackageIdentifier: Example.Denied\nInstallers:\n- Architecture: x64\n  UpgradeBehavior: deny";
var unknownManifest = "PackageIdentifier: Example.Unknown\nInstallerType: exe";
var mixedArchitectureManifest = "PackageIdentifier: Example.Mixed\nInstallers:\n" +
    "- Architecture: x64\n  UpgradeBehavior: install\n" +
    "- Architecture: x86\n  UpgradeBehavior: uninstallPrevious";
if (WinGetManifestSafetyService.ParseUpgradeSafety(safeManifest, "x64") != WinGetUpgradeSafety.Safe ||
    WinGetManifestSafetyService.ParseUpgradeSafety(destructiveManifest, "x64") != WinGetUpgradeSafety.RemovesPreviousVersion ||
    WinGetManifestSafetyService.ParseUpgradeSafety(deniedManifest, "x64") != WinGetUpgradeSafety.UpgradeUnsupported ||
    WinGetManifestSafetyService.ParseUpgradeSafety(mixedArchitectureManifest, "x64") != WinGetUpgradeSafety.RemovesPreviousVersion ||
    WinGetManifestSafetyService.ParseUpgradeSafety(unknownManifest) != WinGetUpgradeSafety.Unknown)
    throw new InvalidOperationException("Classificazione di sicurezza dei manifest WinGet non valida.");
var manifestUris = WinGetManifestSafetyService.BuildManifestUris("JetBrains.CLion", "2026.2");
if (!manifestUris[0].AbsoluteUri.EndsWith(
        "/manifests/j/JetBrains/CLion/2026.2/JetBrains.CLion.installer.yaml",
        StringComparison.Ordinal))
    throw new InvalidOperationException("Percorso del manifest WinGet non valido.");

var riskySelection = new UpdateItem
{
    Id = "Example.Risky",
    Name = "Risky package",
    Kind = UpdateKind.Software,
    RequiresRiskConfirmation = true
};
riskySelection.IsSelected = false;
if (!riskySelection.CanInstall || riskySelection.IsSelected || riskySelection.PriorityLabel != "Conferma")
    throw new InvalidOperationException("Gli aggiornamenti rischiosi devono restare installabili ma non preselezionati.");

var repairableDriver = new DriverProblemItem
{
    DeviceId = "PCI\\VEN_14C3&DEV_0616",
    ErrorCode = 31,
    InstalledInfName = "oem42.inf",
    InstalledDriverSigned = true
};
var unsafeDriver = new DriverProblemItem
{
    DeviceId = "PCI\\VEN_14C3&DEV_0616",
    ErrorCode = 31,
    InstalledInfName = "..\\driver.inf",
    InstalledDriverSigned = true
};
if (!repairableDriver.CanRepairWithInstalledDriver || unsafeDriver.CanRepairWithInstalledDriver)
    throw new InvalidOperationException("La riparazione driver non limita correttamente i pacchetti OEM registrati da Windows.");
if (PreflightService.FormatBytes(125L * 1024 * 1024) != "125 MB")
    throw new InvalidOperationException("La dimensione dei pacchetti remoti non viene formattata correttamente.");

var networkAgent = new NetworkAgentItem();
networkAgent.Apply(new DiscoveredAgent
{
    AgentId = Guid.NewGuid(),
    DisplayName = "PC test",
    MachineName = "PC-TEST",
    Address = "192.168.1.25",
    ApiPort = 47382,
    ConnectionRequestsEnabled = true
}, isPaired: false);
networkAgent.ConnectionRequestStatus = "Collegamento accettato";
networkAgent.Apply(new PairedAgentRecord
{
    AgentId = networkAgent.AgentId,
    DisplayName = networkAgent.DisplayName,
    Address = networkAgent.Address,
    ApiPort = networkAgent.ApiPort,
    CertificateSha256 = new string('A', 64),
    PairedUtc = DateTime.UtcNow
});
if (networkAgent.AssociationText != "Autorizzato" || networkAgent.ConnectionRequestStatus.Length != 0)
    throw new InvalidOperationException("Lo stato terminale della richiesta contraddice l'autorizzazione del dispositivo.");
networkAgent.ConnectionRequestStatus = "Collegamento accettato";
networkAgent.MarkUnpaired(hasController: false);
if (networkAgent.AssociationText != "Non autorizzato" || networkAgent.ConnectionRequestStatus.Length != 0)
    throw new InvalidOperationException("La revoca non ripulisce correttamente lo stato del collegamento.");

var laptopAgent = new NetworkAgentItem();
var laptopId = Guid.NewGuid();
laptopAgent.Apply(new DiscoveredAgent
{
    AgentId = laptopId,
    DisplayName = "PORTATILE-IT",
    MachineName = "PORTATILE-IT",
    Address = "192.168.1.30",
    ApiPort = 47382
}, isPaired: false);
laptopAgent.SetScanResults(Guid.NewGuid(), new ScanResult
{
    HasBattery = true,
    IsOnBattery = true,
    BatteryPercentage = 55,
    SystemDriveFreeBytes = 20L * 1024 * 1024 * 1024,
    Updates = [new RemoteUpdateItem
    {
        Id = "Example.RemoteRisk",
        Name = "Aggiornamento rischioso",
        Kind = "Software",
        CanInstall = true,
        RequiresRiskConfirmation = true,
        DownloadSizeBytes = 125L * 1024 * 1024
    }]
});
var remoteRisk = laptopAgent.Updates.Single();
remoteRisk.IsSelected = true;
var remoteSummary = RemoteUpdateConfirmationService.Build([remoteRisk], [laptopAgent]);
if (!remoteSummary.PowerStatus.Contains("PORTATILE-IT", StringComparison.Ordinal) ||
    !remoteSummary.PowerStatus.Contains("55%", StringComparison.Ordinal) ||
    !remoteSummary.DiskStatus.Contains("125 MB", StringComparison.Ordinal) ||
    !remoteSummary.DiskStatus.Contains("20 GB", StringComparison.Ordinal) ||
    !remoteSummary.RiskItems.Single().Contains("PORTATILE-IT", StringComparison.Ordinal) ||
    remoteSummary.Warnings.Count != 1)
    throw new InvalidOperationException("Il riepilogo remoto non raggruppa correttamente dimensioni, portatili e rischi per PC.");

var duplicateOperaRows = string.Join('\n',
    $"{"Nome",-36}{"Id",-20}{"Versione",-16}{"Disponibile",-16}Origine",
    new string('-', 96),
    $"{"Opera GX Stable 133.0.5932.39",-36}{"Opera.OperaGX",-20}{"133.0.5932.39",-16}{"133.0.5932.56",-16}winget",
    $"{"Opera GX Stable 133.0.5932.39",-36}{"Opera.OperaGX",-20}{"133.0.5932.39",-16}{"",-16}winget");
var parseRowsMethod = typeof(WinGetService).GetMethod("ParsePackageRows", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Parser interno WinGet non trovato.");
var duplicateParsedRows = parseRowsMethod.Invoke(null, [duplicateOperaRows])
    ?? throw new InvalidOperationException("Parsing delle righe duplicate WinGet non riuscito.");
var resolveMatchMethod = typeof(WinGetService).GetMethod("ResolveExactInstalledMatch", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Risoluzione della corrispondenza WinGet non trovata.");
var resolvedOpera = resolveMatchMethod.Invoke(null,
    [duplicateParsedRows, "Opera GX Stable 133.0.5932.39", "Opera.OperaGX"]);
if (resolvedOpera is null)
    throw new InvalidOperationException("Le righe WinGet duplicate dello stesso pacchetto non sono state unificate.");

LocalizationService.Initialize("en");
if (LocalizationService.Translate("Aggiornamenti") != "Updates")
    throw new InvalidOperationException("Traduzione inglese non disponibile.");
LocalizationService.Initialize("it");

var catalogAssembly = typeof(AppSettings).Assembly;
var catalogResource = catalogAssembly.GetManifestResourceNames()
    .SingleOrDefault(x => x.EndsWith("driver-catalog.json", StringComparison.OrdinalIgnoreCase))
    ?? throw new InvalidOperationException("Catalogo driver incorporato nei test non trovato.");
using (var catalogStream = catalogAssembly.GetManifestResourceStream(catalogResource)!)
using (var catalogJson = JsonDocument.Parse(catalogStream))
{
    if (catalogJson.RootElement.GetProperty("schemaVersion").GetInt32() != 1 ||
        catalogJson.RootElement.GetProperty("entries").ValueKind != JsonValueKind.Array)
        throw new InvalidOperationException("Schema del catalogo driver non valido.");
}

var missingDriver = HardwareInventoryService.DescribeDeviceError(28);
var disabledDevice = HardwareInventoryService.DescribeDeviceError(22);
if (!missingDriver.Title.Contains("mancante", StringComparison.OrdinalIgnoreCase) ||
    !missingDriver.Severity.Equals("Critico", StringComparison.Ordinal) ||
    !disabledDevice.Title.Contains("disabilitato", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Classificazione dei problemi PnP non valida.");

var runtimeDependencies = await new GameDependencyService().ScanAsync(CancellationToken.None);
if (!runtimeDependencies.Any(x => x.Name.Contains("DirectX", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("Visual C++", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains(".NET", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("PhysX", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("WebView2", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("Java", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("XNA", StringComparison.OrdinalIgnoreCase)) ||
    !runtimeDependencies.Any(x => x.Name.Contains("Mono", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Catalogo dei runtime incompleto.");
var missingRuntime = new GameDependencyItem
{
    Name = "Runtime non installato",
    PackageId = "Example.Runtime",
    IsAvailable = false
};
var installedRuntimeUpdate = new UpdateItem
{
    Id = "Microsoft.VCRedist.2015+.x64",
    Name = "Microsoft Visual C++ 2015–2022",
    Kind = UpdateKind.Runtime,
    PackageOperation = PackageOperations.Upgrade
};
if (missingRuntime.CanAutoInstall ||
    runtimeDependencies.Where(x => !x.IsAvailable).Any(x => x.CanAutoInstall) ||
    installedRuntimeUpdate.KindLabel != "Runtime" ||
    installedRuntimeUpdate.PackageOperation != PackageOperations.Upgrade ||
    !RuntimePackageCatalog.IsRuntimePackageId("Microsoft.VCRedist.2015+.x64") ||
    !RuntimePackageCatalog.IsRuntimePackageId("Microsoft.DotNet.DesktopRuntime.9"))
    throw new InvalidOperationException("I runtime mancanti non devono essere proposti come aggiornamenti installabili.");

var packageSize = PreflightService.CalculatePackageSize(
[
    new UpdateItem { Id = "Known", Name = "Known", Kind = UpdateKind.Software, DownloadSizeBytes = 150 * 1024 * 1024 },
    new UpdateItem { Id = "Unknown", Name = "Unknown", Kind = UpdateKind.Software }
]);
if (packageSize.TotalBytes != 150L * 1024 * 1024 || packageSize.KnownCount != 1 || packageSize.UnknownCount != 1)
    throw new InvalidOperationException("Calcolo delle dimensioni selezionate non valido.");

var clipboardHardware = new SystemHardwareInfo();
clipboardHardware.ApplyOverview(new HardwareOverviewSnapshot(
    "CPU test", "8 / 16", "GPU test · A\0M\0D GPU", "GPU dedicata rilevata", "12 GB",
    "GPU test: 12 GB", "Non esposta dal driver o da Windows", "VRAM DEDICATA IN USO",
    GpuMemoryDisplayMode.Discrete, "32 GB", "1920x1080", "60 Hz", "Windows 11", "PC test"));
clipboardHardware.ApplyMetrics(new HardwareMetricsSnapshot(
    10, 20, 30, "6 GB", 2L * 1024 * 1024 * 1024, 0, 16L * 1024 * 1024 * 1024,
    "GPU test", 55, null, "Test"));
if (!clipboardHardware.HasCpuTemperature || clipboardHardware.HasGpuTemperature)
    throw new InvalidOperationException("La visibilità condizionale delle temperature hardware non è valida.");
var clipboardText = HardwareClipboardService.Build(
    clipboardHardware,
    [
        new DriverInventoryItem { DeviceName = "Chipset test", IsProcessorOrChipset = true, InstalledVersion = "1.2.3", Provider = "CPU vendor" },
        new DriverInventoryItem { DeviceName = "GPU test", DeviceClass = "Display", InstalledVersion = "4.5.6", Provider = "GPU vendor" }
    ],
    [
        new StorageDeviceItem { Name = "SSD interno", MediaType = "SSD", SizeBytes = 1_000_000_000_000, BusType = "NVMe", HealthStatus = "Healthy" },
        new StorageDeviceItem { Name = "Chiavetta", MediaType = "SSD", SizeBytes = 64_000_000_000, BusType = "USB", HealthStatus = "Healthy" }
    ]);
if (!clipboardText.Contains("SSD interno", StringComparison.Ordinal) ||
    clipboardText.Contains("Chiavetta", StringComparison.Ordinal) ||
    !clipboardText.Contains("Windows 11", StringComparison.Ordinal) ||
    !clipboardText.Contains("Chipset test: 1.2.3", StringComparison.Ordinal) ||
    !clipboardText.Contains("GPU test: 4.5.6", StringComparison.Ordinal) ||
    !clipboardText.Contains("VRAM principale: 12 GB", StringComparison.Ordinal) ||
    !clipboardText.Contains("AMD GPU", StringComparison.Ordinal) ||
    clipboardText.Contains('\0'))
    throw new InvalidOperationException("Il riepilogo hardware non contiene tutti i dati richiesti.");

if (GpuPresentationService.Classify("Intel(R) Iris(R) Xe Graphics") != GpuAdapterKind.Integrated ||
    GpuPresentationService.Classify("Intel Arc A770 Graphics") != GpuAdapterKind.Discrete ||
    GpuPresentationService.Classify("NVIDIA GeForce RTX 4070 Ti") != GpuAdapterKind.Discrete ||
    GpuPresentationService.Classify("AMD Radeon(TM) Graphics") != GpuAdapterKind.Integrated ||
    GpuPresentationService.Classify("Microsoft Basic Display Adapter") != GpuAdapterKind.Virtual ||
    GpuPresentationService.Classify("Intel Arc Graphics") != GpuAdapterKind.Unknown)
    throw new InvalidOperationException("La classificazione adattiva delle GPU non è valida.");

var hybridGpuPresentation = GpuPresentationService.Build(
[
    new GpuAdapterDescriptor("Intel(R) Iris(R) Xe Graphics", 1024L * 1024 * 1024),
    new GpuAdapterDescriptor("Intel Arc A770 Graphics", 16L * 1024 * 1024 * 1024)
]);
if (!hybridGpuPresentation.ConfigurationLabel.Contains("ibrida", StringComparison.OrdinalIgnoreCase) ||
    !hybridGpuPresentation.AdaptersLabel.Contains("GPU integrata", StringComparison.Ordinal) ||
    !hybridGpuPresentation.AdaptersLabel.Contains("GPU dedicata", StringComparison.Ordinal) ||
    !hybridGpuPresentation.MemoryDetails.Contains("RAM condivisa", StringComparison.Ordinal) ||
    !hybridGpuPresentation.PrimaryMemoryLabel.Contains("16 GB dedicati", StringComparison.Ordinal) ||
    hybridGpuPresentation.MemoryDisplayMode != GpuMemoryDisplayMode.Hybrid)
    throw new InvalidOperationException("La presentazione delle configurazioni GPU ibride non è valida.");

var integratedGpuInfo = new SystemHardwareInfo();
integratedGpuInfo.ApplyOverview(new HardwareOverviewSnapshot(
    "CPU test", "4 / 8", "Intel Iris Xe — GPU integrata", "GPU integrata rilevata", "1 GB riservati",
    "Intel Iris Xe — 1 GB riservati; usa anche RAM condivisa dinamicamente",
    "Non esposta dal driver per questa GPU integrata", "MEMORIA GPU CONDIVISA IN USO",
    GpuMemoryDisplayMode.Integrated, "8 GB", "1920x1080", "60 Hz", "Windows 11", "Notebook test"));
integratedGpuInfo.ApplyMetrics(new HardwareMetricsSnapshot(
    10, 20, 1, "2 GB", 64L * 1024 * 1024, 1L * 1024 * 1024 * 1024,
    4L * 1024 * 1024 * 1024, "Windows", null, null, "Test"));
if (integratedGpuInfo.GpuMemoryUsageHeading != "MEMORIA GPU CONDIVISA IN USO" ||
    !integratedGpuInfo.VramUsed.Contains("1 GB di 4 GB condivisi", StringComparison.Ordinal))
    throw new InvalidOperationException("La memoria condivisa delle GPU integrate non viene presentata correttamente.");

var nvidiaAppKnownPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
    "NVIDIA Corporation", "NVIDIA app", "CEF", "NVIDIA App.exe");
if (VendorApplications.Detect().Contains(VendorApplication.Nvidia) &&
    (!File.Exists(nvidiaAppKnownPath) || VendorApplications.ExpectedPath(VendorApplication.Nvidia)!=nvidiaAppKnownPath))
    throw new InvalidOperationException("Percorso di NVIDIA App non verificato.");

var quickHardware = await new QuickHardwareDataService(
    new HardwareInventoryService(),
    new StorageHealthService()).LoadAsync(CancellationToken.None);
if (quickHardware.Hardware is null || quickHardware.Hardware.Drivers.Count == 0)
    throw new InvalidOperationException("L'inventario hardware rapido non ha rilevato i driver installati.");
var storageHealth = quickHardware.Storage
    ?? throw new InvalidOperationException("L'inventario hardware rapido non ha rilevato lo storage.");
if (storageHealth.Volumes.Count == 0)
    throw new InvalidOperationException("Il controllo storage non ha rilevato alcun volume locale.");
var storageRows = StorageTableRowFactory.CreateRows(storageHealth.Devices);
if (storageRows.Count != storageHealth.Devices.Count ||
    storageRows.Any(x => x.KindLabel != "Unità fisica"))
    throw new InvalidOperationException("La tabella storage deve contenere una sola riga per unità fisica.");
var mappedRow = StorageTableRowFactory.CreateRows(
[
    new StorageDeviceItem
    {
        Name = "SSD test",
        MediaType = "SSD",
        BusType = "NVMe",
        SizeBytes = 1_000_000_000_000,
        HealthStatus = "Healthy",
        Volumes =
        [
            new StorageVolumeItem
            {
                DriveLetter = "E",
                Label = "FAST Disk",
                FileSystem = "NTFS",
                SizeBytes = 1_000_000_000_000,
                FreeBytes = 100_000_000_000
            }
        ]
    }
]).Single();
if (!mappedRow.VolumesLabel.Contains("E:", StringComparison.Ordinal) ||
    !mappedRow.VolumesLabel.Contains("FAST Disk", StringComparison.Ordinal) ||
    !mappedRow.VolumesDetail.StartsWith("E:", StringComparison.Ordinal) ||
    mappedRow.CapacityLabel == "—")
    throw new InvalidOperationException("L'associazione tra unità fisica e volume non è valida.");

var multiVolumeRow = StorageTableRowFactory.CreateRows(
[
    new StorageDeviceItem
    {
        Name = "SSD multivolume",
        SizeBytes = 2_000_000_000_000,
        Volumes =
        [
            new StorageVolumeItem { DriveLetter = "Z", FileSystem = "FAT32", SizeBytes = 100_000_000, FreeBytes = 50_000_000 },
            new StorageVolumeItem { DriveLetter = "C", FileSystem = "NTFS", SizeBytes = 1_999_000_000_000, FreeBytes = 500_000_000_000 }
        ]
    }
]).Single();
if (!multiVolumeRow.VolumesLabel.StartsWith("C:", StringComparison.Ordinal) ||
    !multiVolumeRow.VolumesDetail.StartsWith("C: · NTFS", StringComparison.Ordinal) ||
    !multiVolumeRow.VolumesDetail.Contains("Z: · FAT32", StringComparison.Ordinal))
    throw new InvalidOperationException("Il volume principale deve precedere le piccole partizioni nella tabella storage.");

var windowsSizedRow = StorageTableRowFactory.CreateRows(
[
    new StorageDeviceItem
    {
        SizeBytes = 2_000_398_934_016,
        Volumes =
        [
            new StorageVolumeItem
            {
                DriveLetter = "C",
                FileSystem = "NTFS",
                SizeBytes = 1_825_364_418_560,
                FreeBytes = 79_135_057_920
            },
            new StorageVolumeItem
            {
                DriveLetter = "Z",
                FileSystem = "FAT32",
                SizeBytes = 100_663_296,
                FreeBytes = 61_236_900
            }
        ]
    }
]).Single();
var normalizedCapacity = windowsSizedRow.CapacityLabel.Replace('.', ',');
var normalizedVolumeDetail = windowsSizedRow.VolumesDetail.Replace('.', ',');
if (normalizedCapacity != "1,81 TB" ||
    !normalizedVolumeDetail.Contains("73,7 GB liberi di 1,66 TB", StringComparison.Ordinal) ||
    !normalizedVolumeDetail.Contains("58,4 MB liberi di 96,0 MB", StringComparison.Ordinal))
    throw new InvalidOperationException("Le capacità storage devono usare la precisione a tre cifre di Esplora file.");

var systemFat32Volume = new StorageVolumeItem
{
    DriveLetter = "Z",
    FileSystem = "FAT32",
    SizeBytes = 100_663_296,
    FreeBytes = 61_271_040
};
var labeledFat32Volume = new StorageVolumeItem
{
    DriveLetter = "F",
    Label = "DATI",
    FileSystem = "FAT32",
    SizeBytes = 536_870_912
};
if (StorageHealthService.IsUserVisibleVolume(systemFat32Volume) ||
    !StorageHealthService.IsUserVisibleVolume(labeledFat32Volume))
    throw new InvalidOperationException("Le partizioni FAT32 di sistema non devono essere mostrate come volumi dati.");

var repairedHistoryText = JsonStorage.RepairLegacyEncoding("Hytale Launcher non ÃƒÂ¨ applicabile: versione piÃ¹ recente");
if (repairedHistoryText != "Hytale Launcher non è applicabile: versione più recente")
    throw new InvalidOperationException("La riparazione della codifica nella cronologia non è valida.");

if (UserMessageFormatter.FromException(new TaskCanceledException("The operation was canceled.")) !=
        "tempo di attesa scaduto" ||
    UserMessageFormatter.FromException(new InvalidOperationException("RateLimited: Attendi alcuni secondi.")) !=
        "Attendi alcuni secondi.")
    throw new InvalidOperationException("La traduzione degli errori tecnici non è valida.");

var pauseController = new UpdatePauseController();
pauseController.RequestPause();
if (!pauseController.IsPauseRequested || pauseController.CheckBoundary() != PauseDecision.Paused)
    throw new InvalidOperationException("Il segnale di pausa non è stato creato.");
pauseController.Resume();
if (pauseController.IsPauseRequested || pauseController.CheckBoundary() != PauseDecision.Resumed)
    throw new InvalidOperationException("Il segnale di pausa non è stato rimosso.");
pauseController.Cleanup();

Console.WriteLine("Smoke test superati: aggiornamenti, diagnostica driver, runtime, storage e pausa.");

static ItemRunResult CloneBlockedResult(ItemRunResult source) => new()
{
    Id = source.Id,
    Name = source.Name,
    Success = source.Success,
    ResultCode = source.ResultCode,
    FailureReason = source.FailureReason,
    Diagnostics = source.Diagnostics
};

static RestartManagerQueryResult SuccessfulRestartManagerQuery(
    string resource,
    params RestartManagerBlocker[] blockers) =>
    new(
        Available: true,
        Succeeded: true,
        Resources: [resource],
        Blockers: blockers,
        RebootReason: RestartManagerRebootReason.None,
        ErrorCode: 0,
        Diagnostics: blockers.Length == 0 ? "Nessun blocker." : "Blocker rilevati.");

static async Task VerifyRestartManagerIntegrationAsync()
{
    if (!OperatingSystem.IsWindows())
        return;

    var testDirectory = Path.Combine(
        Path.GetTempPath(), $"updatecenter-restart-manager-{Guid.NewGuid():N}");
    Directory.CreateDirectory(testDirectory);
    var lockedFile = Path.Combine(testDirectory, "locked-module.dll");
    await File.WriteAllBytesAsync(lockedFile, [0x4D, 0x5A, 0x00, 0x00]);
    Process? helper = null;
    try
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Percorso del processo SmokeTests non disponibile.");
        var startInfo = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        startInfo.ArgumentList.Add("--hold-restart-manager-file");
        startInfo.ArgumentList.Add(lockedFile);
        helper = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Helper Restart Manager non avviato.");
        var ready = await helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (!string.Equals(ready, "READY", StringComparison.Ordinal))
        {
            var error = await helper.StandardError.ReadToEndAsync();
            throw new InvalidOperationException("Helper Restart Manager non sincronizzato. " + error);
        }

        var service = new WindowsRestartManagerService();
        var sharedResources = WinGetProcessOperations.EnumerateSharedResources([testDirectory]);
        if (sharedResources.Count != 1 ||
            !sharedResources[0].Equals(lockedFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La risorsa shared temporanea non è stata enumerata in sicurezza.");
        var whileLocked = service.Query(sharedResources);
        if (!whileLocked.Succeeded || whileLocked.Blockers.All(x => x.ProcessId != helper.Id))
            throw new InvalidOperationException(
                $"Restart Manager non ha restituito il PID helper {helper.Id}. {whileLocked.Diagnostics}");
        var helperBlocker = whileLocked.Blockers.Single(x => x.ProcessId == helper.Id);
        if (string.IsNullOrWhiteSpace(helperBlocker.ExecutablePath) ||
            helperBlocker.Liveness != RestartManagerProcessLiveness.Live ||
            helperBlocker.ProcessStartTimeFileTime <= 0 ||
            helperBlocker.ParentProcessId <= 0 || helperBlocker.ParentChain is null ||
            helperBlocker.ServiceMappings is null ||
            !helperBlocker.EvidenceResources.Contains(lockedFile, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Lo snapshot immediato Restart Manager non conserva path, parent o risorsa registrata.");
        var sharedContext = new WinGetRecoveryContext(
            "Test.SharedPackage",
            [Path.Combine(testDirectory, "primary-install-root")],
            [],
            [testDirectory],
            sharedResources,
            sharedResources,
            []);
        var sharedDecision = WinGetRecoveryDecisionPolicy.Evaluate(whileLocked, sharedContext);
        var helperClassification = sharedDecision.Blockers
            .Single(x => x.Blocker.ProcessId == helper.Id)
            .Classification;
        if (helperClassification != WinGetBlockerClassification.ExternalConfirmed)
            throw new InvalidOperationException(
                $"Il locker della shared resource è stato classificato come {helperClassification}.");

        await helper.StandardInput.WriteLineAsync();
        if (!helper.WaitForExit(5000))
            throw new InvalidOperationException("Helper Restart Manager non terminato entro il limite.");

        var afterRelease = service.Query(sharedResources);
        if (!afterRelease.Succeeded || afterRelease.Blockers.Any(x => x.ProcessId == helper.Id))
            throw new InvalidOperationException(
                $"Restart Manager segnala ancora il PID helper {helper.Id}. {afterRelease.Diagnostics}");
        Console.WriteLine("Restart Manager integration test: OK");
    }
    finally
    {
        if (helper is not null)
        {
            if (!helper.HasExited)
            {
                try { helper.Kill(entireProcessTree: true); } catch { }
                helper.WaitForExit(2000);
            }
            helper.Dispose();
        }
        try
        {
            var fixture = new DirectoryInfo(Path.GetFullPath(testDirectory));
            var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (string.Equals(fixture.Parent?.FullName, tempRoot, StringComparison.OrdinalIgnoreCase) &&
                fixture.Name.StartsWith("updatecenter-restart-manager-", StringComparison.Ordinal) &&
                (fixture.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                File.Delete(lockedFile);
                Directory.Delete(fixture.FullName, recursive: false);
            }
        }
        catch { }
    }
}

sealed class EditableSmokeItem : IEditableObject
{
    public void BeginEdit() { }
    public void CancelEdit() { }
    public void EndEdit() { }
}

sealed class FakeWinGetProcessOperations(
    WinGetRecoveryContext context,
    IReadOnlyList<WinGetProcessCandidate> remainingAfterClose,
    IReadOnlyList<WinGetProcessCandidate> remainingAfterKill) : IWinGetProcessOperations
{
    public int CloseCalls { get; private set; }
    public int KillCalls { get; private set; }

    public WinGetRecoveryContext CreateContext(UpdateItem item) => context;

    public IReadOnlyList<WinGetProcessCandidate> CloseGracefully(
        IReadOnlyList<WinGetProcessCandidate> processCandidates,
        TimeSpan timeout)
    {
        CloseCalls++;
        return remainingAfterClose;
    }

    public IReadOnlyList<WinGetProcessCandidate> Terminate(
        IReadOnlyList<WinGetProcessCandidate> processCandidates,
        TimeSpan timeout)
    {
        KillCalls++;
        return remainingAfterKill;
    }
}

sealed class FakeRestartManagerService(params RestartManagerQueryResult[] results)
    : IWindowsRestartManagerService
{
    private int _index;

    public RestartManagerQueryResult Query(IReadOnlyCollection<string> resources)
    {
        if (results.Length == 0)
            throw new InvalidOperationException("Nessun risultato Restart Manager configurato.");
        var result = results[Math.Min(_index, results.Length - 1)];
        _index++;
        return result;
    }
}

sealed class FakeWinGetRecoveryPrompt(
    bool confirmClose,
    bool confirmKill,
    bool confirmInteractive = false,
    bool confirmServiceStop = false) : IWinGetProcessRecoveryPrompt
{
    public int KillPrompts { get; private set; }

    public bool ConfirmGracefulClose(
        UpdateItem item,
        IReadOnlyList<WinGetProcessCandidate> candidates) => confirmClose;

    public bool ConfirmForcedTermination(
        UpdateItem item,
        IReadOnlyList<WinGetProcessCandidate> candidates)
    {
        KillPrompts++;
        return confirmKill;
    }

    public int ManualPrompts { get; private set; }
    public int InteractivePrompts { get; private set; }
    public int ServiceStopPrompts { get; private set; }

    public bool ConfirmTemporaryServiceStop(UpdateItem item, WinGetServiceCandidate service)
    {
        ServiceStopPrompts++;
        return confirmServiceStop;
    }

    public bool ConfirmInteractiveInstaller(UpdateItem item)
    {
        InteractivePrompts++;
        return confirmInteractive;
    }

    public void ShowManualCloseRequired(UpdateItem item, string detail) => ManualPrompts++;
}

sealed class FakeRecoveryPollingDelay : IWinGetRecoveryPollingDelay
{
    public void Wait(TimeSpan delay) { }
}

sealed class FakeAtomicFileOperations(
    int failuresBeforeSuccess,
    Exception failure) : IAtomicFileOperations
{
    private readonly AtomicFileOperations _inner = new();

    public int MoveCalls { get; private set; }

    public void WriteAndFlush(string path, string contents) => _inner.WriteAndFlush(path, contents);

    public void MoveReplace(string source, string destination)
    {
        MoveCalls++;
        if (MoveCalls <= failuresBeforeSuccess)
            throw failure;
        _inner.MoveReplace(source, destination);
    }

    public void DeleteIfExists(string path) => _inner.DeleteIfExists(path);
}

sealed class FakeWindowsServiceControl(WindowsServiceProcessSnapshot service)
    : IWindowsServiceControl
{
    public int StopCalls { get; private set; }
    public int StartCalls { get; private set; }

    public WindowsServiceProcessSnapshot? Query(string serviceName) => service;

    public WindowsServiceControlResult StopAndWait(string serviceName, TimeSpan timeout)
    {
        StopCalls++;
        return new WindowsServiceControlResult(true, $"Servizio {serviceName} Stopped.");
    }

    public WindowsServiceControlResult StartAndWait(string serviceName, TimeSpan timeout)
    {
        StartCalls++;
        return new WindowsServiceControlResult(true, $"Servizio {serviceName} Running.");
    }
}
