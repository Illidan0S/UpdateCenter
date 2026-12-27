using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.ViewModels;

internal sealed record ScanServices(
    Func<bool, bool, CancellationToken, Task<IReadOnlyList<UpdateItem>>> Software,
    Func<CancellationToken, Task<QuickHardwareSnapshot>> QuickHardware,
    Func<CancellationToken, Task<HardwareScanResult>> Hardware,
    Func<CancellationToken, IReadOnlyList<DriverInventoryItem>?, Task<DriverScanResult>> Drivers,
    Func<IReadOnlyList<DriverInventoryItem>, CancellationToken, Task<OfficialDriverCatalogScanResult>> Catalog,
    Func<CancellationToken, Task<IReadOnlyList<GameDependencyItem>>> Dependencies,
    Func<CancellationToken, Task<StorageHealthScanResult>> Storage)
{
    internal Func<HardwareScanResult, CancellationToken, Task<IReadOnlyList<OnlineFinding>>>? Discovery { get; init; }
    internal Func<CancellationToken, (Task<HardwareScanResult?> Hardware, Task<StorageHealthScanResult?> Storage)>?
        StartInventory { get; init; }

    internal static ScanServices Create()
    {
        var hardware = new HardwareInventoryService();
        var storage = new StorageHealthService();
        var inventory = new QuickHardwareDataService(hardware, storage);
        return new(WinGetService.ForInteractiveScan().ScanAsync, inventory.LoadAsync,
            hardware.ScanAsync, new WindowsUpdateService().ScanDriversAsync, new OfficialDriverCatalogService().ScanAsync,
            new GameDependencyService().ScanAsync, storage.ScanAsync)
            { Discovery = OnlineDiscovery.ScanAsync, StartInventory = inventory.Start };
    }
}
