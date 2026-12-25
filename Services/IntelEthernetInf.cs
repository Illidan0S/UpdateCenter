using System.Text.RegularExpressions;
using static UpdateCenter.Services.DriverInfPackage;

namespace UpdateCenter.Services;

// Semantic checks for the hash-pinned Intel 31.3 W11 group only. Do not use
// this subset as a general parser or as authorization for an unpinned INF.
internal static class IntelEthernetInf
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const string Workstation = "NTamd64.10.0.1..22000";
    private const string Generic = "NTamd64.10.0...22000";
    private const string Family = @"PCI\\VEN_8086&DEV_(?:0D9F|125B|125C|125D|15F2|15F3|3100|3101|3102|5502|5503)";
    internal static IReadOnlyList<string> Revisions { get; } = Array.AsReadOnly(new[] { "01", "02", "03" });

    internal static bool IsAffectedFamily(string hardware) =>
        Regex.IsMatch(hardware,@"\A"+Family+@"(?=&|\\|\z)",Options);

    internal static IReadOnlySet<string> Validate(string text, string id, string version, int build, bool workstation)
    {
        if (!workstation || build < 22000 || version != IntelWiredRelease.Version ||
            string.IsNullOrEmpty(text) || text.Length > 1024*1024 || text.Contains('\0') ||
            !Regex.IsMatch(id,@"\APCI\\VEN_8086&DEV_(?:15F3|125C)&SUBSYS_[0-9A-F]{8}\z",Options)) throw Invalid();

        var sections = Parse(text);
        List<string> Lines(string name) =>
            sections.TryGetValue(name,out var lines) && lines.Count > 0 ? lines : throw Invalid();
        void Expect(string name, string key, string expected)
        {
            var values = Lines(name).Select(line => line.Split('=',2,StringSplitOptions.TrimEntries))
                .Where(pair => IgnoreCase.Equals(pair[0],key)).ToList();
            if (values is not [[_,var value]] || !IgnoreCase.Equals(value.Replace(" ",""),expected)) throw Invalid();
        }
        void Only(string name, string line)
        {
            if (Lines(name) is not [var single] || !IgnoreCase.Equals(single.Replace(" ",""),line)) throw Invalid();
        }

        if (Lines("Version").Count != 7) throw Invalid();
        Expect("Version","Signature","\"$WindowsNT$\"");
        Expect("Version","Class","Net");
        Expect("Version","ClassGUID","{4d36e972-e325-11ce-bfc1-08002be10318}");
        Expect("Version","Provider","%Intel%");
        Expect("Version","PnpLockDown","1");
        Expect("Version","DriverVer","03/24/2026,"+version);
        Expect("Version","CatalogFile","e2fn.cat");
        if (!Lines("Manufacturer").Select(x => x.Replace(" ","")).SequenceEqual(
            ["%Intel%=Intel,"+Workstation,"%Intel%=Intel,"+Generic],IgnoreCase)) throw Invalid();

        // Both model sections share the same build. Only the workstation one
        // advertises I225-V (three revisions) and I226-V (all revisions).
        var affected = new HashSet<string>(IgnoreCase);
        var supported = new HashSet<string>(IgnoreCase);
        foreach (var suffix in new[] { Workstation,Generic })
        {
            var unique = new HashSet<string>(IgnoreCase);
            foreach (var row in Lines("Intel."+suffix))
            {
                if (row.Split(['=',','],StringSplitOptions.TrimEntries) is not [_,var install,var hardware] ||
                    !Regex.IsMatch(hardware,@"\A"+Family+@"(?:&SUBSYS_[0-9A-F]{8}|&REV_[0-9A-F]{2})?\z",Options) ||
                    !unique.Add(hardware)) throw Invalid();
                affected.Add(hardware);
                var dev = hardware[17..21].ToUpperInvariant();
                if (dev is not ("15F3" or "125C")) continue;
                var expected = (dev == "15F3" ? "I225" : "I226") + ".10.0.1..22000";
                if (suffix != Workstation || !IgnoreCase.Equals(install,expected)) throw Invalid();
                supported.Add(hardware);
            }
        }
        if (!supported.SetEquals(Revisions.Select(rev => @"PCI\VEN_8086&DEV_15F3&REV_"+rev)
             .Append(@"PCI\VEN_8086&DEV_125C"))) throw Invalid();

        if (Lines("SourceDisksFiles").Count != 2 || Lines("DestinationDirs").Count != 3) throw Invalid();
        Expect("SourceDisksFiles","e2fn.sys","1,,");
        Expect("SourceDisksFiles","e2fnmsg.dll","1,,");
        Expect("DestinationDirs","DefaultDestDir","13");
        Expect("DestinationDirs","win10.CopyFiles","13");
        Expect("DestinationDirs","MessageDll.CopyFiles","13");
        Only("win10.CopyFiles","e2fn.sys,,,2");
        Only("MessageDll.CopyFiles","e2fnmsg.dll");
        foreach (var target in new[] { "I225.10.0.1..22000", "I226.10.0.1..22000" })
        {
            Expect(target,"CopyFiles","win10.CopyFiles,MessageDll.CopyFiles");
            Expect(target+".HW","Include","pci.inf");
            Expect(target+".HW","Needs","PciIoSpaceNotRequired.HW,PciD3ColdSupported.HW");
            Only(target+".Services","AddService=e2fnexpress,2,win10.Service,win10.EventLog");
        }
        Expect("win10.Service","ServiceType","1");
        Expect("win10.Service","StartType","3");
        Expect("win10.Service","ServiceBinary",@"%13%\e2fn.sys");
        return affected;
    }

    private static Dictionary<string,List<string>> Parse(string text)
    {
        var sections = new Dictionary<string,List<string>>(IgnoreCase);
        string? current = null;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 4096) throw Invalid();
            var value = line.Split(';',2)[0].Trim();
            if (value.Length == 0) continue;
            if (value.StartsWith('['))
            {
                if (!value.EndsWith(']') || !Regex.IsMatch(value[1..^1],@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,126}\z") ||
                    !sections.TryAdd(current=value[1..^1],[])) throw Invalid();
                continue;
            }
            if (current == null || value.EndsWith('\\') ||
                Regex.IsMatch(value,@"firmware|bios|uefi|\.(?:exe|com|bat|cmd|ps1|vbs|msi|efi)\b",Options) ||
                Regex.IsMatch(value,@"\A(?:CopyINF|AddSoftware|AddComponent|RegisterDlls|UnregisterDlls|CoInstallers32|RunPreSetupCommands|RunPostSetupCommands)\s*=",Options) ||
                !IgnoreCase.Equals(current,"Version") && Regex.IsMatch(value,@"\ADriverVer\s*=",Options) ||
                !current.EndsWith(".HW",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(value,@"\A(?:Include|Needs)\s*=",Options))
                throw Invalid();
            sections[current].Add(value);
        }
        return sections;
    }
}
