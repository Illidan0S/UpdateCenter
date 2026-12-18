using System.Reflection;
using System.Security.Cryptography;
using UpdateCenter.Models;
using UpdateCenter.Services;

// The separate public-assembly driver tests discovery, trust and the 2.0.2 sender.
// Here the 2.1.0 receiver runs in the smoke host. Neither package is ever launched.
internal static class Migration210Tests
{
    private const string SourceHash = "3A7484BF9E8ACDE5F89230B5BCBFB195EE81FE12A45FBD63DF02B7D532488191";
    private const string Package = "UpdateCenter-v2.1.0-Portable.exe";

    internal static void Run(string originalDirectory, string candidateDirectory)
    {
        Require(ReleasePublisherVerifier.UnsignedSourceVersion == new SemanticVersion(2, 1, 0),
            "Expected the approved unsigned 2.1.0 application assembly.");
        SelfUpdateMigrationTests.CheckWindowsAdmission();
        var original = Path.Combine(originalDirectory, "UpdateCenter-v2.0.2-Portable.exe");
        var candidate = Path.Combine(candidateDirectory, Package);
        var download = Path.Combine(AppPaths.UpdatesDirectory, Package);
        CheckReceiverArguments(download);

        var directory = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "Portable with spaces")).FullName;
        var target = Path.Combine(directory, "UpdateCenter.exe");
        var backup = target + ".update-backup";
        File.Copy(original, target);
        File.Copy(candidate, download);
        try
        {
            var nextHash = Hash(download);
            Require(Hash(target) == SourceHash && nextHash != SourceHash &&
                File.ReadAllText(candidate + ".sha256").TrimEnd('\r', '\n') == $"{nextHash}  {Package}",
                "Unexpected migration payload.");
            using var source = File.OpenRead(download);
            int confirmations = 0;
            void Apply(Action acknowledge) =>
                AppUpdateService.ReplacePortable(target, download, source, Convert.FromHexString(SourceHash), "2.1.0",
                    (path, old, staged, version) =>
                    {
                        Require(path == target && old == backup && staged == download && version == "2.1.0" &&
                            Hash(path) == nextHash && Hash(old) == SourceHash, "Wrong paths or payloads at startup.");
                        confirmations++;
                        acknowledge();
                    });
            void Restored(int expected)
            {
                Require(confirmations == expected && !File.Exists(backup) && Hash(target) == SourceHash &&
                    !Directory.EnumerateFiles(directory, "*.update-new-*").Any(), "Original was not safely restored.");
            }

            try
            {
                Apply(() => SelfUpdateMigrationTests.ConfirmChild(prematureExit: true));
                throw new InvalidOperationException("Accepted a premature exit.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("prima di inizializzare", StringComparison.Ordinal)) { }
            Restored(1);
            Console.WriteLine("PASS MigrationEarlyChildExitRestoresPublic202");

            try
            {
                Apply(() => ForeignSupervisorAsync().GetAwaiter().GetResult());
                throw new InvalidOperationException("Accepted a different supervisor PID.");
            }
            catch (UnauthorizedAccessException ex) when (ex.Message == "Identità del processo di aggiornamento non valida.") { }
            Restored(2);
            Console.WriteLine("PASS MigrationForeignSupervisorRestoresPublic202");

            Apply(() => SelfUpdateMigrationTests.ConfirmChild(prematureExit: false));
            Require(confirmations == 3 && !File.Exists(backup) && Hash(target) == nextHash,
                "A successful ready/commit exchange failed to commit the candidate.");
            Console.WriteLine("PASS MigrationSmokeChildConfirms210OverLocalPipe");

            // Model a failed shutdown without starting or terminating a real product process.
            File.Copy(original, target, overwrite: true);
            try
            {
                Apply(() => throw new UpdateProcessStillRunningException(new TimeoutException()));
                throw new InvalidOperationException("Accepted an unconfirmed running child.");
            }
            catch (UpdateProcessStillRunningException) { }
            Require(confirmations == 4 && Hash(target) == nextHash && Hash(backup) == SourceHash,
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

    private static void CheckReceiverArguments(string download)
    {
        // GetInstalledVersion uses the entry assembly. Supply the actual application
        // assembly for the synchronous check and restore the smoke host immediately.
        var entry = Assembly.GetEntryAssembly();
        try
        {
            Assembly.SetEntryAssembly(typeof(AppUpdateService).Assembly);
            string[] args = ["--update-complete", Environment.ProcessPath + ".update-backup", download,
                "2.1.0", PortableUpdateStartup.CreateName(), Environment.ProcessId.ToString()];
            Require(AppUpdateService.IsValidStartupConfirmation(args), "Rejected a valid startup notification.");
            foreach (var (index, replacement) in new[] { (1, download), (2, args[1]), (3, "2.0.2"), (4, "foreign") })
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
