using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public static class OfficialDriverPackageService
{
    internal static ItemRunResult Install(PlanItem item, Action<int, string>? progress = null, CancellationToken token = default,
        Action? beforeDispatch = null, PipeRunnerConsent? channel = null)
    {
        var currentPhase = "official-inf-preflight";
        string? published = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (beforeDispatch is null || channel?.TakeDriver(item) != true)
                throw new InvalidOperationException(DriverExperiment.SelectionMessage);
            DriverExperiment.RequirePlan([item], true);
            using var operation = DriverExperiment.EnterOperation();
            progress?.Invoke(10, LocalizationService.Text("Verifica del piano driver…", "Checking driver plan…"));
            ValidatePlan(item);
            ValidateInstalledDevice(item, new HardwareInventoryService().ScanAsync(token).GetAwaiter().GetResult().Instances);
            DriverExperiment.CheckMachine(item, token);
            beforeDispatch();
            token.ThrowIfCancellationRequested();
            using var stage = DriverArchive.CreatePrivate();
            var extractPath = stage.Root;
            currentPhase = "official-inf-download";
            progress?.Invoke(15, LocalizationService.Text("Download del driver ufficiale…", "Downloading official driver…"));
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromMinutes(10) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("UpdateCenter");
                stage.Prepare(item, client, (percent, message) =>
                {
                    if (percent >= 62) currentPhase = "official-inf-extract";
                    progress?.Invoke(percent, message);
                }, token);
            }
            token.ThrowIfCancellationRequested();
            currentPhase = "official-inf-hardware-validation";
            progress?.Invoke(72, LocalizationService.Text("Verifica del modello, del driver e del catalogo firmato...",
                "Checking the device model, driver and signed catalog..."));
            using var validated = DriverInfPackage.OpenVerified(extractPath, item, Environment.OSVersion.Version,
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture, DriverInfTrust.VerifiedSubject, token: token);
            currentPhase = "official-inf-preflight";
            DriverInventoryItem Inventory()
            {
                var devices = new HardwareInventoryService().ScanAsync(token).GetAwaiter().GetResult().Instances;
                ValidateInstalledDevice(item, devices, validated.AffectedModels);
                var device = devices.Single(d => OfficialDriverPolicy.Same(d.DeviceId, item.DriverDeviceId));
                DriverExtensionGuard.RequireClear(device, token);
                return device;
            }

            var infPath = validated.InfPath;
            progress?.Invoke(78, LocalizationService.Text("Backup e verifica del driver in uso…",
                "Backing up and checking the current driver…"));
            var restartRequired = DriverExperiment.WithBackup(item, Inventory, () => DriverExperiment.CheckMachine(item, token),
                device => DriverBackupStore.Production.Capture(item, device, token), ReadActiveInfSha256,
                () => ConfirmDispatch(item, token), beforeDispatch, recheck =>
                {
                    currentPhase = "official-inf-stage";
                    progress?.Invoke(82, LocalizationService.Text("Preparazione nel Driver Store…", "Staging in the Driver Store…"));
                    return DriverRestoreNative.Apply(infPath, validated.InfSha256, item.DriverDeviceId, item.AvailableVersion,
                        name =>
                        {
                            published = name;
                            progress?.Invoke(88, LocalizationService.Text(
                                "Pacchetto presente nel Driver Store. Verifica prima dell’associazione…",
                                "Package present in the Driver Store. Checking before binding…"));
                        }, () =>
                        {
                            recheck();
                            currentPhase = "official-inf-install";
                        }, token);
                }, token);
            // DiInstallDevice accepted the request. Do one independent readback,
            // even after cancellation. A reboot or unknown link stays unverified.
            const bool succeeded = true;
            currentPhase = "official-inf-verification";
            progress?.Invoke(99, LocalizationService.Text("Verifica del driver e del collegamento…", "Checking the driver and local link…"));
            IReadOnlyList<DriverInventoryItem> after;
            try { after = new HardwareInventoryService().ScanAsync(CancellationToken.None).GetAwaiter().GetResult().Instances; }
            catch { after = []; }
            var verification = IntelDriverReport.Evaluate(item, published, restartRequired, after, ReadActiveInfSha256,
                id => DriverNetworkGuard.TargetLink(id, CancellationToken.None));
            restartRequired |= verification.Status == UpdateVerificationStatuses.PendingRestart;
            var decision = UpdateResultPolicy.Resolve(succeeded, restartRequired, verification);
            return new ItemRunResult
            {
                Id = item.Id, Name = item.Name, Kind = item.Kind, Success = decision.Success,
                InstallerSucceeded = succeeded, Verified = decision.Verified, VerificationStatus = decision.VerificationStatus,
                ResultCode = 0, Phase = currentPhase, Outcome = decision.Outcome, RestartRequired = restartRequired,
                Message = verification.Message, Diagnostics = verification.Diagnostics
            };
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested || currentPhase is "official-inf-stage" or "official-inf-install" or "official-inf-preflight")
        {
            if (published != null) ex.Data["IntelDriverStaging"] = IntelDriverReport.Staging(published);
            throw;
        }
        catch (Exception ex)
        {
            LogService.Write($"Installazione del pacchetto driver ufficiale {item.Name} rifiutata o fallita.", ex);
            var detail = currentPhase is "official-inf-stage" or "official-inf-install"
                ? IntelDriverReport.Staging(published) + " " + ex.Message : ex.Message;
            var failure = Failed(item, detail, currentPhase, ex.HResult, ex.ToString());
            if (currentPhase == "official-inf-preflight") failure.Outcome = UpdateOutcomes.ManualRequired;
            return failure;
        }
    }

    internal static Action ConfirmDispatch(PlanItem item,CancellationToken token)
    {
        if (DriverCatalogFeed.Production is not { } feed)
        {
            ValidatePlan(item);
            return () => ValidatePlan(item);
        }
        using var client = DriverCatalogFeed.NewClient();
        return feed.ConfirmAsync(item,client,token).GetAwaiter().GetResult();
    }

    internal static ProcessResult Dispatch(string infPath, CancellationToken token, Action? beforeDispatch,
        Func<string, string[], CancellationToken, TimeSpan?, Task<ProcessResult>> launch)
    {
        token.ThrowIfCancellationRequested();
        beforeDispatch?.Invoke();
        token.ThrowIfCancellationRequested();
        // The selected driver is now in flight. Never interrupt PnPUtil or its verification.
        return launch(
            Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            ["/add-driver", infPath, "/install"],
            CancellationToken.None,
            null).GetAwaiter().GetResult();
    }

    internal static void ValidateBeforeConsent(IReadOnlyList<PlanItem> items, CancellationToken token, bool interactivePipe)
    {
        var local = items.Where(x => x.DriverInstallMode == DriverInstallModes.OfficialInfPackage).ToArray();
        if (local.Length == 0) return;
        DriverExperiment.RequirePlan(items, interactivePipe);
        if (!IntelTrialCatalog.Configured)
            throw new InvalidOperationException(LocalizationService.Text(
                "Il catalogo firmato per la prova non è configurato.", "The signed trial catalog is not configured."));
        var inventory = new HardwareInventoryService().ScanAsync(token).GetAwaiter().GetResult().Instances;
        foreach (var item in local)
        {
            ValidateInstalledDevice(item, inventory);
            var device = inventory.Single(d => OfficialDriverPolicy.Same(d.DeviceId, item.DriverDeviceId));
            if (!OfficialDriverPolicy.Same(device.Provider, IntelDriverReport.Provider(item)) ||
                !IntelDriverReport.Published(device.InfName) || item.DriverPackageType == RealtekEthernetProfile.Kind &&
                !RealtekEthernetProfile.Original(device, ReadActiveInfSha256))
                throw new InvalidOperationException(LocalizationService.Text(
                    "Il driver di partenza non è un pacchetto OEM riconosciuto. Usa Windows Update o il supporto del produttore.",
                    "The current driver is not a recognized OEM package. Use Windows Update or manufacturer support."));
            DriverExtensionGuard.RequireClear(device, token);
        }
    }

    internal static void ValidatePlan(PlanItem item)
    {
        if (string.IsNullOrWhiteSpace(item.DriverDeviceId) || item.DriverDeviceId.Length > 4096 || item.DriverDeviceId.Any(char.IsControl))
            throw new InvalidOperationException(LocalizationService.Text("Identità del dispositivo mancante o non valida: ripetere la scansione.", "Missing or invalid device identity: run a new scan."));
        if (!item.DriverInstallMode.Equals(DriverInstallModes.OfficialInfPackage, StringComparison.Ordinal))
            throw new InvalidOperationException("Modalità di installazione driver non valida.");
        if (Regex.IsMatch(item.Name, @"\b(bios|uefi|firmware)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("BIOS e firmware non possono essere installati automaticamente.");
        if (OfficialExeProfile.IsExe(item.DriverPackageType) ? OfficialExeProfile.InfDigest(item) is null :
            item.DriverPackageType == RealtekEthernetProfile.Kind ? !RealtekEthernetProfile.Matches(item) :
            item.DriverPackageType == IntelConnectivity.Ethernet ? !IntelEthernetProfile.Matches(item) :
            item.DriverPackageType == IntelWifiProfile.Kind ? !IntelWifiProfile.Matches(item) :
            !item.DriverPackageType.Equals("zip-inf", StringComparison.OrdinalIgnoreCase) ||
            OfficialDriverPolicy.Same(item.ExpectedSha256, IntelWifiProfile.Digest))
            throw DriverInfPackage.Invalid();
        if (item.DriverPackageType != RealtekEthernetProfile.Kind &&
            (!OfficialDriverCatalogService.IsOfficialUri(item.Vendor, item.OfficialDownloadUrl) ||
             !OfficialDriverCatalogService.IsOfficialUri(item.Vendor, item.OfficialReleasePageUrl)))
            throw new InvalidOperationException("Il download non appartiene a un dominio ufficiale consentito.");
        if (!Regex.IsMatch(item.ExpectedSha256, "^[A-Fa-f0-9]{64}$"))
            throw new InvalidOperationException("Hash SHA-256 atteso non valido.");
        if (item.ExpectedSignerSubjects.Count == 0 || item.CompatibleHardwareIds.Count == 0)
            throw new InvalidOperationException("Firmatario o ID hardware verificato mancante.");
        OfficialDriverCatalogService.ValidateAuthorizedPackagePlan(item);
    }

    internal static string? ReadActiveInfSha256(string infName)
    {
        if (!OfficialDriverPolicy.ActiveInfName(infName)) return null;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", infName);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > 4 * 1024 * 1024) return null;
        var digest = Convert.ToHexString(SHA256.HashData(stream));
        return RealtekEthernetProfile.AllowsSize(stream.Length, digest) ? digest : null;
    }

    internal static UpdateVerificationResult VerifyInstalledDriver(PlanItem item, bool restartRequired, string infSha256)
    {
        UpdateVerificationResult? latest = null;
        var attemptDiagnostics = new List<string>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            latest = VerifyInstalledDriverOnce(item, restartRequired, infSha256);
            attemptDiagnostics.Add(
                $"Tentativo inventario {attempt}/3: {latest.Status}. {latest.Diagnostics}");
            if (latest.Verified)
                break;
            if (attempt < 3)
                Thread.Sleep(TimeSpan.FromSeconds(2));
        }

        latest ??= new UpdateVerificationResult
        {
            IsDefinitive = false,
            Status = UpdateVerificationStatuses.Unavailable,
            Message = "Verifica finale dell'inventario non disponibile."
        };
        latest.Diagnostics = string.Join(Environment.NewLine, attemptDiagnostics);
        return latest;
    }

    private static UpdateVerificationResult VerifyInstalledDriverOnce(PlanItem item, bool restartRequired, string infSha256)
    {
        try
        {
            var scan = new HardwareInventoryService()
                .ScanAsync(CancellationToken.None).GetAwaiter().GetResult();
            return EvaluateInstalledDrivers(item, restartRequired, scan.Instances, infSha256, ReadActiveInfSha256);
        }
        catch (Exception ex)
        {
            return new UpdateVerificationResult
            {
                IsDefinitive = false,
                Status = restartRequired
                    ? UpdateVerificationStatuses.PendingRestart
                    : UpdateVerificationStatuses.Unavailable,
                Message = restartRequired
                    ? LocalizationService.Text("Verifica finale rinviata al riavvio.", "Final verification postponed until restart.")
                    : LocalizationService.Text("Verifica finale dell'inventario non disponibile.", "Final inventory verification not available."),
                Diagnostics = ex.ToString()
            };
        }
    }

    internal static void ValidateInstalledDevice(PlanItem item, IReadOnlyList<DriverInventoryItem> drivers,
        IReadOnlySet<string>? affectedModels = null)
    {
        var matches = MatchingDevices(item, drivers, affectedModels);
        if (matches is not [var driver] || !OfficialDriverPolicy.Same(driver.DeviceId, item.DriverDeviceId) ||
            !OfficialDriverPolicy.Same(driver.InstalledVersion, item.InstalledVersion) ||
            !OfficialDriverPolicy.Eligible(driver, item.CompatibleHardwareIds.Single(), item.AvailableVersion, item.DriverPackageType))
            throw new InvalidOperationException(LocalizationService.Text(
                "Il dispositivo o la versione installata sono cambiati o non sono univoci. Ripetere scansione e consenso.",
                "The device or installed version changed or is not unique. Repeat the scan and consent."));
    }

    internal static UpdateVerificationResult EvaluateInstalledDrivers(
        PlanItem item, bool restartRequired, IReadOnlyList<DriverInventoryItem> drivers,
        string? expectedInfSha256 = null, Func<string, string?>? readActiveInf = null)
    {
        var candidates = MatchingDevices(item, drivers);

        // Inventory rows may aggregate several physical instances. An active
        // driver on another compatible device, or a staged package alone, is
        // never proof that this proposal reached its target.
        var driver = candidates.Count == 1 ? candidates[0] : null;
        if (driver is null || driver.Quantity != 1 || !OfficialDriverPolicy.Same(driver.DeviceId, item.DriverDeviceId) ||
            !OfficialDriverPolicy.MatchesClass(driver, item.DriverPackageType) || !driver.IsSigned ||
            !OfficialDriverPolicy.HardwareMatches(driver, item.CompatibleHardwareIds.Single()) ||
            !OfficialDriverPolicy.ActiveInfName(driver.InfName) ||
            !OfficialDriverPolicy.VersionValid(item.AvailableVersion) || !OfficialDriverPolicy.VersionValid(driver.InstalledVersion))
        {
            return new UpdateVerificationResult
            {
                IsDefinitive = false,
                Status = restartRequired ? UpdateVerificationStatuses.PendingRestart : UpdateVerificationStatuses.Unavailable,
                Message = LocalizationService.Text(
                    "Verifica driver inconcludente: servono un dispositivo univoco, un INF attivo firmato e versioni valide.",
                    "Driver verification is inconclusive: a unique device, a signed active INF and valid versions are required."),
                Diagnostics = $"matches={candidates.Count}; target={item.AvailableVersion}; " +
                    string.Join("; ", candidates.Select(x => $"device={x.DeviceId}; quantity={x.Quantity}; inf={x.InfName}; signed={x.IsSigned}; version={x.InstalledVersion}"))
            };
        }

        if (restartRequired || driver.DeviceErrorCode != 0)
        {
            var pending = restartRequired || driver.DeviceErrorCode == 14;
            return new UpdateVerificationResult
            {
                IsDefinitive = false,
                Status = pending ? UpdateVerificationStatuses.PendingRestart : UpdateVerificationStatuses.Unavailable,
                Message = pending
                    ? LocalizationService.Text("Ricontrolla il driver dopo il riavvio.", "Check the driver again after restarting.")
                    : LocalizationService.Text("Windows non conferma il corretto funzionamento del dispositivo.",
                        "Windows could not confirm the device is working."),
                Diagnostics = $"PnP code={driver.DeviceErrorCode}"
            };
        }
        var atLeastTarget = DriverVersionComparer.Compare(driver.InstalledVersion, item.AvailableVersion) >= 0;
        if (atLeastTarget && (!OfficialDriverPolicy.Same(item.AvailableVersion, driver.InstalledVersion) ||
             item.DriverPackageType == IntelConnectivity.Ethernet && !OfficialDriverPolicy.Same(expectedInfSha256, IntelEthernetProfile.ActiveInfHash(item)) ||
             item.DriverPackageType == IntelWifiProfile.Kind && !OfficialDriverPolicy.Same(expectedInfSha256, IntelWifiProfile.ActiveInfHash) ||
             OfficialExeProfile.IsExe(item.DriverPackageType) && !OfficialDriverPolicy.Same(expectedInfSha256, OfficialExeProfile.InfDigest(item)) ||
             expectedInfSha256 is not { Length: 64 } || !expectedInfSha256.All(char.IsAsciiHexDigit) ||
             !OfficialDriverPolicy.Same(expectedInfSha256, readActiveInf?.Invoke(driver.InfName!))))
            return new UpdateVerificationResult
            {
                IsDefinitive = false,
                Status = UpdateVerificationStatuses.Unavailable,
                Message = LocalizationService.Text("Il driver attivo non conferma il pacchetto scelto.",
                    "The active driver does not confirm the selected package.")
            };
        return new UpdateVerificationResult
        {
            IsDefinitive = true,
            Verified = atLeastTarget,
            Status = atLeastTarget ? UpdateVerificationStatuses.Verified : UpdateVerificationStatuses.Failed,
            Message = atLeastTarget
                ? LocalizationService.Text("Driver attivo e pacchetto verificati.", "Active driver and package verified.")
                : LocalizationService.Text("La versione attesa non risulta installata nell'inventario hardware.",
                    "The expected version is not installed in the hardware inventory."),
            Diagnostics = "Versioni rilevate: " + string.Join(", ",
                candidates.Select(x => $"{x.DeviceName}={x.InstalledVersion}"))
        };
    }

    internal static List<DriverInventoryItem> MatchingDevices(PlanItem item, IReadOnlyList<DriverInventoryItem> drivers,
        IReadOnlySet<string>? affectedModels = null)
    {
        if (item.DriverInstallMode != DriverInstallModes.OfficialInfPackage ||
            item.CompatibleHardwareIds is not [var id] || !OfficialDriverPolicy.Supported(id)) return [];
        if (item.DriverPackageType == RealtekEthernetProfile.Kind)
            return RealtekEthernetProfile.Matches(item) ? RealtekEthernetProfile.Targets(drivers, affectedModels) : [];
        if (item.DriverPackageType == IntelConnectivity.Ethernet)
            return IntelEthernetProfile.Matches(item) ? IntelEthernetProfile.Targets(drivers,id,affectedModels) : [];
        if (item.DriverPackageType == IntelConnectivity.Bluetooth)
            return OfficialExeProfile.InfDigest(item) is not null ? IntelBluetoothProfile.Targets(drivers,id) : [];
        if (OfficialExeProfile.IsExe(item.DriverPackageType))
            return OfficialExeProfile.InfDigest(item) is not null ? OfficialDriverIdentity.Targets(drivers,id) : [];
        if (item.DriverPackageType == IntelWifiProfile.Kind)
            return IntelWifiProfile.Matches(item) ? IntelWifiProfile.Targets(drivers, id, affectedModels) : [];
        return OfficialDriverPolicy.PotentialMatches(drivers, id);
    }

    private static ItemRunResult Failed(
        PlanItem item,
        string message,
        string phase = "official-inf-install",
        int? resultCode = null,
        string diagnostics = "") => new()
    {
        Id = item.Id,
        Name = item.Name,
        Kind = item.Kind,
        Success = false,
        InstallerSucceeded = false,
        Verified = false,
        VerificationStatus = UpdateVerificationStatuses.Failed,
        ResultCode = resultCode,
        Phase = phase,
        Outcome = UpdateOutcomes.Failed,
        Message = message,
        Diagnostics = diagnostics
    };

}
