using UpdateCenter.Services;

internal static class M1OfflineTests
{
    internal static async Task RunAsync(string[] args)
    {
        var root = Path.GetFullPath(AppPaths.DataDirectory);
        if (!Guid.TryParseExact(Path.GetFileName(root), "N", out _) ||
            !string.Equals(Path.GetDirectoryName(root), Path.GetFullPath(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests")),
                StringComparison.OrdinalIgnoreCase) || Directory.Exists(root))
            throw new InvalidOperationException("A fresh isolated smoke root is required.");

        switch (args)
        {
            case ["--m1-offline"]:
                await PortablePreflightSurvivesDispatchRefusal();
                await M1IdentityTests.RunAsync();
                await M1ObsTests.RunAsync();
                JsonStorageHardeningTests.Run();
                Console.WriteLine("PASS JsonStorageHardeningTests.Run");
                M1StorageTests.Run();
                await InitialSelectionTests.OnDispatcherAsync(ProviderFailureIsNotAnEmptyInventory);
                break;
            case ["--m1-history", var archive]:
                await M1HistoricalTests.RunAsync(archive);
                break;
            case ["--m1-storage-preservation-invariant", "1176" or "1177"]:
                M1StorageTests.RunPreservationInvariant(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture));
                break;
            default:
                throw new ArgumentException("Unknown offline mode. Refusing to start the full smoke suite.");
        }
    }

    private static async Task ProviderFailureIsNotAnEmptyInventory()
    {
        var empty = InitialSelectionTests.Sources([]);
        var completed = await CoverageInventory.ScanCheckedAsync(empty);
        if (completed.Updates.Count != 0) throw new InvalidOperationException("Expected a valid empty result.");
        try
        {
            await CoverageInventory.ScanCheckedAsync(empty with
            {
                Software = (_, _, _) => throw new IOException("Injected software provider failure.")
            });
        }
        catch (InvalidDataException ex) when (ex.Message == "Software inventory unavailable.")
        {
            Console.WriteLine("PASS " + nameof(ProviderFailureIsNotAnEmptyInventory));
            return;
        }
        throw new InvalidOperationException("A failed provider was reported as an empty inventory.");
    }

    private static async Task PortablePreflightSurvivesDispatchRefusal()
    {
        const string test = nameof(PortablePreflightSurvivesDispatchRefusal);
        const string source = """
            {"Name":"winget","Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe",
             "Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Arg":"https://cdn.winget.microsoft.com/cache","TrustLevel":["StoreOrigin","Trusted"]}
            """;
        const string inventory = "Name      Id                 Version  Source\n" +
            "--------------------------------------------\nFixture   Fixture.Portable   1.0      winget\n";
        foreach (var change in new[] { "stable", "occupied", "source", "duplicate", "preflight" })
        {
            var fixture = new WinGetPortableTests.Fixture(zip: true);
            var item = fixture.ScanItem;
            item.WinGetBinding = await fixture.PrepareAsync() ?? throw new InvalidOperationException(test + ": missing binding");
            if (change == "preflight") fixture.FileHash = new string('B', 64);
            int inventories = 0, exports = 0;
            Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                if (args is ["list", "--accept-source-agreements", "--disable-interactivity", "--nowarn"])
                {
                    inventories++;
                    if (change == "occupied") fixture.DestinationFree = false;
                    var rows = change == "duplicate" ? inventory + "Fixture   Fixture.Portable   1.0      winget\n" : inventory;
                    return Task.FromResult(new ProcessResult(0, rows, ""));
                }
                if (args is ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"])
                {
                    exports++;
                    return Task.FromResult(new ProcessResult(0, change == "source" ? "{}" : source, ""));
                }
                if (args[0] is "install" or "upgrade" && args is not [_, "--help"])
                    throw new InvalidOperationException(test + ": dispatch escaped interception");
                return fixture.Read(args, token, timeout);
            }
            var measured = await CoverageInventory.MeasureAsync(item, true, fixture.Guard, Read);
            bool preflight = change != "preflight", dispatched = change == "stable";
            if (measured.PreflightAdmitted != preflight ||
                string.IsNullOrEmpty(measured.PreflightReason) != preflight ||
                measured.DispatchChecksPassed != (preflight ? dispatched : null) ||
                measured.SourceVerified != (change is "stable" or "source" ? dispatched : null) ||
                string.IsNullOrEmpty(measured.DispatchReason) != (!preflight || dispatched) ||
                measured.SimulatedDispatch != (change is "preflight" or "duplicate" ? null : dispatched) ||
                inventories != (preflight ? 1 : 0) || exports != (change is "stable" or "source" ? 1 : 0) ||
                fixture.Dispatches.Count != 0)
                throw new InvalidOperationException($"{test} {change}: {measured}, inventories={inventories}, exports={exports}");
        }
        Console.WriteLine("PASS " + test);
    }
}
