using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

// Read-only identification of a single Game Ready DCH payload. This result
// never authorizes extraction, execution, installation or driver rollback.
internal static class NvidiaDisplayPackage
{
    internal const string Release = "621.47";
    internal const string WindowsVersion = "32.0.16.2147";
    internal const string InfHash = "47E7C20A00D20671B9F277BCF1B78466982FD2FE3E7EAF2DF3AB3504311924C0";

    private const long Size = 841124536;
    private const string Sha256 = "EB7647000F2A3AA71A943BDA26D1DCB5A62C6DD6DBEBDD8ABB9242F346CF3681";
    private const string Signer = "CN=NVIDIA Corporation, OU=2008B9F, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US";

    internal static bool Verify(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':') ||
                !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
                path != Path.GetFullPath(path) ||
                path[3..].Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.')) ||
                new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;

            using var directories = new StorageDirectoryPins();
            directories.Pin(Path.GetDirectoryName(path)!, create: false);
            // OPEN_REPARSE_POINT, OPEN_NO_RECALL, no write or delete sharing.
            // Keep this pin while WinTrust uses the named stream and its handle.
            using var pin = OpenFile(@"\\?\" + path, 0x80000000, FileShare.Read, 0, FileMode.Open, 0x00300000, 0);
            if (pin.IsInvalid || (File.GetAttributes(pin) & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                FileAttributes.Device | FileAttributes.Offline)) != 0) return false;

            using var file = File.OpenRead(path);
            if (file.Length != Size) return false;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            int read;
            while ((read = file.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            if (Convert.ToHexString(hash.GetHashAndReset()) != Sha256) return false;
            file.Position = 0;
            OfficialExeTrust.ValidateImage(file);
            file.Position = 0;
            token.ThrowIfCancellationRequested();
            var subject = OfficialExeTrust.VerifiedSubject(file);
            token.ThrowIfCancellationRequested();
            return subject == Signer;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedException or CryptographicException or System.Security.SecurityException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenFile(string path, uint access, FileShare share,
        nint security, FileMode creation, uint flags, nint template);
}
