using System.Text.Json;
using System.Text.Json.Serialization;
using UpdateCenter.Contracts;
using UpdateCenter.Core;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// Local SessionHelper pipe only. No plan, proof or authorization is accepted from a LAN request.
public static class SessionUpdateBridge
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Proof(string Target, WinGetScopeBinding? Binding, WinGetVerificationBinding? Verification,
        string? Identity, string? Manifest, string? Source, string NameSuffix, string PublisherSuffix);

    public static Task<List<UpdateItem>?> ReceiveAsync(Stream pipe, CancellationToken token) =>
        ReceiveAsync(pipe, (request, evidence, ct) => new HeadlessScanService().ScanAsync(request, ct, evidence), token);

    internal static async Task<List<UpdateItem>?> ReceiveAsync(Stream pipe,
        Func<ScanRequest, Dictionary<string, JsonElement>, CancellationToken, Task<ScanResult>> scan,
        CancellationToken token)
    {
        var request = await PipeJsonProtocol.ReadAsync<SessionHelperRequest>(pipe, token);
        if (request.Command == SessionEvidence.ScanCommand)
        {
            var evidence = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var result = await scan(request.Scan ?? new ScanRequest(), evidence, token);
            await PipeJsonProtocol.WriteAsync(pipe, new SessionHelperResponse
            {
                IsFinal = true,
                Success = true,
                ScanResult = result,
                Message = "Scansione locale completata."
            }, token);
            // Separate bounded frame keeps evidence outside the public scan and its size budget.
            await PipeJsonProtocol.WriteAsync(pipe, evidence, token);
            return null;
        }

        if (request.Updates.Count is 0 or > AgentProtocol.MaximumUpdateItems) throw Invalid();
        var count = request.Updates.Count(SessionEvidence.IsPackage);
        if (count == 0)
        {
            if (request.Command != SessionHelperCommands.Install) throw Invalid();
            return Restore(request.Updates, new());
        }
        if (request.Command != SessionEvidence.InstallCommand) throw Invalid();
        var proofs = await PipeJsonProtocol.ReadAsync<Dictionary<string, JsonElement>>(pipe, token);
        return Restore(request.Updates, proofs);
    }

    internal static RemoteUpdateItem Project(UpdateItem original, Dictionary<string, JsonElement> evidence)
    {
        var item = HeadlessScanService.Map(original);
        if (!item.CanInstall || !SessionEvidence.IsPackage(item)) return item;
        // Never attach evidence to a truncated target or synthesize it from a later scan.
        if (item.Id != original.Id ||
            item.InstalledVersion != original.InstalledVersion || item.AvailableVersion != original.AvailableVersion ||
            item.Source != original.Source || item.PackageOperation != original.PackageOperation ||
            item.WinGetClientVersion != original.WinGetClientVersion || !Valid(original))
            return HeadlessScanService.Map(original, missingEvidence: true);

        // The public fields stay capped. Retain any omitted text for the original local consent plan.
        var key = SessionEvidence.Key(item);
        evidence.Add(key, JsonSerializer.SerializeToElement(new Proof(key, original.WinGetBinding,
            original.WinGetVerification, original.UnboundIdentitySha256, original.UnboundManifestSha256,
            original.WinGetSourceSha256, original.Name[item.Name.Length..], original.Publisher[item.Publisher.Length..])));
        return item;
    }

    internal static List<UpdateItem> Restore(IReadOnlyList<RemoteUpdateItem> selected,
        Dictionary<string, JsonElement> proofs)
    {
        var updates = new List<UpdateItem>(selected.Count);
        foreach (var remote in selected)
        {
            if (!remote.CanInstall || remote.DriverInstallMode == DriverInstallModes.OfficialInfPackage ||
                !(remote.Kind == "Driver" || SessionEvidence.IsPackage(remote))) throw Invalid();
            if (remote.Kind == "Driver")
            {
                updates.Add(MapUpdate(remote));
                continue;
            }
            var key = SessionEvidence.Key(remote);
            if (!proofs.Remove(key, out var element) || element.Deserialize<Proof>() is not { } proof ||
                proof.Target != key || proof.NameSuffix is null || proof.PublisherSuffix is null) throw Invalid();
            var update = MapUpdate(remote, proof.NameSuffix, proof.PublisherSuffix);
            update.WinGetBinding = proof.Binding;
            update.WinGetVerification = proof.Verification;
            update.UnboundIdentitySha256 = proof.Identity;
            update.UnboundManifestSha256 = proof.Manifest;
            update.WinGetSourceSha256 = proof.Source;
            if (HeadlessScanService.LimitLabel(update.Name) != remote.Name ||
                HeadlessScanService.LimitLabel(update.Publisher) != remote.Publisher || !Valid(update)) throw Invalid();
            updates.Add(update);
        }
        if (proofs.Count != 0) throw Invalid();
        return updates;
    }

    internal static bool RequiresLocalUser(UpdateItem item) =>
        item.WinGetBinding?.VersionedNsis is not null ||
        item.WinGetBinding?.BurnChain is not null ||
        item.WinGetBinding?.CompanionMsi is not null || item.WinGetBinding?.UserMsi is not null ||
        WinGetScopeGuard.MachineInnoDirectory(item.Id, item.WinGetBinding) is not null ||
        item.Id == "Microsoft.GameInput" && item.WinGetBinding?.MsiMajorUpgrade is not null ||
        item.WinGetBinding is { UseNullsoftScopeSwitch: true, IsAlternative: false } ||
        item.WinGetBinding?.PythonBurnTransition is { ProviderKey: "CPython-3.12" };

    private static bool Valid(UpdateItem item)
    {
        if (item.PackageOperation != PackageOperations.Upgrade ||
            item.WinGetBinding is null && item.WinGetVerification is null && item.UnboundIdentitySha256 is null ||
            item.UnboundManifestSha256 is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) ||
            RequiresLocalUser(item) ||
            item.WinGetBinding is { CopySelection: not null } or { Portable: not null } or { IsAlternative: true }
                or { InstallerType: "msix" } or { Safety: "RemovesPreviousVersion" }) return false;
        try
        {
            // Same structural checks as the runner, including ValidateTarget. No provider or consent involved.
            _ = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [ElevatedUpdateRunner.ToPlanItem(item)] }, false);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    private static InvalidDataException Invalid() =>
        new("Prove locali mancanti o non valide. Ripeti la scansione sul PC gestito.");

    internal static UpdateItem MapUpdate(RemoteUpdateItem item, string nameSuffix = "", string publisherSuffix = "")
    {
        if (!Enum.TryParse<UpdateKind>(item.Kind, ignoreCase: true, out var kind))
            throw new InvalidDataException($"Tipo aggiornamento non valido: {item.Kind}.");
        return new UpdateItem
        {
            Id = item.Id,
            Name = item.Name + nameSuffix,
            Kind = kind,
            Publisher = item.Publisher + publisherSuffix,
            InstalledVersion = item.InstalledVersion,
            AvailableVersion = item.AvailableVersion,
            Source = item.Source,
            PackageOperation = item.PackageOperation,
            WinGetClientVersion = item.WinGetClientVersion,
            CanInstall = item.CanInstall && item.DriverInstallMode != DriverInstallModes.OfficialInfPackage,
            RequiresRestart = item.RequiresRestart,
            RequiresRiskConfirmation = item.RequiresRiskConfirmation,
            HasUnverifiedInstallerMetadata = item.HasUnverifiedInstallerMetadata,
            WindowsUpdateId = item.WindowsUpdateId,
            WindowsUpdateRevision = item.WindowsUpdateRevision,
            WindowsUpdateServerSelection = item.WindowsUpdateServerSelection,
            WindowsUpdateServiceId = item.WindowsUpdateServiceId,
            DriverInstallMode = item.DriverInstallMode,
            OfficialReleasePageUrl = item.OfficialReleasePageUrl,
            OfficialDownloadUrl = item.OfficialDownloadUrl,
            ExpectedSha256 = item.ExpectedSha256,
            ExpectedSignerSubjects = item.ExpectedSignerSubjects.ToList(),
            DriverPackageType = item.DriverPackageType,
            CompatibleHardwareIds = item.CompatibleHardwareIds.ToList()
        };
    }
}
