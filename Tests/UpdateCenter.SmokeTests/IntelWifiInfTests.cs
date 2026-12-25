using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Services;

internal static class IntelWifiInfTests
{
    private const string Prefix = @"PCI\VEN_8086&DEV_2725&SUBSYS_";
    private const string Id = Prefix + "00208086";
    private const string Sha512 = "692F884D56E77C7275D42085C93AF41B62D426F2044E20612F1DE762D969B7EB" +
                                  "598CB20251306EC2018E0496B4FF59B4E0834302FA4158F8998D060F575B0DD0";

    internal static void Run(string archivePath)
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        using var stream = File.OpenRead(archivePath);
        if (stream.Length != 64545271 || Convert.ToHexString(SHA512.HashData(stream)) != Sha512)
            throw new InvalidDataException("Unexpected Intel D3 archive");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("Netwtw6e.INF")!.Open(), Encoding.Unicode);
        var inf = reader.ReadToEnd();

        foreach (var build in new[] { 17763, 21261, 21262, 22631 })
        foreach (var sub in new[] { "00208086", "00248086", "20208086", "40208086", "60208086", "60248086", "E0208086", "E0248086" })
        {
            var ids = IntelWifiInf.Validate(inf, Prefix + sub, build);
            if (ids.Count != 237 || !ids.Contains(Id.ToLowerInvariant()) ||
                !ids.Contains(Prefix + "16731A56") || !ids.Contains(Prefix + "16741A56") ||
                !ids.Contains(@"PCI\VEN_8086&DEV_272B&SUBSYS_00F08086"))
                throw new InvalidOperationException("Missing competing model");
        }
        Console.WriteLine("PASS Intel AX210: 8 exact variants across 4 builds, 237 competing model IDs retained");

        void Reject(string name, string text, string id = Id, int build = 22631)
        {
            try { IntelWifiInf.Validate(text, id, build); }
            catch (InvalidOperationException) { Console.WriteLine("PASS Intel INF refused " + name); return; }
            throw new InvalidOperationException("Accepted " + name);
        }
        void Mutate(string name, string from, string to)
        {
            var changed = inf.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            if (changed == inf) throw new InvalidDataException("Mutation missed " + name);
            Reject(name, changed);
        }

        Reject("unsupported build", inf, build: 17762);
        Reject("generic PCI", inf, @"PCI\VEN_8086&DEV_2725");
        Reject("Killer 1675w", inf, Prefix + "16731A56");
        Reject("Killer 1675x", inf, Prefix + "16741A56");
        Reject("unlisted AX210 subsystem", inf, Prefix + "00008086");
        Reject("different model", inf, @"PCI\VEN_8086&DEV_272B&SUBSYS_00F08086");
        Reject("duplicate manufacturer", inf + "\r\n[Manufacturer]\r\n");
        Reject("firmware directive", inf + "\r\n[Extra]\r\nFirmwareFilename=example.bin\r\n");
        Mutate("wrong platform", "NTamd64.10.0...21262", "NTarm64.10.0...21262");
        Mutate("wrong version", "24.90.0.3", "24.90.0.4");
        Mutate("wrong catalog", "Netwtw6e.cat", "Netwtw08.cat");
        Mutate("wrong device class", "4d36e972", "4d36e971");
        Mutate("duplicate model ID", "SUBSYS_00248086", "SUBSYS_00208086");
        Mutate("additional compatible ID", Id, Id + @",PCI\CC_0200");
        Mutate("altered model description", "AX210 160MHz", "AX211 160MHz");
        Mutate("unrelated include", "netvwifibus.inf", "other.inf");
        Mutate("unknown dependency", "VWiFiBus.Services", "Other.Services");
        Mutate("unexpected service", "Netwtw14, 2", "Other, 2");
        Mutate("wrong service binary", @"%13%\Netwtw14.sys", @"%13%\Netwaw14.sys");
        Mutate("wrong DLL", "IntelIHVRouter14.dll", "IntelIHVRouter16.dll");
        Mutate("wrong DAT", "netwfw14.dat", "netwfw16.dat");
        Mutate("foreign payload", "Netwtw14.sys,,,2", "Netwtw14.sys,,,2\r\nforeign.sys,,,2");

        IntelWifiD8Tests.Run(inf);
    }
}
