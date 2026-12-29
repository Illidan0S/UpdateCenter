using System.Net.Http;
using UpdateCenter.Models;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MsiBlock = UpdateCenter.Services.MsiInspectionObservation.Block;

namespace UpdateCenter.Services;

// Open the database only, never an installer session. No actions, transforms or repairs run here.
internal static partial class MsiPackageReader
{
    private const long MaximumBytes = 384L * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(65) };
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly Dictionary<string, (MsiPackageFacts? Facts, MsiBlock Reason)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();

    internal static async Task<MsiPackageFacts?> ReadAsync(string url, string sha256, CancellationToken token)
    {
        if (!Regex.IsMatch(sha256, @"\A[a-fA-F0-9]{64}\z") || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0) return null;
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Cache.TryGetValue(sha256, out var cached))
            {
                MsiInspectionObservation.PackageBlocked(sha256, cached.Reason);
                return cached.Facts;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(65));
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != "https" ||
                response.Content.Headers.ContentLength is > MaximumBytes or 0) return null;
            await using var payload = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".msi");
            bool created = false;
            try
            {
                // Hash and database are read through the same deny-write/deny-delete lock below.
                await using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    var buffer = new byte[128 * 1024];
                    long total = 0;
                    int count;
                    while ((count = await payload.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                    {
                        if ((total += count) > MaximumBytes) return null;
                        await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    }
                }
                var (verified, facts, reason) = await InspectFileAsync(path, sha256, timeout.Token).ConfigureAwait(false);
                if (!verified) return null;
                if (Cache.Count >= 32) Cache.Remove(Order.Dequeue());
                Cache.Add(sha256, (facts, reason));
                Order.Enqueue(sha256);
                return facts;
            }
            finally { if (created) File.Delete(path); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        { return null; }
        finally { Gate.Release(); }
    }

    internal static async Task<MsiPackageFacts?> ReadVerifiedFileAsync(string path, string sha256, CancellationToken token) =>
        (await InspectFileAsync(path, sha256, token).ConfigureAwait(false)).Facts;

    private static async Task<(bool Verified, MsiPackageFacts? Facts, MsiBlock Reason)> InspectFileAsync(string path, string sha256, CancellationToken token)
    {
        await using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (locked.Length is 0 or > MaximumBytes || !Convert.ToHexString(await SHA256.HashDataAsync(locked, token)
                .ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase)) return (false, null, MsiBlock.None);
        return await Task.Run(() =>
        {
            var facts = ReadDatabase(path, false, out var reason);
            MsiInspectionObservation.PackageBlocked(sha256, reason);
            return (true, facts, reason);
        }, token).ConfigureAwait(false);
    }

    internal static string InstalledArchitecture(string? path, MsiRegistrationEvidence registration)
    {
        // LocalPackage belongs to the Windows Installer cache. Never resolve an install source or a UNC share.
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetDirectoryName(path), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer"),
                StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return "";
        if (MsiOpenDatabaseW(path, IntPtr.Zero, out var db) != 0) return "";
        try
        {
            if (MsiGetSummaryInformationW(db, null, 0, out var summary) != 0) return "";
            string template;
            try
            {
                if (!MsiPackageFacts.SameCode(Summary(summary, 9), registration.PackageCode)) return "";
                template = Summary(summary, 7);
            }
            finally { MsiCloseHandle(summary); }
            var properties = ReadProperties(db);
            if (MsiPackageFacts.IsCode(properties.GetValueOrDefault("ProductCode")) &&
                ushort.TryParse(properties.GetValueOrDefault("ProductLanguage"), out var language) && language > 0 &&
                (!MsiPackageFacts.SameCode(properties["ProductCode"], registration.ProductCode) ||
                 properties["ProductLanguage"] != registration.Language))
                MsiInspectionObservation.RegistrationMismatch(registration.ProductCode);
            return MsiPackageFacts.SameCode(properties.GetValueOrDefault("ProductCode", ""), registration.ProductCode) &&
                MsiPackageFacts.IsCode(properties.GetValueOrDefault("UpgradeCode")) &&
                SoftwareVersionEvidence.Compare(properties.GetValueOrDefault("ProductVersion"), registration.ProductVersion) == SoftwareVersionRelation.Equal &&
                properties.GetValueOrDefault("ProductLanguage") == registration.Language
                ? TemplateArchitecture(template, registration.Language) : "";
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return ""; }
        finally { MsiCloseHandle(db); }
    }

    private static Dictionary<string, string> ReadProperties(uint db) =>
        Rows(db, "SELECT `Property`,`Value` FROM `Property`", 2)
            .ToDictionary(r => r[0]!, r => r[1] ?? "", StringComparer.Ordinal);

    private static string TemplateArchitecture(string template, string language)
    {
        var parts = template.Split(';');
        if (parts.Length != 2 || !parts[1].Split(',').Contains(language)) return "";
        return parts[0] switch { "Intel" => "x86", "x64" => "x64", "Arm64" => "arm64", _ => "" };
    }

    internal static MsiPackageFacts? ReadDatabase(string path) => ReadDatabase(path, requireRemovalProperties: false);

    // Only the separately inspected per-user layout supports an explicit disjunction.
    // No missing properties, negations, parentheses, or other conditional terms.
    internal static bool MatchesRemovalProperties(string? condition, IReadOnlyList<MsiUpgradeRule> rules)
    {
        if (string.IsNullOrEmpty(condition) || condition.Length > 1024) return false;
        var properties = rules.Where(r => (r.Attributes & 2) == 0).Select(r => r.ActionProperty).ToArray();
        var terms = Regex.Split(condition, " (?i:or) ");
        return properties.Length is > 0 and <= 8 && terms.Length == properties.Length &&
            terms.All(t => Regex.IsMatch(t, @"\A[A-Z_][A-Z_0-9]*\z")) &&
            terms.Distinct(StringComparer.Ordinal).Count() == terms.Length &&
            terms.Order(StringComparer.Ordinal).SequenceEqual(properties.Order(StringComparer.Ordinal));
    }

    internal static MsiPackageFacts? ReadDatabase(string path, bool requireRemovalProperties) =>
        ReadDatabase(path, requireRemovalProperties, out _);

    private static MsiPackageFacts? ReadDatabase(string path, bool requireRemovalProperties, out MsiBlock reason)
    {
        reason = MsiBlock.None;
        if (MsiOpenDatabaseW(path, IntPtr.Zero, out var db) != 0) return null;
        try
        {
            if (MsiGetSummaryInformationW(db, null, 0, out var summary) != 0) return null;
            string package, template;
            try { template = Summary(summary, 7); package = Summary(summary, 9); }
            finally { MsiCloseHandle(summary); }
            var properties = ReadProperties(db);
            string Get(string key) => properties.GetValueOrDefault(key, "");
            var arch = TemplateArchitecture(template, Get("ProductLanguage"));
            if (arch == "" || Get("MSIINSTALLPERUSER").Length != 0) return null;
            var tables = Rows(db, "SELECT `Name` FROM `_Tables`", 1).Select(r => r[0]).ToHashSet();
            var rules = !tables.Contains("Upgrade") ? [] : Rows(db, "SELECT `UpgradeCode`,`VersionMin`,`VersionMax`,`Language`,`Attributes`,`Remove`,`ActionProperty` FROM `Upgrade`", 7)
                .Select(r => new MsiUpgradeRule(r[0]!, r[1], r[2], r[3], int.Parse(r[4]!), r[5], r[6]!)).ToArray();
            var execute = Rows(db, "SELECT `Action`,`Condition`,`Sequence` FROM `InstallExecuteSequence`", 3)
                .ToDictionary(r => r[0]!, r => (Condition: r[1], Sequence: int.Parse(r[2]!)), StringComparer.Ordinal);
            var noRemoval = rules.All(r => (r.Attributes & 2) != 0);
            execute.TryGetValue("RemoveExistingProducts", out var remove);
            if (requireRemovalProperties && (noRemoval || !MatchesRemovalProperties(remove.Condition, rules))) return null;
            if (!noRemoval && (!execute.TryGetValue("FindRelatedProducts", out var find) ||
                find.Sequence <= 0 || find.Sequence >= remove.Sequence || find.Condition is not (null or "NOT Installed") ||
                !requireRemovalProperties && remove.Condition is not (null or "NOT Installed"))) return null;

            if (tables.Contains("MsiEmbeddedChainer") && Rows(db, "SELECT `MsiEmbeddedChainer` FROM `MsiEmbeddedChainer`", 1).Count != 0)
            {
                reason = MsiBlock.Chainer;
                return null;
            }
            var protectedNames = rules.Select(r => r.ActionProperty).Concat(["ALLUSERS", "MSIINSTALLPERUSER", "REMOVE", "TRANSFORMS"]).ToHashSet();
            if (rules.Any(r => properties.ContainsKey(r.ActionProperty))) return null;
            if (tables.Contains("AppSearch") && execute.ContainsKey("AppSearch") &&
                Rows(db, "SELECT `Property` FROM `AppSearch`", 1).Any(r => protectedNames.Contains(r[0]!))) return null;
            if (tables.Contains("CustomAction"))
            {
                foreach (var action in Rows(db, "SELECT `Action`,`Type`,`Source` FROM `CustomAction`", 3))
                {
                    if (!execute.TryGetValue(action[0]!, out var step)) continue;
                    var type = int.Parse(action[1]!);
                    // A same-product update with other copies must not delegate work to opaque code.
                    if (noRemoval && (type & 63) is not (19 or 35 or 51) ||
                        ChangesRemovalProof(type, action[2], step.Sequence <= remove.Sequence, protectedNames))
                    {
                        if (!noRemoval && step.Sequence > 0 && step.Sequence <= remove.Sequence &&
                            (type & 1024) == 0 && (type & 63) is 1 or 5 or 6 or 17 or 21 or 22 or 37 or 38 or 53 or 54)
                            reason = MsiBlock.ImmediateAction;
                        return null;
                    }
                }
            }
            return new(Get("ProductCode"), package, Get("UpgradeCode"), Get("ProductVersion"), Get("ProductLanguage"),
                arch, Get("ALLUSERS"), Get("SecureCustomProperties"), rules, SafeForSameProductCopies: noRemoval);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or OverflowException) { return null; }
        finally { MsiCloseHandle(db); }
    }

    internal static bool ChangesRemovalProof(int type, string? source, bool beforeRemoval, HashSet<string> protectedNames)
    {
        var kind = type & 63;
        if (kind is 7 or 23 or 39) return true; // Nested installations can affect additional products.
        if (kind == 51) return source is null || protectedNames.Contains(source);
        // Immediate DLLs and scripts have a live MSI session and may rewrite properties.
        // Deferred actions have only restricted CustomActionData access to the session.
        if (!beforeRemoval || (type & 1024) != 0) return false;
        return kind is not (19 or 35); // Abort-with-message and set-directory do not set public properties.
    }

    private static string Summary(uint handle, uint property)
    {
        var buffer = new StringBuilder(4096);
        uint length = (uint)buffer.Capacity;
        if (MsiSummaryInfoGetPropertyW(handle, property, out var type, IntPtr.Zero, IntPtr.Zero, buffer, ref length) != 0 ||
            type != 30) throw new InvalidDataException();
        return buffer.ToString();
    }

    private static List<string?[]> Rows(uint db, string query, int columns)
    {
        if (MsiDatabaseOpenViewW(db, query, out var view) != 0) throw new InvalidDataException();
        try
        {
            if (MsiViewExecute(view, 0) != 0) throw new InvalidDataException();
            var result = new List<string?[]>();
            while (true)
            {
                var status = MsiViewFetch(view, out var record);
                if (status == 259) return result;
                if (status != 0) throw new InvalidDataException();
                try
                {
                    if (result.Count >= 4096) throw new InvalidDataException();
                    var fields = new string?[columns];
                    for (var i = 0; i < columns; i++)
                    {
                        var field = (uint)i + 1;
                        if (MsiRecordIsNull(record, field)) continue;
                        var buffer = new StringBuilder(8192);
                        uint length = (uint)buffer.Capacity;
                        if (MsiRecordGetStringW(record, field, buffer, ref length) != 0) throw new InvalidDataException();
                        fields[i] = buffer.ToString();
                    }
                    result.Add(fields);
                }
                finally { MsiCloseHandle(record); }
            }
        }
        finally { MsiCloseHandle(view); }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiOpenDatabaseW(string path, IntPtr persist, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetSummaryInformationW(uint db, string? path, uint updates, out uint summary);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiSummaryInfoGetPropertyW(uint summary, uint property, out uint type, IntPtr integer, IntPtr filetime, StringBuilder value, ref uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiDatabaseOpenViewW(uint db, string query, out uint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll")] private static extern bool MsiRecordIsNull(uint record, uint field);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder value, ref uint size);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);
}
