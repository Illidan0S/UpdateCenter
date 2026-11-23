using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace UpdateCenter.Services;

internal static class WinGetNativeManifestCache
{
    private const string Family = "Microsoft.Winget.Source_8wekyb3d8bbwe";
    private const string Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const int Limit = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Identifier = new(@"\A[A-Za-z0-9][A-Za-z0-9_+\-]*(?:\.[A-Za-z0-9_+\-]+)*\z", RegexOptions.CultureInvariant);

    internal static string? Read(string id, string version) => Read(id, version, out _);

    internal static string? Read(string id, string version, out bool mayPopulate) => Read(id, version, out mayPopulate, out _);

    internal static string? Read(string id, string version, out bool mayPopulate, out bool rejected) =>
        Read(id, version, out mayPopulate, out rejected, out _);

    internal static string? Read(string id, string version, out bool mayPopulate, out bool rejected, out bool absentVersion)
    {
        mayPopulate = rejected = absentVersion = false;
        try
        {
            var packages = new PackageManager().FindPackagesForUserWithPackageTypes("", Family, PackageTypes.Main).Take(2).ToArray();
            if (packages.Length == 0) return null;
            if (packages is not [var package] || package.Id.FamilyName != Family || package.Id.Publisher != Publisher ||
                package.SignatureKind is not (PackageSignatureKind.Store or PackageSignatureKind.System) ||
                package.IsDevelopmentMode || package.IsFramework || package.IsResourcePackage) { rejected = true; return null; }
            if (!package.Status.VerifyIsOK()) return null;
            return ReadVerified(Path.Combine(package.InstalledLocation.Path, "Public", "index.db"),
                Path.Combine(Path.GetTempPath(), "WinGet", "cache"), id, version, out mayPopulate, out rejected, out absentVersion);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or IOException or ArgumentException)
        { return null; }
    }

    // Mirrors Microsoft/SQLiteIndexSourceV2.cpp and PackageVersionDataManifest.cpp:
    // the published index authenticates compressed versionData and each version authenticates its merged manifest.
    internal static string? ReadVerified(string index, string root, string id, string version, out bool mayPopulate) =>
        ReadVerified(index, root, id, version, out mayPopulate, out _);

    internal static string? ReadVerified(string index, string root, string id, string version, out bool mayPopulate, out bool rejected) =>
        ReadVerified(index, root, id, version, out mayPopulate, out rejected, out _);

    internal static string? ReadVerified(string index, string root, string id, string version, out bool mayPopulate, out bool rejected, out bool absentVersion)
    {
        mayPopulate = rejected = absentVersion = false;
        if (id is not { Length: > 0 and <= 160 } || !Identifier.IsMatch(id) ||
            version is not { Length: > 0 and <= 256 } || version.Any(char.IsControl)) return null;
        try
        {
            var digest = ReadIndexHash(index, id, out rejected, out absentVersion);
            if (digest is null) return null;
            var versionData = ReadChecked(Path.Combine(root, "V2_PVD", Family, "packages", id, digest[..8], "versionData.mszyml"), digest, out rejected);
            if (versionData is null || Expand(versionData) is not { } records) return null;
            var lines = records.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            if (lines.Length < 3 || lines[0] != "sV: 1.0" || lines[1] != "vD:") return null;
            string? path = null, hash = null;
            bool matched = false, reading = false;
            foreach (var line in lines.Skip(2))
            {
                if (line.StartsWith("- v: ", StringComparison.Ordinal))
                {
                    reading = Scalar(line[5..]) == version;
                    if (reading && matched) { rejected = true; return null; }
                    matched |= reading;
                }
                else if (reading && line.StartsWith("  rP: ", StringComparison.Ordinal))
                {
                    if (path is not null) { rejected = true; return null; }
                    path = line[6..];
                }
                else if (reading && line.StartsWith("  s256H: ", StringComparison.Ordinal))
                {
                    if (hash is not null) { rejected = true; return null; }
                    hash = line[9..];
                }
                else if (reading && line.Length > 0 && !line.StartsWith("  aMiV: ", StringComparison.Ordinal) &&
                    !line.StartsWith("  aMaV: ", StringComparison.Ordinal)) return null;
            }
            // The caller distinguishes withdrawn upgrade targets from historical installed versions.
            if (!matched) { absentVersion = ProvesAbsence(lines, version); return null; }
            if (path is null || hash is null || !HexDigest(hash) || !ValidManifestPath(path))
            { rejected = true; return null; }
            var bytes = ReadChecked(Path.Combine(root, "V2_M", Family, path), hash, out rejected);
            if (bytes is null) return null;
            var manifest = Utf8.GetString(bytes);
            var fields = manifest.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            rejected = !Field("PackageIdentifier", id) || !Field("PackageVersion", version) || !Field("ManifestType", "merged");
            return rejected ? null : manifest;

            bool Field(string key, string value)
            {
                var values = fields.Where(x => x.StartsWith(key + ":", StringComparison.Ordinal)).Take(2).ToArray();
                return values is [var field] && Scalar(field[(key.Length + 1)..].Trim()) == value;
            }
        }
        catch (DecoderFallbackException) { rejected = true; return null; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Only cache files are opened after the signed index has produced a digest.
            mayPopulate = true;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return null; }
    }

    private static string Scalar(string value) => value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0]
        ? value[1..^1] : value;

    private static bool HexDigest(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private static bool ValidManifestPath(string path) => path.Length <= 640 && path.StartsWith("manifests/", StringComparison.Ordinal) &&
        path.Split('/').All(part => part.Length <= 160 && Identifier.IsMatch(part));

    // A negative lookup is authoritative only if every entry uses the understood v1.0
    // representation. Escaped YAML or a future record shape could hide the requested version.
    private static bool ProvesAbsence(string[] lines, string requested)
    {
        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = 2;
        while (i < lines.Length && lines[i].Length != 0)
        {
            if (!Take("- v: ", out var value)) return false;
            var version = Scalar(value);
            if (!SimpleVersion(version) || version.Equals(requested, StringComparison.OrdinalIgnoreCase) || !versions.Add(version)) return false;
            if (Take("  aMiV: ", out value) && !SimpleVersion(Scalar(value))) return false;
            if (Take("  aMaV: ", out value) && !SimpleVersion(Scalar(value))) return false;
            if (!Take("  rP: ", out var path) || !ValidManifestPath(path) || !Take("  s256H: ", out var digest) || !HexDigest(digest)) return false;
        }
        return versions.Count > 0 && (i == lines.Length || i == lines.Length - 1);

        static bool SimpleVersion(string value) => value.Length is > 0 and <= 256 && Identifier.IsMatch(value);

        bool Take(string prefix, out string value)
        {
            value = "";
            if (i == lines.Length || !lines[i].StartsWith(prefix, StringComparison.Ordinal)) return false;
            value = lines[i++][prefix.Length..];
            return true;
        }
    }

    private static byte[]? ReadChecked(string path, string expected, out bool rejected)
    {
        rejected = false;
        path = Path.GetFullPath(path);
        var drive = Path.GetPathRoot(path);
        if (drive is not { Length: 3 } || !char.IsAsciiLetter(drive[0]) || drive[1] != ':') return null;
        var component = drive;
        foreach (var part in path[drive.Length..].Split(Path.DirectorySeparatorChar))
        {
            component = Path.Combine(component, part);
            if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0) { rejected = true; return null; }
        }
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > Limit) return null;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        rejected = file.ReadByte() != -1 || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase);
        return rejected ? null : bytes;
    }

    private static string? ReadIndexHash(string path, string id, out bool rejected, out bool absent)
    {
        rejected = absent = false;
        nint db = 0;
        try
        {
            if (sqlite3_open_v2(new Uri(path).AbsoluteUri + "?mode=ro&immutable=1", out db, 1 | 0x40, 0) != 0) return null;
            // Identifier is restricted to ASCII above. The query only reads the supported
            // published schemas and requires a unique, exactly spelled catalog id.
            var sql = "SELECT CASE WHEN p.id IS NULL THEN 'absent' ELSE hex(p.hash) END " +
                "FROM (SELECT 1 WHERE (SELECT COUNT(*) FROM metadata WHERE name IN ('majorVersion','minorVersion'))=2 " +
                "AND (SELECT value FROM metadata WHERE name='majorVersion')='2' " +
                "AND (SELECT value FROM metadata WHERE name='minorVersion') IN ('0','1')) AS supported " +
                "LEFT JOIN packages AS p ON p.id='" + id + "' COLLATE BINARY LIMIT 2";
            string? digest = null;
            var invalidRow = false;
            var result = sqlite3_exec(db, sql, Row, 0, 0);
            rejected = invalidRow;
            absent = result == 0 && digest == "absent";
            return result == 0 && !absent ? digest : null;

            int Row(nint _, int columns, nint values, nint names)
            {
                if (columns != 1 || digest is not null || Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values)) is not { } hex ||
                    hex != "absent" && !HexDigest(hex)) { invalidRow = true; return 1; }
                digest = hex.ToLowerInvariant();
                return 0;
            }
        }
        finally { if (db != 0) sqlite3_close(db); }
    }

    private static string? Expand(byte[] compressed)
    {
        if (!CreateDecompressor(2, 0, out var handle)) return null; // COMPRESS_ALGORITHM_MSZIP
        try
        {
            if (Decompress(handle, compressed, (nuint)compressed.Length, null, 0, out var length) ||
                Marshal.GetLastPInvokeError() != 122 || length is 0 or > Limit) return null;
            var output = new byte[(int)length];
            return Decompress(handle, compressed, (nuint)compressed.Length, output, length, out var written) && written == length
                ? Utf8.GetString(output) : null;
        }
        finally { CloseDecompressor(handle); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RowCallback(nint state, int columns, nint values, nint names);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint db, int flags, nint vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, RowCallback row, nint state, nint error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint db);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cabinet.dll")]
    private static extern bool CreateDecompressor(uint algorithm, nint allocation, out nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool Decompress(nint handle, byte[] input, nuint inputSize, [Out] byte[]? output, nuint outputSize, out nuint written);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cabinet.dll")]
    private static extern bool CloseDecompressor(nint handle);
}
