using System.Security.Cryptography;
using System.Text.RegularExpressions;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

internal static class DriverBinding
{
    internal static bool Run(string source, string digest, string infDirectory, string repository,
        Func<string> publish, Func<string, string> locate, Action<string> staged,
        Func<string, Func<bool>> select, Action beforeBind, CancellationToken token)
    {
        // The caller already authenticated and pinned the complete package. Verify
        // its exact INF and both Windows copies independently before reporting staging.
        token.ThrowIfCancellationRequested();
        if (!Canonical(source) || !ActiveInfName(Path.GetFileName(source)) ||
            digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        using var directories = new StorageDirectoryPins();
        using var input = Pin(source, digest, directories);

        token.ThrowIfCancellationRequested();
        var published = publish();
        if (!Canonical(published) || !Same(Path.GetDirectoryName(published), infDirectory) ||
            !Regex.IsMatch(Path.GetFileName(published), @"\Aoem[0-9]{1,10}\.inf\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) throw new InvalidDataException();
        using var windowsCopy = Pin(published, digest, directories);

        var stored = locate(published);
        if (!Canonical(stored) || Path.GetDirectoryName(stored) is not { } package ||
            !Same(Path.GetDirectoryName(package), repository) ||
            !Same(Path.GetFileName(stored), Path.GetFileName(source))) throw new InvalidDataException();
        using var storeCopy = Pin(stored, digest, directories);

        // A successful publication (possibly reused) is not an active binding.
        // Preserve its receipt even if cancelled while Windows copied the files.
        staged(Path.GetFileName(published));
        token.ThrowIfCancellationRequested();
        var apply = select(published);
        token.ThrowIfCancellationRequested();
        beforeBind();
        token.ThrowIfCancellationRequested();
        return apply(); // No cancellation or retry after handing the device to Windows.
    }

    private static bool Canonical(string path) =>
        path is { Length: > 3 and < 260 } && Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)?.Length == 3 &&
        !path.AsSpan(3).Contains(':') && Same(path, Path.GetFullPath(path));

    private static FileStream Pin(string path, string digest, StorageDirectoryPins directories)
    {
        directories.Pin(Path.GetDirectoryName(path)!, false);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        var file = File.OpenRead(path);
        try
        {
            if (File.GetAttributes(file.SafeFileHandle).HasFlag(FileAttributes.ReparsePoint) ||
                !RealtekEthernetProfile.AllowsSize(file.Length, digest) || !Same(Convert.ToHexString(SHA256.HashData(file)), digest))
                throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
