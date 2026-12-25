namespace UpdateCenter.Models;

public sealed class DriverScanResult
{
    // Coverage evidence only. Excluded/non-installable candidates never enter Updates.
    internal IReadOnlyList<string> ReviewHardwareIds { get; init; } = [];
    internal IReadOnlyDictionary<UpdateItem, DateTime> DriverDates { get; init; } = new Dictionary<UpdateItem, DateTime>();
    public IReadOnlyList<UpdateItem> Updates { get; init; } = [];
    public IReadOnlyList<string> SourcesChecked { get; init; } = [];
    public IReadOnlyList<string> SourceWarnings { get; init; } = [];
}
