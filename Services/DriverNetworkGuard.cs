using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

// Passive local evidence only. A configured interface does not prove Internet reachability.
internal static class DriverNetworkGuard
{
    internal sealed record Adapter(string DeviceId, Guid Id, bool Physical);
    internal sealed record Link(Guid Id, byte[] Mac, NetworkInterfaceType Type, OperationalStatus Status,
        IPAddress[] Local, IPAddress[] Gateways);

    internal static bool? TargetLink(string deviceId, CancellationToken token) => TargetLink(deviceId, token, ReadLocal);

    internal static bool? TargetLink(string deviceId, CancellationToken token,
        Func<CancellationToken, (Adapter[] Adapters, Link[] Links)> read)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var (adapters, links) = read(token);
            token.ThrowIfCancellationRequested();
            // The alternate link and PnP health say nothing about this exact interface.
            var target = FindTarget(deviceId, adapters, links);
            return target?.Status switch
            {
                OperationalStatus.Up => Configured(target),
                OperationalStatus.Down or OperationalStatus.LowerLayerDown => false,
                _ => null
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static void RequireAlternate(string deviceId, CancellationToken token) =>
        RequireAlternate(deviceId, token, ReadLocal);

    internal static void RequireAlternate(string deviceId, CancellationToken token,
        Func<CancellationToken, (Adapter[] Adapters, Link[] Links)> read)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var (adapters, links) = read(token);
            token.ThrowIfCancellationRequested();
            if (HasAlternate(deviceId, adapters, links)) return;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(LocalizationService.Text(
                "Impossibile verificare la seconda connessione di rete. Aggiornamento driver bloccato.",
                "Unable to check the second network connection. Driver update blocked."), ex);
        }
        throw new InvalidOperationException(LocalizationService.Text(
            "Collega un’altra scheda Ethernet o Wi-Fi fisica con un indirizzo IP e un gateway attivi prima di aggiornare questo driver.",
            "Connect another physical Ethernet or Wi-Fi adapter with an active IP address and gateway before updating this driver."));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static Link? Match(Adapter adapter, Adapter[] adapters, Link[] links)
    {
        if (!adapter.Physical || adapter.Id == Guid.Empty || !PhysicalInstance(adapter.DeviceId) ||
            adapters.Count(a => a.Id == adapter.Id || Same(a.DeviceId, adapter.DeviceId)) != 1 ||
            links.Where(l => l.Id == adapter.Id).ToArray() is not [var link] ||
            link.Type is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211) ||
            link.Mac.Length != 6 || (link.Mac[0] & 1) != 0 || !link.Mac.Any(b => b != 0) ||
            links.Count(l => l.Mac.SequenceEqual(link.Mac)) != 1) return null;
        return link;
    }

    private static Link? FindTarget(string deviceId, Adapter[] adapters, Link[] links) =>
        adapters.Where(a => Same(a.DeviceId, deviceId)).ToArray() is [var target] ? Match(target, adapters, links) : null;

    private static bool Configured(Link link) => link.Local.Any(ip =>
        Usable(ip, false) && link.Gateways.Any(gateway => gateway.AddressFamily == ip.AddressFamily &&
            Usable(gateway, true) && !link.Local.Contains(gateway)));

    private static bool HasAlternate(string deviceId, Adapter[] adapters, Link[] links)
    {
        if (FindTarget(deviceId, adapters, links) is null) return false;
        // As in OfficialDriverIdentity, a different revision, subsystem or USB
        // function within the same VEN/DEV or VID/PID family is insufficient.
        return adapters.Any(a => Match(a, adapters, links) is { Status: OperationalStatus.Up } link &&
            !Same(a.DeviceId[..21], deviceId[..21]) && Configured(link));
    }

    private static bool PhysicalInstance(string id) =>
        id.Length is > 22 and <= 4096 && Regex.IsMatch(id,
            @"\A(?:PCI\\VEN_(?!15AD|1AF4|80EE|1414|1AB8|5853)[0-9A-F]{4}&DEV_[0-9A-F]{4}(?:&SUBSYS_[0-9A-F]{8})?(?:&REV_[0-9A-F]{2})?|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&REV_[0-9A-F]{4})?(?:&MI_[0-9A-F]{2})?)\\[^\\\p{C}\s]+\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Usable(IPAddress ip, bool gateway)
    {
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] is > 0 and < 224 and not 127 && !(bytes[0] == 169 && bytes[1] == 254);
        // IPv6 routers commonly use a link-local address. A host needs more than that.
        return ip.AddressFamily == AddressFamily.InterNetworkV6 &&
            ((bytes[0] & 0xE0) == 0x20 || (bytes[0] & 0xFE) == 0xFC || (gateway && ip.IsIPv6LinkLocal));
    }

    private static (Adapter[], Link[]) ReadLocal(CancellationToken token)
    {
        var adapters = new List<Adapter>();
        var links = new List<Link>();
        object? locator = null, service = null, rows = null;
        static void Release(object? obj)
        {
            if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
        }
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!);
            service = ((dynamic)locator!).ConnectServer(".", @"root\StandardCimv2");
            rows = ((dynamic)service).ExecQuery("SELECT InterfaceGuid, PnPDeviceID, HardwareInterface, Virtual FROM MSFT_NetAdapter");
            foreach (dynamic row in (dynamic)rows)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    Guid.TryParse(row.InterfaceGuid as string, out var guid);
                    adapters.Add(new Adapter(row.PnPDeviceID as string ?? "", guid,
                        row.HardwareInterface is true && row.Virtual is false));
                }
                finally { Release(row); }
            }
        }
        finally { Release(rows); Release(service); Release(locator); }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParse(nic.Id, out var guid)) continue;
            var status = nic.OperationalStatus;
            var ip = status == OperationalStatus.Up ? nic.GetIPProperties() : null;
            links.Add(new Link(guid, nic.GetPhysicalAddress().GetAddressBytes(), nic.NetworkInterfaceType, status,
                ip?.UnicastAddresses.Where(a => a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
                    .Select(a => a.Address).ToArray() ?? [],
                ip?.GatewayAddresses.Select(g => g.Address).ToArray() ?? []));
        }
        return (adapters.ToArray(), links.ToArray());
    }
}
