#if PROFILE
using UpdateCenter.Models;
using UpdateCenter.RemoteClient;
using UpdateCenter.Services;

// Use the original public writers. Only the migration test's private directory crosses processes.
internal sealed class MigrationProfile(string exchange, string[] paths)
{
    internal static MigrationProfile Create()
    {
        var folder = new DirectoryInfo(Environment.GetEnvironmentVariable("UPDATECENTER_TEST_PROFILE_210")
            ?? throw new InvalidOperationException("Run the release migration gate."));
        if (folder.Exists || folder.Name != "profile-" + AppUpdateService.GetInstalledVersion().ToString().Replace(".", "") || folder.Parent is not { Exists: true } parent ||
            !parent.Name.StartsWith("UpdateCenter.ReleaseMigration.", StringComparison.Ordinal) ||
            !string.Equals(parent.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase) || parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Unsafe profile export path.");

        JsonStorage.SaveSettings(new AppSettings {
            ThemeMode = "Scuro", LanguageMode = "en", AutomaticScanInterval = "Weekly",
            SilentSoftwareInstall = false, CheckAppUpdatesAutomatically = false,
            IncludeUnknownVersions = true, CreateRestorePoint = false, NotifyWhenUpdatesAreAvailable = false
        });
        var when = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
        JsonStorage.SaveHistory([
            new HistoryEntry { Timestamp = when, Name = "Offline Ø", Kind = "Software", FromVersion = "1.0",
                ToVersion = "1.1", Result = "Completato · da verificare", Details = "Awaiting confirmation",
                Diagnostics = "code=0", LastVerificationMessage = "verification pending",
                PendingVerificationPlan = new PlanItem { Id = "Offline.App", Source = "winget",
                    InstalledVersion = "1.0", AvailableVersion = "1.1" } },
            new HistoryEntry { Timestamp = when.AddDays(-1), Name = "Offline B", Result = "Non riuscito",
                Diagnostics = "code=5" }
        ]);
        var controller = new ControllerIdentityStore(Path.Combine(AppPaths.DataDirectory, "Controller"));
        using var identity = controller.GetOrCreateCertificate();
        controller.SaveAgent(new PairedAgentRecord {
            AgentId = Guid.Parse("1ad5f359-b47b-4385-bae8-ece8df4808f5"), Address = "192.0.2.34",
            DisplayName = "Test remoto", PairedUtc = when, ApiPort = 47382, CertificateSha256 = new string('A', 64)
        });
        folder.Create();
        string[] files = ["settings.json", "history.json", @"Controller\identity.bin", @"Controller\agents.json"];
        Directory.CreateDirectory(Path.Combine(folder.FullName, "Controller"));
        foreach (var name in files)
            File.Copy(Path.Combine(AppPaths.DataDirectory, name), Path.Combine(folder.FullName, name));
        File.WriteAllText(Path.Combine(folder.FullName, "test-thumbprint.txt"), identity.Thumbprint);
        Console.WriteLine($"PASS {PublicUpdateCheck.Source}WroteIsolatedSettingsHistoryAndController");
        return new(folder.FullName, files);
    }

    internal void Check(string mode)
    {
        foreach (var path in paths)
            if (PublicUpdateCheck.Hash(Path.Combine(exchange, path)) !=
                PublicUpdateCheck.Hash(Path.Combine(AppPaths.DataDirectory, path)))
                throw new InvalidOperationException("Profile changed during " + mode);
        Console.WriteLine($"PASS {PublicUpdateCheck.Source}ProfileUnchangedAfter{mode}Handoff");
    }
}
#endif
