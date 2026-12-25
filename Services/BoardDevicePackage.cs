using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

// Two base packages pin both INF and SYS. Extension, APO, service and HSA
// package checks cover only their INF declarations and their own catalogs.
// These hashes cannot certify active effects, applications, or a new release.
internal static class BoardDevicePackage
{
    private const string Signer =
        "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    private sealed record Pin(long Size, string Digest);
    private sealed record Package(Pin Inf, string Catalog, Pin Cat, string? Binary = null, Pin? Sys = null);

    private static Package? Expected(string key) => key switch
    {
        "hdxmsi" => new(
            new(158636, "6A034BE85EB2283475085D45F3A1A9221A9026D973AC3F9EA622CBFD34836F93"),
            "HDXRT.CAT", new(2883544, "BD4E76D1E02FEA2988C05983DA6A9BBC46B0DE7399B250006D784312D55BBC48"),
            "RTKVHD64.sys", new(6682072, "40B8CD01B8884D827CAB8C3F8DD90413B76BCE770E24C3727B2C6F4EE2BEC574")),
        "mtkwl6ex" => new(
            new(270118, "2234ED0E472526E04ADDD08DBA5CEE46C527555CBD5CF18033B6000693BE40F2"),
            "mtkwl6ex.cat", new(26695, "7A7D1C9CF3FFF275E887CD40D88F0B4085DF387C524B7B807DA56BCD4B2680D2"),
            "mtkwl6ex.sys", new(1714808, "7E1CA68F4A4EB0310DD9F1B37CDA06C5B1E81C8E7714CF2E067837CFE0F6F009")),
        "hdx_msiext_rtk" => new(
            new(61671, "935B511C37AB637841A9FB743A6FAC4555821F23BD870799E27574053E6C230D"),
            "HDXRTExt.cat", new(3295419, "4130EEB0641D7EC301AF0DD23685F6249916BE081608EC3F160AF9DA51B905B9")),
        "realtekservice" => new(
            new(40192, "73C6660ADDB3A760C350C7A712F869A28CC305257E3F1B5309072838714C3FA6"),
            "RealtekService.cat", new(32568, "46B369EFBCD42758466682EBE8F6B6E62E0B7705FF7DF4015F5CA14FF9DF45AA")),
        "realtekhsa" => new(
            new(1325, "2CFEF2707CFB3EB4E2B558A507EE976DBFD0F879C1E95C4A6A5F0CFA96C4C368"),
            "RealtekHSA.cat", new(12228, "6BD80228FE9CB7B9BDDE0EFDADDB69C0DF8D7D54C49C76B34CA4308CEDB8FE7A")),
        "realtekapo" => new(
            new(38594, "728D30559A4959C04AE62AB37E2E338557020856ECA587A127AEE845BC314ACF"),
            "RealtekAPO.cat", new(106171, "350A1A40D60D90DA826B6F40EFE4641DBA263CBDD180A3A9DF7FEB4C6B1D42C2")),
        _ => null
    };

    internal static string? InfHash(string key) => Expected(key)?.Inf.Digest;

    internal static bool Verify(string key, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Expected(key) is { } expected &&
            VerifyCore(key, expected, directory, directory, Signer, token);
    }

    // Windows supplies the inbox Bluetooth catalog in CatRoot, separately from the INF.
    internal static bool VerifyInbox(string directory, string catalogDirectory, CancellationToken token) =>
        VerifyCore("bth", new Package(new(100354, WindowsRadioPackage.InfHash), WindowsRadioPackage.Catalog,
            new(21880, "1156F57723E1208E1A2968B53EA54B37F242B0580FC2475EFF34D78B4C9FB064"),
            "BTHUSB.SYS", new(143360, "17B42288F8574BB660EB85EB18E958C26D5CA9EB5FDDC13047FCC58FC127796F")),
            directory, catalogDirectory, "CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", token);

    private static bool VerifyCore(string key, Package expected, string directory, string catalogDirectory,
        string signer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(catalogDirectory)) return false;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(directory);
            string catalogs = Path.TrimEndingDirectorySeparator(catalogDirectory);
            using var pins = new StorageDirectoryPins();
            foreach (var path in new[] { root, catalogs }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                    path.AsSpan(2).Contains(':') || path != Path.GetFullPath(path) ||
                    path[3..].Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.')) ||
                    new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
                pins.Pin(path, create: false);
            }
            using var inf = Open(Path.Combine(root, key + ".inf"));
            using var cat = Open(Path.Combine(catalogs, expected.Catalog));
            using var sys = expected.Binary == null ? null : Open(Path.Combine(root, expected.Binary));
            if (!Matches(inf, expected.Inf) || !Matches(cat, expected.Cat) ||
                (expected.Sys is { } binary ? sys == null || !Matches(sys, binary) : sys != null)) return false;

            token.ThrowIfCancellationRequested();
            if (DriverInfTrust.VerifiedSubject(cat.Name, inf) != signer) return false;
            token.ThrowIfCancellationRequested();
            if (sys != null && DriverInfTrust.VerifiedSubject(cat.Name, sys) != signer) return false;
            token.ThrowIfCancellationRequested();
            return true;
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

    private static FileStream Open(string path)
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
