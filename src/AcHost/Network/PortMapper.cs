using System.IO;
using System.Net;
using System.Text.Json;
using AcHost.Server;
using Mono.Nat;

namespace AcHost.Network;

public sealed record PortMapResult(bool Success, IPAddress? ExternalIp, string Message);

/// <summary>
/// Opens the server ports on the router with UPnP / NAT-PMP and removes them again.
/// Mappings are leased for <see cref="LeaseSeconds"/> and renewed while hosting, so a crash
/// leaves them open for at most that long on routers that honour leases. Routers that only
/// take permanent mappings get one, and the open mappings are written to
/// <c>portmaps.json</c> so the next launch can remove what a crash left behind.
/// </summary>
public sealed class PortMapper : IDisposable
{
    public const int LeaseSeconds = 3600;
    private const string DescriptionPrefix = "AC Host ";

    private static string StateFile => Path.Combine(ServerInstall.DataDir, "portmaps.json");

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly List<Mapping> _mappings = new();
    private INatDevice? _device;
    private Timer? _renewTimer;

    /// <summary>Messages for the app log (renewal failures, leftover cleanup).</summary>
    public event Action<string>? Log;

    public async Task<PortMapResult> MapAsync(int tcpUdpPort, int httpPort, TimeSpan timeout)
    {
        await _lock.WaitAsync();
        try
        {
            _device = await DiscoverAsync(timeout);
            if (_device is null)
                return new(false, null, "No UPnP router found (UPnP may be turned off on the router).");

            IPAddress? external = null;
            try { external = await _device.GetExternalIPAsync(); }
            catch (Exception) { /* some routers refuse this but still map ports */ }

            var wanted = new[]
            {
                (Protocol.Tcp, tcpUdpPort, DescriptionPrefix + "game TCP"),
                (Protocol.Udp, tcpUdpPort, DescriptionPrefix + "game UDP"),
                (Protocol.Tcp, httpPort, DescriptionPrefix + "HTTP"),
            };
            var failed = new List<string>();
            foreach (var (protocol, port, description) in wanted)
            {
                try
                {
                    _mappings.Add(await CreateLeasedAsync(_device, protocol, port, description));
                }
                catch (Exception ex)
                {
                    failed.Add($"{protocol} {port}: {ex.Message}");
                }
            }
            SaveState();
            StartRenewing();

            if (failed.Count > 0)
                return new(false, external, "The router refused some ports: " + string.Join("; ", failed));
            if (external is not null && IsNotPublic(external))
                return new(false, external,
                    $"Ports opened, but the router's internet address {external} is not public " +
                    "(your provider probably uses CGNAT). Friends can't reach you this way; use a VPN.");
            return new(true, external, "Ports opened on the router with UPnP.");
        }
        finally { _lock.Release(); }
    }

    public async Task UnmapAsync()
    {
        await _lock.WaitAsync();
        try
        {
            StopRenewing();
            var stillOpen = new List<Mapping>();
            if (_device is not null)
            {
                foreach (var m in _mappings)
                {
                    try { await _device.DeletePortMapAsync(m); }
                    catch (Exception) { stillOpen.Add(m); }
                }
            }
            // Mappings the router would not remove stay in portmaps.json for the next launch.
            _mappings.Clear();
            _mappings.AddRange(stillOpen);
            SaveState();
            _mappings.Clear();
        }
        finally { _lock.Release(); }
    }

    /// <summary>
    /// Removes mappings that a crashed session left on the router (listed in portmaps.json).
    /// Call once at launch; a Start meanwhile waits for it.
    /// </summary>
    public async Task CleanUpLeftoversAsync(TimeSpan timeout)
    {
        await _lock.WaitAsync();
        try
        {
            // A session started in this run owns the file now: nothing left over to clean.
            if (_device is not null || !File.Exists(StateFile)) return;
            List<SavedMapping>? leftovers;
            try { leftovers = JsonSerializer.Deserialize<List<SavedMapping>>(File.ReadAllText(StateFile)); }
            catch (Exception) { leftovers = null; }
            if (leftovers is not { Count: > 0 }) { DeleteStateFile(); return; }

            var device = await DiscoverAsync(timeout);
            if (device is null) return; // keep the file and try again next launch

            var removed = 0;
            foreach (var saved in leftovers)
            {
                try
                {
                    // Only remove a mapping that is still ours: same port and our description.
                    var current = await device.GetSpecificMappingAsync(saved.Protocol, saved.PublicPort);
                    if (current.Description?.StartsWith(DescriptionPrefix, StringComparison.Ordinal) != true) continue;
                    await device.DeletePortMapAsync(current);
                    removed++;
                }
                catch (Exception) { /* not there any more */ }
            }
            DeleteStateFile();
            if (removed > 0)
                Log?.Invoke($"Removed {removed} router port mapping{(removed == 1 ? "" : "s")} left over from the last session.");
        }
        finally { _lock.Release(); }
    }

    /// <summary>Leases first; routers that only allow permanent mappings (UPnP error 725) get one.</summary>
    private static async Task<Mapping> CreateLeasedAsync(INatDevice device, Protocol protocol, int port, string description)
    {
        try
        {
            return await device.CreatePortMapAsync(new Mapping(protocol, port, port, LeaseSeconds, description));
        }
        catch (Exception) when (device.NatProtocol == NatProtocol.Upnp)
        {
            return await device.CreatePortMapAsync(new Mapping(protocol, port, port, 0, description));
        }
    }

    private void StartRenewing()
    {
        StopRenewing();
        if (!_mappings.Any(m => m.Lifetime > 0)) return;
        var every = TimeSpan.FromSeconds(LeaseSeconds / 2);
        _renewTimer = new Timer(_ => _ = RenewAsync(), null, every, every);
    }

    private void StopRenewing()
    {
        _renewTimer?.Dispose();
        _renewTimer = null;
    }

    private async Task RenewAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_device is null) return;
            for (var i = 0; i < _mappings.Count; i++)
            {
                var m = _mappings[i];
                if (m.Lifetime <= 0) continue;
                try
                {
                    _mappings[i] = await _device.CreatePortMapAsync(
                        new Mapping(m.Protocol, m.PrivatePort, m.PublicPort, LeaseSeconds, m.Description));
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"Could not renew router port {m.Protocol} {m.PublicPort}: {ex.Message}");
                }
            }
        }
        finally { _lock.Release(); }
    }

    private void SaveState()
    {
        try
        {
            if (_mappings.Count == 0) { DeleteStateFile(); return; }
            Directory.CreateDirectory(ServerInstall.DataDir);
            var saved = _mappings.Select(m => new SavedMapping(m.Protocol, m.PublicPort)).ToList();
            File.WriteAllText(StateFile, JsonSerializer.Serialize(saved));
        }
        catch (Exception) { /* best effort */ }
    }

    private static void DeleteStateFile()
    {
        try { File.Delete(StateFile); } catch (Exception) { }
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

    public void Dispose() => StopRenewing();

    private sealed record SavedMapping(Protocol Protocol, int PublicPort);
}
