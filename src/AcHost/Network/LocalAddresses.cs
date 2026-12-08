using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AcHost.Network;

public enum AddressKind { Lan, Vpn }

public sealed record LocalAddress(AddressKind Kind, string Label, IPAddress Ip);

/// <summary>Lists this PC's IPv4 addresses, marking the ones on known VPN adapters.</summary>
public static class LocalAddresses
{
    private static readonly string[] VpnNames = { "Radmin", "Hamachi", "ZeroTier", "Tailscale", "WireGuard" };

    public static List<LocalAddress> Get()
    {
        var list = new List<LocalAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var text = nic.Name + " " + nic.Description;
            var vpn = VpnNames.FirstOrDefault(v => text.Contains(v, StringComparison.OrdinalIgnoreCase));

            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = ua.Address;
                if (ip.GetAddressBytes() is [169, 254, ..]) continue; // link-local, unusable

                if (vpn is not null)
                    list.Add(new(AddressKind.Vpn, $"{vpn} VPN", ip));
                else if (nic.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                    list.Add(new(AddressKind.Lan, "Local network", ip));
            }
        }
        return list;
    }

    /// <summary>Web invite link (the format AssettoServer itself prints); clickable in chat apps, opens CM.
    /// acstuff.ru forwards the query to CM unchanged, so a password rides along as <c>plainPassword</c>.</summary>
    public static string ShareLink(IPAddress ip, int httpPort, string password = "") =>
        $"https://acstuff.ru/s/q:race/online/join?{Query(ip, httpPort, password)}";

    /// <summary>Direct Content Manager link, for joining from this PC.</summary>
    public static string CmLink(IPAddress ip, int httpPort, string password = "") =>
        $"acmanager://race/online/join?{Query(ip, httpPort, password)}";

    // CM reads `plainPassword` as is. Its `password` parameter is XOR-encrypted with a key that
    // is not in CM's public source, so we can't produce it.
    private static string Query(IPAddress ip, int httpPort, string password) =>
        $"ip={ip}&httpPort={httpPort}" +
        (password.Length > 0 ? $"&plainPassword={Uri.EscapeDataString(password)}" : "");
}
