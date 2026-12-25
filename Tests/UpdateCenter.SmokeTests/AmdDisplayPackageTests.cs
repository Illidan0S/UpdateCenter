using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Services;

internal static class AmdDisplayPackageTests
{
    internal static void Run(string packageDirectory)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() &&
            Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory), "N", out _), "Expected an isolated GUID root.");
        Check(AmdDisplayPackage.Verify(packageDirectory, default), "AMD display package not verified.");
        Console.WriteLine("PASS AMD display package, pinned SHA-256 and Microsoft WHCP catalog membership for INF and SYS.");

        string inf = Path.Combine(packageDirectory, "u0196283.inf");
        string cat = Path.Combine(packageDirectory, "u0196283.cat");
        string sys = Path.Combine(packageDirectory, "B025522", "amdkmdag.sys");
        Hash(inf, "44A88145466B9C58F7EDC6A5897111C9EA756BF6A07EF262AC1CE55B1F86451D");
        Hash(cat, "BEFA40E3B604FA511CD8F93668A2DFAA0010E823DBEA63FF3981CAD9A5F47938");
        Hash(sys, "6BCC7FD650016FB3D0FB36ECF422BD634695DFA790A2279D1DE26D646868E165");

        var lines = File.ReadAllLines(inf, Encoding.Latin1).Select(line => line.Trim()).ToArray();
        void Expect(string section, string key, string value)
        {
            var entries = lines.SkipWhile(line => line != "[" + section + "]").Skip(1)
                .TakeWhile(line => !line.StartsWith('[')).Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries));
            Check(entries.Any(entry => entry.Length == 2 && entry[0] == key && entry[1] == value),
                $"Missing [{section}] {key} = {value}.");
        }
        Expect("Version", "Class", "Display");
        Expect("Version", "ClassGUID", "{4D36E968-E325-11CE-BFC1-08002BE10318}");
        Expect("Version", "Provider", "%ATI%");
        Expect("Strings", "ATI", "\"Advanced Micro Devices, Inc.\"");
        Expect("Version", "CatalogFile", "u0196283.cat");
        Expect("Version", "DriverVer", "11/28/2025, 32.0.21037.1004");
        Check(AmdDisplayPackage.WindowsVersion == "32.0.21037.1004", "Windows version mapped to a marketing release.");
        Expect("Manufacturer", "%ATI%", "ATI.Mfg, NTamd64.10.0.1..16299, NTamd64.10.0.1, NTamd64.6.0.1, NTamd64.6.1.1, NTamd64.6.2.1, NTamd64.6.3.1");
        Expect("ATI.Mfg.NTamd64.10.0.1..16299", "\"%AMD164E.323%\"",
            @"ati2mtag_Raphael, PCI\VEN_1002&DEV_164E&SUBSYS_7E161462&REV_CB");
        Expect("Strings", "AMD164E.323", "\"AMD Radeon(TM) Graphics\"");
        Expect("ati2mtag_Raphael.Services", "AddService",
            "amduw23g-196283-af4b12f4, 0x00000002, ati2mtag_KMD_DS, R300_EventLog_Inst");
        Expect("ati2mtag_KMD_DS", "ServiceBinary", @"%13%\B025522\amdkmdag.sys");
        // These declarations are not verification of the separate software component packages.
        Expect("ati2mtag_Raphael.Components", "AddComponent", "AMDFDANS,,FDANSComponent");
        Expect("ati2mtag_Raphael.Components", "AddComponent", "AMDOCL,,AMDOCLComponent");
        Expect("ati2mtag_Raphael.Components", "AddComponent", "AMDWIN,,AMDWINComponent");
        Console.WriteLine("PASS AMD64 workstation section, exact Raphael SUBSYS and REV, provider, driver version, service and component declarations.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            AmdDisplayPackage.Verify(packageDirectory, cancelled.Token);
            throw new InvalidOperationException("Cancellation ignored.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }
        foreach (var invalid in new[] { "", ".", @"\\server.invalid\share", @"\\?\" + packageDirectory,
                     packageDirectory + ":stream", Path.Combine(packageDirectory, ".") })
            Check(!AmdDisplayPackage.Verify(invalid, default), "Unsafe directory path accepted.");

        var root = Path.Combine(AppPaths.DataDirectory, Guid.NewGuid().ToString("N"));
        string copy = Path.Combine(root, "u0196283.inf");
        string binaryFolder = Path.Combine(root, "B025522");
        string copySys = Path.Combine(binaryFolder, "amdkmdag.sys");
        string copyCat = Path.Combine(root, "u0196283.cat");
        Directory.CreateDirectory(binaryFolder);
        try
        {
            File.Copy(inf, copy);
            File.Copy(cat, copyCat);
            Check(!AmdDisplayPackage.Verify(root, default), "Missing SYS accepted.");
            File.Copy(sys, copySys);
            using (var altered = File.Open(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                int first = altered.ReadByte();
                altered.Position = 0;
                altered.WriteByte((byte)(first ^ 1));
            }
            Check(!AmdDisplayPackage.Verify(root, default), "Same-size INF alteration accepted.");
        }
        finally
        {
            File.Delete(copy);
            File.Delete(copyCat);
            File.Delete(copySys);
            Directory.Delete(binaryFolder);
            Directory.Delete(root);
        }
        Console.WriteLine("PASS cancellation, invalid paths, missing SYS and same-size altered AMD INF.");
    }

    private static void Hash(string path, string expected)
    {
        using var file = File.OpenRead(path);
        Check(Convert.ToHexString(SHA256.HashData(file)) == expected, "Unexpected digest for " + Path.GetFileName(path));
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
