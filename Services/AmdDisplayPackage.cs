using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

// Read-only proof of the three named display files. This is neither a driver
// offer nor verification of the full software bundle or the running GPU.
internal static class AmdDisplayPackage
{
    internal const string WindowsVersion = "32.0.21037.1004";
    internal const string InfHash = "44A88145466B9C58F7EDC6A5897111C9EA756BF6A07EF262AC1CE55B1F86451D";
    private const string CatHash = "BEFA40E3B604FA511CD8F93668A2DFAA0010E823DBEA63FF3981CAD9A5F47938";
    private const string SysHash = "6BCC7FD650016FB3D0FB36ECF422BD634695DFA790A2279D1DE26D646868E165";
    private const string Signer =
        "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    internal static bool Verify(string packageDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrEmpty(packageDirectory)) return false;
            var root = Path.TrimEndingDirectorySeparator(packageDirectory);
            if (root.Length < 4 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\' ||
                root.AsSpan(2).Contains(':') || root != Path.GetFullPath(root) ||
                root[3..].Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.')) ||
                new DriveInfo(root[..3]).DriveType != DriveType.Fixed) return false;

            var binaries = Path.Combine(root, "B025522");
            // Pin the entire chain, including the package directory, before opening any member.
            using var pins = new StorageDirectoryPins();
            pins.Pin(binaries, create: false);
            using var inf = Open(Path.Combine(root, "u0196283.inf"));
            using var cat = Open(Path.Combine(root, "u0196283.cat"));
            using var sys = Open(Path.Combine(binaries, "amdkmdag.sys"));
            if (!Matches(inf, 654831, InfHash, token) || !Matches(cat, 3217448, CatHash, token) ||
                !Matches(sys, 101990416, SysHash, token)) return false;

            token.ThrowIfCancellationRequested();
            if (DriverInfTrust.VerifiedSubject(cat.Name, inf) != Signer) return false;
            token.ThrowIfCancellationRequested();
            var subject = DriverInfTrust.VerifiedSubject(cat.Name, sys);
            token.ThrowIfCancellationRequested();
            return subject == Signer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or CryptographicException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static FileStream Open(string path)
    {
        // OPEN_REPARSE_POINT | OPEN_NO_RECALL, without sharing for write/delete.
        // Transfer the pin to a named read stream for catalog membership checks.
        using var pin = OpenFile(@"\\?\" + path, 0x80000000, FileShare.Read, 0, FileMode.Open, 0x00300000, 0);
        if (pin.IsInvalid || (File.GetAttributes(pin) & (FileAttributes.Directory | FileAttributes.ReparsePoint |
            FileAttributes.Device | FileAttributes.Offline)) != 0) throw new UnauthorizedAccessException();
        return File.OpenRead(path);
    }

    private static bool Matches(FileStream file, long expectedSize, string expectedHash, CancellationToken token)
    {
        if (file.Length != expectedSize) return false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int count;
        while ((count = file.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        file.Position = 0;
        return Convert.ToHexString(hash.GetHashAndReset()) == expectedHash;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenFile(string path, uint access, FileShare share,
        nint security, FileMode creation, uint flags, nint template);
}
