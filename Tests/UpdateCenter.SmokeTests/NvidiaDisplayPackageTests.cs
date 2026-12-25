using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Services;

internal static class NvidiaDisplayPackageTests
{
    private const string CatalogSigner =
        "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    // Only --nvidia-files. The original EXE is never run or extracted here.
    internal static void Run(string exePath, string extractFolder)
    {
        Check(!string.Equals(AppPaths.DataDirectory, AppPaths.ResolveDefaultRoot(), StringComparison.OrdinalIgnoreCase),
            "An isolated data root is required.");
        Check(NvidiaDisplayPackage.Verify(exePath, default), "Unverified NVIDIA Game Ready 621.47 EXE.");
        Console.WriteLine("PASS 621.47 Game Ready EXE: exact size, SHA-256, PE and NVIDIA Authenticode.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            NvidiaDisplayPackage.Verify(exePath, cancelled.Token);
            throw new InvalidOperationException("Cancellation ignored.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }

        foreach (var invalid in new[] { "", Path.GetFileName(exePath), @"\\server.invalid\share\driver.exe",
                     @"\\?\" + exePath, exePath + ":hidden.exe", exePath + ".zip",
                     Path.Combine(Path.GetDirectoryName(exePath)!, ".", Path.GetFileName(exePath)) })
            Check(!NvidiaDisplayPackage.Verify(invalid, default), "Unsafe path accepted.");

        var root = Directory.CreateDirectory(AppPaths.DataDirectory);
        var altered = Path.Combine(root.FullName, Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(exePath, altered);
        try
        {
            using (var file = File.Open(altered, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                file.Position = 65536;
                var value = file.ReadByte();
                file.Position--;
                file.WriteByte((byte)(value ^ 1));
            }
            Check(!NvidiaDisplayPackage.Verify(altered, default), "Altered EXE accepted.");
            using (var truncated = File.Create(altered)) truncated.WriteByte(0x4d);
            Check(!NvidiaDisplayPackage.Verify(altered, default), "Truncated EXE accepted.");
        }
        finally { File.Delete(altered); }
        Console.WriteLine("PASS cancellation, invalid paths, same-size mutation and truncated EXE.");

        var display = Path.Combine(extractFolder, "Display.Driver");
        using var cat = File.OpenRead(Path.Combine(display, "NV_DISP.CAT"));
        using var inf = File.OpenRead(Path.Combine(display, "nv_dispi.inf"));
        using var sys = File.OpenRead(Path.Combine(display, "nvlddmkm.sys"));
        Hash(cat, "25D382905C00218707087ACE88A3DFAA4B486F76674B1153F19C00E56392F820");
        Hash(inf, NvidiaDisplayPackage.InfHash);
        Hash(sys, "65D6A3F5D8AF3955A3E7026FE650343C9C3101B94C14224164A9D27AF6E03774");
        Check(DriverInfTrust.VerifiedSubject(cat.Name, inf) == CatalogSigner, "INF membership or signer.");
        Check(DriverInfTrust.VerifiedSubject(cat.Name, sys) == CatalogSigner, "SYS membership or signer.");
        Console.WriteLine("PASS NV_DISP.CAT: nv_dispi.inf and nvlddmkm.sys, Microsoft WHCP.");

        inf.Position = 0;
        using var reader = new StreamReader(inf, Encoding.Latin1);
        var lines = reader.ReadToEnd().Split('\n').Select(line => line.Trim()).ToArray();
        void Expect(string section, string key, string value)
        {
            var entries = lines.SkipWhile(line => line != "[" + section + "]").Skip(1)
                .TakeWhile(line => !line.StartsWith('[')).Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries));
            Check(entries.Any(entry => entry.Length == 2 && entry[0] == key && entry[1] == value),
                $"Missing [{section}] {key} = {value}.");
        }
        Expect("Version", "Class", "Display");
        Expect("Version", "ClassGUID", "{4D36E968-E325-11CE-BFC1-08002BE10318}");
        Expect("Version", "DriverVer", "11/28/2026, " + NvidiaDisplayPackage.WindowsVersion);
        Expect("Version", "CatalogFile", "NV_DISP.CAT");
        Expect("Manufacturer", "%NVIDIA_A%", "NVIDIA_Devices,NTamd64.10.0...17134,NTamd64.10.0...26200");
        // Generic device match in this INF. It does not certify any board's SUBSYS or OEM customizations.
        Expect("NVIDIA_Devices.NTamd64.10.0...26200", "%NVIDIA_DEV.2782%", @"Section059, PCI\VEN_10DE&DEV_2782");
        Expect("Section059", "CopyINF", "nvppc.inf");
        Expect("Section059", "CopyFiles", "nv_telemetry_copyfiles__01");
        Expect("Section059", "DelReg", "nv_dch_delreg");
        Expect("Strings", "NVIDIA_DEV.2782", "\"NVIDIA GeForce RTX 4070 Ti\"");

        using var setup = File.OpenRead(Path.Combine(extractFolder, "setup.cfg"));
        Hash(setup, "0B1E3981963CA7D1EBA1CA0E0BD2EAD667FA3DC5E70710872350D4306150DB7F");
        using var configReader = new StreamReader(setup);
        var config = configReader.ReadToEnd();
        Check(config.Contains($"version=\"{NvidiaDisplayPackage.Release}\"") &&
              config.Contains("<filter name=\"isDCHPackage\"/>") &&
              config.Contains("<sub-package name=\"Display.Driver\" disposition=\"critical\">") &&
              config.Contains("<bool name=\"enableTelemetry\" property=\"EnableTelemetry\"/>"), "NVIDIA package metadata.");
        Console.WriteLine("PASS DCH metadata, AMD64 26200 branch, Section059 generic DEV_2782, auxiliary INF and telemetry references.");
    }

    private static void Hash(FileStream file, string expected)
    {
        Check(Convert.ToHexString(SHA256.HashData(file)) == expected, "Unexpected digest for " + Path.GetFileName(file.Name));
        file.Position = 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
