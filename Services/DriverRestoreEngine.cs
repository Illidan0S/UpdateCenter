using System.ComponentModel;
using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

internal sealed record DriverRestoreResult(bool Verified, bool RestartRequired, string Message);

internal static class DriverRestoreEngine
{
    private sealed class RestartPending() : InvalidOperationException(Text(
        "La scheda richiede un riavvio. Verifica lo stato dopo il riavvio prima di procedere.",
        "The adapter requires a restart. Check its status after restarting before proceeding."));

    private static void CheckRestart(DriverInventoryItem? device)
    {
        if (device?.DeviceErrorCode == 14) throw new RestartPending();
    }

    // The caller holds the verified package lease through staging, binding and readback.
    internal static DriverRestoreResult Restore(DriverBackupLease backup, string observedVersion, CancellationToken token) =>
        Run(backup.Info, observedVersion, token,
            ct => new HardwareInventoryService().ScanAsync(ct).GetAwaiter().GetResult().Instances,
            OfficialDriverPackageService.ReadActiveInfSha256,
            (staged, beforeBind) => DriverRestoreNative.Apply(backup.InfPath, backup.Info.InfSha256, backup.Info.DeviceId,
                backup.Info.Version, staged, beforeBind, token),
            device =>
            {
                DriverExtensionGuard.RequireClear(device, token);
                if (!WpfRunnerConsent.HasInteractiveSession()) throw new InvalidDataException();
            }, id => DriverNetworkGuard.TargetLink(id, CancellationToken.None));

    internal static DriverRestoreResult Run(DriverBackupInfo info, string observedVersion, CancellationToken token,
        Func<CancellationToken, IReadOnlyList<DriverInventoryItem>> inventory,
        Func<string, string?> readDigest, Func<Action<string>, Action, bool> install,
        Action<DriverInventoryItem> requireClear, Func<string,bool?> link)
    {
        string? published = null;
        DriverRestoreResult Blocked(string? reason = null) => new(false, false,
            IntelDriverReport.Staging(published) + " " + (reason ?? Text(
                "Ripristino interrotto. Verifica dispositivo, versione e copia di sicurezza.",
                "Recovery stopped. Check the device, version and backup.")));
        bool reboot;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!VersionValid(info.Version) || !VersionValid(info.TargetVersion) ||
                DriverVersionComparer.Compare(info.TargetVersion, info.Version) <= 0 ||
                !IntelDriverReport.Published(info.InfName) || info.InfSha256 is not { Length: 64 } ||
                !info.InfSha256.All(char.IsAsciiHexDigit) || !NetworkName(info.DeviceName))
                return Blocked();
            var device = Identify(info, inventory(token));
            CheckRestart(device);
            if (device == null || !Same(device.InstalledVersion, observedVersion)) return Blocked();
            if (Same(observedVersion, info.Version)) return Report(info, device, null, false, readDigest, link);
            if (!Target(info, device, readDigest)) return Blocked();
            requireClear(device);
            token.ThrowIfCancellationRequested();
            reboot = install(name => published = name, () =>
            {
                token.ThrowIfCancellationRequested();
                var current = Identify(info, inventory(token));
                CheckRestart(current);
                if (!IntelDriverReport.Published(published) || current == null ||
                    !Same(current.InfName, device.InfName) || !Target(info, current, readDigest))
                    throw new InvalidDataException();
                requireClear(current);
                token.ThrowIfCancellationRequested();
            });
        }
        catch (RestartPending pending)
        {
            return Blocked(pending.Message) with { RestartRequired = true };
        }
        catch (OperationCanceledException)
        {
            return Blocked(Text("Ripristino annullato.", "Recovery cancelled."));
        }
        catch (Win32Exception error)
        {
            return Blocked(Text($"Windows non ha completato il ripristino (0x{error.NativeErrorCode:X8}).",
                $"Windows could not complete recovery (0x{error.NativeErrorCode:X8})."));
        }
        catch (InvalidOperationException ex) { return Blocked(ex.Message); }
        catch (Exception) { return Blocked(); }

        // Cancellation cannot undo the native operation. One passive readback only.
        DriverInventoryItem? active = null;
        try { active = Identify(info, inventory(CancellationToken.None)); }
        catch { }
        return Report(info, active, published, reboot, readDigest, link);
    }

    private static DriverRestoreResult Report(DriverBackupInfo info, DriverInventoryItem? device, string? published,
        bool reboot, Func<string,string?> readDigest, Func<string,bool?> link)
    {
        var proof = IntelDriverReport.Observe(device, published, info.Version, info.InfSha256, reboot, readDigest, link, info.Provider);
        return new(proof.Verified, proof.Status == UpdateVerificationStatuses.PendingRestart, proof.Message);
    }

    internal static string Observe(DriverBackupInfo info, IReadOnlyList<DriverInventoryItem> inventory,
        Func<string, string?> readDigest)
    {
        var device = Identify(info, inventory);
        CheckRestart(device);
        if (device != null && Same(device.Provider, info.Provider) &&
            (Same(device.InstalledVersion, info.Version) && device.DeviceErrorCode == 0 &&
                Same(readDigest(device.InfName), info.InfSha256) || Target(info, device, readDigest)))
            return device.InstalledVersion;
        throw new InvalidOperationException(Text(
            "Dispositivo o driver attivo non corrispondente al backup. Verifica in Gestione dispositivi.",
            "The device or active driver does not match the backup. Check Device Manager."));
    }

    private static bool Target(DriverBackupInfo info, DriverInventoryItem device, Func<string, string?> readDigest)
    {
        var expected = info.TargetVersion switch
        {
            RealtekEthernetProfile.Version when info.MatchesRealtek => RealtekEthernetProfile.InfHash,
            "24.90.0.3" when IntelWifiInf.IsTarget(info.HardwareId) => IntelWifiProfile.ActiveInfHash,
            IntelWiredRelease.Version when !info.Realtek => IntelWiredRelease.InfHash,
            _ => null
        };
        return expected != null && Same(device.Provider, info.Provider) && Same(device.InstalledVersion, info.TargetVersion) &&
            Same(readDigest(device.InfName), expected);
    }

    private static DriverInventoryItem? Identify(DriverBackupInfo info, IReadOnlyList<DriverInventoryItem> inventory)
    {
        // A signed but malfunctioning adapter may need recovery. Missing PnP
        // evidence, a disconnected device or an unrelated driver cannot qualify.
        if (info.Realtek && !info.MatchesRealtek) return null;
        var matches = info.Realtek ? RealtekEthernetProfile.Targets(inventory) :
            OfficialDriverIdentity.Targets(inventory, info.HardwareId);
        if (matches is not [var device] ||
            device.Quantity != 1 || !Same(device.DeviceId, info.DeviceId) || !Same(device.DeviceClass, "Net") ||
            !NetworkName(device.DeviceName) || device.IsProcessorOrChipset || !device.IsSigned ||
            !IntelDriverReport.Published(device.InfName) || device.DeviceErrorCode is null or 45 or < 0)
            return null;
        return device;
    }

    private static bool NetworkName(string name) => !string.IsNullOrWhiteSpace(name) &&
        !name.Contains("firmware", StringComparison.OrdinalIgnoreCase) && !name.Contains("BIOS", StringComparison.OrdinalIgnoreCase);
}
