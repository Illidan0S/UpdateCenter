using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

// Local DriverStore evidence only. A matching catalog and its members do not
// establish that the installer ran or that a provisioning package was applied.
internal static class AmdChipsetPackage
{
    private const string Signer =
        "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    private sealed record Pin(long Size, string Digest);
    private sealed record Package(Pin Inf, Pin Cat, Pin? Sys = null, (string Name, Pin Hash)[]? Extra = null)
    {
        internal IEnumerable<(string Name, Pin Hash)> Members(string key)
        {
            yield return (key + ".inf", Inf);
            if (Sys != null) yield return (key + ".sys", Sys);
            if (Extra != null)
                foreach (var member in Extra) yield return member;
        }
    }

    private static Package? Expected(string key) => key switch
    {
        "amd3dvcache" => new(
            new(3655, "7988F04539323DCEDB6045A1D534481A16C164449741089FCDF0F1923306203D"),
            new(12373, "7DAF325A0A1640D0B1AA82C34921CC872E7D8C44195D5A940F6F3D956528E4E0"),
            new(43384, "A69FB01AA62BBF5C2B81357B344608834052C15566F4677A7A80E6CC2C2798F1")),
        "amdgpio2" => new(
            new(1840, "E9D225F68791962D7E5DFD4ADA8C5CD07116A96A742C6451CFFD74E76739E19E"),
            new(11589, "D1938EC1D967C659B30E9EDA5D08375BB94D20B5C3F016B0CD348B34817D2917"),
            new(60264, "BC5E9F8EA42D02E505F8C8AE518D3C34D999F16F68DA4B0C909765EADBB1445C")),
        "amdgpio3" => new(
            new(3856, "9B96AC997682B9FCA5ED541A925CF3FF42E7EC9E52169A08EF150CF79F7C00DC"),
            new(11536, "1A370F63FB124292269C930FFAF608CA9B967CAB7BD2CF7D562F169ECBFC939D"),
            new(33664, "8E6D91B8CA754799BBF3AB775F81309E3DBC1B5149FEF4BB435AE050208CA16D")),
        "amdppkg" => new(
            new(4555, "62D57815B44A8232D14C252F29B87B5DD7B79359633412A3E57966E215E66E31"),
            new(13785, "4060F8344D624A5C4894B2A7949E451AF3D1877339D11481D22EEE2B0F07C19B"),
            new(35224, "0BCFA132E1BBD1B10195A3DE8E61F0B481F713502E567398D7972EEEE14AB117")),
        "amdpsp" => new(
            new(7416, "89298E4FA11307AAC6BEE3CAD0C3BFA64CACE67DE35875BCFCE3152B907C3C08"),
            new(13303, "177A935E6C80F39EF487894D5013D41FCACF023FB3BFF7CF41BC66754985C79C"),
            new(61840, "0FE55990D74636A7C53BCF6098437353A6333700617391896EF31C69EADB6348")),
        "smbusamd" => new(
            new(1903, "2C37918D9BC6CBE9CE7025C11249655B52F9F035BFEB973EBA07BDF5A48EE772"),
            new(11417, "6BF1FA369EBE90997185D291B8390BC62BD1069FC3E31A60BBA55F71B9B24748")),
        _ => null
    };

    // Observed on Windows 11 x64 after the interactive 8.11.26.148 upgrade.
    // Keep these pins separate from the pre-upgrade profiles: no fallback
    // between revisions even if the driver has the same service and INF name.
    private static Package? Target(string key) => key switch
    {
        "amdpsp" => new(
            new(7204, "30694ABABEEFCA3C55F7FB3188E9FCBE86B5A88C52ECC2568FAB2CE47F04CA49"),
            new(13303, "288668B8009034096EFE9CC84AE739EE2025AB9AFB0BA34B623C641B3C909AF7"),
            new(74272, "7739D8A79446339487736D75FC9DB144556A4019AC8F1E7921C34519B123CC1D"),
            [
                ("amdtee_api32.dll", new(396320, "3CF6BD97AD6A6030A80805D1355C7BC7839EC95D0D4F010AAB931F0950B7D495")),
                ("amdtee_api64.dll", new(524840, "3952416339B48CA6FB71FEFC938739959C8BB71013652C1317C48C27940E3C36"))
            ]),
        "amdppkg" => new(
            new(5162, "F67CB6C7580E86228C77D4E1A5C9105D1A3F7E7C36688122763B6661B80B3096"),
            new(14200, "E2B299F1F78AD62DB2F2B0292A16262E96A46DE96A779E3F182BA1A5D96D77B0"),
            new(31640, "7283B781E2A2272D7FAF187C57A442ECA08ED935950A5958467B86984636E872"),
            [
                ("AMD.Power.NVMe.ppkg", new(17654, "20A1D33DED154908680B09723FC0F38A825430DCCBDD0845186E76D31A9D433A")),
                ("AMD.Power.Processor.2.ppkg", new(74508, "4B6C0FC4B7223038A8AC9285A4AC4BC294506F6627203CB0327B795B6279985C")),
                ("AMD.Power.Processor.NoParking.ppkg", new(17331, "064FAB7CF3F0268DA8136D63FBF41687A1A87B2415324BBADE625722B3CF8D39")),
                ("AMD.Power.Processor.ppkg", new(46253, "A1D665B61FA33101219E11E629F6FE6DE6E19B113FC15ED23E2E4544E74AB3A0")),
                ("AmdPpkgEvents.man", new(5167, "05262C4502B97FEBA390D58E0FA99F172B712015C8EFB7BAC2516EA57BFEF09B")),
                ("AmdPpkgSvc.exe", new(356752, "996D3E02798417D59C2DF8E94DE4ED774E53CD4A07CA1CC016DEE6D05E080579"))
            ]),
        _ => null
    };

    internal static string? InfHash(string key) => Expected(key)?.Inf.Digest;
    internal static string? TargetInfHash(string key) => Target(key)?.Inf.Digest;

    internal static bool Verify(string key, string directory, CancellationToken token) =>
        Verify(key, directory, Expected(key), token);

    internal static bool VerifyTarget(string key, string directory, CancellationToken token) =>
        Verify(key, directory, Target(key), token);

    private static bool Verify(string key, string directory, Package? expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected == null || string.IsNullOrEmpty(directory)) return false;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(directory);
            if (root.Length < 4 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\' ||
                root.AsSpan(2).Contains(':') || root != Path.GetFullPath(root) ||
                root[3..].Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.')) ||
                new DriveInfo(root[..3]).DriveType != DriveType.Fixed) return false;

            using var pins = new StorageDirectoryPins();
            pins.Pin(root, create: false);
            using var cat = Open(Path.Combine(root, key + ".cat"));
            if (!Matches(cat, expected.Cat)) return false;
            // Keep every member open without write/delete sharing until the last
            // check has finished. The selected CAT must authenticate each member.
            var members = new List<FileStream>();
            try
            {
                foreach (var (name, hash) in expected.Members(key))
                {
                    token.ThrowIfCancellationRequested();
                    var member = Open(Path.Combine(root, name));
                    members.Add(member);
                    if (!Matches(member, hash)) return false;
                }
                foreach (var member in members)
                {
                    token.ThrowIfCancellationRequested();
                    if (DriverInfTrust.VerifiedSubject(cat.Name, member) != Signer) return false;
                }
                token.ThrowIfCancellationRequested();
                return true;
            }
            finally
            {
                foreach (var member in members) member.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or CryptographicException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool Matches(FileStream file, Pin pin)
    {
        if (file.Length != pin.Size) return false;
        byte[] digest = SHA256.HashData(file);
        file.Position = 0;
        return Convert.ToHexString(digest) == pin.Digest;
    }

    internal static FileStream Open(string path)
    {
        // OPEN_REPARSE_POINT | OPEN_NO_RECALL, without sharing for write/delete.
        // Transfer the pin to a named read stream for catalog membership checks.
        using var pin = OpenFile(@"\\?\" + path, 0x80000000, FileShare.Read, 0, FileMode.Open, 0x00300000, 0);
        if (pin.IsInvalid || (File.GetAttributes(pin) & (FileAttributes.Directory | FileAttributes.ReparsePoint |
            FileAttributes.Device | FileAttributes.Offline)) != 0) throw new UnauthorizedAccessException();
        return File.OpenRead(path);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenFile(string path, uint access, FileShare share,
        nint security, FileMode creation, uint flags, nint template);
}
