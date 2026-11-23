using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record WinGetPortableFile(string InstallLocation, string Sha256);

internal static class WinGetPortableRegistration
{
    // This is the identifier of the community source, as stored by WinGet in its ARP entry.
    internal const string SourceId = "Microsoft.Winget.Source_8wekyb3d8bbwe";

    internal static bool OwnsLocalId(string localId, string id, string scope) =>
        WinGetScopeGuard.ValidLocalId(localId, scope) &&
        localId.Split('\\')[3].Equals(id + "_" + SourceId, StringComparison.OrdinalIgnoreCase);

    internal static bool ValidLocation(string? value) =>
        value is { Length: > 3 and <= 1024 } && Regex.IsMatch(value, @"\A[A-Za-z]:\\") &&
        value[3..].Split('\\').All(part => part.Length > 0 && !part.EndsWith('.') && !part.EndsWith(' ') &&
            part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);

    // WinGet may clear the old state before moving in the new files. Limit automatic updates
    // to dedicated roots with the existing application's top-level entry and WinGet's own index.
    internal static bool DestinationAvailable(string localId, WinGetPortableBinding portable)
    {
        try
        {
            if (!ValidLocation(portable.InstallLocation) || !WinGetPortableRecipe.ValidRelative(portable.InstalledRelativePath) ||
                !WinGetPortableRecipe.ValidRelative(portable.TargetRelativePath)) return false;
            var dir = new DirectoryInfo(portable.InstallLocation);
            var current = portable.InstalledRelativePath.Split('\\')[0];
            var next = portable.TargetRelativePath.Split('\\')[0];
            var index = localId.Split('\\')[^1] + ".db";
            if (!OrdinaryPath(dir) || Equal(index, current) || Equal(index, next)) return false;
            var entries = dir.EnumerateFileSystemInfos().Take(3).ToArray();
            return entries.Length <= 2 && entries.Count(entry => Equal(entry.Name, current)) == 1 && entries.All(entry =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (Equal(entry.Name, current) || Equal(entry.Name, index) && entry is FileInfo));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return false; }
    }

    internal static WinGetPortableFile? Read(string localId, string id, string version, string relative, string alias, bool archive)
    {
        var parts = localId.Split('\\');
        if (parts.Length != 4 || !OwnsLocalId(localId, id, parts[1].ToLowerInvariant()) ||
            !WinGetPortableRecipe.ValidRelative(relative) || !WinGetPortableRecipe.ValidAlias(alias)) return null;
        try
        {
            bool user = parts[1] == "User";
            using var hive = RegistryKey.OpenBaseKey(user ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                parts[2] is "X86" or "Arm" ? RegistryView.Registry32 : RegistryView.Registry64);
            using var entry = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + parts[3]);
            if (entry?.GetValue("WinGetPackageIdentifier") is not string nativeId || !Equal(nativeId, id) ||
                entry.GetValue("WinGetSourceIdentifier") is not string source || !Equal(source, SourceId) ||
                entry.GetValue("WinGetInstallerType") is not string type || !Equal(type, "portable") ||
                entry.GetValue("DisplayVersion") as string != version ||
                entry.GetValue("InstallLocation") is not string location || !ValidLocation(location)) return null;
            var target = Path.Combine(location, relative);
            var file = new FileInfo(target);
            if (!file.Exists || file.Length is 0 or > 536870912 || !OrdinaryPath(file)) return null;

            var links = Path.Combine(Environment.GetFolderPath(user ? Environment.SpecialFolder.LocalApplicationData :
                Environment.SpecialFolder.ProgramFiles), user ? @"Microsoft\WinGet\Links" : @"WinGet\Links");
            var link = new FileInfo(Path.Combine(links, alias));
            string? commandDirectory;
            if (link.LinkTarget is not null)
            {
                if (link.Directory is null || !OrdinaryPath(link.Directory) ||
                    !Equal(link.ResolveLinkTarget(true)?.FullName, target)) return null;
                commandDirectory = links;
            }
            else
            {
                // If WinGet cannot create a symlink it puts the installed command's directory on
                // PATH. Resolve the scoped persistent entry, independent of the launching shell.
                if (link.Exists || entry.GetValue("InstallDirectoryAddedToPath") is not 1 ||
                    !Equal(file.Name, alias)) return null;
                commandDirectory = file.DirectoryName;
            }
            var paths = Environment.GetEnvironmentVariable("PATH", user ? EnvironmentVariableTarget.User : EnvironmentVariableTarget.Machine);
            if (paths is null || !paths.Split(';').Any(path => Equal(
                Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).TrimEnd('\\'), commandDirectory))) return null;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            var index = new FileInfo(Path.Combine(location, parts[3] + ".db"));
            if (archive || index.Exists || index.LinkTarget is not null)
            {
                if (!index.Exists || index.Length is < 100 or > 16777216 || !OrdinaryPath(index) ||
                    !WinGetPortableIndex.Matches(index.FullName, location, relative, link.FullName, hash)) return null;
            }
            else if (!DirectFieldsAgree(key => entry.GetValue(key) as string, target, hash, link.FullName, link.LinkTarget is not null))
                return null;
            return new(location, hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static bool DirectFieldsAgree(Func<string, string?> read, string target, string hash, string link, bool symlinkExists)
    {
        var storedLink = read("SymlinkFullPath");
        return Equal(read("TargetFullPath"), target) && Equal(read("SHA256"), hash) &&
            ((!symlinkExists && string.IsNullOrEmpty(storedLink)) || Equal(storedLink, link));
    }

    private static bool OrdinaryPath(FileSystemInfo path)
    {
        for (FileSystemInfo? current = path; current is not null;
            current = current is DirectoryInfo dir ? dir.Parent : ((FileInfo)current).Directory)
            if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    internal static bool Equal(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
