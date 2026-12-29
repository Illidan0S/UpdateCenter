using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace UpdateCenter.Models;

public enum UpdateKind
{
    Software,
    Driver,
    Runtime
}

public static class PackageOperations
{
    public const string Upgrade = "Upgrade";
    public const string Install = "Install";
}

public static class DriverInstallModes
{
    public const string WindowsUpdate = "WindowsUpdate";
    public const string OfficialInfPackage = "OfficialInfPackage";
}

public sealed class UpdateItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _status = "Da aggiornare";
    private string _resultDetails = "";
    private string _diagnostics = "";
    private double _progress;
    private bool _canInstall = true;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var allowedValue = CanInstall && value;
            if (_isSelected == allowedValue) return;
            _isSelected = allowedValue;
            OnPropertyChanged();
        }
    }

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required UpdateKind Kind { get; init; }
    public string KindLabel => Kind switch
    {
        UpdateKind.Software => "Software",
        UpdateKind.Runtime => "Runtime",
        _ => UpdateCenter.Services.LocalizationService.Text("Driver", "Driver")
    };
    public string Publisher { get; init; } = "";
    public string InstalledVersion { get; init; } = "—";
    public string AvailableVersion { get; init; } = "—";
    public string Source { get; init; } = "";
    public Services.ReleaseNotesInfo ProviderReleaseNotes { get; init; } = new();
    public string PackageOperation { get; init; } = PackageOperations.Upgrade;
    public string WinGetClientVersion { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WinGetSourceSha256 { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnboundIdentitySha256 { get; set; }
    internal string WinGetClientIssue { get; set; } = "";
    public string RemovalManifestSha256 { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnboundManifestSha256 { get; set; }
    public WinGetScopeBinding? WinGetBinding { get; set; }
    // Local scan hint only. The runner must never treat an offer to inspect as approval.
    private bool _inspectBurnChain;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool InspectBurnChain
    {
        get => _inspectBurnChain;
        internal set
        {
            if (_inspectBurnChain == value) return;
            _inspectBurnChain = value;
            OnPropertyChanged();
        }
    }
    private string _companionManifestDigest = "";
    [System.Text.Json.Serialization.JsonIgnore]
    internal string CompanionManifestDigest
    {
        get => _companionManifestDigest;
        set
        {
            if (_companionManifestDigest == value) return;
            _companionManifestDigest = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanInspectInstaller));
            OnPropertyChanged(nameof(CanRecheckWinGet));
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanInspectInstaller => !CanInstall && !HasCopyChoices && Kind == UpdateKind.Software &&
        PackageOperation == PackageOperations.Upgrade && string.Equals(Source, "winget", StringComparison.OrdinalIgnoreCase) &&
        CompanionManifestDigest is { Length: 64 } && CompanionManifestDigest.All(Uri.IsHexDigit);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanRecheckWinGet => !CanInstall && Kind == UpdateKind.Software &&
        PackageOperation == PackageOperations.Upgrade && Services.WinGetScopeGuard.IsOfficialSource(Source) &&
        !CanInspectInstaller && !CopyChoices.Any(x => x.Eligible) &&
        Services.WinGetService.IsSafePackageId(Id) && Services.WinGetService.IsExactPackageVersion(InstalledVersion) &&
        Services.WinGetService.IsExactPackageVersion(AvailableVersion) &&
        Services.WinGetScopeGuard.IsSupportedClientVersion(WinGetClientVersion);
    private IReadOnlyList<WinGetCopyChoice> _copyChoices = [];
    private WinGetCopyChoice? _selectedCopy;
    public IReadOnlyList<WinGetCopyChoice> CopyChoices
    {
        get => _copyChoices;
        set
        {
            _copyChoices = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCopyChoices));
            NotifyCopyPlacement();
            OnPropertyChanged(nameof(CanInspectInstaller));
            OnPropertyChanged(nameof(CanRecheckWinGet));
            OnPropertyChanged(nameof(IsDeferrable));
        }
    }
    public bool HasCopyChoices => CopyChoices.Count > 0;
    private bool _isCopyAutoSelected;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCopyAutoSelected
    {
        get => _isCopyAutoSelected && CanInstall && SelectedCopy is not null && CopyChoices.Contains(SelectedCopy);
        internal set
        {
            if (_isCopyAutoSelected == value) return;
            _isCopyAutoSelected = value;
            NotifyCopyPlacement();
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasSharedExecutable => CopyChoices.Any(c => c.SharesExecutable);
    // A row that needs a target belongs in the main view. Only selecting
    // and verifying a concrete copy may enable installation.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsCopyChoice => !CanInstall && SelectedCopy is null && Kind == UpdateKind.Software &&
        PackageOperation == PackageOperations.Upgrade && CopyChoices.Any(c => c.Eligible);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? SelectionGroup => NeedsCopyChoice ? null : NeedsIndividualSelection;
    [System.Text.Json.Serialization.JsonIgnore]
    public string CopyChoiceSummary
    {
        get
        {
            if (IsCopyAutoSelected && SelectedCopy is { } chosen)
                return HasSharedExecutable
                    ? Services.LocalizationService.Text($"{CopyChoices.Count} registrazioni · Eseguibile condiviso",
                        $"{CopyChoices.Count} registrations · Shared executable")
                    : Services.LocalizationService.Text($"{CopyChoices.Count} installazioni · Si aggiorna solo la {chosen.InstalledVersion}",
                        $"{CopyChoices.Count} installations · Only {chosen.InstalledVersion} will be updated");
            var count = CopyChoices.Count(c => c.Eligible);
            return Services.LocalizationService.Text(
                count == 1 ? $"1 copia idonea su {CopyChoices.Count}" : $"{count} copie idonee su {CopyChoices.Count}",
                $"{count} of {CopyChoices.Count} copies eligible");
        }
    }
    private void NotifyCopyPlacement()
    {
        OnPropertyChanged(nameof(IsCopyAutoSelected));
        OnPropertyChanged(nameof(HasSharedExecutable));
        OnPropertyChanged(nameof(NeedsCopyChoice));
        OnPropertyChanged(nameof(CopyChoiceSummary));
        OnPropertyChanged(nameof(SelectionGroup));
        OnPropertyChanged(nameof(PriorityLabel));
        OnPropertyChanged(nameof(PriorityDescription));
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDeferrable => Kind == UpdateKind.Software && PackageOperation == PackageOperations.Upgrade &&
        !IsImportant && CanInstall && !HasCopyChoices && !string.IsNullOrWhiteSpace(Id) &&
        !string.IsNullOrWhiteSpace(Source) && AvailableVersion is not ("—" or "-") &&
        !string.IsNullOrWhiteSpace(AvailableVersion) && !AvailableVersion.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsIndividualSelection => RequiresRiskConfirmation || IsVendorDriver;
    [System.Text.Json.Serialization.JsonIgnore]
    public string SelectionWarning => IsVendorDriver ? PriorityDescription :
        RequiresRiskConfirmation ? Services.LocalizationService.Text(
            "La versione attuale potrebbe essere rimossa prima di installare la nuova. In caso di errore potresti dover reinstallare il programma.",
            "The current version may be removed first. If the update fails, you may need to reinstall the app.") : "";
    public WinGetCopyChoice? SelectedCopy
    {
        get => _selectedCopy;
        set
        {
            if (_selectedCopy != value) _isCopyAutoSelected = false;
            _selectedCopy = value;
            OnPropertyChanged();
            NotifyCopyPlacement();
        }
    }
    public WinGetVerificationBinding? WinGetVerification { get; set; }
    private string _size = "—";
    public string Size
    {
        get => _size;
        set { if (_size != value) { _size = value; OnPropertyChanged(); } }
    }
    public long DownloadSizeBytes { get; set; }
    public bool RequiresRestart { get; init; }
    public bool IsImportant { get; init; }
    public bool IsOptional { get; init; }
    private bool _requiresRiskConfirmation;
    public bool RequiresRiskConfirmation
    {
        get => _requiresRiskConfirmation;
        set
        {
            if (_requiresRiskConfirmation == value) return;
            _requiresRiskConfirmation = value;
            if (value) IsSelected = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsIndividualSelection));
            OnPropertyChanged(nameof(SelectionGroup));
            OnPropertyChanged(nameof(SelectionWarning));
            OnPropertyChanged(nameof(PriorityLabel));
            OnPropertyChanged(nameof(PriorityDescription));
        }
    }
    public bool HasUnverifiedInstallerMetadata { get; set; }
    public bool CanInstall
    {
        get => _canInstall;
        set
        {
            if (_canInstall == value) return;
            _canInstall = value;
            if (!value) _isSelected = false;
            OnPropertyChanged();
            NotifyCopyPlacement();
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(CanInspectInstaller));
            OnPropertyChanged(nameof(CanRecheckWinGet));
            OnPropertyChanged(nameof(IsDeferrable));
            OnPropertyChanged(nameof(SelectionWarning));
            OnPropertyChanged(nameof(CanRetry));
        }
    }
    // Scan-only evidence. Never added to the WUA plan, network protocol or persisted DTO.
    internal string? WindowsDriverHardwareId { get; init; }
    internal string? WindowsDriverClass { get; init; }
    internal bool IsVendorDriver => Kind == UpdateKind.Driver && DriverInstallMode == DriverInstallModes.OfficialInfPackage;
    public string? WindowsUpdateId { get; init; }
    public int WindowsUpdateRevision { get; init; }
    public int WindowsUpdateServerSelection { get; init; }
    public string WindowsUpdateServiceId { get; init; } = "";
    public string DriverInstallMode { get; init; } = "";
    public string DriverDeviceId { get; init; } = "";
    public string OfficialReleasePageUrl { get; init; } = "";
    public string OfficialDownloadUrl { get; init; } = "";
    public string ExpectedSha256 { get; init; } = "";
    public List<string> ExpectedSignerSubjects { get; init; } = [];
    public string DriverPackageType { get; init; } = "";
    public List<string> CompatibleHardwareIds { get; init; } = [];
    public string SourceConfidence { get; init; } = "";
    public string CompatibilityDetail { get; init; } = "";
    public bool CanOpenOfficialSource => Uri.TryCreate(OfficialReleasePageUrl, UriKind.Absolute, out var uri) &&
                                         uri.Scheme == Uri.UriSchemeHttps;
    public string SourceSummary => string.IsNullOrWhiteSpace(SourceConfidence)
        ? Source
        : $"{Source} · {SourceConfidence}";
    public string PriorityLabel => NeedsCopyChoice
        ? Services.LocalizationService.Text("Più copie", "Multiple copies")
        : !CanInstall
        ? UpdateCenter.Services.LocalizationService.Text("Solo verifica", "Review only")
        : RequiresRiskConfirmation
        ? UpdateCenter.Services.LocalizationService.Text("Conferma", "Confirm")
        : HasUnverifiedInstallerMetadata
        ? UpdateCenter.Services.LocalizationService.Text("Verifica", "Review")
        : IsImportant
        ? UpdateCenter.Services.LocalizationService.Text("Importante", "Important")
        : IsOptional
            ? UpdateCenter.Services.LocalizationService.Text("Facoltativo", "Optional")
            : "Standard";
    public string PriorityDescription => NeedsCopyChoice
        ? Services.LocalizationService.Text("Scegli una copia e attendi la verifica prima di selezionare l’aggiornamento.",
            "Choose a copy and wait for verification before selecting the update.")
        : !CanInstall
        ? UpdateCenter.Services.LocalizationService.Text(
            "Questo elemento non è selezionabile in UpdateCenter. Consulta la colonna Stato per i dettagli.",
            "This item cannot be selected in UpdateCenter. See the Status column for details.")
        : IsVendorDriver && DriverPackageType == IntelConnectivity.Bluetooth
        ? IntelConnectivity.DisconnectWarning
        : IsVendorDriver
        ? UpdateCenter.Services.LocalizationService.Text(
            "Driver del produttore. Selezionalo singolarmente su questo PC. La rete potrebbe disconnettersi.",
            "Manufacturer driver. Select it individually on this PC. The network may disconnect.")
        : RequiresRiskConfirmation
        ? UpdateCenter.Services.LocalizationService.Text(
            "Questo installer può rimuovere la versione funzionante prima di installare quella nuova. È richiesta una conferma separata.",
            "This installer may remove the working version before installing the new one. Separate confirmation is required.")
        : HasUnverifiedInstallerMetadata
        ? UpdateCenter.Services.LocalizationService.Text(
            "I metadati dell'installer non sono disponibili o non sono stati verificati. Questo avviso non richiede una conferma aggiuntiva; restano necessari i controlli prima dell'avvio.",
            "Installer metadata is unavailable or could not be verified. This notice does not require additional confirmation; pre-launch checks remain necessary.")
        : IsImportant
        ? UpdateCenter.Services.LocalizationService.Text(
            "Aggiornamento obbligatorio o di sicurezza secondo la fonte ufficiale.",
            "Mandatory or security update according to the source.")
        : IsOptional
            ? UpdateCenter.Services.LocalizationService.Text(
                "Driver non selezionato automaticamente da Windows Update.",
                "Driver not automatically selected by Windows Update.")
            : Kind is UpdateKind.Software or UpdateKind.Runtime
                ? UpdateCenter.Services.LocalizationService.Text(
                    Kind == UpdateKind.Runtime
                        ? "Runtime disponibile tramite WinGet; verrà installato solo dopo la conferma."
                        : "Aggiornamento software standard disponibile tramite WinGet; non costituisce una raccomandazione.",
                    Kind == UpdateKind.Runtime
                        ? "Runtime available through WinGet; it will be installed only after confirmation."
                        : "Standard software update available through WinGet; this is not a recommendation.")
                : UpdateCenter.Services.LocalizationService.Text(
                    "Driver selezionato automaticamente da Windows Update, senza priorità di sicurezza dichiarata.",
                    "Driver automatically selected by Windows Update, with no declared security priority.");
    public string RestartLabel => RequiresRestart
        ? UpdateCenter.Services.LocalizationService.Text("Sì", "Yes")
        : "No";
    public bool CanRetry => CanInstall && (Status.Equals("Errore", StringComparison.OrdinalIgnoreCase) ||
                            Status.Equals("Error", StringComparison.OrdinalIgnoreCase) ||
                            Status.Equals("Non riuscito", StringComparison.OrdinalIgnoreCase) ||
                            Status.Equals("Failed", StringComparison.OrdinalIgnoreCase));
    public bool CanShowDetails => !string.IsNullOrWhiteSpace(ResultDetails) || !string.IsNullOrWhiteSpace(Diagnostics);

    public string Status
    {
        get => Services.LocalizationService.Translate(_status);
        set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRetry));
        }
    }

    public string ResultDetails
    {
        get => Services.LocalizationService.Translate(_resultDetails);
        set
        {
            _resultDetails = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanShowDetails));
        }
    }

    public string Diagnostics
    {
        get => _diagnostics;
        set
        {
            _diagnostics = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanShowDetails));
        }
    }

    public double Progress
    {
        get => _progress;
        set { _progress = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ResultDetails));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(SelectionWarning));
        OnPropertyChanged(nameof(PriorityLabel));
        OnPropertyChanged(nameof(PriorityDescription));
        OnPropertyChanged(nameof(CopyChoiceSummary));
        OnPropertyChanged(nameof(RestartLabel));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
