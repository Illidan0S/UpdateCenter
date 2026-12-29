using System.Runtime.InteropServices;
using UpdateCenter.Contracts;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed class HeadlessScanService
{
    private readonly WinGetService _winGet = new();
    private readonly HardwareInventoryService _hardwareInventory = new();
    private readonly WindowsUpdateService _windowsUpdate = new();
    private readonly GameDependencyService _gameDependencies = new();

    public Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken cancellationToken) =>
        ScanAsync(request, cancellationToken, null);

    internal async Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken cancellationToken,
        Dictionary<string, System.Text.Json.JsonElement>? evidence)
    {
        var startedUtc = DateTime.UtcNow;
        var warnings = new List<string>();
        var updates = new Dictionary<string, UpdateItem>(StringComparer.OrdinalIgnoreCase);
        HardwareScanResult? hardware = null;
        var runtimeCheckCount = 0;

        void AddUpdates(IEnumerable<UpdateItem> items)
        {
            foreach (var item in items)
                updates.TryAdd($"{item.Kind}:{item.Id}", item);
        }

        if (request.IncludeSoftware || request.IncludeRuntimes)
        {
            try
            {
                var wingetUpdates = await _winGet.ScanAsync(request.IncludeUnknownVersions, cancellationToken);
                AddUpdates(wingetUpdates.Where(item =>
                    request.IncludeSoftware && item.Kind == UpdateKind.Software ||
                    request.IncludeRuntimes && item.Kind == UpdateKind.Runtime));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Software/WinGet: {ex.Message}");
                LogService.Write("Scansione headless WinGet fallita.", ex);
            }
        }

        if (request.IncludeDrivers)
        {
            try
            {
                hardware = await _hardwareInventory.ScanAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Inventario driver: {ex.Message}");
                LogService.Write("Inventario driver headless fallito.", ex);
            }

            try
            {
                var microsoft = await _windowsUpdate.ScanDriversAsync(cancellationToken, hardware?.Drivers);
                AddUpdates(microsoft.Updates);
                warnings.AddRange(microsoft.SourceWarnings.Select(x => $"Driver Microsoft: {x}"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Driver Microsoft: {ex.Message}");
                LogService.Write("Scansione headless dei driver Microsoft fallita.", ex);
            }

            // A vendor INF needs a local device identity and a local, individual choice.
            // Do not load or project the embedded catalog into a remote scan.
        }

        if (request.IncludeRuntimes)
        {
            try
            {
                runtimeCheckCount = (await _gameDependencies.ScanAsync(cancellationToken)).Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Runtime: {ex.Message}");
                LogService.Write("Scansione headless dei runtime fallita.", ex);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var machinePreflight = PreflightService.CaptureMachineSnapshot();
        var orderedUpdates = updates.Values
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (orderedUpdates.Count > AgentProtocol.MaximumScanItems)
            warnings.Add($"Risultati limitati ai primi {AgentProtocol.MaximumScanItems} elementi.");
        return new ScanResult
        {
            StartedUtc = startedUtc,
            CompletedUtc = DateTime.UtcNow,
            MachineName = Environment.MachineName,
            OperatingSystem = RuntimeInformation.OSDescription,
            UserName = Environment.UserName,
            Updates = orderedUpdates
                .Take(AgentProtocol.MaximumScanItems)
                .Select(item => evidence is null ? Map(item) : SessionUpdateBridge.Project(item, evidence))
                .ToList(),
            Warnings = warnings
                .Distinct(StringComparer.Ordinal)
                .Take(AgentProtocol.MaximumWarnings)
                .Select(x => Limit(x, 1_024))
                .ToList(),
            InstalledDriverCount = hardware?.Drivers.Count ?? 0,
            RuntimeCheckCount = runtimeCheckCount,
            HasBattery = machinePreflight.HasBattery,
            IsOnBattery = machinePreflight.IsOnBattery,
            BatteryPercentage = machinePreflight.BatteryPercentage,
            SystemDriveFreeBytes = machinePreflight.SystemDriveFreeBytes
        };
    }

    internal static RemoteUpdateItem Map(UpdateItem item) => Map(item, missingEvidence: false);

    internal static RemoteUpdateItem Map(UpdateItem item, bool missingEvidence)
    {
        // These workflows still require interactive local choices or removal confirmation.
        var localRemoval = item.CanInstall && (item.RemovalManifestSha256.Length > 0 ||
            item.WinGetBinding?.Safety == "RemovesPreviousVersion");
        var localMsix = item.WinGetBinding?.InstallerType == "msix";
        var localChoice = item.HasCopyChoices || item.WinGetBinding?.CopySelection is not null;
        var localAlternative = item.WinGetBinding?.IsAlternative == true;
        var localUser = SessionUpdateBridge.RequiresLocalUser(item);
        var localOnly = item.IsVendorDriver || missingEvidence || localRemoval || localMsix || localChoice || localAlternative || localUser || item.WinGetBinding?.Portable is not null;
        return new RemoteUpdateItem
        {
            Id = Limit(item.Id, 512),
            Name = LimitLabel(item.Name),
            Kind = item.Kind.ToString(),
            Publisher = LimitLabel(item.Publisher),
            InstalledVersion = Limit(item.InstalledVersion, 128),
            AvailableVersion = Limit(item.AvailableVersion, 128),
            Source = Limit(item.Source, 1_024),
            Status = localOnly ? LocalizationService.Text("Aggiornamento manuale", "Manual update") : Limit(item.Status, 256),
            ResultDetails = item.IsVendorDriver ? LocalizationService.Text(
                "Scegli il driver del produttore direttamente sul PC interessato.",
                "Choose the manufacturer's driver locally on the affected PC.")
                : missingEvidence ? LocalizationService.Text(
                "Prova di identità locale incompleta. Ripeti la scansione sul PC gestito.",
                "Incomplete local identity evidence. Scan the managed PC again.")
                : localChoice ? LocalizationService.Text(
                "Apri UpdateCenter sul PC interessato per scegliere la copia da aggiornare.",
                "Open UpdateCenter on the affected PC to choose which installation to update.")
                : localAlternative ? LocalizationService.Text(
                "Apri UpdateCenter sul PC interessato per aggiornare la copia verificata alla versione compatibile.",
                "Open UpdateCenter on the affected PC to update the verified installation to its compatible version.")
                : localUser ? LocalizationService.Text(
                "Apri UpdateCenter con l’account della copia installata per confermare questo aggiornamento.",
                "Open UpdateCenter under the installation's user account to confirm this update.")
                : localRemoval ? LocalizationService.Text(
                "L'aggiornamento rimuove la versione attuale. Apri Update Center sul PC interessato per verificare la copia installata e confermare la rimozione.",
                "This update removes the current version. Open Update Center on the affected PC to verify the installation and confirm removal.")
                : item.WinGetBinding?.Portable is not null ? LocalizationService.Text(
                    "Apri UpdateCenter sul PC interessato per verificare il percorso e gli alias della copia Portable.",
                    "Open UpdateCenter on the affected PC to verify the portable installation path and aliases.")
                : localMsix ? LocalizationService.Text(
                    "Apri Update Center sul PC interessato per verificare la famiglia MSIX dell'utente e aggiornare.",
                    "Open Update Center on the affected PC to verify the user's MSIX package family and update.")
                    : Limit(item.ResultDetails, 2_048),
            PackageOperation = Limit(item.PackageOperation, 64),
            WinGetClientVersion = Limit(item.WinGetClientVersion, 64),
            CanInstall = item.CanInstall && !localOnly,
            RequiresRestart = item.RequiresRestart,
            IsImportant = item.IsImportant,
            IsOptional = item.IsOptional,
            RequiresRiskConfirmation = item.RequiresRiskConfirmation,
            DownloadSizeBytes = Math.Clamp(item.DownloadSizeBytes, 0, 1024L * 1024 * 1024 * 1024),
            HasUnverifiedInstallerMetadata = item.HasUnverifiedInstallerMetadata,
            WindowsUpdateId = item.WindowsUpdateId,
            WindowsUpdateRevision = item.WindowsUpdateRevision,
            WindowsUpdateServerSelection = item.WindowsUpdateServerSelection,
            WindowsUpdateServiceId = Limit(item.WindowsUpdateServiceId, 128),
            DriverInstallMode = Limit(item.DriverInstallMode, 64),
            OfficialReleasePageUrl = Limit(item.OfficialReleasePageUrl, 2_048),
            OfficialDownloadUrl = Limit(item.OfficialDownloadUrl, 2_048),
            ExpectedSha256 = Limit(item.ExpectedSha256, 128),
            ExpectedSignerSubjects = item.ExpectedSignerSubjects
                .Take(AgentProtocol.MaximumCollectionItemsPerUpdate)
                .Select(x => Limit(x, 512))
                .ToList(),
            DriverPackageType = Limit(item.DriverPackageType, 64),
            CompatibleHardwareIds = item.CompatibleHardwareIds
                .Take(AgentProtocol.MaximumCollectionItemsPerUpdate)
                .Select(x => Limit(x, 512))
                .ToList()
        };
    }

    // Keep a surrogate pair together when the omitted text travels in the private frame.
    internal static string LimitLabel(string value) =>
        value is { Length: > 512 } && char.IsSurrogatePair(value, 511) ? value[..511] : Limit(value, 512);

    private static string Limit(string? value, int maximumLength)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }
}
