using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// A projection of the last scan only. No fetching, installation or changes to
// the raw inventory used for device consent, verification and recovery.
internal static class DriverEvidence
{
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;

    internal static void Project(HardwareScanResult scan)
    {
        var raw = scan.Instances;
        scan.Instances = raw;
        var rows = new List<DriverInventoryItem>();
        var byId = new Dictionary<string, DriverInventoryItem>(Ids);
        foreach (var device in raw)
        {
            string id = device.DeviceId.Trim();
            // An observation without an instance ID cannot identify a device. Keep it
            // in the raw sample as a veto, never project or count it as a new instance.
            if (id.Length == 0) continue;
            if (byId.TryGetValue(id, out var previous))
            {
                // A second observation is not a second device. Contradictory samples must
                // not turn a repaired or reinstalled instance into a verified update.
                previous.ConflictingIdentity |=
                    !Ids.Equals(previous.InfName, device.InfName) ||
                    !Ids.Equals(previous.InstalledVersion, VersionLabel(device.InstalledVersion)) ||
                    !Ids.Equals(previous.DeviceClass, device.DeviceClass) ||
                    !Ids.Equals(previous.Provider, device.Provider) ||
                    !new HashSet<string>(previous.HardwareIds, Ids).SetEquals(device.HardwareIds);
                if (device.IsProblem) previous.DeviceErrorCode = device.DeviceErrorCode;
                if (previous.ConflictingIdentity)
                {
                    previous.SupportLinks.Clear();
                    previous.IsSigned = false;
                    previous.InfName = "";
                    previous.InstalledVersion = "—";
                }
                continue;
            }

            var row = new DriverInventoryItem
            {
                DeviceId = id,
                DeviceName = device.DeviceName,
                ParentId = device.ParentId,
                DriverService = device.DriverService,
                DeviceClass = device.DeviceClass,
                Provider = device.Provider,
                Manufacturer = device.Manufacturer,
                InstalledVersion = VersionLabel(device.InstalledVersion),
                DriverDate = device.DriverDate,
                DeviceErrorCode = device.DeviceErrorCode,
                InfName = device.InfName,
                IsSigned = device.IsSigned,
                IsProcessorOrChipset = device.IsProcessorOrChipset,
                HardwareIds = [.. device.HardwareIds],
                CompatibleIds = [.. device.CompatibleIds],
                MissingDriverName = device.MissingDriverName,
                IsUnbound = device.IsUnbound || (string.IsNullOrWhiteSpace(device.InfName) &&
                    string.IsNullOrWhiteSpace(device.DeviceName) && VersionLabel(device.InstalledVersion) == "—")
            };
            row.SupportLinks.AddRange(device.SupportLinks);
            if (row.IsUnbound)
            {
                row.InstalledVersion = "—";
                row.InfName = "";
                row.IsSigned = false;
            }
            byId.Add(id, row);
            rows.Add(row);
        }
        foreach (var problem in scan.Problems)
        {
            var id = problem.DeviceId.Trim();
            if (id.Length == 0 || problem.ErrorCode is 0 or 45) continue;
            if (!byId.TryGetValue(id, out var row))
            {
                row = new DriverInventoryItem { DeviceId = id, DeviceName = problem.DeviceName,
                    DeviceClass = problem.DeviceClass, Manufacturer = problem.Manufacturer, IsUnbound = true };
                byId.Add(id, row);
                rows.Add(row);
            }
            row.DeviceErrorCode = problem.ErrorCode;
        }
        scan.Drivers = rows;
    }

    private static string VersionLabel(string version) =>
        string.IsNullOrWhiteSpace(version) ? "—" : version.Trim();

    private static string ClassName(string? cls) => cls?.Trim().ToUpperInvariant() switch
    {
        "NETWORK ADAPTERS" or "SCHEDE DI RETE" => "NET",
        "DISPLAY ADAPTERS" or "SCHEDE VIDEO" => "DISPLAY",
        "BTH" => "BLUETOOTH",
        var other => other ?? ""
    };

    private static bool Exact(DriverInventoryItem row, string id, string? driverClass)
    {
        if (row.ConflictingIdentity || row.Quantity != 1 || string.IsNullOrWhiteSpace(row.DeviceId) ||
            !HardwareMatches(row, id) || !Same(ClassName(driverClass), ClassName(row.DeviceClass))) return false;
        // A shared PCI family or USB class ID is not a model-specific OEM match.
        if (id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
            return Regex.IsMatch(id, @"\APCI\\VEN_[\dA-F]{4}&DEV_[\dA-F]{4}&SUBSYS_[\dA-F]{8}(?:&REV_[\dA-F]{2})?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            return Regex.IsMatch(id, @"\AUSB\\VID_[\dA-F]{4}&PID_[\dA-F]{4}(?:&REV_[\dA-F]{4})?(?:&MI_[\dA-F]{2})?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) &&
            !id.Contains("&SUBSYS_", StringComparison.OrdinalIgnoreCase)) return false;
        return id.Contains('\\') && !id.Contains('*') && !id.Contains("Class_", StringComparison.OrdinalIgnoreCase);
    }

    internal static DriverInventoryItem? ExactWindowsMatch(IReadOnlyList<DriverInventoryItem> rows,
        string hardwareId, string? driverClass, CancellationToken token)
    {
        DriverInventoryItem? match = null;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (!HardwareMatches(row, hardwareId) && !row.CompatibleIds.Contains(hardwareId, Ids)) continue;
            if (match != null || !Exact(row, hardwareId, driverClass)) return null;
            match = row;
        }
        return match;
    }

    private sealed class Findings
    {
        internal readonly List<UpdateItem> Windows = [];
        internal readonly List<UpdateItem> Vendor = [];
        internal readonly List<DriverReference> References = [];
        internal bool Ambiguous;
        internal bool Excluded;
    }

    internal static void Apply(HardwareScanResult scan, DriverScanResult? windows,
        OfficialDriverCatalogScanResult? catalog, DateTimeOffset checkedAt, bool windowsAttempted = true,
        bool catalogFailed = false, IReadOnlyList<DriverReference>? references = null)
    {
        Project(scan);
        var findings = scan.Drivers.ToDictionary(d => d, _ => new Findings());
        var byId = scan.Drivers.Where(d => d.DeviceId.Length != 0).ToDictionary(d => d.DeviceId, Ids);
        var anonymousIds = scan.Instances.Where(d => string.IsNullOrWhiteSpace(d.DeviceId))
            .SelectMany(d => d.HardwareIds.Concat(d.CompatibleIds)).ToHashSet(Ids);
        var hardware = scan.Drivers.SelectMany(d => d.HardwareIds.Concat(d.CompatibleIds).Distinct(Ids)
            .Select(id => (id, d))).ToLookup(pair => pair.id, pair => pair.d, Ids);
        foreach (var offer in windows?.Updates ?? [])
        {
            if (offer.Kind != UpdateKind.Driver || offer.IsVendorDriver ||
                string.IsNullOrWhiteSpace(offer.WindowsDriverHardwareId)) continue;
            string id = offer.WindowsDriverHardwareId;
            var possible = hardware[id].ToArray();
            if (possible is [var match] && !anonymousIds.Contains(id) && Exact(match, id, offer.WindowsDriverClass))
                findings[match].Windows.Add(offer);
            else foreach (var candidate in possible) findings[candidate].Ambiguous = true;
        }
        foreach (string id in windows?.ReviewHardwareIds ?? [])
            foreach (var candidate in hardware[id]) findings[candidate].Excluded = true;
        foreach (var item in catalog?.Updates ?? [])
        {
            if (!item.IsVendorDriver || !byId.TryGetValue(item.DriverDeviceId, out var row)) continue;
            if (item.CompatibleHardwareIds is [var id] && !anonymousIds.Contains(id) && HardwareMatches(row, id) &&
                Same(item.InstalledVersion, row.InstalledVersion) && hardware[id].Take(2).Count() == 1)
                findings[row].Vendor.Add(item);
            else findings[row].Ambiguous = true;
        }
        foreach (var reference in references ?? [])
            if (byId.TryGetValue(reference.DeviceId, out var match)) findings[match].References.Add(reference);

        var online = scan.Online.Distinct().ToLookup(x=>x.DeviceId, Ids);
        foreach (var (row, facts) in findings)
        {
            AddProfile(scan, row);
            Assess(row, facts, windows, checkedAt, windowsAttempted, catalogFailed || catalog?.Warnings.Count > 0);
            DiscoveryEvidence.Apply(scan, row, online[row.DeviceId].Concat(online[""]));
        }
    }

    private static void AddProfile(HardwareScanResult scan, DriverInventoryItem row)
    {
        if (row.ConflictingIdentity || row.IsUnbound || row.DeviceId.Length == 0) return;
        // Historical, hardware-specific panels are local diagnostics only. Their
        // frozen package versions do not participate in an online comparison.
        if (scan.NvidiaDisplay != null && Same(row.DeviceClass, "Display") &&
            HardwareMatches(row, NvidiaDisplayProfile.Family + "&SUBSYS_16E110DE&REV_A1"))
            row.ProfileKey = "nvidia";
        if (scan.Radeon is { } display && Same(display.InfName, row.InfName) && Same(row.DeviceClass, "Display") &&
            HardwareMatches(row, AmdDisplayProfile.Family + "&SUBSYS_7E161462&REV_CB"))
            row.ProfileKey = "radeon";
        if (scan.Chipset?.Rows.Any(component => Same(row.InfName, component.InfName) &&
            Same(row.InstalledVersion, component.Installed) &&
            Same(row.DeviceClass, component.Key == "amdpsp" ? "SecurityDevices" : "System") &&
            scan.Instances.Count(d => Same(d.InfName, component.InfName)) == component.Count) == true)
            row.ProfileKey = "chipset";
        foreach (var board in scan.BoardDevices)
        {
            if (!Same(row.InfName, board.InfName) || !Same(row.InstalledVersion, board.Version)) continue;
            if (board.Key switch
            {
                "hdxmsi" => HardwareMatches(row, @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16&REV_1005"),
                "mtkwl6ex" => HardwareMatches(row, @"PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00"),
                "bth" => HardwareMatches(row, @"USB\VID_0A12&PID_0001&REV_5276"),
                _ => false
            }) row.ProfileKey = board.Key;
        }
    }

    private static void Assess(DriverInventoryItem row, Findings facts, DriverScanResult? windows,
        DateTimeOffset checkedAt, bool windowsAttempted, bool catalogFailed)
    {
        var it = new List<string>();
        var en = new List<string>();
        void Note(string italian, string english) { it.Add(italian); en.Add(english); }
        void Result(DriverAssessment state, string confidence, string confidenceEn, string source, string? sourceEn = null)
        {
            row.Assessment = state;
            row.AvailableSource = source;
            row.EnglishSource = sourceEn ?? source;
            row.SourceConfidence = confidence;
            row.EnglishConfidence = confidenceEn;
        }
        bool incomplete = windowsAttempted && (windows == null || windows.SourcesChecked.Count == 0 ||
            windows.SourceWarnings.Count > 0);
        bool hasReferences = facts.References.Count != 0 || facts.Vendor.Count != 0;
        if (windowsAttempted || hasReferences || catalogFailed) row.CheckedAt = checkedAt;
        if (row.IsUnbound)
            Note("Nessun driver associato rilevato.", "No associated driver was detected.");
        if (row.ConflictingIdentity)
            Note("Rilevazioni discordanti per la stessa istanza.", "Conflicting observations for this instance.");
        if (incomplete)
            Note("Ricerca Windows Update incompleta o non disponibile.", "Windows Update search incomplete or unavailable.");
        else if (!windowsAttempted)
            Note("Ricerca Windows Update non eseguita.", "Windows Update search has not run.");
        if (catalogFailed)
            Note("Verifica del catalogo incompleta.", "Catalog check incomplete.");
        if (facts.Ambiguous)
            Note("Corrispondenza ambigua per ID, classe o istanza.", "Ambiguous ID, class or instance match.");
        if (windows is { SourcesChecked.Count: > 0 })
        {
            string sources = string.Join(", ", windows.SourcesChecked);
            Note($"Ricerche Microsoft · {sources}", $"Microsoft searches · {sources.Replace("Windows Update configurato", "Configured Windows Update")}");
        }
        if (facts.Excluded)
            Note("Windows Update ha segnalato un elemento fuori dai criteri di installazione.",
                "Windows Update reported an item outside the installation criteria.");

        foreach (var item in facts.Vendor)
            facts.References.Add(new(row.DeviceId, item.Source, item.AvailableVersion, item.CanInstall,
                item.CanInstall ? "Corrispondenza del catalogo per istanza e INF." : "Offerta del catalogo non abilitata.",
                item.CanInstall ? "Catalog match for instance and INF." : "Catalog offer is not enabled."));
        var comparable = new List<DriverReference>();
        foreach (var r in facts.References)
        {
            var date = r.ReferenceDate is { } d ? $" ({d:yyyy-MM-dd})" : "";
            string label = $"{r.Source}{date} {r.Version}".TrimEnd();
            Note($"{label} · {r.Reason}", $"{label} · {r.ReasonEnglish ?? r.Reason}");
            if (r.Exact && !string.IsNullOrWhiteSpace(r.Source) && VersionValid(r.Version) &&
                VersionValid(row.InstalledVersion) && !row.IsUnbound && !row.ConflictingIdentity)
                comparable.Add(r);
        }
        var versions = comparable.Select(r => Version.Parse(r.Version)).Distinct().ToArray();
        if (versions.Length > 1)
            Note("Le fonti indicano versioni diverse.", "Sources report different versions.");
        string source = string.Join(" / ", facts.References.Select(r => r.Source).Distinct(Ids));
        const string wu = "Windows Update";
        if (facts.Windows.Count == 1 && windows != null)
        {
            var offer = facts.Windows[0];
            row.MatchedOffer = offer;
            Result(DriverAssessment.Available, "ID hardware e classe", "Hardware ID and class",
                offer.Source.StartsWith("Microsoft Update", StringComparison.OrdinalIgnoreCase) ? "Microsoft Update" : wu);
            Note("Windows Update offre un driver per l’ID hardware e la classe di questa istanza. Versione INF non indicata.",
                "Windows Update offers a driver matching the hardware ID and class of this instance. INF version not supplied.");
            if (windows.DriverDates.TryGetValue(offer, out var date))
                Note($"Data del driver offerto {date:yyyy-MM-dd}.", $"Offered driver date {date:yyyy-MM-dd}.");
        }
        else if (facts.Windows.Count > 1 || row.ConflictingIdentity || versions.Length > 1)
        {
            if (facts.Windows.Count > 1)
                Note("Più offerte Windows Update per la stessa istanza.", "Multiple Windows Update offers for this instance.");
            Result(DriverAssessment.Review, "Dati discordanti", "Conflicting data",
                facts.Windows.Count > 1 ? wu : source.Length > 0 ? source : "PnP");
        }
        else if (versions.Length == 1 && versions[0] > Version.Parse(row.InstalledVersion))
        {
            var reference = comparable[0];
            row.AvailableVersion = reference.Version;
            row.MatchedOffer = facts.Vendor is [var candidate] && candidate.CanInstall ? candidate : null;
            Result(DriverAssessment.Available, "Confronto INF esatto", "Exact INF comparison", reference.Source);
        }
        else if (incomplete || catalogFailed)
            Result(DriverAssessment.Incomplete, "Copertura parziale", "Partial coverage",
                incomplete ? wu : "Catalogo", incomplete ? wu : "Catalog");
        else if (facts.Ambiguous || facts.Excluded)
            Result(DriverAssessment.Review, "Corrispondenza da verificare", "Match needs review",
                facts.Excluded || windows?.Updates.Count > 0 ? wu : source);
        else if (versions.Length == 1 && versions[0] == Version.Parse(row.InstalledVersion))
        {
            Result(DriverAssessment.Aligned, "Confronto INF esatto", "Exact INF comparison", comparable[0].Source);
            Note("Versione identica alla fonte indicata alla data di riferimento.",
                "Version matches the listed source at the reference date.");
        }
        else if (hasReferences)
        {
            Result(DriverAssessment.Review, "Solo riferimento", "Reference only", source);
            if (versions.Length == 1)
                Note("La versione installata è più recente del riferimento.", "Installed version is newer than the reference.");
            else
                Note("Nessuna versione INF applicabile confermata.", "No applicable INF version has been confirmed.");
        }
        else if (windowsAttempted)
            Result(DriverAssessment.NoOffer, "Ricerca Windows Update", "Windows Update search", wu);
        else Result(DriverAssessment.Unchecked, "Inventario locale", "Local inventory", "PnP");
        if (windowsAttempted && !incomplete && !facts.Excluded && !facts.Ambiguous && facts.Windows.Count == 0)
            Note("Nessuna offerta Windows Update associata. Altre fonti potrebbero avere versioni diverse.",
                "No associated Windows Update offer. Other sources may have different versions.");
        row.CompatibilityDetail = string.Join(Environment.NewLine, it);
        row.EnglishDetail = string.Join(Environment.NewLine, en);
    }
}
