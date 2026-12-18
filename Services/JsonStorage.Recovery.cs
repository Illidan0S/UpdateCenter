using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UpdateCenter.Services;

public static partial class JsonStorage
{
    [ThreadStatic] private static int _transactionDepth;
    internal static bool InTransaction => _transactionDepth != 0;

    internal static string MutexName(string path) => @"Global\UpdateCenter.Json." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    // All participants take one per-path mutex synchronously. No awaits or callbacks to the UI
    // while holding it. Reentrant acquisition allows a transaction to call Read/WriteAtomic.
    internal static T WithFileLock<T>(string path, Func<T> operation, bool createDirectory = true, int timeoutMs = 3000)
    {
        path = Path.GetFullPath(path);
        if (Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new UnauthorizedAccessException("Nome di archivio non valido.");
        using var mutex = new Mutex(false, MutexName(path));
        bool held = false;
        try
        {
            try { held = mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) throw new IOException("Timeout di accesso all'archivio " + Path.GetFileName(path));
            using var pins = new StorageDirectoryPins();
            pins.Pin(Path.GetDirectoryName(path)!, createDirectory);
            _ = RegularFile(path);
            _transactionDepth++;
            try { return operation(); }
            finally { _transactionDepth--; }
        }
        finally { if (held) mutex.ReleaseMutex(); }
    }

    // File.Exists also returns false for access failures. Only true absence may seed defaults.
    private static bool RegularFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new UnauthorizedAccessException("Archivio non regolare.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static FileSecurity Access(string path) =>
        new FileInfo(path).GetAccessControl(AccessControlSections.Access);

    private static bool SameAccess(FileSecurity left, FileSecurity right) => Dacl(left) == Dacl(right);

    private static string Dacl(FileSecurity access)
    {
        // CreateFile can omit SE_DACL_AUTO_INHERITED for an explicit descriptor.
        // Compare the entire ordered ACL (including inherited ACE flags) and protection.
        var descriptor = new RawSecurityDescriptor(access.GetSecurityDescriptorBinaryForm(), 0);
        descriptor.SetFlags(descriptor.ControlFlags & ~ControlFlags.DiscretionaryAclAutoInherited);
        return descriptor.GetSddlForm(AccessControlSections.Access);
    }

    private static string Fingerprint(byte[] bytes, FileSecurity access)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(Dacl(access)));
        hash.AppendData([0]);
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static byte[] ReadBytes(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var input = OpenSnapshot(path);
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                return bytes.ToArray();
            }
            catch (IOException ex) when (IsTransientReplaceFailure(ex) && attempt < AtomicWriteAttempts)
            {
                Thread.Sleep(AtomicWriteRetryDelay);
            }
        }
    }

    private static bool Matches(string path, byte[]? content) =>
        RegularFile(path) ? content is not null && ReadBytes(path).AsSpan().SequenceEqual(content) : content is null;

    // The pair is specific to one publication. The digest authenticates consistency,
    // not provenance. Concurrent writers outside this protocol are not trusted to cooperate.
    internal static string StagePath(string path, byte[]? previous, FileSecurity? access = null)
    {
        var digest = previous is null ? "new" : Fingerprint(previous, access ?? Access(path));
        return Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.uc-{Guid.NewGuid():N}-{digest}.tmp");
    }

    private static void RestoreMissing(string path, string backup, byte[] previous, FileSecurity access)
    {
        // With a supplied backup 1177 leaves the original at that name. If a provider
        // removed the original without making a backup, recreate only the captured bytes.
        if (!RegularFile(backup)) AtomicFileOperations.WriteBytes(backup, previous, access);
        if (!Matches(backup, previous) || !SameAccess(access, Access(backup)))
            throw new IOException("Copia di recupero non verificata.");
        File.Move(backup, path, overwrite: false);
        if (!Matches(path, previous) || !SameAccess(access, Access(path)))
            throw new IOException("Ripristino non verificato.");
    }

    // A current valid destination always wins. Missing destinations can be recovered
    // only from a single interrupted pair whose old bytes and JSON type are verified.
    private static void RecoverInterrupted<T>(string path, bool cleanup, bool writing = false)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory)) return;
        var prefix = "." + Path.GetFileName(path) + ".uc-";
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, prefix + "*"))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(name) is not (".tmp" or ".bak")) continue;
            var token = name[prefix.Length..^4];
            if (token.Length is not (36 or 97) || token[32] != '-' ||
                !Guid.TryParseExact(token[..32], "N", out _) ||
                (token[33..] != "new" && (token.Length != 97 || !token[33..].All(Uri.IsHexDigit)))) continue;
            entries.Add(file[..^4]);
        }
        if (entries.Count == 0) return;
        var current = RegularFile(path);
        if (current)
        {
            if (!cleanup) return;
            _ = Decode<T>(ReadBytes(path), path);
        }
        else
        {
            var incomplete = entries.Where(x => !x.EndsWith("-new", StringComparison.Ordinal)).ToArray();
            if (incomplete.Length > 0)
            {
                if (incomplete.Length != 1) throw new IOException("Più sostituzioni incomplete. Recupero sospeso.");
                var stem = incomplete[0];
                var backup = stem + ".bak";
                if (!RegularFile(backup) || !RegularFile(stem + ".tmp"))
                    throw new IOException("Sostituzione incompleta. Prove di recupero insufficienti.");
                var previous = ReadBytes(backup);
                if (!stem.EndsWith("-" + Fingerprint(previous, Access(backup)), StringComparison.Ordinal))
                    throw new IOException("Impronta della copia di recupero non valida.");
                _ = Decode<T>(previous, path);
                RestoreMissing(path, backup, previous, Access(backup));
                LogAtomicWrite("startup-recovery", path, 1, "previous-restored", null);
            }
        }
        foreach (var stem in entries)
        {
            try
            {
                var old = stem + ".bak";
                if (RegularFile(old))
                {
                    if (!RegularFile(path) || !SameAccess(Access(path), Access(old)) ||
                        !stem.EndsWith("-" + Fingerprint(ReadBytes(old), Access(old)), StringComparison.Ordinal))
                        throw new IOException("Copia precedente incoerente. Recupero sospeso.");
                    File.Delete(old);
                }
                if (RegularFile(stem + ".tmp")) File.Delete(stem + ".tmp");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogAtomicWrite("startup-recovery", path, 1, "cleanup-deferred", ex);
                if (writing || !RegularFile(path)) throw;
            }
        }
    }

    // First-publication debris has no canonical name to drive normal retention.
    // Only the exact uncommitted "new" marker can be retired without a destination.
    internal static void RetireUncommittedChannels(DateTime olderThan)
    {
        foreach (var file in Directory.EnumerateFiles(AppPaths.DataDirectory, ".*.json.uc-*-new.tmp"))
        {
            var name = Path.GetFileName(file);
            var marker = name.LastIndexOf(".uc-", StringComparison.Ordinal);
            if (marker <= 1 || name.Length != marker + 44 ||
                !Guid.TryParseExact(name.Substring(marker + 4, 32), "N", out _) ||
                !name.EndsWith("-new.tmp", StringComparison.Ordinal)) continue;
            var channel = name[1..marker];
            if (!channel.StartsWith("update-plan-", StringComparison.Ordinal) &&
                !channel.StartsWith("update-status-", StringComparison.Ordinal) &&
                !channel.StartsWith("driver-repair-", StringComparison.Ordinal)) continue;
            var path = Path.Combine(AppPaths.DataDirectory, channel);
            try
            {
                WithFileLock(path, () =>
                {
                    if (RegularFile(file) && File.GetLastWriteTimeUtc(file) < olderThan &&
                        !RegularFile(path) && !RegularFile(Path.ChangeExtension(file, "bak")))
                        File.Delete(file);
                    return true;
                }, createDirectory: false, timeoutMs: 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogAtomicWrite("channel-retention", path, 1, "cleanup-deferred", ex);
            }
        }
    }

    // Only ephemeral plan/status/request channels use this method. A busy channel
    // or an unresolved transaction must outlive the requesting process.
    internal static void TryDeleteChannel(string path, DateTime? olderThan = null)
    {
        if (AppPaths.UpdateStartupPending) return;
        try
        {
            WithFileLock(path, () =>
            {
                if (!RegularFile(path) ||
                    (olderThan is not null && File.GetLastWriteTimeUtc(path) >= olderThan.Value)) return false;
                RecoverInterrupted<JsonElement>(path, cleanup: true, writing: true);
                File.Delete(path);
                return true;
            }, createDirectory: false, timeoutMs: 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogAtomicWrite("channel-retention", path, 1, "cleanup-deferred", ex);
        }
    }
}
