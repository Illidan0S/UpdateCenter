using UpdateCenter.Models;
using UpdateCenter.Services;
using static UpdateCenter.Services.DriverExtensionGuard;

internal static class DriverExtensionTests
{
    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Production root");
        const string hw = @"PCI\VEN_8086&DEV_2725&SUBSYS_00208086";
        const string generic = @"PCI\VEN_8086&DEV_2725";
        const string cls = @"PCI\CC_0280";
        var target = new DriverInventoryItem
        {
            DeviceId = hw + @"&REV_1A\FIXTURE", DeviceClass = "Net", InfName = "oem8.inf",
            HardwareIds = [hw + "&REV_1A", hw], CompatibleIds = [generic, cls]
        };
        var net = new Inf("Net", new("4d36e972-e325-11ce-bfc1-08002be10318"), []);
        var extension = new Inf("Extension", new("e2f84ce7-8efa-411c-aa69-97454ca4cb57"), [hw.ToLowerInvariant()]);
        int blocked = 0;
        void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (InvalidOperationException) { blocked++; return; }
            throw new Exception("OEM check failed to veto " + name);
        }
        void Check(Inf other, bool child = false, Func<IEnumerable<string>>? files = null,
            CancellationToken token = default) =>
            RequireClear(target, token, files ?? (() => ["oem8.inf", "oem12.inf"]),
                file => file == target.InfName ? net : other, id => id == target.DeviceId ? child : throw new Exception("Wrong device"));

        Reject("exact hardware extension", () => Check(extension));
        Reject("compatible family", () => Check(extension with { Ids = [generic] }));
        Reject("device class", () => Check(extension with { Ids = [@"USB\VID_0001", cls] }));
        Reject("revision", () => Check(extension with { Ids = [hw + "&REV_1A"] }));
        Reject("class disagreement", () => Check(extension with { ClassId = net.ClassId }));
        Reject("GUID disagreement", () => Check(extension with { ClassName = "Net" }));
        Reject("unresolved extension", () => Check(extension with { Ids = [] }));
        Reject("unknown class", () => Check(net with { ClassId = Guid.Empty }));
        Reject("missing base", () => Check(net, files: () => ["oem12.inf"]));
        Reject("child component", () => Check(net, child: true));
        Reject("inventory failed", () => Check(net, files: () => throw new IOException("synthetic")));
        int calls = 0;
        Reject("changed inventory", () => Check(net, files: () => ++calls == 1 ? ["oem8.inf"] : ["oem8.inf","oem12.inf"]));
        Reject("unreadable INF", () => RequireClear(target, default, () => ["oem8.inf"], _ => throw new IOException(), _ => false));
        target.CompatibleIds = [];
        Reject("missing compatible IDs", () => Check(net));
        target.CompatibleIds = [generic, cls];
        Check(net);
        Check(extension with { Ids = [@"PCI\VEN_8086&DEV_2725&SUBSYS_FFFF0000", @"USB\VID_0001"] });
        try
        {
            Check(net, token: new CancellationToken(true));
            throw new Exception("Ignored cancellation");
        }
        catch (OperationCanceledException) {}

        var sections = new Dictionary<string, IReadOnlyList<string[]>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Manufacturer"] = [["Adapter", "NTamd64", "NTamd64.10.0...22000"], ["Generic"]],
            ["Adapter.NTamd64"] = [["Install", @"USB\VID_0001", generic]],
            ["Adapter.NTamd64.10.0...22000"] = [["InstallNew", hw]],
            ["Generic"] = [["Svc", cls]]
        };
        IReadOnlyList<string> Parse() => DriverExtensionGuard.Models(section =>
            sections.TryGetValue(section, out var lines) ? lines : throw new InvalidDataException());
        if (!new HashSet<string>(Parse()).SetEquals([@"USB\VID_0001", generic, hw, cls]))
            throw new Exception("Model or compatible ID ignored");
        foreach (var invalid in new string[][][] { [], [["NoDevice"]], [["Setup", "%Unknown%"]], [["Setup", ""]] })
        {
            sections["Generic"] = invalid;
            try { Parse(); }
            catch (InvalidDataException) { blocked++; continue; }
            throw new Exception("Malformed extension data accepted");
        }
        Console.WriteLine($"PASS OEM extension policy, {blocked} vetoes, unrelated models allowed, all decorations and compatible IDs, cancellation. Synthetic only.");
    }
}
