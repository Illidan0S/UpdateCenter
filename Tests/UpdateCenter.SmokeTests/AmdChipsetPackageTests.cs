using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Services;

internal static class AmdChipsetPackageTests
{
    internal static void Run(string root)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() &&
            Guid.TryParseExact(Path.GetFileName(AppPaths.DataDirectory), "N", out _), "Expected an isolated GUID root.");

        // Match the exact Windows 11 section, including the two different GPIO families.
        CheckPackage(root, "amdgpio2", "2.2.0.137", "Amd.NTamd64.10.0...16299", "GPIO.DeviceDesc",
            @"GPIO_Inst,ACPI\AMDI0030", "AMD GPIO Controller", "GPIO_Service_Inst", @"%13%\amdgpio2.sys");
        CheckPackage(root, "amdgpio3", "3.0.5.0", "Amd.NTamd64.10.0...22000", "GPIO.DeviceDesc",
            @"GPIO_Inst,ACPI\AMDIF031", "AMD GPIO Controller", "GPIO_Service_Inst", @"%13%\amdgpio3.sys");
        CheckPackage(root, "amd3dvcache", "1.0.0.12", "Standard.NTamd64.10.0...18362", "amd3dvcache.DeviceDesc",
            @"Amd3dvcache_Device,ACPI\AMDI0101", "AMD 3D V-Cache Performance Optimizer",
            "Amd3dvcache_Service_Inst", @"%13%\amd3dvcache.sys");
        CheckPackage(root, "amdppkg", "8.0.0.62", "Standard.NTamd64.10.0...22621", "AmdPpkg.DeviceDesc",
            @"InstallSection_Win11_22H2,ACPI\AMDI0052", "AMD Provisioning Packages", "AmdPpkg_Inst", @"%13%\AmdPpkg.sys");

        // These INF models are generic PCI IDs. Board and revision need independent inventory checks.
        CheckPackage(root, "amdpsp", "5.44.0.0", "AMDMfg.NTamd64.10.0...16299", "amdpsp_110.DeviceDesc",
            @"amdpsp_Device_110_RS3,PCI\VEN_1022&DEV_1649", "AMD PSP 11.0 Device", "amdpsp_Service_Inst", @"%12%\amdpsp.sys");
        CheckPackage(root, "smbusamd", "5.12.0.44", "InstallSection.NTamd64", "AMD.DeviceDesc0",
            @"AMDSMBus64,PCI\VEN_1022&DEV_790B", "AMD SMBus", "AMDSMBus64.Services", null);

        const string key = "amdgpio2";
        string source = Path.Combine(root, key);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            AmdChipsetPackage.Verify(key, source, cancelled.Token);
            throw new InvalidOperationException("Cancellation ignored.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }
        foreach (var invalid in new[] { "", ".", @"\\server.invalid\share", @"\\?\" + source,
                     source + ":stream", Path.Combine(source, ".") })
            Check(!AmdChipsetPackage.Verify(key, invalid, default), "Unsafe directory path accepted.");
        foreach (var invalid in new[] { "", "AMDGpio2", @"..\amdgpio2", "amdpcidev", "amdinterface" })
            Check(AmdChipsetPackage.InfHash(invalid) == null && !AmdChipsetPackage.Verify(invalid, source, default),
                "Unknown identity admitted.");
        Check(!AmdChipsetPackage.Verify("amdgpio3", source, default), "Interchanged GPIO packages.");

        var temp = Path.Combine(AppPaths.DataDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string FileAt(string extension) => Path.Combine(temp, key + extension);
        void Copy(string extension) => File.Copy(Path.Combine(source, key + extension), FileAt(extension));
        try
        {
            Copy(".inf");
            Copy(".cat");
            Check(!AmdChipsetPackage.Verify(key, temp, default), "Missing SYS accepted.");
            Copy(".sys");
            Check(AmdChipsetPackage.Verify(key, temp, default), "Unaltered copy failed verification.");
            foreach (var extension in new[] { ".inf", ".sys", ".cat" })
            {
                var path = FileAt(extension);
                var content = File.ReadAllBytes(path);
                content[0] ^= 1;
                File.WriteAllBytes(path, content);
                Check(!AmdChipsetPackage.Verify(key, temp, default), $"Altered {extension} accepted.");
                content[0] ^= 1;
                File.WriteAllBytes(path, content);
            }
        }
        finally
        {
            foreach (var extension in new[] { ".inf", ".sys", ".cat" }) File.Delete(FileAt(extension));
            Directory.Delete(temp);
        }
        Console.WriteLine("PASS cancellation, invalid paths/keys, GPIO swap, missing SYS, altered INF/SYS/CAT of equal size.");
    }

    private static void CheckPackage(string root, string key, string version, string model, string name,
        string assignment, string label, string service, string? binary)
    {
        var directory = Path.Combine(root, key);
        Check(AmdChipsetPackage.Verify(key, directory, default), $"Unverified package {key}.");
        var file = Path.Combine(directory, key + ".inf");
        var data = File.ReadAllBytes(file);
        Check(Convert.ToHexString(SHA256.HashData(data)) == AmdChipsetPackage.InfHash(key), "Wrong INF digest.");
        var text = data.AsSpan().StartsWith(Encoding.Unicode.Preamble)
            ? Encoding.Unicode.GetString(data[2..]) : Encoding.Latin1.GetString(data);
        var lines = text.Split('\n').Select(l => l.Split(';', 2)[0].Trim()).ToArray();
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        IEnumerable<string> Values(string section, string field) => lines.SkipWhile(l => !Same(l, "[" + section + "]")).Skip(1)
            .TakeWhile(l => !l.StartsWith('[')).Select(l => l.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(pair => pair.Length == 2 && Same(pair[0], field)).Select(pair => pair[1]);
        string Value(string section, string field) => Values(section, field).Single();
        string provider = Value("Version", "Provider").Trim('%');
        string company = key switch
        {
            "amdpsp" => "Advanced Micro Devices Inc.",
            "amdgpio2" or "smbusamd" => "Advanced Micro Devices, Inc",
            _ => "Advanced Micro Devices, Inc."
        };
        Check(Value("Strings", provider).Trim('"') == company &&
            Value("Version", "Class") == (key == "amdpsp" ? "SecurityDevices" : "System") &&
            Same(Value("Version", "ClassGuid"), key == "amdpsp" ? "{d94ee5d8-d189-4994-83d2-f68d7d41b0e6}" :
                "{4d36e97d-e325-11ce-bfc1-08002be10318}") &&
            Same(Value("Version", "CatalogFile"), key + ".cat") &&
            Version.Parse(Value("Version", "DriverVer").Split(',')[1].Trim()) == Version.Parse(version),
            $"Version/provider/class mismatch for {key}.");
        var sections = Value("Manufacturer", "%" + provider + "%").Split(',', StringSplitOptions.TrimEntries);
        Check(sections.Skip(1).Any(s => Same(sections[0] + "." + s, model)) &&
            Value("Strings", name).Trim('"') == label &&
            Values(model, "%" + name + "%").Count(value => value.Replace(" ", "") == assignment) == 1, $"Wrong Windows model for {key}.");
        if (binary == null)
            Check(Value(service, "AddService").Replace(" ", "") == ",0x00000002" &&
                !lines.Any(l => l.StartsWith("ServiceBinary", StringComparison.OrdinalIgnoreCase)), "Unexpected SMBus SYS.");
        else
            Check(Value(service, "ServiceBinary") == binary, $"Wrong SYS for {key}.");
        Console.WriteLine($"PASS {key} {version}, {assignment}, pinned SHA-256, Microsoft WHCP " +
            (binary == null ? "INF with null service." : "INF and SYS."));
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
