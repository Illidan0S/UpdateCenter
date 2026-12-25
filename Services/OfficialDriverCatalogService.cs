using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed class OfficialDriverCatalogService
{
    private readonly Func<string,string?> _readInf;
    public OfficialDriverCatalogService() : this(OfficialDriverPackageService.ReadActiveInfSha256) { }
    internal OfficialDriverCatalogService(Func<string,string?> readInf) => _readInf = readInf;

    private const string ResourceName = "UpdateCenter.Assets.driver-catalog.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly Dictionary<string, string[]> OfficialDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AMD"] = ["amd.com"],
        ["Intel"] = ["intel.com"],
        ["NVIDIA"] = ["nvidia.com"],
        ["MSI"] = ["msi.com"],
        ["ASUS"] = ["asus.com"],
        ["GIGABYTE"] = ["gigabyte.com"],
        ["Dell"] = ["dell.com"],
        ["HP"] = ["hp.com"],
        ["Lenovo"] = ["lenovo.com"],
        ["Acer"] = ["acer.com"],
        ["Epson"] = ["epson.com", "epson.it"],
        ["Logitech"] = ["logitech.com", "logi.com"],
        ["Realtek"] = ["realtek.com"],
        ["MediaTek"] = ["mediatek.com"],
        ["VB-Audio"] = ["vb-audio.com"]
    };

    public Task<OfficialDriverCatalogScanResult> ScanAsync(
        IReadOnlyList<DriverInventoryItem> installedDrivers,
        CancellationToken cancellationToken) =>
        Task.Run(() => Scan(installedDrivers, cancellationToken), cancellationToken);

    private OfficialDriverCatalogScanResult Scan(
        IReadOnlyList<DriverInventoryItem> installedDrivers,
        CancellationToken cancellationToken)
    {
        if (IntelTrialCatalog.Embedded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return Evaluate(IntelTrialCatalog.Read(), installedDrivers, Environment.OSVersion.Version.Build,
                    RuntimeInformation.OSArchitecture, cancellationToken, _readInf);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new() { Warnings = [LocalizationService.Text(
                    "Catalogo driver locale scaduto o non verificabile. Usa Windows Update o il supporto del produttore.",
                    "Local driver catalog expired or unverifiable. Use Windows Update or manufacturer support.")] };
            }
        }
        if (DriverCatalogFeed.Production is not { } feed)
            return Evaluate(LoadCatalog(), installedDrivers, Environment.OSVersion.Version.Build,
                RuntimeInformation.OSArchitecture, cancellationToken);
        using var client = DriverCatalogFeed.NewClient();
        return ScanFeedAsync(feed, client, installedDrivers, Environment.OSVersion.Version.Build,
            RuntimeInformation.OSArchitecture, cancellationToken).GetAwaiter().GetResult();
    }

    internal static async Task<OfficialDriverCatalogScanResult> ScanFeedAsync(DriverCatalogFeed feed,
        HttpClient client, IReadOnlyList<DriverInventoryItem> inventory, int build, Architecture architecture,
        CancellationToken token)
    {
        OfficialDriverCatalog catalog;
        try { catalog = await feed.RefreshAsync(client, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            token.ThrowIfCancellationRequested();
            LogService.Write("Catalogo driver non aggiornato.", ex);
            var warning = LocalizationService.Text(
                "Catalogo driver non aggiornato. Ripeti la scansione prima di installare.",
                "Driver catalog could not be refreshed. Scan again before installing.");
            try { catalog = feed.ReadCurrent(); }
            catch (Exception) { return new() { Warnings = [warning] }; }
            var cached = Evaluate(catalog, inventory, build, architecture, token);
            foreach (var item in cached.Updates)
            {
                item.CanInstall = false;
                item.IsSelected = false;
                item.Status = LocalizationService.Text("Solo verifica", "Review only");
                item.ResultDetails = warning;
            }
            return new() { Updates=cached.Updates, Warnings=[warning, ..cached.Warnings], SourcesChecked=cached.SourcesChecked };
        }
        return Evaluate(catalog, inventory, build, architecture, token);
    }

    internal static OfficialDriverCatalogScanResult Evaluate(OfficialDriverCatalog catalog,
        IReadOnlyList<DriverInventoryItem> installedDrivers, int build, Architecture architecture, CancellationToken cancellationToken, Func<string,string?>? readInf = null)
    {
        var warnings = new List<string>();
        if (catalog.SchemaVersion != 1)
            throw new InvalidOperationException("Versione del catalogo driver non supportata.");

        var updates = new List<UpdateItem>();

        var ambiguous = catalog.Entries.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ambiguous.Contains(entry.Id))
            {
                warnings.Add($"{entry.Id}: identificativo di catalogo duplicato");
                continue;
            }
            if (entry.MinimumWindowsBuild >= 17763 && !(entry.MaximumWindowsBuild < entry.MinimumWindowsBuild) &&
                (build < entry.MinimumWindowsBuild || build > entry.MaximumWindowsBuild)) continue;
            if (!TryValidateEntry(entry, build, architecture, out var validationError))
            {
                warnings.Add($"{entry.Id}: {validationError}");
                continue;
            }

            if (entry.PackageType == RealtekEthernetProfile.Kind && !RealtekEthernetProfile.Trial(catalog)) continue;
            var matchedId = entry.HardwareIds.Single();
            var matches = entry.PackageType == RealtekEthernetProfile.Kind ? RealtekEthernetProfile.Targets(installedDrivers) :
                entry.PackageType == IntelConnectivity.Bluetooth ? IntelBluetoothProfile.Targets(installedDrivers,matchedId) :
                entry.PackageType == IntelConnectivity.Ethernet ? IntelEthernetProfile.Targets(installedDrivers,matchedId) :
                OfficialExeProfile.IsExe(entry.PackageType) ? OfficialDriverIdentity.Targets(installedDrivers,matchedId) :
                entry.PackageType == IntelWifiProfile.Kind
                ? IntelWifiProfile.Targets(installedDrivers, matchedId)
                : OfficialDriverPolicy.PotentialMatches(installedDrivers, matchedId);
            if (matches is not [var installed] || !OfficialDriverPolicy.Eligible(installed, matchedId, entry.Version, entry.PackageType))
                continue;
            if (entry.PackageType == RealtekEthernetProfile.Kind && (!RealtekEthernetProfile.Platform() ||
                !RealtekEthernetProfile.Original(installed, readInf))) continue;
            var compatibility = LocalizationService.Text($"ID hardware esatto {matchedId} · Windows {build} x64",
                $"Exact hardware ID {matchedId} · Windows {build} x64");

            updates.Add(new UpdateItem
            {
                Id = OfficialDriverIdentity.OfferId(entry),
                Name = entry.DeviceName,
                Kind = UpdateKind.Driver,
                Publisher = entry.Vendor,
                InstalledVersion = installed.InstalledVersion,
                AvailableVersion = entry.Version,
                Source = SourceLabel(entry,catalog,LocalizationService.IsEnglish),
                Size = "—",
                RequiresRestart = entry.RequiresRestart,
                IsImportant = false,
                IsOptional = true,
                IsSelected = false,
                DriverInstallMode = DriverInstallModes.OfficialInfPackage,
                DriverDeviceId = installed.DeviceId,
                CanInstall = true,
                OfficialReleasePageUrl = entry.ReleasePageUrl,
                OfficialDownloadUrl = entry.DownloadUrl,
                ExpectedSha256 = entry.Sha256,
                ExpectedSignerSubjects = entry.SignerSubjects,
                DriverPackageType = entry.PackageType,
                CompatibleHardwareIds = [matchedId],
                SourceConfidence = LocalizationService.Text("Fonte ufficiale · verifica di hash e firma richiesta",
                    "Official source · hash and signature checks required"),
                CompatibilityDetail = compatibility,
                ResultDetails = entry.PackageType == IntelConnectivity.Bluetooth ? IntelConnectivity.DisconnectWarning :
                    LocalizationService.Text(
                    "Seleziona singolarmente questo driver sul PC. Verifica la connessione prima di aggiornare la scheda di rete.",
                    "Select this driver individually on the PC. Check connectivity before updating the network adapter.")
            });
        }

        LogService.Write($"Catalogo driver ufficiali {catalog.CatalogVersion}: {updates.Count} aggiornamenti applicabili, {warnings.Count} voci ignorate.");
        return new OfficialDriverCatalogScanResult
        {
            Updates = updates,
            SourcesChecked = RealtekEthernetProfile.Trial(catalog) ? [RealtekEthernetProfile.Source] :
                [$"Catalogo Update Center {catalog.CatalogVersion} (URL produttore)"],
            Warnings = warnings
        };
    }

    internal static OfficialDriverCatalog LoadCatalog()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Catalogo driver incorporato non disponibile.");
        return JsonSerializer.Deserialize<OfficialDriverCatalog>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Catalogo driver incorporato non leggibile.");
    }

    private static string SourceLabel(OfficialDriverCatalogEntry entry, OfficialDriverCatalog catalog, bool english)
    {
        if (entry.PackageType == RealtekEthernetProfile.Kind) return RealtekEthernetProfile.Source;
        if (OfficialExeProfile.IsExe(entry.PackageType)) return OfficialExeProfile.Source(entry.Vendor);
        if (entry.PackageType == IntelWifiProfile.Kind) return IntelWifiRelease.SourceFor(entry.DeviceName);
        if (entry.PackageType == IntelConnectivity.Ethernet) return IntelEthernetProfile.Source;
        var source = english && entry.SourceName == "Produttore ufficiale" ? "Official manufacturer" : entry.SourceName;
        return english ? $"{entry.Vendor} · {source} · Update Center catalog {catalog.CatalogVersion}" :
            $"{entry.Vendor} · {source} · catalogo Update Center {catalog.CatalogVersion}";
    }

    internal static bool ValidFeedEntry(OfficialDriverCatalogEntry entry) =>
        entry.PackageType != RealtekEthernetProfile.Kind &&
        TryValidateEntry(entry, entry.MinimumWindowsBuild, Architecture.X64, out _) &&
        entry.SignerSubjects.All(OfficialExeTrust.FullSubject) &&
        (entry.PackageType is not ("zip-inf" or IntelWifiProfile.Kind or IntelConnectivity.Ethernet)
            ? OfficialExeProfile.IsExe(entry.PackageType) : new Uri(entry.DownloadUrl).AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    private static bool TryValidateEntry(
        OfficialDriverCatalogEntry entry,
        int windowsBuild,
        Architecture architecture,
        out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.DeviceName) ||
            !OfficialDriverPolicy.VersionValid(entry.Version) || DriverVersionComparer.Compare(entry.Version, "0") <= 0)
            return Fail("identità o versione non valida", out error);
        if (ContainsFirmwareTerm(entry.DeviceName) || ContainsFirmwareTerm(entry.Notes))
            return Fail("BIOS e firmware sono esclusi", out error);
        if (entry.HardwareIds is not [var id] || !OfficialDriverPolicy.Supported(id) || entry.CompatibleIds is not { Count: 0 })
            return Fail("occorre un ID hardware specifico e univoco", out error);
        if (id.StartsWith(NvidiaDisplayProfile.Family + "&", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(AmdDisplayProfile.Family + "&", StringComparison.OrdinalIgnoreCase))
            return Fail("profilo video riservato alla sola verifica", out error);
        if (AmdChipsetProfile.Reserved(id))
            return Fail("chipset riservato alla sola verifica", out error);
        if (BoardDeviceProfile.Reserved(id))
            return Fail("profilo radio riservato alla sola verifica", out error);
        if (architecture != Architecture.X64 || entry.Architectures is null || !entry.Architectures.Contains("x64", StringComparer.OrdinalIgnoreCase))
            return Fail("architettura non applicabile", out error);
        if (windowsBuild < entry.MinimumWindowsBuild ||
            entry.MaximumWindowsBuild is int maximum && windowsBuild > maximum)
            return Fail("versione di Windows non applicabile", out error);
        // Only this pinned entry may use these two Microsoft URLs. It is never a feed or generic ZIP entry.
        if (entry.PackageType == RealtekEthernetProfile.Kind)
            return RealtekEthernetProfile.Matches(entry) || Fail("profilo Realtek non applicabile", out error);
        if (!OfficialExeProfile.IsExe(entry.PackageType) && entry.PackageType != IntelConnectivity.Ethernet &&
            (entry.ActiveInfSha256 != null || entry.Id.StartsWith("uc-exe-", StringComparison.OrdinalIgnoreCase) ||
             entry.Id.StartsWith("uc-eth-", StringComparison.OrdinalIgnoreCase)))
            return Fail("metadati del pacchetto non ammessi", out error);
        if (OfficialExeProfile.IsExe(entry.PackageType))
        {
            if (windowsBuild < 17763 || !OfficialExeProfile.Matches(entry))
                return Fail("profilo EXE non applicabile", out error);
        }
        else if (entry.PackageType == IntelConnectivity.Ethernet)
        {
            if (!IntelEthernetProfile.Matches(entry)) return Fail("profilo Ethernet non applicabile", out error);
        }
        else if (entry.PackageType == IntelWifiProfile.Kind)
        {
            if (windowsBuild < 17763 || !IntelWifiProfile.Matches(entry))
                return Fail("profilo Intel non applicabile", out error);
        }
        else if (!string.Equals(entry.PackageType, "zip-inf", StringComparison.OrdinalIgnoreCase) ||
                 OfficialDriverPolicy.Same(entry.Sha256, IntelWifiProfile.Digest) ||
                 entry.DownloadUrl == IntelWifiProfile.Download || IntelEthernetProfile.Reserved(entry))
            return Fail("profilo ZIP non valido", out error);
        if (entry.Sha256 is not { Length: 64 } || !entry.Sha256.All(char.IsAsciiHexDigit) ||
            entry.SignerSubjects is not { Count: > 0 } || entry.SignerSubjects.Any(string.IsNullOrWhiteSpace))
            return Fail("hash SHA-256 o firmatario atteso mancante", out error);
        if (!IsOfficialUri(entry.Vendor, entry.DownloadUrl) || !IsOfficialUri(entry.Vendor, entry.ReleasePageUrl))
            return Fail("URL non appartenente a un dominio ufficiale consentito", out error);
        return true;
    }

    public static bool IsOfficialUri(string vendor, string value)
    {
        if (string.IsNullOrWhiteSpace(vendor) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            value.Any(c => c == '\\' || c == '#' || char.IsWhiteSpace(c) || char.IsControl(c)) ||
            value.Contains('@') || !OfficialDomains.TryGetValue(vendor, out var domains)) return false;
        return domains.Any(domain => uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                                     uri.Host.EndsWith('.' + domain, StringComparison.OrdinalIgnoreCase));
    }

    public static void ValidateAuthorizedPackagePlan(PlanItem item)
    {
        if (item.DriverPackageType == RealtekEthernetProfile.Kind && !IntelTrialCatalog.RealtekBuild)
            throw new InvalidOperationException(DriverExperiment.SelectionMessage);
        var current = IntelTrialCatalog.Embedded ? IntelTrialCatalog.Read() :
            DriverCatalogFeed.Production?.ReadCurrent() ?? LoadCatalog();
        if (!IsAuthorized(current, item, Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture))
            throw new InvalidOperationException(LocalizationService.Text(
                "Il pacchetto non corrisponde al catalogo driver autorizzato. Ripeti la scansione.",
                "The package does not match the authorized driver catalog. Scan again."));
    }

    internal static bool IsAuthorized(OfficialDriverCatalog catalog, PlanItem item, int build, Architecture architecture)
    {
        return catalog.SchemaVersion == 1 && item.CompatibleHardwareIds.Count == 1 &&
            item.DriverInstallMode == DriverInstallModes.OfficialInfPackage && item.Kind == nameof(UpdateKind.Driver) &&
            catalog.Entries.Count(entry =>
        {
            if (!TryValidateEntry(entry, build, architecture, out _)) return false;
            if (item.Source != SourceLabel(entry,catalog,false) && item.Source != SourceLabel(entry,catalog,true)) return false;
            if (entry.PackageType == RealtekEthernetProfile.Kind &&
                (!RealtekEthernetProfile.Trial(catalog) || !RealtekEthernetProfile.Matches(item))) return false;
            if (entry.PackageType == IntelConnectivity.Ethernet && !IntelEthernetProfile.Matches(item)) return false;
            if (entry.PackageType == IntelWifiProfile.Kind && !IntelWifiProfile.Matches(item)) return false;
            if (OfficialExeProfile.IsExe(entry.PackageType) && OfficialExeProfile.InfDigest(item) is null) return false;
            return OfficialDriverIdentity.OfferId(entry).Equals(item.Id, StringComparison.Ordinal) &&
                   catalog.Entries.Count(x => x.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)) == 1 &&
                   entry.Vendor.Equals(item.Vendor, StringComparison.OrdinalIgnoreCase) &&
                   entry.DeviceName.Equals(item.Name, StringComparison.Ordinal) &&
                   entry.Version.Equals(item.AvailableVersion, StringComparison.OrdinalIgnoreCase) &&
                   entry.DownloadUrl.Equals(item.OfficialDownloadUrl, StringComparison.Ordinal) &&
                   entry.ReleasePageUrl.Equals(item.OfficialReleasePageUrl, StringComparison.Ordinal) &&
                   entry.Sha256.Equals(item.ExpectedSha256, StringComparison.OrdinalIgnoreCase) &&
                   entry.PackageType.Equals(item.DriverPackageType, StringComparison.OrdinalIgnoreCase) &&
                   entry.SignerSubjects.ToHashSet(StringComparer.OrdinalIgnoreCase)
                       .SetEquals(item.ExpectedSignerSubjects) &&
                   OfficialDriverPolicy.Same(entry.HardwareIds.Single(), item.CompatibleHardwareIds.Single());
        }) == 1;
    }

    private static bool ContainsFirmwareTerm(string value) =>
        Regex.IsMatch(value ?? "", @"\b(bios|uefi|firmware)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static bool Fail(string message, out string error) { error = message; return false; }
}
