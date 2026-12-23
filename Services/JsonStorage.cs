using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public static partial class JsonStorage
{
    // File.Replace can briefly make the destination unavailable to readers on Windows.
    // Keep the retry window independent of the write policy (30 delays of 25 ms).
    private const int ReadAttempts = 31;
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(25);
    private const int AtomicWriteAttempts = 3;
    private static readonly TimeSpan AtomicWriteRetryDelay = TimeSpan.FromMilliseconds(25);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static bool RepairLegacyEncoding(HistoryEntry entry)
    {
        var original = string.Join('\u001f', entry.Name, entry.Kind, entry.Result, entry.Details, entry.Diagnostics);
        entry.Name = RepairLegacyEncoding(entry.Name);
        entry.Kind = RepairLegacyEncoding(entry.Kind);
        entry.Result = RepairLegacyEncoding(entry.Result);
        entry.Details = RepairLegacyEncoding(entry.Details);
        entry.Diagnostics = RepairLegacyEncoding(entry.Diagnostics);
        return original != string.Join('\u001f', entry.Name, entry.Kind, entry.Result, entry.Details, entry.Diagnostics);
    }

    internal static string RepairLegacyEncoding(string value) => value
        .Replace("ÃƒÂ¨", "è", StringComparison.Ordinal)
        .Replace("ÃƒÂ©", "é", StringComparison.Ordinal)
        .Replace("ÃƒÂ¹", "ù", StringComparison.Ordinal)
        .Replace("ÃƒÂ ", "à", StringComparison.Ordinal)
        .Replace("ÃƒÂ²", "ò", StringComparison.Ordinal)
        .Replace("ÃƒÂ¬", "ì", StringComparison.Ordinal)
        .Replace("Ã¨", "è", StringComparison.Ordinal)
        .Replace("Ã©", "é", StringComparison.Ordinal)
        .Replace("Ã¹", "ù", StringComparison.Ordinal)
        .Replace("Ã ", "à", StringComparison.Ordinal)
        .Replace("Ã²", "ò", StringComparison.Ordinal)
        .Replace("Ã¬", "ì", StringComparison.Ordinal);

    // Polling callers accept a missing snapshot. Mutating callers use ReadPersistent instead.
    public static T? Read<T>(string path) => ReadSnapshot<T>(path, waitForCreation: true);

    internal static T? ReadSnapshot<T>(string path, bool waitForCreation) => Read<T>(path, file =>
    {
        return WithFileLock(file, () =>
        {
            if (!AppPaths.UpdateStartupPending && !RegularFile(file))
            {
                RecoverInterrupted<T>(file, cleanup: false);
                // Only confirmed absence under the writer's mutex can skip polling.
                // Failures opening an existing file still use the normal retry policy.
                if (!waitForCreation && !RegularFile(file)) return null;
            }
            return OpenSnapshot(file);
        }, createDirectory: false);
    }, Thread.Sleep);

    private static FileStream OpenSnapshot(string file) =>
        new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    internal static T? ReadPersistent<T>(string path) where T : class => WithFileLock(path, () =>
    {
        try
        {
            if (!AppPaths.UpdateStartupPending) RecoverInterrupted<T>(path, cleanup: true);
            if (!RegularFile(path)) return null;
            return Decode<T>(ReadBytes(path), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogAtomicWrite("read-persistent", path, 1, "failed", ex);
            throw new IOException($"Impossibile leggere {Path.GetFileName(path)}. Dati non sovrascritti.", ex);
        }
    });

    private static T Decode<T>(byte[] bytes, string path)
    {
        // Stream deserialization accepts the UTF-8 BOM used by older settings files.
        using var stream = new MemoryStream(bytes, writable: false);
        var value = JsonSerializer.Deserialize<T>(stream, Options);
        if (!ValidSnapshot(value)) throw new JsonException($"JSON non valido in {Path.GetFileName(path)}.");
        return value!;
    }

    private static bool ValidSnapshot<T>(T? value) => value switch
    {
        null => false,
        AppSettings settings => settings.FontSizeMode is not null && settings.ThemeMode is not null,
        List<HistoryEntry> history => history.All(x => x is { Name: not null, Kind: not null, Result: not null,
            Details: not null, Diagnostics: not null, LastVerificationMessage: not null }),
        _ => true
    };

    private static T? ReadValidated<T>(Stream stream)
    {
        var value = JsonSerializer.Deserialize<T>(stream, Options);
        return ValidSnapshot(value) ? value : default;
    }

    internal static T? Read<T>(string path, Func<string, Stream?> openRead, Action<TimeSpan> retryDelay)
    {
        for (var attempt = 1; attempt <= ReadAttempts; attempt++)
        {
            try
            {
                using var stream = openRead(path);
                return stream is null ? default : ReadValidated<T>(stream);
            }
            catch (Exception ex) when (IsTransientReadFailure(ex) && attempt < ReadAttempts)
            {
                retryDelay(ReadRetryDelay);
            }
            catch
            {
                return default;
            }
        }
        return default;
    }

    public static void WriteAtomic<T>(string path, T value) => WriteAtomic(path, value, "json-storage");

    internal static void WriteAtomic<T>(string path, T value, string stage)
    {
        if (AppPaths.UpdateStartupPending)
            throw new IOException("Scrittura sospesa durante la conferma dell'aggiornamento.");
        path = Path.GetFullPath(path);
        WithFileLock(path, () =>
        {
            AppPaths.EnsureCreated();
            try
            {
                RecoverInterrupted<T>(path, cleanup: true, writing: true);
                WriteAtomic(path, value, stage, new AtomicFileOperations(), Thread.Sleep);
            }
            catch (JsonException ex)
            {
                LogAtomicWrite(stage, path, 0, "invalid-json", ex);
                throw new IOException("Archivio JSON non valido. Scrittura annullata.", ex);
            }
            return true;
        }, createDirectory: true);
    }

    // Low-level injectable publication primitive. Production takes the path lock above,
    // including the preceding read when a consumer performs a read/modify/write.
    internal static void WriteAtomic<T>(string path, T value, string diagnosticStage,
        IAtomicFileOperations operations, Action<TimeSpan> retryDelay)
    {
        if (AppPaths.UpdateStartupPending) throw new IOException("Scrittura sospesa.");
        ArgumentNullException.ThrowIfNull(value);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(value, Options);
        var expected = Encoding.UTF8.GetBytes(json);
        if (!ValidSnapshot(value)) throw new JsonException("Snapshot non valido.");
        var previous = RegularFile(path) ? ReadBytes(path) : null;
        if (previous is not null) _ = Decode<T>(previous, path);
        var access = previous is null ? null : Access(path);
        var temporary = StagePath(path, previous, access);
        var backup = Path.ChangeExtension(temporary, "bak");
        bool preserve = false;
        int attempt = 1;
        try
        {
            operations.WriteAndFlush(temporary, json, access);
            if (!Matches(temporary, expected) || (access is not null && !SameAccess(access, Access(temporary))))
                throw new IOException("Contenuto o permessi dello staging non verificati.");
            for (;; attempt++)
            {
                try
                {
                    if (!Matches(path, previous)) throw new IOException("La destinazione è cambiata.");
                    operations.MoveReplace(temporary, path);
                    preserve = true;
                    if (RegularFile(temporary) || !Matches(path, expected) ||
                        (access is not null && !SameAccess(access, Access(path))))
                        throw new IOException("Contenuto o permessi della pubblicazione non verificati.");
                    preserve = false;
                    // Cleanup after a verified commit cannot make that commit a failed write.
                    try { if (RegularFile(backup)) operations.DeleteIfExists(backup); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        LogAtomicWrite(diagnosticStage, path, attempt, "cleanup-deferred", ex);
                    }
                    if (attempt > 1 || diagnosticStage != "status-heartbeat")
                        LogAtomicWrite(diagnosticStage, path, attempt, attempt > 1 ? "retry-succeeded" : "verified", null);
                    return;
                }
                catch (Exception ex) when (!preserve && IsTransientReplaceFailure(ex) &&
                    attempt < AtomicWriteAttempts && Matches(path, previous) && Matches(temporary, expected) &&
                    !RegularFile(backup))
                {
                    LogAtomicWrite(diagnosticStage, path, attempt, "retrying", ex);
                    retryDelay(AtomicWriteRetryDelay);
                }
            }
        }
        catch (Exception ex)
        {
            Exception cause = ex;
            try
            {
                if (previous is not null && !RegularFile(path))
                {
                    preserve = true;
                    RestoreMissing(path, backup, previous, access!);
                    preserve = false;
                    LogAtomicWrite(diagnosticStage, path, attempt, "previous-restored", ex);
                }
                if (RegularFile(backup)) preserve = true;
            }
            catch (Exception recovery)
            {
                preserve = true;
                cause = new AggregateException(ex, recovery);
                LogAtomicWrite(diagnosticStage, path, attempt, "recovery-failed", recovery);
            }
            LogAtomicWrite(diagnosticStage, path, attempt, "failed", ex);
            throw new AtomicWriteException(path, attempt, IsTransientReplaceFailure(ex),
                $"Pubblicazione atomica non riuscita per {Path.GetFileName(path)}.", cause);
        }
        finally
        {
            if (!preserve)
            {
                try { operations.DeleteIfExists(temporary); }
                catch (Exception ex) { LogAtomicWrite(diagnosticStage, path, attempt, "cleanup-failed", ex); }
            }
        }
    }

    private static bool IsTransientReplaceFailure(Exception exception)
    {
        if (exception is not IOException)
            return false;
        var win32 = exception.HResult & 0xFFFF;
        return win32 is 32 or 33;
    }

    private static bool IsTransientReadFailure(Exception exception)
    {
        if (exception is FileNotFoundException or DirectoryNotFoundException)
            return true;
        if (exception is not IOException)
            return false;
        var win32 = exception.HResult & 0xFFFF;
        return win32 is 2 or 3 or 32 or 33;
    }

    private static void LogAtomicWrite(
        string stage,
        string path,
        int attempt,
        string outcome,
        Exception? exception)
    {
        var hresult = exception?.HResult ?? 0;
        if (Path.GetFileName(path).StartsWith("update-pause-", StringComparison.OrdinalIgnoreCase))
        {
            // The controller records transitions. Never include a signal path or raw exception.
            if (exception is not null)
                LogService.WriteEvent("pause-storage", stage, outcome, resultCode: hresult);
            return;
        }
        LogService.WriteEvent(
            "status-channel",
            stage,
            outcome,
            resultCode: exception is null ? null : hresult,
            details: $"path={path}; exception={exception?.GetType().Name ?? "none"}; " +
                     $"hresult=0x{hresult:X8}; win32={hresult & 0xFFFF}; attempt={attempt}; outcome={outcome}",
            exception: exception);
    }
}

internal interface IAtomicFileOperations
{
    void WriteAndFlush(string path, string contents);
    void WriteAndFlush(string path, string contents, FileSecurity? access) => WriteAndFlush(path, contents);
    void MoveReplace(string source, string destination);
    void DeleteIfExists(string path);
}

internal sealed class AtomicFileOperations : IAtomicFileOperations
{
    public void WriteAndFlush(string path, string contents) => WriteAndFlush(path, contents, null);
    public void WriteAndFlush(string path, string contents, FileSecurity? access) =>
        WriteBytes(path, Encoding.UTF8.GetBytes(contents), access);

    internal static void WriteBytes(string path, byte[] bytes, FileSecurity? access)
    {
        using var stream = access is null
            ? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)
            : new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096,
                FileOptions.WriteThrough, access);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public void MoveReplace(string source, string destination)
    {
        if (File.Exists(destination))
            File.Replace(source, destination, Path.ChangeExtension(source, "bak"), ignoreMetadataErrors: false);
        else
            File.Move(source, destination);
    }

    public void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}

internal sealed class AtomicWriteException : IOException
{
    public AtomicWriteException(
        string path,
        int attempts,
        bool transient,
        string message,
        Exception innerException) : base(message, innerException)
    {
        Path = path;
        Attempts = attempts;
        WasTransient = transient;
        HResult = innerException is AggregateException { InnerException: { } original }
            ? original.HResult : innerException.HResult;
    }

    public string Path { get; }
    public int Attempts { get; }
    public bool WasTransient { get; }
}
