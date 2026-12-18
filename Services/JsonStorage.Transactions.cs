using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public static partial class JsonStorage
{
    private static readonly ConditionalWeakTable<AppSettings, SettingsBaseline> SettingsBaselines = new();
    private static readonly PropertyInfo[] SettingsProperties = typeof(AppSettings)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(property => property.GetMethod?.IsPublic == true && property.SetMethod?.IsPublic == true)
        .ToArray();
    private static readonly JsonSerializerOptions HistoryComparisonOptions = new()
    {
        IgnoreReadOnlyProperties = true
    };

    public static AppSettings LoadSettings()
    {
        var settings = LoadPersistentSnapshot(AppPaths.SettingsFile, () => new AppSettings(),
            value => value.ApplyMigrations());
        SettingsBaselines.Add(settings, new SettingsBaseline(CopySettings(settings)));
        return settings;
    }

    public static void SaveSettings(AppSettings settings)
    {
        if (AppPaths.UpdateStartupPending) return;
        var path = AppPaths.SettingsFile;
        WithFileLock(path, () =>
        {
            var stored = ReadPersistent<AppSettings>(path);
            if (!SettingsBaselines.TryGetValue(settings, out var baseline))
            {
                WriteAtomic(path, settings);
                return true;
            }

            var desired = CopySettings(settings);
            var current = stored ?? new AppSettings();
            var changed = current.ApplyMigrations() || stored is null;
            // Each local edit wins over a concurrent edit to the same property. Other
            // properties retain their current disk values even when the VM predates them.
            foreach (var property in SettingsProperties)
            {
                var value = property.GetValue(desired);
                // The offered version and the check timestamp describe one observation.
                var pairedVersion = property.Name == nameof(AppSettings.PendingAppUpdateVersion) &&
                    desired.LastAppUpdateCheckUtc != baseline.Value.LastAppUpdateCheckUtc;
                if ((!pairedVersion && Equals(value, property.GetValue(baseline.Value))) ||
                    Equals(value, property.GetValue(current)))
                    continue;
                property.SetValue(current, value);
                changed = true;
            }
            if (changed) WriteAtomic(path, current);
            baseline.Value = desired;
            return true;
        });
    }

    public static List<HistoryEntry> LoadHistory() =>
        LoadPersistentSnapshot(AppPaths.HistoryFile, () => new List<HistoryEntry>(), RepairHistory, SortHistory);

    public static void SaveHistory(IEnumerable<HistoryEntry> entries)
    {
        if (AppPaths.UpdateStartupPending) return;
        var path = AppPaths.HistoryFile;
        WithFileLock(path, () =>
        {
            ReadPersistent<List<HistoryEntry>>(path);
            WriteAtomic(path, SortHistory(entries));
            return true;
        });
    }

    internal static List<HistoryEntry> AppendHistory(IEnumerable<HistoryEntry> additions)
    {
        if (AppPaths.UpdateStartupPending) return SortHistory(additions.Concat(LoadHistory()));
        var path = AppPaths.HistoryFile;
        return WithFileLock(path, () =>
        {
            var history = ReadPersistent<List<HistoryEntry>>(path) ?? [];
            RepairHistory(history);
            var result = SortHistory(additions.Concat(history));
            WriteAtomic(path, result);
            return result;
        });
    }

    internal static string HistorySnapshot(HistoryEntry entry) =>
        JsonSerializer.Serialize(entry, HistoryComparisonOptions);

    internal static List<HistoryEntry> ReconcileHistory(string[] originals, HistoryEntry[] verified)
    {
        if (AppPaths.UpdateStartupPending) return LoadHistory();
        var path = AppPaths.HistoryFile;
        return WithFileLock(path, () =>
        {
            var history = ReadPersistent<List<HistoryEntry>>(path) ?? [];
            var changed = RepairHistory(history);
            var bySnapshot = history.Select((entry, index) => (entry, index))
                .ToLookup(row => HistorySnapshot(row.entry), row => row.index, StringComparer.Ordinal);
            // Rows from older releases have no stable ID. Require a unique, unchanged row
            // in both snapshots to avoid guessing which attempt to update.
            foreach (var group in originals.Zip(verified).ToLookup(pair => pair.First, StringComparer.Ordinal))
            {
                if (group.Count() != 1) continue;
                var (original, updated) = group.Single();
                var matches = bySnapshot[original];
                if (matches.Count() != 1 || string.Equals(original, HistorySnapshot(updated), StringComparison.Ordinal))
                    continue;
                history[matches.Single()] = updated;
                changed = true;
            }

            if (!changed) return history;
            var result = SortHistory(history);
            WriteAtomic(path, result);
            return result;
        });
    }

    private static T LoadPersistentSnapshot<T>(string path, Func<T> empty, Func<T, bool> repair,
        Func<T, T>? prepareWrite = null) where T : class
    {
        if (!AppPaths.UpdateStartupPending)
        {
            try
            {
                return WithFileLock(path, () =>
                {
                    var value = ReadPersistent<T>(path) ?? empty();
                    if (repair(value)) WriteAtomic(path, prepareWrite is null ? value : prepareWrite(value));
                    return value;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // A failed read or migration can still supply an in-memory UI snapshot.
            }
        }

        var fallback = Read<T>(path) ?? empty();
        repair(fallback);
        return fallback;
    }

    private static AppSettings CopySettings(AppSettings settings) =>
        JsonSerializer.SerializeToElement(settings, Options).Deserialize<AppSettings>(Options)!;

    private static bool RepairHistory(List<HistoryEntry> history)
    {
        var repaired = false;
        foreach (var entry in history)
            repaired |= RepairLegacyEncoding(entry);
        return repaired;
    }

    private static List<HistoryEntry> SortHistory(IEnumerable<HistoryEntry> entries) =>
        entries.OrderByDescending(entry => entry.Timestamp).Take(500).ToList();

    private sealed class SettingsBaseline(AppSettings value)
    {
        internal AppSettings Value { get; set; } = value;
    }
}
