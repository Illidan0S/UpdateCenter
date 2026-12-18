using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetSuppressionTests
{
    private const string Latest = "4.0.2.263060742";
    private const string Alternative = "3.7.9";
    internal static WinGetVerificationBinding AudacityVerification() => new(
        @"ARP\Machine\X64\Audacity_is1", @"ARP\Machine\X64\Audacity_is1", "machine",
        "x64", "S-1-5-21-123", new string('A', 64), "3.7.8", Latest);

    private static UpdateItem Proposal(string target, WinGetScopeBinding binding, string source = "winget") => new()
    {
        Id = "Audacity.Audacity", Kind = UpdateKind.Software, Name = "Audacity", Source = source,
        InstalledVersion = "3.7.8", AvailableVersion = target, WinGetBinding = binding, CanInstall = true
    };

    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot())
            throw new InvalidOperationException("Production data root selected");
        AppPaths.EnsureCreated();
        var path = AppPaths.WinGetApplicabilityFile;
        Check(!File.Exists(path) && WinGetApplicabilityStore.ReadForScan().Count == 0 && !File.Exists(path),
            "An absent refusal file must not be created by a scan");
        var evidence = AudacityVerification();
        var binding = new WinGetScopeBinding(evidence.Scope, evidence.OldLocalId, evidence.AccountSid,
            "v1.29.380", evidence.ManifestSha256, "inno", evidence.Architecture, "Safe");
        var latest = Proposal(Latest, binding);
        var sibling = Proposal(Latest, binding with { Scope = "user", LocalId = @"ARP\User\X64\Audacity_is1" });
        var alternative = Proposal(Alternative, binding with { ManifestSha256 = new string('B', 64) });
        // A genuine pre-upgrade file. Reading it must not change or discard the historical entry.
        var legacy = $$"""[{"PackageId":"Audacity.Audacity","InstalledVersion":"3.7.8","AvailableVersion":"{{Latest}}","RecordedUtc":"{{DateTime.UtcNow:O}}"}]""";
        File.WriteAllText(AppPaths.WinGetApplicabilityFile, legacy);
        Check(WinGetApplicabilityStore.ExcludeSuppressed([latest, sibling, alternative]).Count == 3,
            "A legacy exclusion hid newly evaluated evidence");
        Check(File.ReadAllText(AppPaths.WinGetApplicabilityFile) == legacy, "Scan rewrote a legacy exclusion");
        // A missing destination can still have a recoverable, committed M2 snapshot.
        var stage = JsonStorage.StagePath(path, File.ReadAllBytes(path));
        File.WriteAllText(stage, "[]");
        File.Move(path, Path.ChangeExtension(stage, "bak"));
        Check(WinGetApplicabilityStore.ReadForScan().Single().PackageId == latest.Id &&
              File.ReadAllText(path) == legacy, "A missing destination bypassed recovery or promoted staging");
        WinGetApplicabilityStore.RecordNotApplicable(ElevatedUpdateRunner.ToPlanItem(latest));
        var changedManifest = Proposal(Latest, binding with { ManifestSha256 = new string('C', 64) });
        var changedClient = Proposal(Latest, binding with { ClientVersion = "v1.30.310" });
        var changedRegistration = Proposal(Latest, binding with { RegisteredInstallerCategory = "msi" });
        var otherSource = Proposal(Latest, binding, "another-source");
        UpdateItem[] candidates = [latest, sibling, alternative, changedManifest, changedClient, changedRegistration, otherSource];
        Check(WinGetApplicabilityStore.ExcludeSuppressed(candidates).SequenceEqual(candidates.Skip(1)),
            "Rejection matched a changed copy, source, target, client, installer or manifest");
        Check(WinGetApplicabilityStore.ExcludeSuppressed([Proposal(Latest, binding with { IsAlternative = true })]).Count == 0,
            "Catalog rank alone invalidated an exact refusal");
        WinGetApplicabilityStore.RecordNotApplicable(ElevatedUpdateRunner.ToPlanItem(sibling));
        WinGetApplicabilityStore.RecordNotApplicable(ElevatedUpdateRunner.ToPlanItem(alternative));
        WinGetApplicabilityStore.RecordNotApplicable(ElevatedUpdateRunner.ToPlanItem(latest));
        Check(WinGetApplicabilityStore.ExcludeSuppressed([latest, sibling, alternative]).Count == 0,
            "Recording another genuine rejection removed an existing rejection");
        var entries = WinGetApplicabilityStore.ReadForScan();
        Check(entries.Count == 4, "Refusals were duplicated or the historical row was erased");
        var choice = new WinGetCopyChoice(latest.Name, latest.InstalledVersion, binding.Scope,
            binding.Architecture, binding.LocalId, "") { AvailableVersion = Latest, ObservedBinding = binding };
        var alternativeChoice = choice with { AvailableVersion = "3.7.10", ObservedBinding = binding with { ManifestSha256 = new string('D', 64) } };
        var group = Proposal("5.0", binding);
        group.WinGetBinding = null;
        group.CopyChoices = [choice, alternativeChoice];
        Check(!WinGetApplicabilityStore.IsSuppressed(entries, group) &&
            WinGetApplicabilityStore.IsChoiceSuppressed(entries, group, choice) &&
            !WinGetApplicabilityStore.IsChoiceSuppressed(entries, group, alternativeChoice),
            "A rejection incorrectly applied to the group or to a different copy destination");
        var unfocused = ElevatedUpdateRunner.ToPlanItem(latest);
        unfocused.WinGetBinding = null;
        Check(!WinGetApplicabilityStore.RecordNotApplicable(unfocused) && WinGetApplicabilityStore.ReadForScan().Count == 4,
            "An unbound refusal created a package-wide exclusion");
        var historical = WinGetApplicabilityStore.ReadForScan()
            .Single(e => WinGetApplicabilityStore.Matches(e, latest));
        historical.RecordedUtc = DateTime.UtcNow.AddYears(-1);
        var otherRows = Enumerable.Range(0, 513).Select(i => new WinGetApplicabilitySuppression
        {
            PackageId = "Fixture.App" + i, AvailableVersion = "5.0", RecordedUtc = DateTime.UtcNow
        });
        JsonStorage.WriteAtomic(AppPaths.WinGetApplicabilityFile, otherRows.Append(historical).ToList());
        WinGetApplicabilityStore.RecordNotApplicable(ElevatedUpdateRunner.ToPlanItem(alternative));
        Check(WinGetApplicabilityStore.ExcludeSuppressed([latest]).Count == 0,
            "An unchanged exact refusal expired or was displaced by unrelated entries");
        Console.WriteLine("PASS scoped WinGet exclusions, migration, fallback targets and copy choices");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
