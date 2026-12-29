using System.Reflection;
using System.Security.Cryptography;
using UpdateCenter.Models;
using UpdateCenter.Services;

// The public-assembly driver tests the sender. Only the smoke host runs the receiver.
internal static class MigrationReceiverTests
{
    internal sealed record Source(string Version, string Hash)
    {
        internal string Code => Version.Replace(".", "");
    }

    internal static Source Predecessor(string version, string target) => (version, target) switch
    {
        ("2.0.0", "2.1.1" or "2.1.3" or "2.1.4") => new(version, "94C1265B2D53887BC537EAB66B5C04196D87A1EDF013826661A29FDA8201298C"),
        ("2.0.2", "2.1.0" or "2.1.1" or "2.1.2" or "2.1.3" or "2.1.4") => new(version, "3A7484BF9E8ACDE5F89230B5BCBFB195EE81FE12A45FBD63DF02B7D532488191"),
        ("2.1.0", "2.1.1" or "2.1.2" or "2.1.3" or "2.1.4") => new(version, "1BFBE3DE40DD171208262729EABFA006DAAA682A6BB61D348CB8374DFF52C483"),
        ("2.1.1", "2.1.2" or "2.1.3" or "2.1.4") => new(version, "772FC7E7D39DEAFC4D7BD058C4C79963C861C2E520D000113B4D3FC2115FD105"),
        ("2.1.2", "2.1.3" or "2.1.4") => new(version, "0DD7FEF28B69D899904C652B000D2BB64676D05199CD7F255C35E5FE07C3E74C"),
        ("2.1.3", "2.1.4") => new(version, "F75E9940883FFE00B30D63C5038EC38CAB533F6B450E3DC5CFA324D50D07531B"),
        _ => throw new ArgumentException("Unsupported direct migration.")
    };

    internal static void CheckReleaseNotes(string body, string target)
    {
        foreach (var language in new[] { "it", "en" })
        {
            var text = AppUpdateReleaseNotes.ToPlainText(body, language);
            var (it, en) = target switch
            {
                "2.1.4" => ("Compatibilità", "Compatibility"),
                "2.1.3" => ("Scansione", "Scan results"),
                "2.1.2" => ("Lingua del programma", "Program language"),
                _ => throw new ArgumentException("Unsupported notes version.")
            };
            var (command, other) = language == "it" ? (it, en) : (en, it);
            string[] required = target != "2.1.2"
                ? [command, target, "2.1.3", "2.1.2", "2.1.1", "2.1.0", "2.0.2", "2.0.0", "Setup", "Portable", "SHA-256"]
                : [command, "2.1.2", "2.1.1", "2.1.0", "2.0.2", "Bluetooth", "Wi-Fi", "Setup", "Portable", "SHA-256"];
            Require(required.All(value => text.Contains(value, StringComparison.Ordinal)) &&
                !text.Contains(other, StringComparison.Ordinal) && !text.EndsWith('…'),
                $"Incomplete, mixed or truncated release notes in {language}.");
        }
    }

    internal static void CheckContract(string target)
    {
        Require(ReleasePublisherVerifier.UnsignedSourceVersion?.ToString() == target, $"Missing release approval for {target}.");
        CheckReceiver(target);
    }

    internal static void CheckOfflineContract(string target)
    {
        Require(ReleasePublisherVerifier.UnsignedSourceVersion is null, "Offline probe requires a local, unapproved build.");
        CheckReceiver(target);
    }

    private static void CheckReceiver(string target)
    {
        Require(target is "2.1.2" or "2.1.3" or "2.1.4" && typeof(AppUpdateService).Assembly.GetName().Version == Version.Parse(target + ".0"),
            $"Expected application assembly {target}.");
        var current = target is "2.1.3" or "2.1.4";
        foreach (var invalid in new[] { "1.1.5", current ? "2.0.3" : "2.0.0", "2.0.1", target, "2.1.5", "2.1.0.0", "../210" })
        {
            try { Predecessor(invalid, target); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Unexpected source {invalid}.");
        }
        // The migration gate also byte-compares this assembly with the one in both packages.
        var app = typeof(AppUpdateService).Assembly;
        var metadata = app.GetCustomAttributes<AssemblyMetadataAttribute>().ToList();
        var resources = app.GetManifestResourceNames();
        Require(!metadata.Any(m => m.Key is "IntelTrialP256" or "RealtekTrialP256" or "DriverCatalogP256") &&
            !resources.Any(r => r is "UpdateCenter.IntelTrial" or "UpdateCenter.RealtekTrial") &&
            !IntelTrialCatalog.Configured && !IntelTrialCatalog.RealtekBuild &&
            OfficialDriverCatalogService.LoadCatalog().Entries is { Count: 0 },
            "This candidate must contain no trial resources, catalog keys or installable vendor entries.");
        Console.WriteLine($"PASS Ordinary{target.Replace(".", "")}NoTrialsOrKeysAndEmptyVendorCatalog");
        var hashes = new HashSet<string>();
        string[] versions = target switch
        {
            "2.1.4" => ["2.0.0", "2.0.2", "2.1.0", "2.1.1", "2.1.2", "2.1.3"],
            "2.1.3" => ["2.0.0", "2.0.2", "2.1.0", "2.1.1", "2.1.2"],
            _ => ["2.0.2", "2.1.0", "2.1.1"]
        };
        foreach (var version in versions)
        {
            var item = Predecessor(version, target);
            Require(item.Version == version && Convert.FromHexString(item.Hash).Length == 32 && hashes.Add(item.Hash),
                "Missing or duplicate source digest.");
        }
        CheckReceiverArguments(Path.Combine(AppPaths.UpdatesDirectory, $"UpdateCenter-v{target}-Portable.exe"), target);
        SelfUpdateMigrationTests.CheckWindowsAdmission();
    }

    internal static void Run(string originalDirectory, string candidateDirectory, Source previous, string destination)
    {
        Require(ReleasePublisherVerifier.UnsignedSourceVersion?.ToString() == destination,
            $"Expected the approved unsigned {destination} application assembly.");
        ExerciseReceiver(originalDirectory, candidateDirectory, previous, destination);
    }

    internal static void RunOffline(string originalDirectory, string fixtureDirectory, Source previous, string target)
    {
        Require(target is "2.1.3" or "2.1.4" && typeof(AppUpdateService).Assembly.GetName().Version == Version.Parse(target + ".0") &&
            Path.IsPathFullyQualified(originalDirectory) && Path.IsPathFullyQualified(fixtureDirectory) &&
            ReleasePublisherVerifier.UnsignedSourceVersion is null &&
            System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(fixtureDirectory, $"UpdateCenter-Setup-v{target}.exe"))
                .FileDescription?.Trim() == "Offline fixture only", "Expected an isolated, non-installable Setup fixture.");
        ExerciseReceiver(originalDirectory, fixtureDirectory, previous, target);
    }

    private static void ExerciseReceiver(string originalDirectory, string candidateDirectory, Source previous, string destination)
    {
        SelfUpdateMigrationTests.CheckWindowsAdmission();
        var original = Path.Combine(originalDirectory, $"UpdateCenter-v{previous.Version}-Portable.exe");
        var package = $"UpdateCenter-v{destination}-Portable.exe";
        var candidate = Path.Combine(candidateDirectory, package);
        var download = Path.Combine(AppPaths.UpdatesDirectory, package);
        CheckReceiverArguments(download, destination);

        var directory = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "Portable with spaces")).FullName;
        var target = Path.Combine(directory, "UpdateCenter.exe");
        var backup = target + ".update-backup";
        File.Copy(original, target);
        File.Copy(candidate, download);
        try
        {
            var nextHash = Hash(download);
            Require(Hash(target) == previous.Hash && nextHash != previous.Hash &&
                File.ReadAllText(candidate + ".sha256").TrimEnd('\r', '\n') == $"{nextHash}  {package}",
                "Unexpected migration payload.");
            using var source = File.OpenRead(download);
            int confirmations = 0;
            void Apply(Action acknowledge) =>
                AppUpdateService.ReplacePortable(target, download, source, Convert.FromHexString(previous.Hash), destination,
                    (path, old, staged, version) =>
                    {
                        Require(path == target && old == backup && staged == download && version == destination &&
                            Hash(path) == nextHash && Hash(old) == previous.Hash, "Wrong paths or payloads at startup.");
                        confirmations++;
                        acknowledge();
                    });
            void Restored(int expected)
            {
                Require(confirmations == expected && !File.Exists(backup) && Hash(target) == previous.Hash &&
                    !Directory.EnumerateFiles(directory, "*.update-new-*").Any(), "Original was not safely restored.");
            }

            try
            {
                Apply(() => SelfUpdateMigrationTests.ConfirmChild(prematureExit: true));
                throw new InvalidOperationException("Accepted a premature exit.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("prima di inizializzare", StringComparison.Ordinal)) { }
            Restored(1);
            Console.WriteLine($"PASS MigrationEarlyChildExitRestoresPublic{previous.Code}");

            try
            {
                Apply(() => ForeignSupervisorAsync().GetAwaiter().GetResult());
                throw new InvalidOperationException("Accepted a different supervisor PID.");
            }
            catch (UnauthorizedAccessException ex) when (ex.Message == "Identità del processo di aggiornamento non valida.") { }
            Restored(2);
            Console.WriteLine($"PASS MigrationForeignSupervisorRestoresPublic{previous.Code}");

            Apply(() => SelfUpdateMigrationTests.ConfirmChild(prematureExit: false));
            Require(confirmations == 3 && !File.Exists(backup) && Hash(target) == nextHash,
                "A successful ready/commit exchange failed to commit the candidate.");
            Console.WriteLine($"PASS MigrationSmokeChildConfirms{destination.Replace(".", "")}OverLocalPipe");

            // Model a failed shutdown without starting or terminating a real product process.
            File.Copy(original, target, overwrite: true);
            try
            {
                Apply(() => throw new UpdateProcessStillRunningException(new TimeoutException()));
                throw new InvalidOperationException("Accepted an unconfirmed running child.");
            }
            catch (UpdateProcessStillRunningException) { }
            Require(confirmations == 4 && Hash(target) == nextHash && Hash(backup) == previous.Hash,
                "An active target must keep its recovery copy.");
            Console.WriteLine("PASS MigrationSimulatedRunningChildRetainsBackup");
        }
        finally
        {
            // Only copies made in the isolated smoke profile, never a package directory.
            File.Delete(target);
            File.Delete(backup);
            File.Delete(download);
        }
    }

    private static void CheckReceiverArguments(string download, string destination)
    {
        // GetInstalledVersion uses the entry assembly. Supply the actual application
        // assembly for the synchronous check and restore the smoke host immediately.
        var entry = Assembly.GetEntryAssembly();
        try
        {
            Assembly.SetEntryAssembly(typeof(AppUpdateService).Assembly);
            string[] args = ["--update-complete", Environment.ProcessPath + ".update-backup", download,
                destination, PortableUpdateStartup.CreateName(), Environment.ProcessId.ToString()];
            Require(AppUpdateService.IsValidStartupConfirmation(args), "Rejected a valid startup notification.");
            foreach (var (index, replacement) in new[] { (1, download), (2, args[1]), (3, destination switch { "2.1.4" => "2.1.3", "2.1.3" => "2.1.2", "2.1.2" => "2.1.1", "2.1.1" => "2.1.0", _ => "2.0.2" }), (4, "foreign") })
            {
                var other = (string[])args.Clone();
                other[index] = replacement;
                Require(!AppUpdateService.IsValidStartupConfirmation(other), $"Accepted changed startup argument {index}.");
            }
        }
        finally { Assembly.SetEntryAssembly(entry); }
        Console.WriteLine("PASS MigrationReceiverRejectsWrongBackupDownloadVersionAndPipe");
    }

    private static async Task ForeignSupervisorAsync()
    {
        var name = PortableUpdateStartup.CreateName();
        using var server = RunnerConsentChannel.Create(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var connection = server.WaitForConnectionAsync(timeout.Token);
        var receiver = PortableUpdateStartup.SignalWindowRenderedAsync(name, int.MaxValue);
        await connection;
        await receiver.WaitAsync(timeout.Token);
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
