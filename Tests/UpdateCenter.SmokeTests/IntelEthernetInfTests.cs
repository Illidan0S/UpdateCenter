using UpdateCenter.Services;

internal static class IntelEthernetInfTests
{
    private const string Device = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086";
    private const string Other = @"PCI\VEN_8086&DEV_15F3&SUBSYS_00008086";

    // Minimal invented sections and IDs. Never supplied to the Windows helpers.
    internal static readonly string Fixture = string.Join("\n", new[]
    {
        "[Version]", "Signature=\"$Windows NT$\"", "Class=Net", "ClassGUID={4d36e972-e325-11ce-bfc1-08002be10318}",
        "Provider=%Intel%", "PnpLockDown=1", "DriverVer=03/24/2026,2.1.5.12", "CatalogFile=e2fn.cat",
        "[Manufacturer]", "%Intel%=Intel,NTamd64.10.0.1..22000", "%Intel%=Intel,NTamd64.10.0...22000",
        "[Intel.NTamd64.10.0.1..22000]", "QA=I226.10.0.1..22000,"+Device[..21],
        "QA1=I225.10.0.1..22000,"+Other[..21]+"&REV_01", "QA2=I225.10.0.1..22000,"+Other[..21]+"&REV_02",
        "QA3=I225.10.0.1..22000,"+Other[..21]+"&REV_03", "[Intel.NTamd64.10.0...22000]", @"QA4=Dummy,PCI\VEN_8086&DEV_125B",
        "[SourceDisksFiles]", "e2fn.sys=1,,", "e2fnmsg.dll=1,,", "[DestinationDirs]", "DefaultDestDir=13",
        "win10.CopyFiles=13", "MessageDll.CopyFiles=13", "[win10.CopyFiles]", "e2fn.sys,,,2",
        "[MessageDll.CopyFiles]", "e2fnmsg.dll", "[win10.Service]", "ServiceType=1", "StartType=3", @"ServiceBinary=%13%\e2fn.sys"
    }.Concat(new[]{"I225","I226"}.SelectMany(x => new[]
    {
        "["+x+".10.0.1..22000]", "CopyFiles=win10.CopyFiles,MessageDll.CopyFiles",
        "["+x+".10.0.1..22000.HW]", "Include=pci.inf", "Needs=PciIoSpaceNotRequired.HW,PciD3ColdSupported.HW",
        "["+x+".10.0.1..22000.Services]", "AddService=e2fnexpress,2,win10.Service,win10.EventLog"
    })));

    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        IReadOnlySet<string> Parse(string text, string id=Device, int build=26100, bool workstation=true) =>
            IntelEthernetInf.Validate(text,id,"2.1.5.12",build,workstation);
        void Reject(string name, string text, string id=Device, int build=26100, bool workstation=true)
        {
            try { Parse(text,id,build,workstation); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unsafe Ethernet INF accepted: " + name);
        }
        void Mutate(string from, string to)
        {
            var changed=Fixture.Replace(from,to);
            if (changed==Fixture) throw new Exception("Missing fixture text: "+from);
            Reject(from,changed);
        }
        if (Parse(Fixture,Device,22000).Count!=5 || Parse(Fixture,Other).Count!=5)
            throw new Exception("Missing affected models");
        Reject("server",Fixture,workstation:false);
        Reject("Windows 10",Fixture,build:19045);
        Reject("generic inventory",Fixture,Device[..21]);
        Reject("wrong family",Fixture,@"PCI\VEN_8086&DEV_2725&SUBSYS_00008086");
        Mutate("Class=Net","Class=Bluetooth");
        Mutate("4d36e972","4d36e973");
        Mutate("$Windows NT$","$Chicago$");
        Mutate("2.1.5.12","2.1.5.7");
        Mutate("03/24/2026","02/30/2026");
        Mutate("CopyFiles=","DriverVer=10/13/2026,1.0.0.0\nCopyFiles=");
        Mutate("e2fn.cat","other.cat");
        Mutate("CatalogFile=","CatalogFile.NTamd64=extra.cat\nCatalogFile=");
        Mutate("NTamd64","NTarm64");
        Mutate("DEV_125C","DEV_125C&REV_02");
        Mutate("REV_02","REV_04");
        Mutate("QA=I226","Duplicate=I226.10.0.1..22000,"+Device[..21]+"\nQA=I226");
        Mutate("e2fn.sys=1,,","e2fn.sys=1,,\nhelper.exe=1,,");
        Mutate("e2fn.sys=1,,","e2fn.sys=1,subdir");
        Mutate("e2fn.sys,,,2","other.sys,,,2");
        Mutate("e2fnmsg.dll","unrelated.dll");
        Mutate(@"%13%\e2fn.sys",@"%13%\other.sys");
        Mutate("ServiceType=1","ServiceType=16");
        Mutate("CopyFiles=","CoInstallers32=bad.dll\nCopyFiles=");
        Mutate("Include=pci.inf","Include=other.inf");
        Mutate("PciD3ColdSupported.HW","Wrong.HW");
        Mutate("CopyFiles=","RunPreSetupCommands=Setup\nCopyFiles=");
        Mutate("CopyFiles=","CopyINF=helper.inf\nCopyFiles=");
        Mutate("CopyFiles=","ServiceBinary=%13%\\helper.exe\nCopyFiles=");
        Reject("duplicate section",Fixture+"\n[Version]\nClass=Net");
        Reject("trailing null",Fixture+"\0");
        Console.WriteLine("PASS D8 Ethernet workstation decoration, revision, signed payload requirements and helper rejection");
    }
}
