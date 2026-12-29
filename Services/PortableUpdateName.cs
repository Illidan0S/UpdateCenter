using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Only the version component of a release filename is owned by the updater.
// Neutral names, custom names and Setup installations keep their existing paths.
internal static class PortableUpdateName
{
    private static readonly Regex Versioned = new(
        @"\AUpdateCenter-v(?<old>[0-9]+\.[0-9]+\.[0-9]+)(?:-Portable)?\.exe\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static string Destination(string currentPath, string version)
    {
        var file = Path.GetFileName(currentPath);
        if (file.Length > 100 || !SemanticVersion.TryParse(version, out var next) || next.ToString() != version)
            return currentPath;
        var match = Versioned.Match(file);
        var old = match.Groups["old"];
        if (!match.Success || !SemanticVersion.TryParse(old.Value, out var previous) ||
            previous.ToString() != old.Value || next <= previous) return currentPath;
        var offset = currentPath.Length - file.Length + old.Index;
        return currentPath[..offset] + version + currentPath[(offset + old.Length)..];
    }

    // A public 2.1.3 or older helper replaces the bytes at the *old* name.
    // Do not change the process path while the UI still needs it for runner
    // authentication. Arm a rename only after the supervisor committed startup.
    internal static Action? AfterCommit(string current, string version, string verifiedDownload) =>
        WinGetScopeGuard.CurrentIsAdministrator() ? null : Prepare(current, version, verifiedDownload);

    internal static Action? Prepare(string current, string version, string verifiedDownload)
    {
        var destination = Destination(current, version);
        if (current == destination ||
            !string.Equals(verifiedDownload, Path.Combine(AppPaths.UpdatesDirectory,
                $"UpdateCenter-v{version}-Portable.exe"), StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var pins = PortableSourceUpdate.GuardPaths(current);
            PortableSourceUpdate.RejectReparse(verifiedDownload);
            using var candidate = File.OpenRead(verifiedDownload);
            using var running = File.OpenRead(current);
            var expected = SHA256.HashData(candidate);
            if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(running))) return null;
            return () => Finish(current, destination, expected);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            LogService.Write("Nome Portable conservato dopo il riavvio.", ex);
            return null;
        }
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;

    private static void Finish(string current, string destination, byte[] expected)
    {
        try
        {
            using var pins = PortableSourceUpdate.GuardPaths(current);
            if (Path.Exists(current + ".update-backup") || Path.Exists(destination + ".update-backup") ||
                Path.Exists(destination)) return;
            // Hold the exact file for the digest check AND the rename. Do not
            // follow a link at the final path or replace a competing destination.
            using var handle = VerifiedHandle(current, expected);
            // FILE_RENAME_INFO, ReplaceIfExists = FALSE, RootDirectory = NULL.
            int lengthOffset = IntPtr.Size * 2;
            var name = Encoding.Unicode.GetBytes(destination);
            var data = new byte[lengthOffset + sizeof(int) + name.Length + sizeof(char)];
            BitConverter.GetBytes(name.Length).CopyTo(data, lengthOffset);
            name.CopyTo(data, lengthOffset + sizeof(int));
            if (!SetFileInformationByHandle(handle, 3, data, (uint)data.Length))
                throw new IOException("Rinomina Portable non disponibile.", Marshal.GetLastPInvokeError());
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            LogService.Write("Nome Portable conservato alla chiusura.", ex);
        }
    }

    internal static void RemoveVerified(string path, byte[] expected)
    {
        using var handle = VerifiedHandle(path, expected);
        // FileDispositionInfo on this open handle avoids deleting a replacement by name.
        if (!SetFileInformationByHandle(handle, 4, [1, 0, 0, 0], 4))
            throw new IOException("Impossibile rimuovere il file temporaneo verificato.", Marshal.GetLastPInvokeError());
    }

    private static SafeFileHandle VerifiedHandle(string path, byte[] expected)
    {
        var handle = OpenForRename(path, 0x80000000 | 0x00010000, FileShare.Read, IntPtr.Zero,
            FileMode.Open, 0x00200000, IntPtr.Zero); // GENERIC_READ | DELETE, OPEN_REPARSE_POINT
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
                (File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Percorso Portable non disponibile per la modifica.");
            // The stream owns a non-owning wrapper. Keep the original handle pinned.
            using var borrowed = new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false);
            using var file = new FileStream(borrowed, FileAccess.Read);
            if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(file)))
                throw new IOException("Il contenuto del Portable è cambiato.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInfoHeader { [FieldOffset(40)] internal uint Links; }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenForRename(string path, uint access, FileShare share,
        IntPtr security, FileMode creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoHeader info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, uint length);
}
