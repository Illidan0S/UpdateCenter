using System.Net;
using System.Net.NetworkInformation;
using UpdateCenter.Services;
using static UpdateCenter.Services.DriverNetworkGuard;

internal static class DriverNetworkGuardTests
{
    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        var target = new Adapter(@"PCI\VEN_8086&DEV_2725&SUBSYS_00248086&REV_1A\4&10&0&00E0", Guid.NewGuid(), true);
        var alternate = new Adapter(@"PCI\VEN_8086&DEV_125C&SUBSYS_00008086&REV_01\4&22&0&00E1", Guid.NewGuid(), true);
        var wifi = new Link(target.Id, [0x00,1,2,3,4,5], NetworkInterfaceType.Wireless80211,
            OperationalStatus.Up, [IPAddress.Parse("10.0.0.2")], [IPAddress.Parse("10.0.0.1")]);
        var ethernet = new Link(alternate.Id, [0x02,6,7,8,9,10], NetworkInterfaceType.Ethernet,
            OperationalStatus.Up, [IPAddress.Parse("192.168.1.2")], [IPAddress.Parse("192.168.1.1")]);

        int blocked = 0;
        void Reject(string name, Adapter[]? adapters = null, Link[]? links = null)
        {
            try { RequireAlternate(target.DeviceId, default, _ => (adapters ?? [target, alternate], links ?? [wifi, ethernet])); }
            catch (InvalidOperationException) { blocked++; return; }
            throw new Exception("Unsafe alternate network accepted: " + name);
        }
        Reject("target only", [target], [wifi]);
        Reject("no target", [alternate]);
        Reject("target not exact", [target with { DeviceId = target.DeviceId + "1" }, alternate]);
        Reject("nonphysical target", [target with { Physical = false }, alternate]);
        Reject("duplicate PnP", [target, alternate, alternate with { Id = Guid.NewGuid() }]);
        Reject("duplicate adapter GUID", [target, alternate, alternate with { DeviceId = "" }]);
        Reject("duplicate link GUID", links: [wifi, ethernet, ethernet]);
        Reject("missing target link", links: [ethernet]);
        Reject("same MAC", links: [wifi, ethernet with { Mac = [..wifi.Mac] }]);
        Reject("missing MAC", links: [wifi, ethernet with { Mac = [] }]);
        Reject("unusable MAC", links: [wifi, ethernet with { Mac = new byte[6] }]);
        Reject("multicast MAC", links: [wifi, ethernet with { Mac = [1,2,3,4,5,6] }]);
        Reject("virtual", [target, alternate with { Physical = false }]);
        Reject("missing GUID", [target, alternate with { Id = Guid.Empty }], [wifi, ethernet with { Id = Guid.Empty }]);
        foreach (var id in new[] { "", @"ROOT\NET\0000", @"SWD\VPN\VNIC", @"PCI\VEN_15AD&DEV_07B0\VM",
            @"PCI\VEN_8086&DEV_2725&SUBSYS_DEADBEEF\OTHER", @"USB\VID_0001&PID_1234", @"PCI\VEN_XXXX&DEV_125C\1" })
            Reject("PnP " + id, [target, alternate with { DeviceId = id }]);
        foreach (var type in new[] { NetworkInterfaceType.Loopback, NetworkInterfaceType.Ppp, NetworkInterfaceType.Tunnel,
            NetworkInterfaceType.Unknown })
            Reject(type.ToString(), links: [wifi, ethernet with { Type = type }]);
        Reject("down", links: [wifi, ethernet with { Status = OperationalStatus.Down }]);
        Reject("no gateway", links: [wifi, ethernet with { Gateways = [] }]);
        Reject("no address", links: [wifi, ethernet with { Local = [] }]);
        Reject("gateway is this host", links: [wifi, ethernet with { Gateways = ethernet.Local }]);
        foreach (string ip in new[] { "0.0.0.0", "127.0.0.1", "169.254.4.3", "224.1.2.3", "255.255.255.255", "fe80::1" })
        {
            Reject("address " + ip, links: [wifi, ethernet with { Local = [IPAddress.Parse(ip)] }]);
            Reject("gateway " + ip, links: [wifi, ethernet with { Gateways = [IPAddress.Parse(ip)] }]);
        }
        var ipv6 = ethernet with { Local = [IPAddress.Parse("fd01::5")], Gateways = [IPAddress.Parse("fe80::1")] };
        foreach (string ip in new[] { "::", "::1", "ff02::1", "fe80::2", "::ffff:192.168.1.2" })
            Reject("IPv6 " + ip, links: [wifi, ipv6 with { Local = [IPAddress.Parse(ip)] }]);

        // No real inventory, sockets or native driver operations, including the exception paths.
        RequireAlternate(target.DeviceId.ToLowerInvariant(), default, _ => ([target, alternate], [wifi, ethernet]));
        RequireAlternate(alternate.DeviceId, default, _ => ([target, alternate], [wifi, ethernet with { Status = OperationalStatus.Down }]));
        RequireAlternate(target.DeviceId, default, _ => ([target, alternate], [wifi, ipv6]));
        var usb = alternate with { DeviceId = @"USB\VID_0BDA&PID_8153&MI_00\ABC" };
        RequireAlternate(target.DeviceId, default, _ => ([target, usb], [wifi, ethernet]));
        try
        {
            RequireAlternate(usb.DeviceId, default, _ => ([usb, target with { DeviceId = @"USB\VID_0BDA&PID_8153&MI_01\XYZ" }], [wifi, ethernet]));
            throw new Exception("Second USB function accepted");
        }
        catch (InvalidOperationException) { blocked++; }
        try
        {
            RequireAlternate(target.DeviceId, default, _ => throw new IOException("Synthetic inventory failure"));
            throw new Exception("Unreadable inventory accepted");
        }
        catch (InvalidOperationException) { blocked++; }
        try
        {
            RequireAlternate(target.DeviceId, new CancellationToken(true), _ => throw new Exception("Inventory after cancellation"));
            throw new Exception("Cancelled guard accepted");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine($"PASS driver alternate network, 4 accepted, {blocked} blocked, cancellation propagated (synthetic only)");
        CheckTarget(target, alternate, wifi, ethernet, ipv6);
    }

    private static void CheckTarget(Adapter target, Adapter alternate, Link wifi, Link ethernet, Link ipv6)
    {
        int count = 0;
        void Expect(string name, bool? expected, Adapter[] adapters, Link[] links, string? id = null)
        {
            int reads = 0;
            bool? actual = TargetLink(id ?? target.DeviceId, default, _ =>
            {
                reads++;
                return (adapters, links);
            });
            if (actual != expected || reads != 1) throw new Exception($"Incorrect target link evidence: {name}");
            count++;
        }

        // A healthy second connection is never evidence about the updated interface.
        Expect("Wi-Fi alone", true, [target], [wifi], target.DeviceId.ToLowerInvariant());
        Expect("Ethernet alone", true, [alternate], [ethernet], alternate.DeviceId);
        Expect("IPv6 link-local router", true, [alternate], [ipv6], alternate.DeviceId);
        Expect("alternate up, target down", false, [target, alternate],
            [ethernet, wifi with { Status = OperationalStatus.Down }]);
        Expect("lower layer down", false, [target], [wifi with { Status = OperationalStatus.LowerLayerDown }]);
        Expect("no gateway", false, [target, alternate], [wifi with { Gateways = [] }, ethernet]);
        Expect("no address", false, [target, alternate], [wifi with { Local = [] }, ethernet]);
        Expect("gateway is host", false, [target], [wifi with { Gateways = wifi.Local }]);
        Expect("APIPA", false, [target], [wifi with { Local = [IPAddress.Parse("169.254.10.2")] }]);
        Expect("mixed IP families", false, [target], [wifi with { Gateways = ipv6.Gateways }]);
        Expect("different instance", null, [target with { DeviceId = target.DeviceId + "A" }], [wifi]);
        Expect("only alternate visible", null, [alternate], [ethernet]);
        Expect("target not physical", null, [target with { Physical = false }], [wifi]);
        Expect("unbound interface", null, [target], [ethernet]);
        Expect("duplicate instance", null, [target, target with { Id = alternate.Id }], [wifi, ethernet]);
        Expect("shared GUID", null, [target, alternate with { Id = target.Id }], [wifi]);
        Expect("duplicate link", null, [target], [wifi, wifi]);
        Expect("cloned MAC", null, [target, alternate], [wifi, ethernet with { Mac = [..wifi.Mac] }]);
        Expect("tunnel", null, [target], [wifi with { Type = NetworkInterfaceType.Tunnel }]);
        Expect("unresolved status", null, [target], [wifi with { Status = OperationalStatus.Unknown }]);
        Expect("removed target", null, [target], [wifi with { Status = OperationalStatus.NotPresent }]);
        if (TargetLink(target.DeviceId, default, _ => throw new IOException("Synthetic failure")) != null)
            throw new Exception("Unavailable target inventory misreported");
        using var cancel = new CancellationTokenSource();
        try
        {
            TargetLink(target.DeviceId, cancel.Token, _ => { cancel.Cancel(); return ([target], [wifi]); });
            throw new Exception("Target probe swallowed cancellation");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine($"PASS D10 target link, {count} snapshots, unavailable inventory and cancellation (passive, synthetic only)");
    }
}
