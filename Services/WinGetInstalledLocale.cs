using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal static class WinGetInstalledLocale
{
    internal static string? Read(WinGetScopeGuard.InstalledIdentity identity)
    {
        if (!WinGetScopeGuard.ValidLocalId(identity.LocalId, identity.Scope)) return null;
        var parts = identity.LocalId.Split('\\');
        try
        {
            using var root = RegistryKey.OpenBaseKey(identity.Scope == "user" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                parts[2] is "X86" or "Arm" ? RegistryView.Registry32 : RegistryView.Registry64);
            using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + parts[3], false);
            if (entry?.GetValue("DisplayName") as string != identity.Name ||
                entry.GetValue("DisplayVersion") is not string version ||
                SoftwareVersionEvidence.Compare(version, identity.Version) != SoftwareVersionRelation.Equal) return null;
            if (FromLanguageId(entry.GetValue("Language")) is { } registered) return registered;

            // Some installers leave Language at zero. Inspect only the registered
            // product executable, never its uninstaller, a shell command or a directory scan.
            var path = ProductPath(identity.Name, entry.GetValue("InstallLocation") as string,
                entry.GetValue("DisplayIcon") as string);
            if (path is null || !LocalProduct(path, identity.Scope)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!MatchesProduct(path, version, info.OriginalFilename, info.ProductName, info.FileVersion)) return null;
            return ResourceLocale(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or BadImageFormatException or NotSupportedException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    internal static string? FromLanguageId(object? value)
    {
        if (value is not (int or string) ||
            !ushort.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var lcid) ||
            lcid is 0 or 0x7f or 0x400 or 0x800 or 0xc00 or 0x1000 or 0x1400) return null;
        try { return CultureInfo.GetCultureInfo(lcid).Name; }
        catch (CultureNotFoundException) { return null; }
    }

    internal static string? ProductPath(string name, string? location, string? icon)
    {
        if (location is not { Length: > 0 and <= 1030 } || icon is { Length: > 1050 }) return null;
        var directory = location.Trim();
        if (directory.Length > 2 && directory[0] == '"' && directory[^1] == '"') directory = directory[1..^1];
        directory = directory.TrimEnd('\\');
        if (!WinGetPortableRegistration.ValidLocation(directory)) return null;
        var path = string.IsNullOrWhiteSpace(icon)
            ? Path.Combine(directory, Path.GetFileName(directory) + ".exe")
            : Regex.Replace(icon.Trim(), @",\s*-?[0-9]+\z", "").TrimEnd();
        if (path.Length > 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        if (!WinGetPortableRegistration.ValidLocation(path) ||
            !WinGetPortableRegistration.Equal(directory, Path.GetDirectoryName(path)) ||
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var product = Path.GetFileNameWithoutExtension(path);
        return product.Length > 0 && (name.Equals(product, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(product + " ", StringComparison.OrdinalIgnoreCase)) ? path : null;
    }

    private static bool LocalProduct(string path, string scope)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (scope == "machine" ? !WinGetCopyEvidenceReader.ValidMachineExeLocation(directory) :
            !WinGetPortableRegistration.Equal(Path.GetDirectoryName(directory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"))) return false;
        if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
        var current = path[..3];
        foreach (var part in path[3..].Split('\\'))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    internal static bool MatchesProduct(string path, string version, string? originalName, string? product, string? fileVersion) =>
        WinGetPortableRegistration.Equal(Path.GetFileName(path), originalName) &&
        WinGetPortableRegistration.Equal(Path.GetFileNameWithoutExtension(path), product) &&
        SoftwareVersionEvidence.Compare(fileVersion, version) == SoftwareVersionRelation.Equal;

    // Read the file's own translation table, not a localized MUI overlay or the
    // display name of a language. Multiple product languages are inconclusive.
    private static string? ResourceLocale(string path)
    {
        const uint Neutral = 2; // FILE_VER_GET_NEUTRAL
        var size = GetFileVersionInfoSizeExW(Neutral, path, out _);
        if (size is 0 or > 1024 * 1024) return null;
        var data = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!GetFileVersionInfoExW(Neutral, path, 0, size, data) ||
                !VerQueryValueW(data, @"\VarFileInfo\Translation", out var table, out var bytes) ||
                bytes != 4 || table == IntPtr.Zero) return null;
            return FromLanguageId((int)(ushort)Marshal.ReadInt16(table));
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [DllImport("version.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFileVersionInfoSizeExW(uint flags, string file, out uint handle);

    [DllImport("version.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetFileVersionInfoExW(uint flags, string file, uint handle, uint size, IntPtr data);

    [DllImport("version.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool VerQueryValueW(IntPtr data, string key, out IntPtr value, out uint bytes);
}
