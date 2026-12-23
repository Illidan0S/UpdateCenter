using System.Security.Cryptography;
using UpdateCenter.Agent;
using UpdateCenter.RemoteClient;
using UpdateCenter.Services;

internal static class MigrationDataTests
{
    internal static void Run(MigrationReceiverTests.Source source, Action exercisePortable)
    {
        var folder = new DirectoryInfo(Environment.GetEnvironmentVariable("UPDATECENTER_TEST_PROFILE_210")
            ?? throw new InvalidOperationException("Missing the profile written by the public client."));
        if (!folder.Exists || folder.Name != $"profile-{source.Code}" || folder.Parent is not { } parent ||
            !parent.Name.StartsWith("UpdateCenter.ReleaseMigration.", StringComparison.Ordinal) ||
            !string.Equals(parent.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase) || parent.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Unsafe profile input.");
        var root = AppPaths.DataDirectory;
        string[] files = ["settings.json", "history.json", @"Controller\identity.bin", @"Controller\agents.json"];
        var controller = Directory.CreateDirectory(Path.Combine(root, "Controller")).FullName;
        foreach (var file in files)
            File.Copy(Path.Combine(folder.FullName, file), Path.Combine(root, file));
        try
        {
            // Agent is a separate product. Exercise its store under the temporary gate
            // directory only, without starting a service or enumerating network adapters.
            var agentRoot = Path.Combine(parent.FullName, $"test-agent-{source.Code}");
            var agentPath = Path.Combine(agentRoot, "network-settings.json");
            var agent = new AgentNetworkSettingsStore(agentRoot);
            using (var originalIdentity = new ControllerIdentityStore(controller).GetOrCreateCertificate())
                agent.PairController("Offline", originalIdentity);
            var agentSnapshot = File.ReadAllBytes(agentPath);
            exercisePortable();
            if (!agentSnapshot.SequenceEqual(File.ReadAllBytes(agentPath)))
                throw new InvalidOperationException("The update changed the separate Agent profile.");

            AppPaths.UpdateStartupPending = true;
            try
            {
                JsonStorage.SaveSettings(new());
                JsonStorage.SaveHistory([]);
                AppPaths.EnsureCreated();
            }
            finally { AppPaths.UpdateStartupPending = false; }

            foreach (var file in files)
                if (!File.ReadAllBytes(Path.Combine(root, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(folder.FullName, file))))
                    throw new InvalidOperationException("Pending startup changed profile data.");
            Console.WriteLine($"PASS PendingStartupPreservedPublic{source.Code}ProfileBytes");

            for (var pass = 1; pass <= 2; pass++)
            {
                var settings = JsonStorage.LoadSettings();
                var history = JsonStorage.LoadHistory();
                if (settings is not { ThemeMode: "Scuro", LanguageMode: "en", AutomaticScanInterval: "Weekly",
                    SilentSoftwareInstall: false, CheckAppUpdatesAutomatically: false, IncludeUnknownVersions: true,
                    CreateRestorePoint: false, NotifyWhenUpdatesAreAvailable: false, DefaultsRevision: 3 } ||
                    history is not [{ Name: "Offline Ø", Kind: "Software", FromVersion: "1.0", ToVersion: "1.1",
                        Result: "Completato · da verificare", Details: "Awaiting confirmation", Diagnostics: "code=0",
                        LastVerificationMessage: "verification pending", PendingVerificationPlan: { Id: "Offline.App",
                            Source: "winget", InstalledVersion: "1.0", AvailableVersion: "1.1" } },
                        { Name: "Offline B", Result: "Non riuscito", Diagnostics: "code=5" }] ||
                    history[0].Timestamp != new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc))
                    throw new InvalidOperationException("Lost settings or history during profile migration.");

                var store = new ControllerIdentityStore(controller);
                var paired = store.LoadAgents().Single();
                using var identity = store.GetOrCreateCertificate();
                var reopened = new AgentNetworkSettingsStore(agentRoot);
                if (reopened.GetControllerCertificateSha256() != Convert.ToHexString(SHA256.HashData(identity.RawData)) ||
                    !agentSnapshot.SequenceEqual(File.ReadAllBytes(agentPath)))
                    throw new InvalidOperationException("Agent lost its Controller pairing or configuration.");
                if (!identity.HasPrivateKey || identity.Thumbprint != File.ReadAllText(Path.Combine(folder.FullName, "test-thumbprint.txt")) ||
                    paired.AgentId != Guid.Parse("1ad5f359-b47b-4385-bae8-ece8df4808f5") ||
                    paired.Address != "192.0.2.34" || paired.ApiPort != 47382 || paired.DisplayName != "Test remoto" ||
                    paired.CertificateSha256 != new string('A', 64) || paired.PairedUtc != history[0].Timestamp ||
                    files.Skip(2).Any(file => !File.ReadAllBytes(Path.Combine(root, file)).SequenceEqual(
                        File.ReadAllBytes(Path.Combine(folder.FullName, file)))))
                    throw new InvalidOperationException("Controller identity or pairing changed.");
                if (pass == 1)
                {
                    JsonStorage.SaveSettings(settings);
                    JsonStorage.SaveHistory(history);
                }
                Console.WriteLine($"PASS Public{source.Code}SettingsHistoryPendingPlanAndControllerRead{pass}");
            }
            Console.WriteLine("PASS IsolatedAgentConfigurationAndControllerFingerprintSurviveReopen");
        }
        finally
        {
            // Only temporary copies in the smoke harness's fresh GUID directory.
            foreach (var file in files) File.Delete(Path.Combine(root, file));
        }
    }
}
