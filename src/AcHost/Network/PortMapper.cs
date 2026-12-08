using System.Net;
using Mono.Nat;

namespace AcHost.Network;

public sealed record PortMapResult(bool Success, IPAddress? ExternalIp, string Message);

/// <summary>Opens the server ports on the router with UPnP / NAT-PMP and removes them again.</summary>
public sealed class PortMapper
{
    private INatDevice? _device;
    private readonly List<Mapping> _mappings = new();

    public async Task<PortMapResult> MapAsync(int tcpUdpPort, int httpPort, TimeSpan timeout)
    {
        _device = await DiscoverAsync(timeout);
        if (_device is null)
            return new(false, null, "No UPnP router found (UPnP may be turned off on the router).");

        IPAddress? external = null;
        try { external = await _device.GetExternalIPAsync(); }
        catch (Exception) { /* some routers refuse this but still map ports */ }

        var lifetime = _device.NatProtocol == NatProtocol.Pmp ? 7200 : 0;
        var wanted = new[]
        {
            new Mapping(Protocol.Tcp, tcpUdpPort, tcpUdpPort, lifetime, "AC Host game TCP"),
            new Mapping(Protocol.Udp, tcpUdpPort, tcpUdpPort, lifetime, "AC Host game UDP"),
            new Mapping(Protocol.Tcp, httpPort, httpPort, lifetime, "AC Host HTTP"),
        };
        var failed = new List<string>();
        foreach (var m in wanted)
        {
            try
            {
                _mappings.Add(await _device.CreatePortMapAsync(m));
            }
            catch (Exception ex)
            {
                failed.Add($"{m.Protocol} {m.PublicPort}: {ex.Message}");
            }
        }

        if (failed.Count > 0)
            return new(false, external, "The router refused some ports: " + string.Join("; ", failed));
        if (external is not null && IsNotPublic(external))
            return new(false, external,
                $"Ports opened, but the router's internet address {external} is not public " +
                "(your provider probably uses CGNAT). Friends can't reach you this way; use a VPN.");
        return new(true, external, "Ports opened on the router with UPnP.");
    }

    public async Task UnmapAsync()
    {
        if (_device is null) return;
        foreach (var m in _mappings)
        {
            try { await _device.DeletePortMapAsync(m); } catch (Exception) { }
        }
        _mappings.Clear();
    }

    private static async Task<INatDevice?> DiscoverAsync(TimeSpan timeout)
    {
        var found = new TaskCompletionSource<INatDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFound(object? sender, DeviceEventArgs e) => found.TrySetResult(e.Device);

        NatUtility.DeviceFound += OnFound;
        try
        {
            NatUtility.StartDiscovery(NatProtocol.Upnp, NatProtocol.Pmp);
            var done = await Task.WhenAny(found.Task, Task.Delay(timeout));
            return done == found.Task ? found.Task.Result : null;
        }
        finally
        {
            NatUtility.StopDiscovery();
            NatUtility.DeviceFound -= OnFound;
        }
    }

    /// <summary>Private (RFC 1918) or carrier-grade NAT (100.64.0.0/10) addresses.</summary>
    public static bool IsNotPublic(IPAddress ip)
    {
        var b = ip.MapToIPv4().GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] is >= 64 and <= 127)
            || b[0] == 127;
    }
}
