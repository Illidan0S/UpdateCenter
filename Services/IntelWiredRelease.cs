using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Models;
using static UpdateCenter.Services.DriverInfPackage;

namespace UpdateCenter.Services;

// Only the reviewed Windows 11 group inside the SHA-256/SHA-512 pinned Intel
// 31.3 ZIP. No installer, server driver, additional payload or NVM component.
internal static class IntelWiredRelease
{
    internal const string Version = "2.1.5.12";
    internal const string ArchiveHash = "A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB";
    internal const string InfHash = "BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C";
    internal const string SelectedInf = "e2fn.inf";
    private const string Catalog = "e2fn.cat";
    private const string DirectoryPrefix = @"PRO2500\Winx64\W11\";
    private sealed record FileSpec(string Name, long Length, string Hash);
    private static readonly FileSpec[] Files =
    [
        new(SelectedInf, 102406, InfHash),
        new(Catalog, 13867, "5BB5676D1C9439E607700A2B32136E0A1CF34F70AD659957EF5E6106AF2039D7"),
        new("e2fn.sys", 1476176, "7400AFF707F05FAB1A55F0506F8A3BA1030801EE9B4FDF96D245CD66C957E279"),
        new("e2fnmsg.dll", 86096, "9C309E86D43910E6B74E029E107D11D485C9CF0D498E23CD39AB93C9BADF4A49")
    ];
    internal static int FileCount => Files.Length;

    // Windows 11 and Server can share a build. Only the VER_NT_WORKSTATION
    // decoration advertises the two V models in this INF.
    internal static bool Workstation()
    {
        const uint productType = 0x80;
        const byte workstation = 1, equal = 1;
        var version = new VersionInfo { Size = (uint)Marshal.SizeOf<VersionInfo>(), ProductType = workstation };
        return OperatingSystem.IsWindows() &&
            VerifyVersionInfoW(ref version,productType,VerSetConditionMask(0,productType,equal));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct VersionInfo
    {
        internal uint Size, Major, Minor, Build, Platform;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] internal string? ServicePack;
        internal ushort ServicePackMajor, ServicePackMinor, Suite;
        internal byte ProductType, Reserved;
    }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool VerifyVersionInfoW(ref VersionInfo version,uint mask,ulong conditions);

    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ulong VerSetConditionMask(ulong conditions,uint mask,byte condition);

    internal static List<ZipArchiveEntry> Members(ZipArchive zip, CancellationToken token)
    {
        if (zip.Entries.Count != 473) throw Invalid();
        var result = new List<ZipArchiveEntry>();
        foreach (var spec in Files)
        {
            token.ThrowIfCancellationRequested();
            // The official archive uses backslashes. Never build a disk path
            // from the ZIP path. Require a unique exact path and flat leaf.
            var expected = DirectoryPrefix + spec.Name;
            var matches = zip.Entries.Where(file => string.Equals(file.FullName.Replace('/','\\'),
                expected,StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (matches is not [var file] || file.FullName != expected || file.Name != spec.Name ||
                file.Length != spec.Length || file.ExternalAttributes != 0) throw Invalid();
            result.Add(file);
        }
        return result;
    }

    internal static IReadOnlySet<string> Verify(IReadOnlyDictionary<string, FileStream> streams, PlanItem item,
        int build, Func<string,FileStream,string?> verifiedSubject, CancellationToken token)
    {
        if (!IntelEthernetProfile.Matches(item) || streams.Count != Files.Length) throw Invalid();
        foreach (var spec in Files)
        {
            token.ThrowIfCancellationRequested();
            if (!streams.TryGetValue(spec.Name,out var file) || file.Length != spec.Length ||
                Convert.ToHexString(SHA256.HashData(file)) != spec.Hash) throw Invalid();
            file.Position = 0;
        }
        // Localized string tables use more than one code page. Pin all bytes
        // first and parse only the strict ASCII directives before those tables.
        var inf = streams[SelectedInf];
        var bytes = new byte[inf.Length];
        inf.ReadExactly(bytes);
        var end = bytes.AsSpan().IndexOf("[Strings]"u8);
        if (end <= 0 || !System.Text.Ascii.IsValid(bytes.AsSpan(0,end))) throw Invalid();
        var models = IntelEthernetInf.Validate(Encoding.ASCII.GetString(bytes,0,end),
            item.CompatibleHardwareIds.Single(), item.AvailableVersion,build, Workstation());
        if (models.Count != 22) throw Invalid();

        foreach (var spec in Files)
        {
            token.ThrowIfCancellationRequested();
            if (spec.Name == Catalog) continue;
            var member = streams[spec.Name];
            member.Position = 0;
            if (!OfficialDriverPolicy.Same(item.ExpectedSignerSubjects.Single(),verifiedSubject(streams[Catalog].Name,member)))
                throw Invalid();
        }
        token.ThrowIfCancellationRequested();
        return models;
    }
}
