using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed record AmdRelease(string Revision, string Platform, int Build, DateTimeOffset CheckedAt);

internal sealed record AmdBundleTarget(string Key, string DeviceId, string HardwareId, string Installed,
    string Target, string InfName, string InfHash, string TargetInfHash);

internal sealed record AmdBundlePlan(string Revision, string Source, DateTimeOffset CheckedAt,
    IReadOnlyList<AmdBundleTarget> Targets)
{
    // No dispatch path or runtime switch. This is a comparison of one specific bundle.
    internal bool CanInstall => false;
}

internal sealed record AmdReadiness(string ApprovedPath, string CurrentPath, string Sha256, bool SignatureValid,
    bool CatalogsValid, bool Consent, bool EulaAccepted, bool BackupVerified, bool RestorePointVerified,
    bool RebootPending, bool AcPower, bool UacGranted, bool OtherComponentsExcluded, bool IdentityRechecked);

internal sealed record AmdReadback(string Key, string DeviceId, string HardwareId, string Version,
    string InfHash, bool Signed, bool Healthy, bool CatalogValid, bool ProvisioningVerified);

internal enum AmdReadbackState { Unverified, Partial, Verified }

[Flags]
internal enum AmdBlocker
{
    Contract = 1, Scope = 2, Stale = 4, Image = 8, Catalogs = 16, Consent = 32, Backup = 64,
    Restore = 128, Restart = 256, Power = 512, Elevation = 1024, Identity = 2048
}

internal static class AmdBundleGate
{
    internal const string Notes = "https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-8-11-26-148.html";
    internal const string Revision = "8.11.26.148";
    internal const string FileName = "amd_chipset_software_" + Revision + ".exe";
    internal const string Sha256 = "0283908061C66544757E3D395AB6BE1A4509DEF6529BD28DDBE79430D5DFEE65";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private const string Signer = "CN=Advanced Micro Devices, O=Advanced Micro Devices, S=California, C=US";
    private sealed record Rule(string Key, string Hardware, string Previous, string Target);
    private static readonly Rule[] Rules =
    [
        new("amdpsp", @"PCI\VEN_1022&DEV_1649&SUBSYS_7E161462&REV_00", "5.44.0.0", "5.53.0.0"),
        new("amdppkg", @"ACPI\AMDI0052", "8.0.0.62", "8.0.0.66")
    ];

    internal static bool Fresh(DateTimeOffset checkedAt, DateTimeOffset now) =>
        checkedAt <= now && now - checkedAt < Lifetime;

    // The local profile pins the board, CPU, OS, signed active INF and revision.
    // The separate online observation must describe both targets in the same response.
    internal static AmdBundlePlan? Prepare(HardwareScanResult scan, DateTimeOffset now)
    {
        if (scan.Chipset is not { } profile || profile.Rows.Any(r=>r.NeedsRestart)) return null;
        AmdRelease? release = null;
        var targets = new List<AmdBundleTarget>();
        foreach (var rule in Rules)
        {
            if (profile.Rows.Where(r=>r.Key==rule.Key).ToArray() is not [var local] ||
                local.Count!=1 || local.Installed!=rule.Previous || local.Reference!=rule.Target ||
                scan.Drivers.Where(d=>Same.Equals(d.InfName,local.InfName)).ToArray() is not [var device] ||
                device.ProfileKey!="chipset" || device.Assessment!=DriverAssessment.Candidate ||
                device.IsProblem || device.DeviceErrorCode!=0 || !device.IsSigned || device.HasUpdate ||
                !Same.Equals(device.DriverService,rule.Key) || device.InstalledVersion!=local.Installed ||
                !device.HardwareIds.Contains(rule.Hardware, Same) ||
                scan.Online.Where(x=>x.Source=="AMD Chipset" && Same.Equals(x.DeviceId,device.DeviceId))
                    .ToArray() is not [var finding] ||
                finding.State!=OnlineState.Candidate || finding.Version!=rule.Target || finding.Url!=Notes ||
                finding.Released!=new DateOnly(2026,12,3) ||
                finding.ChipsetRelease is not { Revision:Revision, Platform:"X670E", Build:26320 } fact ||
                (release!=null && release!=fact) || !Fresh(fact.CheckedAt,now) ||
                AmdChipsetPackage.InfHash(rule.Key) is not string original ||
                AmdChipsetPackage.TargetInfHash(rule.Key) is not string expected)
                return null;
            release = fact;
            targets.Add(new(rule.Key,device.DeviceId,rule.Hardware,local.Installed,rule.Target,
                local.InfName,original,expected));
        }
        var plan = new AmdBundlePlan(Revision,Notes,release!.CheckedAt,targets.AsReadOnly());
        return ValidScope(plan) ? plan : null;
    }

    private static bool ValidScope(AmdBundlePlan plan)
    {
        if (plan.Revision!=Revision || plan.Source!=Notes || plan.Targets.Count!=Rules.Length ||
            plan.Targets.Select(t=>t.InfName).Distinct(Same).Count()!=Rules.Length) return false;
        foreach (var rule in Rules)
        {
            if (plan.Targets.Where(t=>t.Key==rule.Key).ToArray() is not [var target] ||
                !Same.Equals(target.HardwareId,rule.Hardware) ||
                !Regex.IsMatch(target.DeviceId,@"\A"+Regex.Escape(rule.Hardware)+@"\\[^\\\p{C}]{1,256}\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                !Regex.IsMatch(target.InfName,@"\Aoem[0-9]{1,10}\.inf\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                target.Installed!=rule.Previous || target.Target!=rule.Target ||
                target.InfHash!=AmdChipsetPackage.InfHash(rule.Key) ||
                target.TargetInfHash!=AmdChipsetPackage.TargetInfHash(rule.Key)) return false;
        }
        return true;
    }

    private static bool Canonical(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length>512 || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
            path[3..].IndexOfAny([':', '/', '*', '?', '"', '<', '>', '|'])>=0 || path.Any(char.IsControl) ||
            !Same.Equals(Path.GetFileName(path),FileName) ||
            path.Split('\\').Any(p=>p.Length==0 || p.EndsWith('.') || p.EndsWith(' '))) return false;
        return Path.GetFullPath(path)==path;
    }

    // A user-selected file is read in place. Never launch, extract, copy or register it.
    internal static bool CheckImage(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Canonical(path) || new DriveInfo(path[..3]).DriveType!=DriveType.Fixed) return false;
            using var pins = new StorageDirectoryPins();
            pins.Pin(Path.GetDirectoryName(path)!,create:false);
            using var file = AmdChipsetPackage.Open(path);
            if (file.Length!=82193808) return false;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128*1024];
            int count;
            while ((count=file.Read(buffer))>0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,count);
            }
            if (Convert.ToHexString(hash.GetHashAndReset())!=Sha256) return false;
            file.Position = 0;
            OfficialExeTrust.ValidateImage(file);
            token.ThrowIfCancellationRequested();
            return OfficialExeTrust.VerifiedSubject(file)==Signer && !token.IsCancellationRequested;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            CryptographicException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        { return false; }
    }

    // Design contract exercised by the test double. No production process adapter exists.
    internal static AmdBlocker Blockers(AmdBundlePlan plan, AmdReadiness state, DateTimeOffset now)
    {
        var result = AmdBlocker.Contract;
        if (!ValidScope(plan) || !state.OtherComponentsExcluded) result |= AmdBlocker.Scope;
        if (!Fresh(plan.CheckedAt,now)) result |= AmdBlocker.Stale;
        if (state.ApprovedPath!=state.CurrentPath || !Canonical(state.CurrentPath) ||
            state.Sha256!=Sha256 || !state.SignatureValid) result |= AmdBlocker.Image;
        if (!state.CatalogsValid) result |= AmdBlocker.Catalogs;
        if (!state.Consent || !state.EulaAccepted) result |= AmdBlocker.Consent;
        if (!state.BackupVerified) result |= AmdBlocker.Backup;
        if (!state.RestorePointVerified) result |= AmdBlocker.Restore;
        if (state.RebootPending) result |= AmdBlocker.Restart;
        if (!state.AcPower) result |= AmdBlocker.Power;
        if (!state.UacGranted) result |= AmdBlocker.Elevation;
        if (!state.IdentityRechecked) result |= AmdBlocker.Identity;
        return result;
    }

    internal static AmdReadbackState Readback(AmdBundlePlan plan, IReadOnlyList<AmdReadback> rows)
    {
        if (!ValidScope(plan) || rows.Count>plan.Targets.Count ||
            rows.Any(r=>!plan.Targets.Any(t=>t.Key==r.Key))) return AmdReadbackState.Unverified;
        int confirmed = plan.Targets.Count(t =>
            rows.Where(r=>r.Key==t.Key).ToArray() is [var row] &&
            Same.Equals(t.DeviceId,row.DeviceId) && Same.Equals(t.HardwareId,row.HardwareId) &&
            t.Target==row.Version && t.TargetInfHash==row.InfHash && row.Signed && row.Healthy &&
            row.CatalogValid && (t.Key!="amdppkg" || row.ProvisioningVerified));
        return confirmed==plan.Targets.Count ? AmdReadbackState.Verified :
            confirmed>0 ? AmdReadbackState.Partial : AmdReadbackState.Unverified;
    }
}
