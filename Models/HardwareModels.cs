using UpdateCenter.Services;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace UpdateCenter.Models;

public enum DriverAssessment { Unchecked, Incomplete, NoOffer, Review, Available, Aligned, Candidate, Managed }

// Only a validated, per-instance and per-component version can be marked exact.
// A reference is never an installable offer and carries no execution authority.
internal sealed record DriverReference(string DeviceId, string Source, string Version, bool Exact, string Reason,
    string? ReasonEnglish = null, DateOnly? ReferenceDate = null);

public sealed class DriverInventoryItem : INotifyPropertyChanged
{
    public string DeviceName { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Provider { get; set; } = "";
    public string InstalledVersion { get; set; } = "—";
    public DateTime? DriverDate { get; set; }
    public string DeviceClass { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public List<string> HardwareIds { get; set; } = [];
    public List<string> CompatibleIds { get; set; } = [];
    public string InfName { get; set; } = "";
    internal string ParentId { get; set; } = "";
    internal string DriverService { get; set; } = "";
    public bool IsSigned { get; set; }
    internal int? DeviceErrorCode { get; set; }
    public int Quantity { get; set; } = 1;

    public bool IsProcessorOrChipset { get; set; }
    public bool IsUnbound { get; set; }
    public bool IsProblem => DeviceErrorCode is > 0 and not 45;
    public List<VendorSupportItem> SupportLinks { get; } = [];
    internal IReadOnlyList<string> SupportPages { get; set; } = [];
    internal HashSet<VendorApplication> VerifiedApplications { get; set; } = [];
    internal VendorApplication? VendorTool { get; set; }
    public string ProfileKey { get; internal set; } = "";
    public DateTimeOffset? CheckedAt { get; internal set; }
    public DriverAssessment Assessment { get; internal set; }
    public int InventoryPriority => Assessment switch
    {
        DriverAssessment.Available => 4,
        DriverAssessment.Candidate => 3,
        _ when IsProblem => 2,
        DriverAssessment.Review => 1,
        _ => 0
    };
    public bool HasUpdate
    {
        get => Assessment == DriverAssessment.Available;
        set
        {
            if (value) Assessment = DriverAssessment.Available;
            else if (HasUpdate) Assessment = DriverAssessment.Unchecked;
        }
    }

    internal bool MissingDriverName { get; set; }
    internal bool ConflictingIdentity { get; set; }
    internal UpdateItem? MatchedOffer { get; set; }
    public bool CanOpenUpdate => HasUpdate && MatchedOffer is { CanInstall: true };
    public string AvailableVersion { get; set; } = "—";
    private string _availableSource = "";
    public string AvailableSource
    {
        get => LocalizationService.IsEnglish && EnglishSource != null ? EnglishSource : _availableSource;
        set => _availableSource = value;
    }
    private string _sourceConfidence = "";
    public string SourceConfidence
    {
        get => LocalizationService.IsEnglish && EnglishConfidence != null ? EnglishConfidence : _sourceConfidence;
        set => _sourceConfidence = value;
    }
    private string _compatibilityDetail = "";
    internal string ItalianDetail => _compatibilityDetail;
    public string CompatibilityDetail
    {
        get => LocalizationService.IsEnglish && EnglishDetail != null ? EnglishDetail : _compatibilityDetail;
        set => _compatibilityDetail = value;
    }
    internal string? EnglishDetail { get; set; }
    internal string? EnglishConfidence { get; set; }
    internal string? EnglishSource { get; set; }

    public string Status => Assessment switch
    {
        DriverAssessment.Available => LocalizationService.Text("Aggiornamento disponibile", "Update available"),
        DriverAssessment.Aligned => LocalizationService.Text("Allineato alla fonte", "Matches source"),
        DriverAssessment.Review => LocalizationService.Text("Da verificare", "Needs review"),
        DriverAssessment.Candidate => LocalizationService.Text("Versione più recente da confermare", "Newer version to confirm"),
        DriverAssessment.Managed => LocalizationService.Text("Gestito dal produttore", "Managed by manufacturer"),
        DriverAssessment.NoOffer => LocalizationService.Text("Nessun aggiornamento trovato", "No update found"),
        _ => LocalizationService.Text("Non verificato", "Not checked")
    };
    public string StatusDetail => string.IsNullOrWhiteSpace(CompatibilityDetail) ? Status : CompatibilityDetail;
    public string DriverDateLabel => DriverDate?.ToString("dd/MM/yyyy") ?? "—";
    public string DisplayName => string.IsNullOrWhiteSpace(DeviceName)
        ? LocalizationService.Text("Dispositivo sconosciuto", "Unknown device") : DeviceName;
    public string CategoryLabel => IsProcessorOrChipset ? "CPU / Chipset" :
        string.IsNullOrWhiteSpace(DeviceClass) ? LocalizationService.Translate("Dispositivo") : DeviceClass;
    public string ProviderLabel => string.IsNullOrWhiteSpace(Provider) ? Manufacturer : Provider;

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(AvailableSource));
        OnPropertyChanged(nameof(SourceConfidence));
        OnPropertyChanged(nameof(CompatibilityDetail));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(CategoryLabel));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class VendorSupportItem : INotifyPropertyChanged
{
    private string _name = "";
    private string _description = "";
    private string _actionLabel = "Apri controllo ufficiale";
    private string _sourceLabel = "Produttore ufficiale";
    private string _confidenceLabel = "Fonte ufficiale";
    private string _compatibilityLabel = "Rilevato dall'hardware del PC";

    public string Name { get => LocalizationService.Translate(_name); set => _name = value; }
    internal VendorApplication? Tool { get; init; }
    internal HashSet<VendorApplication>? Applications { get; init; }
    internal VendorApplication? LocalApplication => Tool is { } app && Applications?.Contains(app)==true ? app : null;
    public string Description
    {
        get => Tool is { } app && Applications!=null
            ? LocalApplication!=null
                ? LocalizationService.Text($"Apre {VendorApplications.Name(app)} già installata sul PC.",
                    $"Opens {VendorApplications.Name(app)} installed on this PC.")
                : LocalizationService.Text($"App locale non verificata. Consulta la pagina ufficiale di {VendorApplications.Name(app)}.",
                    $"Local app not verified. Visit the official {VendorApplications.Name(app)} website.")
            : LocalizationService.Translate(_description);
        set => _description = value;
    }
    public string Url { get; set; } = "";
    public string ApplicationPath { get; set; } = "";
    public bool IsInstalledApplication => LocalApplication!=null || !string.IsNullOrWhiteSpace(ApplicationPath);
    public string LaunchTarget => !string.IsNullOrWhiteSpace(ApplicationPath) ? ApplicationPath : Url;
    public string ActionLabel
    {
        get => Tool is { } app && Applications!=null
            ? LocalApplication!=null
                ? LocalizationService.Text($"Apri {VendorApplications.Name(app)}", $"Open {VendorApplications.Name(app)}")
                : LocalizationService.Text($"Pagina ufficiale di {VendorApplications.Name(app)} ↗",
                    $"Official website for {VendorApplications.Name(app)} ↗")
            : LocalizationService.Translate(_actionLabel);
        set => _actionLabel = value;
    }
    public string ActionHint => LocalApplication==null ? Url : Description;
    public string SourceLabel { get => LocalizationService.Translate(_sourceLabel); set => _sourceLabel = value; }
    public string ConfidenceLabel { get => LocalizationService.Translate(_confidenceLabel); set => _confidenceLabel = value; }
    public string CompatibilityLabel { get => LocalizationService.Translate(_compatibilityLabel); set => _compatibilityLabel = value; }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(ActionHint));
        OnPropertyChanged(nameof(IsInstalledApplication));
        OnPropertyChanged(nameof(SourceLabel));
        OnPropertyChanged(nameof(ConfidenceLabel));
        OnPropertyChanged(nameof(CompatibilityLabel));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class HardwareScanResult
{
    internal string BoardProduct { get; set; } = "";
    internal string BoardManufacturer { get; set; } = "";
    internal IReadOnlyList<OnlineFinding> Online { get; set; } = [];
    internal NvidiaDisplaySnapshot? NvidiaDisplay { get; set; }
    internal AmdDisplaySnapshot? Radeon { get; set; }
    internal AmdChipsetSnapshot? Chipset { get; set; }
    internal IReadOnlyList<BoardDeviceRow> BoardDevices { get; set; } = [];
    public string ComputerManufacturer { get; set; } = "";
    public string ComputerModel { get; set; } = "";
    public string CpuName { get; set; } = "Processore non rilevato";
    public string CpuManufacturer { get; set; } = "";
    public List<DriverInventoryItem> Drivers { get; set; } = [];
    // Keep raw, ungrouped observations for ambiguity checks, independent of presentation rows.
    private IReadOnlyList<DriverInventoryItem>? _instances;
    internal IReadOnlyList<DriverInventoryItem> Instances
    {
        get => _instances ?? Drivers;
        set => _instances = value;
    }
    public List<DriverProblemItem> Problems { get; set; } = [];
    public List<VendorSupportItem> VendorTools { get; set; } = [];
    internal HashSet<VendorApplication> VerifiedApplications { get; set; } = [];
}

public sealed record QuickHardwareSnapshot(
    HardwareScanResult? Hardware,
    StorageHealthScanResult? Storage)
{
    public bool HasAnyData => Hardware is not null || Storage is not null;
}
