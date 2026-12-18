using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

// Input is the original Coverage/_output directory, never AppPaths or the live catalog.
// No shell, installers, native guard, hardware providers, or HTTP fallback are reachable here.
internal static class M1HistoricalTests
{
    private const string OffersHash = "056ACA130CCF6CADF589456B7761F040C0978D2B0469C2D76D96CFAE307FE27C";
    private sealed record MsiCapture(string PayloadSha256);
    private sealed record Copy(string LocalId, string Scope, string Architecture, string InstalledVersion,
        string AvailableVersion, bool Eligible, bool? PreflightAdmitted);
    private sealed record Receipt(string Id, string InstalledVersion, string AvailableVersion, bool CanInstall,
        bool IsSelected, bool RequiresRiskConfirmation, bool? PreflightAdmitted, bool? SimulatedDispatch,
        MsiCapture? InspectedMsi, Copy[] CopyChoices);
    private sealed record Report(string FrozenOffersSha256, int Installations, Receipt[] Items);
    private sealed record Reply(int ExitCode, string StandardOutput);

    internal static async Task RunAsync(string archive)
    {
        var root = Path.GetFullPath(archive);
        var audit = Path.Combine(root, "phase3-audit");
        var offers = ReadPinned(Path.Combine(root, "coverage", "offers-before-20261123.txt"), OffersHash);
        var expected = ReadReport("phase4-independent-normal-20261123-222503072.json",
            "E3511271A1583800942350A70F1FD1C07B94AE8914B29DF5CE4CC82C131AADE1");
        CompareReceipts(expected, ReadReport("phase4-final-cold429-20261123-222400710.json",
            "C1701ED8F607908FE5D06A801EE2F9A5FC1D509A45F88F19D94B223E758E9B78"));
        CompareReceipts(expected, ReadReport("phase4-independent-warm429-20261123-222510000.json",
            "819D197FB6B47FAE15A55FE066B8CAB67580C392A3A2D0D89C7B9C2DA631314E"));
        Check(expected.Length == 43 && expected.Count(x => x.CanInstall) == 28 &&
            expected.Count(x => x.InspectedMsi is not null) == 4 &&
            expected.Count(x => x.IsSelected) == 23 && expected.Count(x => x.RequiresRiskConfirmation) == 5 &&
            expected.All(x => x.PreflightAdmitted == (x.CanInstall ? true : null) &&
                x.SimulatedDispatch == x.PreflightAdmitted), "Inconsistent historical receipts.");
        Check(expected.Sum(x => x.CopyChoices.Length) == 6 &&
            expected.SelectMany(x => x.CopyChoices).All(x => !x.Eligible && x.PreflightAdmitted == false),
            "An archived copy was eligible or admitted after choice.");
        RejectSwappedAdmissions(expected);
        Console.WriteLine("PASS CompareReceipts");

        var replies = ReadReplies(audit);
        string ReplyText(params string[] args)
        {
            var key = Digest(JsonSerializer.SerializeToUtf8Bytes(args));
            if (!replies.TryGetValue(key, out var r)) throw new FileNotFoundException("Missing archived CLI reply: " + key);
            Check(r.ExitCode == 0, "CLI capture failed: " + key);
            return r.StandardOutput;
        }
        Check(ReplyText("--version").Trim() == "v1.30.310", "Unexpected captured client.");
        var inventory = WinGetService.ParsePackageRows(ReplyText("list", "--accept-source-agreements",
            "--disable-interactivity", "--nowarn"));
        var detected = WinGetService.FilterVerifiedInstalledCandidates(WinGetService.ParseUpgradeTable(offers), inventory)
            .ToDictionary(x => x.Id, StringComparer.Ordinal);
        Check(detected.Count == expected.Length && expected.All(x => detected.TryGetValue(x.Id, out var item) &&
            item.Source == "winget" && item.InstalledVersion == x.InstalledVersion), "Offer or installed identity changed.");
        Console.WriteLine("PASS DetectArchivedOffers");

        // For alternatives, verify the recorded target against the original list of versions.
        // This exercises ordering, not the missing local proof or pin-dependent admission.
        var manifests = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashes = new StringBuilder();
        var alternatives = 0;
        foreach (var row in expected)
        {
            var item = detected[row.Id];
            if (item.AvailableVersion != row.AvailableVersion)
            {
                var versions = ReplyText("show", "--id", row.Id, "--exact", "--source", "winget",
                    "--versions", "--disable-interactivity", "--nowarn");
                Check(WinGetService.AlternativeVersions(versions, row.Id, item.InstalledVersion,
                    item.AvailableVersion).Contains(row.AvailableVersion), "Alternative not in range: " + row.Id);
                alternatives++;
            }
            var path = Path.Combine(root, "phase2-manifests-ff412b1", "manifests",
                char.ToLowerInvariant(row.Id[0]).ToString(), row.Id.Replace('.', Path.DirectorySeparatorChar),
                row.AvailableVersion, row.Id + ".installer.yaml");
            var bytes = File.ReadAllBytes(path);
            hashes.Append(Digest(bytes));
            manifests.Add(row.Id, Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        Check(alternatives == 2 && Digest(Encoding.ASCII.GetBytes(hashes.ToString())) ==
            "4544CD142231257E934F17C6DBAF959BBF41C73E9720C876DF4E9B78D30854C7", "Manifest corpus or alternative count changed.");
        Console.WriteLine("PASS ArchivedAlternativeVersions");

        var evidence = new Dictionary<string, string>();
        foreach (var row in expected)
        {
            var item = detected[row.Id];
            // Never fabricate a SID, ARP registration or file proof from the expected decision.
            var identity = item.HasCopyChoices ? null : WinGetScopeGuard.ParseIdentity(
                ReplyText("list", "--id", row.Id, "--exact", "--source", "winget", "--details",
                    "--disable-interactivity", "--nowarn"), row.Id, allowMsix: true);
            evidence.Add(row.Id, CheckArchivedGuards(row, item, identity, manifests[row.Id]));
        }
        Console.WriteLine("PASS CheckArchivedGuards");

        // Admission and risk are recorded INPUTS to the UI test, never a new admission result.
        await InitialSelectionTests.OnDispatcherAsync(() => ReplayInitialSelection(expected));
        Console.WriteLine("PASS ReplayInitialSelection");
        Console.WriteLine("MATRIX\tId\tInstalled\tOffered\tTarget\tDetection\tRecordedAdmission\tRecordedSelected\tRecordedRiskConsentRequired\tRecordedPreflight\tRecordedSimulatedDispatch\tPartialGuard\tSelectionFromReceipt\tAdmissionReplay\tConsentGranted\tPreflightReplay\tDispatchReplay\tFinalVerification");
        foreach (var row in expected)
            Console.WriteLine(string.Join('\t', "ROW", row.Id, row.InstalledVersion, detected[row.Id].AvailableVersion,
                row.AvailableVersion, "PASS", row.CanInstall, row.IsSelected, row.RequiresRiskConfirmation,
                row.PreflightAdmitted?.ToString() ?? "N/A", row.SimulatedDispatch?.ToString() ?? "N/A",
                evidence[row.Id], "PASS", "BLOCKED", "NOT TESTED", row.CanInstall ? "BLOCKED" : "N/A",
                row.CanInstall ? "BLOCKED" : "N/A", "NOT TESTED"));
        Console.WriteLine("COPIES\tId\tCopy\tScope\tArchitecture\tInstalled\tTarget\tRecordedEligible\tRecordedPreflight\tBindingReplay");
        foreach (var row in expected)
            for (var i = 0; i < row.CopyChoices.Length; i++)
            {
                var copy = row.CopyChoices[i];
                Console.WriteLine(string.Join('\t', "COPY", row.Id, i + 1, copy.Scope, copy.Architecture,
                    copy.InstalledVersion, copy.AvailableVersion, copy.Eligible, copy.PreflightAdmitted, "BLOCKED"));
            }
        Console.WriteLine("BLOCKED Full historical replay: no frozen local registration, account and file evidence. No live fallback.");

        Receipt[] ReadReport(string name, string hash)
        {
            var report = JsonSerializer.Deserialize<Report>(ReadPinned(Path.Combine(audit, name), hash))!;
            Check(report.FrozenOffersSha256 == OffersHash && report.Installations == 0, "Not a frozen simulation.");
            return report.Items;
        }
    }

    private static Dictionary<string, Reply> ReadReplies(string audit)
    {
        var index = ReadPinned(Path.Combine(audit, "commands.tsv"),
            "D87B0453D249E2904FA1EC89E3F40B900F89A712491FBB3BF58A899F8D4FE944");
        var replies = new Dictionary<string, Reply>();
        var hashes = new StringBuilder();
        foreach (var line in index.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\t');
            Check(fields.Length == 3 && Digest(Encoding.UTF8.GetBytes(fields[2])) == fields[0], "CLI key mismatch.");
            var bytes = File.ReadAllBytes(Path.Combine(audit, "command-replies", fields[0] + ".json"));
            hashes.Append(Digest(bytes));
            var reply = JsonSerializer.Deserialize<Reply>(bytes)!;
            Check(reply.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) == fields[1], "CLI code mismatch.");
            replies.Add(fields[0], reply);
        }
        Check(replies.Count == 128 && Digest(Encoding.ASCII.GetBytes(hashes.ToString())) ==
            "5690C271F0BE1EC2CB5423B164EAB5C6FC45931CD1BA404B8743F512CF570FBC", "CLI corpus changed.");
        return replies;
    }

    private static string CheckArchivedGuards(Receipt row, UpdateItem item,
        WinGetScopeGuard.InstalledIdentity? identity, string manifest)
    {
        var metadata = WinGetInstallerMetadata.Parse(manifest)
            ?? throw new InvalidDataException("Unreadable historical manifest: " + row.Id);
        Check(metadata.Id == row.Id && metadata.Version == row.AvailableVersion, "Manifest identity changed: " + row.Id);
        if (item.HasCopyChoices)
        {
            Check(row.Id is "OpenMedia.4KVideoDownloader" or "Opera.OperaGX" or "Python.Launcher" &&
                item.CopyChoices.Count == 2 && row.CopyChoices.Length == 2 &&
                row.CopyChoices.Select(x => x.LocalId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2 &&
                item.CopyChoices.Select(x => x.InstalledVersion).Order(StringComparer.Ordinal)
                    .SequenceEqual(row.CopyChoices.Select(x => x.InstalledVersion).Order(StringComparer.Ordinal)) &&
                !item.CanInstall && !item.IsSelected && !row.CanInstall,
                "Ambiguous inventory became directly eligible: " + row.Id);
            return "multiple-registrations";
        }
        if (identity is null || identity.Version != row.InstalledVersion)
            throw new InvalidDataException("CLI identity mismatch: " + row.Id);
        var scope = WinGetManifestSafetyService.ParseInstallerScope(manifest);
        var safety = WinGetManifestSafetyService.ParseUpgradeSafety(manifest, "x64");
        // Exercise the product's unbound checks in isolation. Passing these checks
        // does not imply the native binding, alternative and suppression checks passed.
        var candidate = new UpdateItem { Id = row.Id, Name = item.Name, Source = "winget", Kind = item.Kind,
            InstalledVersion = identity.Version, AvailableVersion = row.AvailableVersion };
        WinGetManifestSafetyService.ApplySafetyClassification(candidate, safety);
        WinGetManifestSafetyService.ApplyScopeCompatibility(candidate, identity.Scope, scope);
        var requirements = WinGetScopeGuard.AssessRequirements(metadata, row.Id, row.AvailableVersion,
            "x64", identity.Scope, windowsVersion: new Version(10, 0, 17763));
        WinGetManifestSafetyService.ApplyInstallationRequirements(candidate, requirements);
        if (row.CanInstall)
        {
            // Check the archived prerequisites independently of the admission flag.
            // A compatible variant is necessary, but it does not prove which copy was bound.
            Check(safety != WinGetUpgradeSafety.UpgradeUnsupported && row.RequiresRiskConfirmation ==
                (row.InspectedMsi is not null || safety == WinGetUpgradeSafety.RemovesPreviousVersion),
                "Previously eligible recipe or risk category changed: " + row.Id);
            Check(metadata.Installers.Any(x => WinGetInstallerMetadata.Compatible(x.Architecture, "x64") &&
                (string.IsNullOrEmpty(x.Scope) || x.Scope == identity.Scope) &&
                (identity.InstallerType switch
                {
                    "msi" => x.Type is "msi" or "wix" && row.InspectedMsi is not null &&
                        x.Hash.Equals(row.InspectedMsi.PayloadSha256, StringComparison.OrdinalIgnoreCase),
                    "exe" => x.Type is "exe" or "inno" or "nullsoft" or "burn",
                    "msix" => x.Type == "msix",
                    "portable" => x.Type == "zip" && x.NestedType == "portable",
                    _ => false
                })), "Archived installer family, scope or inspected payload changed: " + row.Id);
            return "identity-" + identity.InstallerType + "-unbound-" + requirements.State;
        }

        Check(!candidate.CanInstall && !candidate.IsSelected, "Unbound guard opened: " + row.Id);
        bool protectedReason = row.Id switch
        {
            "Anaconda.Miniconda3" => safety == WinGetUpgradeSafety.UpgradeUnsupported,
            "Perplexity.Comet" or "HypixelStudios.Hytale" or "Modrinth.ModrinthApp" =>
                scope is "user" or "machine" && identity.Scope != scope,
            "Git.Git" or "ArduinoSA.IDE.stable" or "Anthropic.Claude" => scope == "ambiguous",
            "Microsoft.GameInput" => metadata.Installers.Any(x => x is { Type: "zip", NestedType: "wix" }) &&
                !requirements.CanContinue,
            "Oracle.VirtualBox" => metadata.Installers.Any(x => x.HasDependencies) && !requirements.CanContinue,
            "EpicGames.EpicGamesLauncher" or "Oracle.JDK.25" or "ProjectLibre.ProjectLibre" =>
                metadata.Installers.Any(x => x.Type == "wix") && !requirements.CanContinue,
            _ => false
        };
        Check(protectedReason, "Expected historical guard absent: " + row.Id);
        return "rejected-unbound-" + safety + "-" + scope + "-" + requirements.State;
    }

    private static async Task ReplayInitialSelection(Receipt[] expected)
    {
        var input = expected.Select(row => new UpdateItem { Id = row.Id, Name = row.Id, Kind = UpdateKind.Software,
            Source = "winget", InstalledVersion = row.InstalledVersion, AvailableVersion = row.AvailableVersion,
            CanInstall = row.CanInstall, RequiresRiskConfirmation = row.RequiresRiskConfirmation, IsSelected = false }).ToArray();
        var vm = new MainViewModel(InitialSelectionTests.Sources(input));
        await vm.ScanAsync();
        var actual = vm.Updates.ToDictionary(x => x.Id);
        Check(actual.Count == expected.Length && vm.SelectedCount == 23 && expected.All(x =>
            actual[x.Id].IsSelected == x.IsSelected && actual[x.Id].CanInstall == x.CanInstall &&
            actual[x.Id].RequiresRiskConfirmation == x.RequiresRiskConfirmation), "Per-ID selection/consent changed.");
    }

    private static void CompareReceipts(Receipt[] expected, Receipt[] actual)
    {
        var indexed = actual.ToDictionary(x => x.Id);
        Check(indexed.Count == expected.Length && expected.All(x => indexed.TryGetValue(x.Id, out var other) &&
            other with { CopyChoices = x.CopyChoices } == x && x.CopyChoices.SequenceEqual(other.CopyChoices)),
            "Per-ID history differs despite matching totals.");
    }

    private static void RejectSwappedAdmissions(Receipt[] expected)
    {
        var changed = expected.ToArray();
        var yes = Array.FindIndex(expected, x => x.CanInstall);
        var no = Array.FindIndex(expected, x => !x.CanInstall);
        changed[yes] = changed[yes] with { CanInstall = false };
        changed[no] = changed[no] with { CanInstall = true };
        try { CompareReceipts(expected, changed); }
        catch (InvalidDataException) { Console.WriteLine("PASS RejectSwappedAdmissions"); return; }
        throw new InvalidOperationException("Identical totals concealed a changed admission.");
    }

    private static string ReadPinned(string path, string digest)
    {
        var data = File.ReadAllBytes(path);
        Check(Digest(data) == digest, "Changed archive input: " + Path.GetFileName(path));
        return Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
