namespace UpdateCenter.Models;

// Evidence for read-only verification only. Never authorizes an installer transition.
public sealed record WinGetVerificationBinding(string OldLocalId, string TargetLocalId,
    string Scope, string Architecture, string AccountSid, string ManifestSha256,
    string OldDisplayVersion, string TargetDisplayVersion,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RemovalUpgradeCode = null);

// A reviewed execution constraint, not an authorization token or a payload signature.
// InstalledType identifies the exact-copy recipe. RegisteredInstallerCategory also
// records the provider's observed category for ordinary packages and Burn transitions.
public sealed record WinGetScopeBinding(string Scope, string LocalId, string AccountSid,
    string ClientVersion, string ManifestSha256, string InstallerType, string Architecture, string Safety,
    string ElevationRequirement = "", PythonBurnTransitionBinding? PythonBurnTransition = null,
    WinGetCopyEvidence? CopyEvidence = null, string DependencySnapshot = "", string InstalledType = "",
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RegisteredInstallerCategory = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    MsiMajorUpgradeBinding? MsiMajorUpgrade = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    WinGetCopySelectionBinding? CopySelection = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool IsAlternative = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool UseNullsoftScopeSwitch = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    WinGetPortableBinding? Portable = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ExeInstallLocation = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    VersionedNsisBinding? VersionedNsis = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CompanionMsiBinding? CompanionMsi = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    UserMsiBinding? UserMsi = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BurnChainBinding? BurnChain = null);

public sealed record BurnChainBinding(string Name, string InstalledVersion, string TargetVersion, string OldManifestSha256,
    string TargetProduct, string TargetHash, string Layout, string State, string PathState, string LauncherState);

// Scope is the authenticated Windows Installer context. LocalId records
// the distinct ARP row WinGet actually uses for catalog matching.
public sealed record UserMsiBinding(string Name, string InstalledVersion, string TargetVersion, string OldManifestSha256,
    string UpgradeCode, string TargetProductCode, string TargetPackageCode, string TargetDisplayVersion,
    string PayloadSha256, string SignerDigest, string LayoutDigest, string FilesDigest, string FamiliesDigest);

// WinGet inventories the per-user package. The actual upgrade is an existing
// machine MSI which owns this exact package and its replacement.
public sealed record CompanionMsiBinding(string RegisteredFullName, string TargetFullName,
    string CurrentDigest, string TargetDigest, string Service);

// Two independently versioned identities: release number and ARP build number.
public sealed record VersionedNsisBinding(string Product, string InstalledVersion, string TargetVersion,
    string TargetDisplayVersion, string OldManifestSha256, SignedNsisCopy Installed);

public sealed record SignedNsisCopy(string VendorDirectory, string AppFile, string Publisher,
    string SignerSha256, string AppSha256, string UninstallerSha256);

public sealed record WinGetPortableBinding(string InstallLocation, string CommandAlias, string InstalledRelativePath,
    string TargetRelativePath, string InstalledFileSha256, string InstalledManifestSha256, string TargetFileSha256, bool InstalledArchive);

public sealed record WinGetCopySelectionBinding(int CopyCount, string SiblingsSha256, string? ExactName = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool UseLocalId = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? TargetMsiPackageCode = null);

public sealed record WinGetCopyChoice(string Name, string InstalledVersion, string Scope, string Architecture,
    string LocalId, string BlockReason)
{
    public bool Eligible => BlockReason.Length == 0;
    public string AvailableVersion { get; init; } = "";
    internal WinGetScopeBinding? ObservedBinding { get; init; }
    internal bool SoleTargetVerified { get; init; }
    // A verified relationship for local presentation only. Never infer it from matching names.
    internal bool SharesExecutable { get; init; }
}

// Read-only continuity evidence. It never authorizes executing this path.
public sealed record WinGetCopyEvidence(string DisplayVersion, bool UnspecifiedScope = false,
    string ExecutablePath = "", string ProductName = "", string CompanyName = "",
    string ProductVersion = "", string ExecutableSha256 = "", MsiRegistrationEvidence? MsiRegistration = null);

// Registration identity, not permission to execute an MSI or infer a major upgrade.
public sealed record MsiRegistrationEvidence(string ProductCode, int Context, string UserSid,
    string ProductVersion, string Language, string PackageCode,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    string PackageArchitecture = "");

// Explicit old -> target bundle continuity. This is not an MSI ProductCode rule.
public sealed record PythonBurnTransitionBinding(string OldManifestSha256, string TargetLocalId,
    string UpgradeCode, string ProviderKey, string InstallPath, string FeatureNames,
    string ExecutableSha256, string WindowedExecutableSha256, string UserPathSha256,
    string CustomArguments, string LauncherStateSha256);
