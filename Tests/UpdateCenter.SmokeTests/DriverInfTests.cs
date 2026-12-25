using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class DriverInfTests
{
    internal const string Id = @"PCI\VEN_1111&DEV_2222&SUBSYS_12345678";
    internal const string Signer = "CN=Fixture Driver Authority, O=Fixture";
    internal const string Inf = """
        [Version]
        Signature="$Windows NT$"
        Class=Net
        ClassGUID={4d36e972-e325-11ce-bfc1-08002be10318}
        Provider=%Vendor%
        DriverVer=01/20/2026,1.2.3.4
        CatalogFile.NTamd64=example.cat
        PnpLockdown=1
        [Manufacturer]
        %Vendor%=Adapters,NTamd64.10.0...19041
        [Adapters.NTamd64.10.0...19041]
        %Name%=Ethernet,PCI\VEN_1111&DEV_2222&SUBSYS_12345678
        [Ethernet.NT]
        Characteristics=0x84
        CopyFiles=@example.sys
        [Ethernet.NT.Services]
        AddService=Example,2,DriverService
        [DriverService]
        ServiceType=1
        StartType=3
        ErrorControl=1
        ServiceBinary=%13%\example.sys
        [DestinationDirs]
        DefaultDestDir=13
        [SourceDisksNames]
        1=%Vendor%
        [SourceDisksFiles]
        example.sys=1
        [Strings]
        Vendor="Fixture"
        Name="Fixture adapter"
        """;

    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        var root = Path.Combine(AppPaths.DataDirectory, "inf");
        Directory.CreateDirectory(root);
        string FileInRoot(string name) => Path.Combine(root, name);
        var inf = FileInRoot("example.inf");
        var sys = FileInRoot("example.sys");
        var cat = FileInRoot("example.cat");
        File.WriteAllText(sys, "fixture only");
        File.WriteAllText(cat, "fixture only");
        var item = new PlanItem
        {
            CompatibleHardwareIds = [Id], ExpectedSignerSubjects = [Signer],
            AvailableVersion = "1.2.3.4", InstalledVersion = "1.2.3.3"
        };
        var requested = new List<string>();
        string? Trust(string catalog, FileStream member)
        {
            if (catalog != cat) throw new Exception("Verification used another catalog");
            requested.Add(member.Name);
            return Signer;
        }
        DriverInfPackage Open(string text, Func<string, FileStream, string?>? trust = null, Architecture architecture = Architecture.X64)
        {
            File.WriteAllText(inf, text);
            return DriverInfPackage.OpenVerified(root, item, new Version(10, 0, 22631), architecture, trust ?? Trust);
        }
        void Reject(string name, string text, Func<string, FileStream, string?>? trust = null, Architecture architecture = Architecture.X64)
        {
            try { using var accepted = Open(text, trust, architecture); }
            catch (InvalidOperationException) { Console.WriteLine("PASS " + name); return; }
            throw new Exception(name + " accepted");
        }

        Reject("D10 comment only", "; " + Id);
        Reject("D10 identifier prefix", Inf.Replace(Id, Id + "&REV_01"));
        Reject("D10 token outside model", Inf.Replace(Id, @"PCI\VEN_1111&DEV_2222&SUBSYS_87654321") + "\nExtra=" + Id);
        Reject("D11 wrong architecture", Inf.Replace("NTamd64", "NTarm64"));
        Reject("D11 host CPU", Inf, architecture: Architecture.Arm64);
        Reject("D11 future build", Inf.Replace("19041", "99999"));
        Reject("D11 wrong OS", Inf.Replace(".10.0...", ".11.0..."));
        Reject("D11 decorated section mismatch", Inf.Replace("[Adapters.NTamd64.", "[Adapters.NTarm64."));
        Reject("D11 wrong SUBSYS", Inf.Replace("12345678", "12340000"));
        Reject("D11 missing SUBSYS", Inf.Replace("&SUBSYS_12345678", ""));
        Reject("D12 duplicate model", Inf.Replace("[Ethernet.NT]", "%Other%=Other," + Id + "\n[Ethernet.NT]"));
        Reject("D12 additional model", Inf.Replace("[Ethernet.NT]", "%Other%=Other,USB\\VID_0001&PID_0002\n[Ethernet.NT]"));
        Reject("D12 extra recipient", Inf.Replace(Id, Id + @",PCI\CC_0200"));
        Reject("D14 wrong device class", Inf.Replace("Class=Net", "Class=Firmware"));
        Reject("D14 different class GUID", Inf.Replace("4d36e972", "4d36e97d"));
        Reject("D14 firmware", Inf.Replace("Fixture adapter", "UEFI Firmware"));
        Reject("D14 foreign service", Inf.Replace(@"%13%\example.sys", @"%12%\other.sys"));
        Reject("D14 companion", Inf.Replace("CopyFiles=", "CoInstallers32=bad.dll\nCopyFiles="));
        Reject("D14 missing service", Inf.Replace("[DriverService]", "[OtherService]"));
        Reject("D14 alternate source", Inf.Replace("example.sys=1", @"example.sys=1,\OTHER"));
        Reject("D14 non-local catalog", Inf.Replace("example.cat", @"..\example.cat"));
        Reject("D15 wrong driver version", Inf.Replace("1.2.3.4", "1.2.3.2"));
        Reject("D15 override", Inf.Replace("CopyFiles=", "DriverVer=01/20/2026,1.2.3.3\nCopyFiles="));
        Reject("D15 unexpected version", Inf.Replace("1.2.3.4", "1.2.3.4-beta"));
        Reject("D15 bad date", Inf.Replace("01/20/2026", "13/32/2026"));
        Reject("D13 other CAT", Inf.Replace("example.cat", "wrong.cat"));
        Reject("D13 CAT architecture", Inf.Replace("CatalogFile.NTamd64", "CatalogFile.NTx86"));
        Reject("D13 duplicate CAT", Inf.Replace("PnpLockdown", "CatalogFile=example.cat\nPnpLockdown"));

        var extra = FileInRoot("other.inf");
        File.WriteAllText(extra, Inf);
        Reject("D12 multiple INF", Inf);
        File.Delete(extra);
        extra = FileInRoot("extra.dll");
        File.WriteAllText(extra, "fixture only");
        Reject("D14 extra payload", Inf);
        File.Delete(extra);
        if (requested.Count != 0) throw new Exception("An invalid profile reached the trust boundary");
        Reject("D13 INF not in signed catalog", Inf, (_, file) => file.Name == inf ? null : Signer);
        Reject("D13 SYS not in signed catalog", Inf, (_, file) => file.Name == sys ? null : Signer);
        Reject("D13 unexpected signer suffix", Inf, (_, _) => Signer + ", OU=Different");
        Reject("D13 signer not trusted", Inf, (_, _) => null);
        using (var verified = Open(Inf))
        {
            if (verified.InfPath != inf || verified.InfSha256 != Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(inf))) ||
                !requested.SequenceEqual([inf, sys])) throw new Exception("Verification skipped a file or selected an unrelated INF");
            foreach (var path in new[] { inf, sys, cat })
            {
                try { using var writer = File.OpenWrite(path); }
                catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) { continue; }
                throw new Exception("A verified package member could be changed during dispatch.");
            }
        }
        // A synthetic reparse directory must terminate the walk before inspecting
        // any descendant, even when the candidate members themselves look clean.
        foreach (var marked in new[] { AppPaths.DataDirectory, root, inf, cat, sys })
        {
            var inspected = false;
            var denied = false;
            FileAttributes ReadAttributes(string path)
            {
                if (path.StartsWith(marked + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("D13 crossed a simulated reparse directory: " + Path.GetFileName(marked));
                if (!path.Equals(marked, StringComparison.OrdinalIgnoreCase)) return File.GetAttributes(path);
                inspected = true;
                return File.GetAttributes(path) | FileAttributes.ReparsePoint;
            }
            try
            {
                using var invalid = DriverInfPackage.OpenVerified(root, item, new Version(10, 0, 22631),
                    Architecture.X64, (_, _) => throw new Exception("Untrusted path reached verification"), ReadAttributes);
            }
            catch (InvalidOperationException) { denied = true; }
            if (!denied || !inspected) throw new Exception("D13 did not inspect and reject the simulated reparse point");
        }
        Console.WriteLine("PASS D13 simulated reparse ancestor, stage and members refused before descent or trust");

        // A flattened stage must never resolve a child directory written after extraction.
        var parent = Path.Combine(AppPaths.DataDirectory, "other-stage");
        var nested = Directory.CreateDirectory(Path.Combine(parent, "nested")).FullName;
        foreach (var source in new[] { inf, cat, sys })
            File.Copy(source, Path.Combine(nested, Path.GetFileName(source)));
        var blocked = false;
        try
        {
            using var invalid = DriverInfPackage.OpenVerified(parent, item, new Version(10, 0, 22631),
                Architecture.X64, (_, _) => Signer);
        }
        catch (InvalidOperationException) { blocked = true; }
        if (!blocked) throw new Exception("D13 selected members below a child of the flat staging directory");
        Console.WriteLine("PASS D13 only immediate children of the stage accepted");

        var digest = Enumerable.Range(0, 32).Select(n => (byte)n).ToArray();
        if (DriverInfTrust.CatalogMemberTag(digest, 32) != "000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F" ||
            DriverInfTrust.CatalogMemberTag(digest, 20) is not null ||
            DriverInfTrust.CatalogMemberTag(new byte[20], 20) is not null ||
            DriverInfTrust.CatalogMemberTag(new byte[64], 64) is not null)
            throw new Exception("D13 invalid SHA-256 catalog member tag or size accepted");
        Console.WriteLine("PASS D13 only SHA-256 catalog member tags with exact length");

        const string usb = @"USB\VID_1111&PID_2222&MI_01";
        item.CompatibleHardwareIds = [usb];
        using var verifiedUsb = Open(Inf.Replace(Id, usb).Replace("CatalogFile.NTamd64", "CatalogFile"));
        Console.WriteLine("PASS exact PCI and USB packages; trust boundary simulated; files pinned; installations=0");
    }
}
