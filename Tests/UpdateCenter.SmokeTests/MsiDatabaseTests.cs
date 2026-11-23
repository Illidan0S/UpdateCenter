using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UpdateCenter.Services;

internal static class MsiDatabaseTests
{
    internal static async Task ReadDatabaseOnly()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        foreach (var scenario in new[] { "same", "replace", "ambiguous" })
        {
            var path = Path.Combine(AppPaths.DataDirectory, Guid.NewGuid().ToString("N") + ".msi");
            try
            {
                CreateDatabase(path, scenario);
                using var input = File.OpenRead(path);
                var sha = Convert.ToHexString(await SHA256.HashDataAsync(input));
                if (await MsiPackageReader.ReadVerifiedFileAsync(path, new string('0', 64), default) is not null)
                    throw new Exception("The unapproved database was opened.");
                var facts = await MsiPackageReader.ReadVerifiedFileAsync(path, sha, default);
                if (scenario == "ambiguous" ? facts is not null :
                    facts is not { Architecture: "x86", Language: "1033" } || facts.SafeForSameProductCopies != (scenario == "same") ||
                    facts.Rules.Count != (scenario == "replace" ? 1 : 0))
                    throw new Exception("Unexpected facts for native database: " + scenario);
            }
            finally { File.Delete(path); }
        }
    }

    // Create only database tables in the isolated smoke root. No installer session or product registration.
    private static void CreateDatabase(string path, string scenario)
    {
        Ensure(MsiOpenDatabaseW(path, (IntPtr)3, out var db));
        try
        {
            void Sql(string query)
            {
                Ensure(MsiDatabaseOpenViewW(db, query, out var view));
                try { Ensure(MsiViewExecute(view, 0)); } finally { MsiCloseHandle(view); }
            }
            Sql("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(255) NOT NULL PRIMARY KEY `Property`)");
            Sql("INSERT INTO `Property` (`Property`,`Value`) VALUES ('ProductLanguage','1033')");
            Sql("CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)");
            Sql("INSERT INTO `InstallExecuteSequence` (`Action`,`Sequence`) VALUES ('InstallInitialize',1500)");
            if (scenario != "same")
            {
                Sql("CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(20), `Attributes` SHORT NOT NULL, `Remove` CHAR(72), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`)");
                Sql("INSERT INTO `Upgrade` (`UpgradeCode`,`VersionMax`,`Attributes`,`ActionProperty`) VALUES ('{33333333-3333-4333-8333-333333333333}','2.0',1,'OLD')");
                Sql("INSERT INTO `InstallExecuteSequence` (`Action`,`Sequence`) VALUES ('FindRelatedProducts',25)");
                Sql("INSERT INTO `InstallExecuteSequence` (`Action`,`Sequence`) VALUES ('RemoveExistingProducts',1401)");
            }
            if (scenario == "ambiguous")
            {
                Sql("CREATE TABLE `CustomAction` (`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72) PRIMARY KEY `Action`)");
                Sql("INSERT INTO `CustomAction` (`Action`,`Type`,`Source`) VALUES ('RunNativeCode',1,'Binary')");
                Sql("INSERT INTO `InstallExecuteSequence` (`Action`,`Sequence`) VALUES ('RunNativeCode',1200)");
            }
            Ensure(MsiGetSummaryInformationW(db, null, 2, out var summary));
            try
            {
                Ensure(MsiSummaryInfoSetPropertyW(summary, 7, 30, 0, IntPtr.Zero, "Intel;1033"));
                Ensure(MsiSummaryInfoSetPropertyW(summary, 9, 30, 0, IntPtr.Zero, "{22222222-2222-4222-8222-222222222222}"));
                Ensure(MsiSummaryInfoPersist(summary));
            }
            finally { MsiCloseHandle(summary); }
            Ensure(MsiDatabaseCommit(db));
        }
        finally { MsiCloseHandle(db); }
    }

    private static void Ensure(uint result) { if (result != 0) throw new Exception("Fixture database error " + result); }
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint MsiOpenDatabaseW(string path, IntPtr mode, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint MsiDatabaseOpenViewW(uint db, string query, out uint view);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint MsiGetSummaryInformationW(uint db, string? path, uint updates, out uint summary);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint MsiSummaryInfoSetPropertyW(uint summary, uint property, uint type, int value, IntPtr filetime, string text);
    [DllImport("msi.dll")] private static extern uint MsiSummaryInfoPersist(uint summary);
    [DllImport("msi.dll")] private static extern uint MsiDatabaseCommit(uint db);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);
}
