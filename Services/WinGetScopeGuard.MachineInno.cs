using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    private const string GitId = "Git.Git";
    private const string GitLocal = @"ARP\Machine\X64\Git_is1";
    private const string GitPublisher = "The Git Development Community";
    private const string GitManifest = "CC8DE90189248440418CADBFF8D03D41DE3685031F261498B221A482C48551F8";
    private const string CrystalPublisher = "Crystal Dew World";

    // Generate the directory ourselves. Never interpolate a path sent in a plan or
    // read from the registry into an installer command line.
    private static string MachineDirectory(string localId) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), localId switch
        {
            GitLocal => "Git",
            CrystalLocal => "CrystalDiskMark9",
            CrystalLegacyLocal => "CrystalDiskMark8",
            _ => throw new ArgumentOutOfRangeException(nameof(localId))
        });

    internal static string? MachineInnoDirectory(string id, WinGetScopeBinding? binding) =>
        binding is { InstallerType: "inno", Scope: "machine", Architecture: "x64", IsAlternative: false } &&
        (id == GitId && binding is { LocalId: GitLocal, CopySelection: null } ||
         id == CrystalId && binding is { LocalId: CrystalLocal, CopySelection.UseLocalId: true })
            ? MachineDirectory(binding.LocalId) : null;

    internal static bool RequiresReviewedArguments(PlanItem item) =>
        item.WinGetBinding?.BurnChain is not null ||
        item.WinGetBinding?.CompanionMsi is not null || item.WinGetBinding?.UserMsi is not null ||
        item.WinGetBinding?.VersionedNsis is not null ||
        MachineInnoDirectory(item.Id, item.WinGetBinding) is not null ||
        item.Id == CursorId && item.WinGetBinding?.CopySelection is not null ||
        item.Id == GameInputId && item.WinGetBinding?.MsiMajorUpgrade is not null;

    // Git's Inno installer has PrivilegesRequired=none. Without a split token it
    // can choose a per-user installation. Never elevate WinGet or the user runner.
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int elevationType, int length, out int returned);

    private static bool LimitedAdminToken()
    {
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenElevationType = 18, limited = 3;
        return GetTokenInformation(identity.AccessToken, tokenElevationType, out var type, sizeof(int), out var size)
            && size == sizeof(int) && type == limited;
    }

    private WinGetCopyEvidence? MachineInnoCopy(string localId) =>
        (readMachineInnoCopy ?? ReadMachineInnoCopy)(localId);

    private static WinGetCopyEvidence? ReadMachineInnoCopy(string localId)
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
        var product = localId.Split('\\').Last();
        var git = localId == GitLocal;
        var directory = MachineDirectory(localId);
        var path = Path.Combine(directory, git ? @"cmd\git.exe" : "DiskMark64.exe");
        var publisher = git ? GitPublisher : CrystalPublisher;
        var name = git ? "Git" : "CrystalDiskMark";
        try
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(uninstall + product);
                using var vendor = git ? root.OpenSubKey(@"SOFTWARE\GitForWindows") : null;
                if (hive != RegistryHive.LocalMachine || view != RegistryView.Registry64)
                {
                    if (key is not null || vendor is not null) return null;
                    continue;
                }
                if (key?.GetValue("DisplayVersion") is not string v ||
                    key.GetValue("DisplayName") as string != (git ? name : name + " " + v) ||
                    key.GetValue("Publisher") as string != publisher ||
                    key.GetValue("WindowsInstaller") is not null ||
                    key.GetValue("Inno Setup: App Path") as string != directory ||
                    key.GetValue("InstallLocation") as string != directory + "\\" ||
                    key.GetValue("UninstallString") as string != $"\"{directory}\\unins000.exe\"" ||
                    (git ? vendor?.GetValue("CurrentVersion") as string != v ||
                           vendor?.GetValue("InstallPath") as string != directory
                         : key.GetValue("DisplayIcon") as string != path)) return null;
            }
            if (!WinGetCopyEvidenceReader.SafePath(path) ||
                !WinGetCopyEvidenceReader.SafePath(Path.Combine(directory, "unins000.exe"))) return null;
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            var display = WinGetInstalledScopeService.ReadDisplayVersion(localId);
            if (info.CompanyName != publisher || info.ProductName != name || display is null ||
                !MachineVersionMatches(localId, display, info.ProductVersion) || info.FileVersion != info.ProductVersion) return null;
            stream.Position = 0;
            return new(display, false, path, name, publisher, info.ProductVersion!, Convert.ToHexString(SHA256.HashData(stream)));
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    private static bool MachineVersionMatches(string local, string display, string? peVersion) => local switch
    {
        GitLocal => (display, peVersion) is ("2.50.1", "2.50.1.windows.1") or ("2.56.1.2", "2.56.1.windows.2"),
        CrystalLocal => display is "9.0.1" or "9.0.4" && peVersion == display + ".0",
        CrystalLegacyLocal => display == "8.0.5" && peVersion == "8.0.5.0",
        _ => false
    };

    private static bool MachineCopyMatches(WinGetCopyEvidence? copy, string localId, string version)
    {
        var git = localId == GitLocal;
        return copy is { UnspecifiedScope: false, MsiRegistration: null } && copy.DisplayVersion == version &&
            copy.ExecutablePath == Path.Combine(MachineDirectory(localId), git ? @"cmd\git.exe" : "DiskMark64.exe") &&
            copy.CompanyName == (git ? GitPublisher : CrystalPublisher) &&
            copy.ProductName == (git ? "Git" : "CrystalDiskMark") &&
            MachineVersionMatches(localId, version, copy.ProductVersion) && WinGetCopyEvidenceReader.Valid(copy);
    }

    internal static bool ReviewedCrystalExecutable(WinGetCopyEvidence copy) =>
        copy is { ProductName: "CrystalDiskMark", CompanyName: CrystalPublisher, MsiRegistration: null, UnspecifiedScope: false } &&
        (copy.ExecutablePath == Path.Combine(MachineDirectory(CrystalLocal), "DiskMark64.exe") &&
            MachineVersionMatches(CrystalLocal, copy.DisplayVersion, copy.ProductVersion) ||
         copy.ExecutablePath == Path.Combine(MachineDirectory(CrystalLegacyLocal), "DiskMark64.exe") &&
            MachineVersionMatches(CrystalLegacyLocal, copy.DisplayVersion, copy.ProductVersion));

    private bool GitCopyMatches(InstalledIdentity identity, WinGetCopyEvidence? copy) =>
        identity is { Name: "Git", LocalId: GitLocal, InstallerType: "exe", Scope: "machine", Architecture: "" or "x64" } &&
        architecture == "x64" && !(isAdministrator ?? CurrentIsAdministrator)() && (hasSplitToken ?? LimitedAdminToken)() &&
        MachineCopyMatches(copy, GitLocal, identity.Version) && readDisplayVersion?.Invoke(GitLocal) == identity.Version;

    private async Task<WinGetScopeBinding?> PrepareGitAsync(UpdateItem item, string manifest,
        WinGetInstallerMetadata metadata, InstalledIdentity identity, string sid, string clientVersion, CancellationToken token)
    {
        var copy = MachineInnoCopy(GitLocal);
        if (Digest(manifest) != GitManifest || metadata.Id != GitId || item.AvailableVersion != "2.56.1.2" ||
            metadata.Version != item.AvailableVersion || item.InstalledVersion != "2.50.1" || !GitCopyMatches(identity, copy) ||
            !await WinGetClientContract.SupportsInstallerOverrideAsync(clientVersion, execute, token).ConfigureAwait(false))
            return null;
        var binding = new WinGetScopeBinding("machine", GitLocal, sid, clientVersion, GitManifest, "inno", "x64",
            "Safe", "elevatesSelf", CopyEvidence: copy, InstalledType: "exe", RegisteredInstallerCategory: "exe");
        if (!ValidBinding(binding) ||
            !AssessRequirements(metadata, GitId, item.AvailableVersion, architecture, "machine", binding, windowsVersion).CanContinue ||
            !await CatalogPayloadMatchesAsync(GitId, item.AvailableVersion, binding, metadata, token).ConfigureAwait(false) ||
            await ReadIdentity(GitId, item.Source, "", token).ConfigureAwait(false) != identity ||
            await ReadIdentity(GitId, item.Source, "machine", token).ConfigureAwait(false) != identity ||
            !await ClientMatches(clientVersion, token).ConfigureAwait(false) ||
            MachineInnoCopy(GitLocal) != copy || !GitCopyMatches(identity, copy) || readSid() != sid) return null;
        return binding;
    }
}
