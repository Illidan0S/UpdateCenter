using System.Runtime.InteropServices;
using UpdateCenter.Models;
using UpdateCenter.Services;

// RunSynthetic uses invented INF contents. Run also accepts the independently verified D3 INF.
internal static class IntelWifiD8Tests
{
    private const string Name = "Intel(R) Wi-Fi 6E AX211 160MHz";
    private const string Hardware = @"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086";
    private const string Other = @"PCI\VEN_8086&DEV_4D40&SUBSYS_40908086";
    private const string Ax210 = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
    private const string Signer = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    internal static void RunSynthetic() => Run(SyntheticInf());

    internal static void Run(string inf)
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        foreach (var sub in new[] { "00208086", "00248086", "20208086", "40208086", "60208086", "60248086", "E0208086", "E0248086" })
            Check(IntelWifiInf.Validate(inf, @"PCI\VEN_8086&DEV_2725&SUBSYS_" + sub, 22631).Contains(Ax210), "AX210 regression");
        Console.WriteLine("PASS D8 Intel AX210 retains all eight reviewed IDs");
        foreach (var dev in new[] { "51F0", "51F1", "54F0", "7A70", "7AF0", "7F70", "7E40", "4D40", "7740", "A840", "E340", "E440" })
        foreach (var sub in new[] { "00908086", "00948086", "00988086", "009C8086", "40908086" })
        {
            var id = $@"PCI\VEN_8086&DEV_{dev}&SUBSYS_{sub}";
            Check(IntelWifiInf.IsTarget(id), "AX211 exact ID rejected " + id);
            foreach (var build in new[] { 17763, 21262 })
            {
                var ids = IntelWifiInf.Validate(inf, id, build);
                Check(ids.Count == 237 && ids.Contains(id) && ids.Contains(Ax210), "Missing affected model");
            }
        }
        Console.WriteLine("PASS D8 Intel AX211 60 exact IDs");
        CheckInf(inf);
        foreach (var id in new[] { @"PCI\VEN_8086&DEV_51F0", Hardware + "&REV_1A",
            @"PCI\VEN_8086&DEV_51F0&SUBSYS_16711A56", @"PCI\VEN_8086&DEV_4D40&SUBSYS_01108086",
            @"PCI\VEN_8086&DEV_51F0&SUBSYS_00B08086", @"PCI\VEN_8086&DEV_6E70&SUBSYS_00908086" })
            Check(!IntelWifiInf.IsTarget(id), "Unreviewed ID " + id);
        Console.WriteLine("PASS D8 Intel AX211 rejects generic IDs, Killer, BE211 and AX411");

        foreach (var id in new[] { Hardware, Other, Ax210 })
            CheckPlan(id);
        Console.WriteLine("PASS D8 Intel AX210/AX211 offer, local consent IT/EN, competing devices and active INF");
    }

    private static void CheckInf(string inf)
    {
        Console.WriteLine("PASS D8 Intel AX211 both INF branches, 237 competing IDs retained");

        void Reject(string id, string from, string to)
        {
            var changed = inf.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            Check(changed != inf, "Mutation missed " + from);
            try { IntelWifiInf.Validate(changed, id, 22631); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("AX211 accepted changed " + from);
        }
        Reject(Hardware, "AX211 160MHz", "AX210 160MHz");
        Reject(Hardware, "SLR_GfP2_211_AX_6G_2x2_WinT ,", "MAG_GfP2_211_AX_6G_2x2_WinT ,");
        Reject(Other, "BLZ_GfP2_211_AX_6G_2x2_WinT ,", "SCP_GfP2_211_AX_6G_2x2_WinT ,");
        Reject(Other, "Netwtw16, 2", "Netwtw14, 2");
        Reject(Other, @"%13%\Netwtw16.sys", @"%13%\Netwtw20.sys");
        Reject(Other, "netwfw16.dat,,,2", "netwfw14.dat,,,2");
        Reject(Other, "IntelIHVRouter16.dll,,,2", "IntelIHVRouter14.dll,,,2");
        Reject(Other, "Reg_NDI_WIFI_SENSING_16,", "Reg_NDI_WIFI_SENSING_14,");
        Reject(Other, "MSI_NDIS_blazar_legacy.reg_16", "MSI_NDIS_scorpius_legacy.reg_16");
        Console.WriteLine("PASS D8 Intel AX211 rejects wrong route, service and dependencies");
    }

    private static void CheckPlan(string id)
    {
        var model = id == Ax210 ? "AX210" : "AX211";
        var name = id == Ax210 ? "Intel(R) Wi-Fi 6E AX210 160MHz" : Name;
        var entry = new OfficialDriverCatalogEntry
        {
            Id = "fixture.intel." + model.ToLowerInvariant(), Vendor = "Intel", DeviceName = name, Version = "24.90.0.3",
            HardwareIds = [id], Architectures = ["x64"], MinimumWindowsBuild = 17763, SignerSubjects = [Signer],
            Sha256 = IntelWifiProfile.Digest, PackageType = IntelWifiProfile.Kind,
            DownloadUrl = IntelWifiProfile.Download, ReleasePageUrl = IntelWifiProfile.ReleasePage
        };
        var catalog = new OfficialDriverCatalog { SchemaVersion = 1, CatalogVersion = "test", Entries = [entry] };
        var device = new DriverInventoryItem
        {
            DeviceName = name, DeviceClass = "NET", DeviceId = id + @"&REV_1A\INSTANCE", InstalledVersion = "24.80.0.2",
            HardwareIds = [id + "&REV_1A", id], CompatibleIds = [id.Split("&SUBSYS_")[0]],
            InfName = "oem8.inf", IsSigned = true, DeviceErrorCode = 0
        };
        IReadOnlyList<UpdateItem> Offers(params DriverInventoryItem[] inventory) =>
            OfficialDriverCatalogService.Evaluate(catalog, inventory, 22631, Architecture.X64, default).Updates;
        var offer = Offers(device).Single();
        Check(offer.CanInstall && !offer.IsSelected && offer.IsOptional && !HeadlessScanService.Map(offer).CanInstall,
            model + " local selection or LAN");
        var plan = ElevatedUpdateRunner.ToPlanItem(offer);
        bool Allowed() => OfficialDriverCatalogService.IsAuthorized(catalog, plan, 22631, Architecture.X64);
        Check(Allowed() && plan.Source == "Intel · Wi-Fi 24.90.0 · " + model, model + " approval");
        var prior = LocalizationService.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "it", "en" })
            {
                LocalizationService.Initialize(language);
                var summary = UpdateCenter.InstallationSummaryRow.From(new RunnerPlanItem(plan), new UpdateCenter.InstallationSummaryHint(offer));
                Check(summary.SourceLabel.Contains(model) && summary.Warning.Contains(model) &&
                    summary.Warning.Contains(id[^8..]) && summary.Warning.Contains("DLL") && summary.Warning.Contains("DAT") &&
                    summary.Warning.Contains("AutoLogger") && summary.Warning.Contains(language == "it" ? "disconnettersi" : "disconnect"),
                    model + " warning " + language);
            }
        }
        finally { LocalizationService.Initialize(prior); }

        var source = plan.Source;
        plan.Source = id == Ax210 ? "Intel · Wi-Fi 24.90.0 · AX211" : IntelWifiRelease.Source;
        Check(!Allowed(), "Cross-model label accepted");
        plan.Source = source;
        entry.DeviceName = id == Ax210 ? Name : "Intel(R) Wi-Fi 6E AX210 160MHz";
        Check(!Allowed() && Offers(device).Count == 0, "Mismatched hardware and name");
        entry.DeviceName = name;
        var other = new DriverInventoryItem { DeviceId = "UNBOUND", CompatibleIds = [id == Ax210 ? Hardware : Ax210] };
        Check(Offers(device, other).Count == 0, "Second device ignored");
        device.CompatibleIds.Add(id == Ax210 ? @"PCI\VEN_8086&DEV_51F0" : @"PCI\VEN_8086&DEV_2725");
        Check(Offers(device).Count == 0, "Contradictory PCI family ignored");
        device.CompatibleIds.RemoveAt(1);
        device.CompatibleIds.Add(id[..21] + "&REV_99");
        Check(Offers(device).Count == 0, "Contradictory PCI revision ignored");
        device.CompatibleIds.RemoveAt(1);
        OfficialDriverPackageService.ValidateInstalledDevice(plan, [device]);
        device.InstalledVersion = entry.Version;
        bool Verified(string hash) => OfficialDriverPackageService.EvaluateInstalledDrivers(plan, false, [device],
            IntelWifiProfile.ActiveInfHash, _ => hash).Verified;
        Check(Verified(IntelWifiProfile.ActiveInfHash) && !Verified(new string('F', 64)), model + " final verification");
    }

    // Never passed to Windows or to the package verifier. Invented rows stand in
    // for the remaining models and inert text stands in for registry sections.
    private static string SyntheticInf()
    {
        var sections = new Dictionary<string, List<string>>
        {
            ["Version"] = ["Signature=\"$Windows NT$\"", "Compatible=1", "Class=Net",
                "ClassGUID={4d36e972-e325-11ce-bfc1-08002be10318}", "Provider=%PROVIDER_NAME%",
                "DriverVer=10/25/2026,24.90.0.3", "PnpLockdown=1", "CatalogFile=Netwtw6e.cat"],
            ["Manufacturer"] = ["%COMPANY_NAME%=Device,NTamd64.10.0...17735,NTamd64.10.0...21262"],
            ["Strings"] = ["PROVIDER_NAME=\"Intel\"", "COMPANY_NAME=\"Intel Corporation\"",
                "NIC_210_2x2_AX_6G=\"Intel(R) Wi-Fi 6E AX210 160MHz\"", $"NIC_211_2x2_AX_6G=\"{Name}\"",
                "NIC_Service_DispName_WINT_64=\"Synthetic\"", "Filler=\"Synthetic\""],
            ["DestinationDirs"] = ["DefaultDestDir=13"],
            ["SourceDisksFiles"] = [],
            ["Unused"] = ["Synthetic"]
        };
        var rows = new List<string>();
        var ax211 = new[] { "00908086", "00948086", "00988086", "009C8086", "40908086" };
        AddRoute("SLR_TyP_210", 14, "solar",
            ["00208086", "00248086", "20208086", "40208086", "60208086", "60248086", "E0208086", "E0248086"], "2725");
        AddRoute("SLR_GfP2_211", 14, "solar", ax211, "51F0", "51F1", "54F0", "7A70", "7AF0", "7F70");
        AddRoute("MAG_GfP2_211", 14, "magnetar", ax211, "7E40");
        AddRoute("BLZ_GfP2_211", 16, "blazar_legacy", ax211, "4D40", "7740", "A840");
        AddRoute("SCP_GfP2_211", 16, "scorpius_legacy", ax211, "E340", "E440");
        while (rows.Count < 237)
            rows.Add($@"%Filler%=Unused,PCI\VEN_8086&DEV_272B&SUBSYS_{rows.Count:X8}");
        sections["Device.NTamd64.10.0...17735"] = rows;
        sections["Device.NTamd64.10.0...21262"] = rows;

        foreach (var n in new[] { 14, 16 })
        {
            sections[$"NIC_Service_{n}_WinT"] = ["DisplayName=\"___\" %NIC_Service_DispName_WINT_64%", "ServiceType=1",
                "StartType=3", "ErrorControl=1", $@"ServiceBinary=%13%\Netwtw{n}.sys", "LoadOrderGroup=NDIS"];
            sections[$"Common_EventLog_{n}_WinT"] = [$"AddReg=Reg_CommonAddEventLog_{n}_WinT"];
            sections[$"Reg_CommonAddEventLog_{n}_WinT"] = ["Synthetic"];
            sections["DestinationDirs"].AddRange([$"CopyFiles_Driver_{n}_WinT=13", $"CopyFiles_IHV_Router_{n}_WinT=13"]);
            sections[$"CopyFiles_Driver_{n}_WinT"] = [$"Netwtw{n}.sys,,,2", $"netwfw{n}.dat,,,2"];
            sections[$"CopyFiles_IHV_Router_{n}_WinT"] = [$"IntelIHVRouter{n}.dll,,,2"];
            sections["SourceDisksFiles"].AddRange([$"Netwtw{n}.sys=1,,", $"Netwfw{n}.dat=1,,", $"IntelIHVRouter{n}.dll=1,,"]);
        }
        return string.Join("\r\n", sections.Select(x => $"[{x.Key}]\r\n" + string.Join("\r\n", x.Value)));

        void AddRoute(string branch, int n, string msi, string[] subs, params string[] devices)
        {
            var token = $"NIC_{branch[^3..]}_2x2_AX_6G";
            var install = $"Install_GEN_{branch}_AX_6G_2x2_WinT";
            foreach (var device in devices)
            foreach (var sub in subs)
                rows.Add($@"%{token}% = {install} , PCI\VEN_8086&DEV_{device}&SUBSYS_{sub}");
            var extra = branch.EndsWith("210", StringComparison.Ordinal) ? "Reg_NDI_TYP_14" :
                $"Reg_NDI_WIFI_SENSING_{n},Reg_NDI_GFP2_{n}";
            var add = $"Reg_Common_{n},Reg_Common_WPP_{n},Reg_NDI_{n},Reg_NDI_INT_WDI_{n},Reg_IHV_Router_{n}," +
                $"Reg_EnableChLoad4ApSelection_{n},Reg_2x2_{n},Reg_NDI_2x2_{n},Reg_NDI_AX_{n},Reg_NDI_6G_{n}," +
                $"Reg_AX_6G_{n},Reg_6E_{n},{extra},Reg_{token}";
            var hw = $"Reg_DMA_Remapping_HW_{n},MSI_NDIS_{msi}.reg_{n}";
            foreach (var key in $"{add},{hw},DelReg_Common_{n}".Split(',')) sections[key] = ["Synthetic"];
            sections[install] = ["Include=netvwifibus.inf", "Needs=VWiFiBus.CopyFiles", "Characteristics=0x84",
                "BusType=5", "*IfType=71", "*MediaType=16", "*PhysicalMediaType=9",
                $"CopyFiles=CopyFiles_Driver_{n}_WinT,CopyFiles_IHV_Router_{n}_WinT", $"DelReg=DelReg_Common_{n}", "AddReg=" + add];
            sections[install + ".HW"] = ["Include=netvwifibus.inf", "Needs=VWiFiBus.PnPFilterRegistration.HW", "AddReg=" + hw];
            sections[install + ".Services"] = ["Include=netvwifibus.inf", "Needs=VWiFiBus.Services",
                $"AddService=Netwtw{n}, 2,NIC_Service_{n}_WinT,Common_EventLog_{n}_WinT"];
        }
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }
}
