using System.IO;
using System.Net;
using AcHost.Server;

namespace AcHost.Tunnel;

/// <summary>
/// The embedded ZeroTier node. libzt allows one node per process, so it is started once and kept
/// for the app's lifetime. Everyone joins the same controller-less ad-hoc network; a host is
/// found by its node id, which is the join code.
/// </summary>
public static class ZtService
{
    /// <summary>
    /// Ad-hoc networks only carry TCP/UDP for ports in their range. The tunnel uses 9610-9612 for the
    /// server, 9613 for friends (FriendLink) and 9614 for shared mods.
    /// </summary>
    public const ushort PortRangeStart = 9600, PortRangeEnd = 9699;
    public const int HttpPort = 9610, GameTcpPort = 9611, GameUdpPort = 9612, ContentPort = 9614;

    private static ZeroTier.Core.Node? _node;
    private static readonly SemaphoreSlim StartLock = new(1, 1);

    /// <summary>Where the node keeps its identity (one per PC; overridable for testing two nodes on one PC).</summary>
    public static string StorageDir { get; set; } = Path.Combine(ServerInstall.DataDir, "zerotier");

    public static ulong NetworkId { get; }= ZeroTier.Core.Node.zts_net_compute_adhoc_id(PortRangeStart, PortRangeEnd);
    public static ulong NodeId => _node?.Id ?? 0;
    public static bool IsReady { get; private set; }

    /// <summary>Raised for peer path changes, e.g. "direct" or "relay" (from libzt's thread).</summary>
    public static event Action<string>? PathEvent;

    public static async Task EnsureStartedAsync(IProgress<string> log, CancellationToken ct = default)
    {
        await StartLock.WaitAsync(ct);
        try
        {
            if (IsReady) return;
            await Task.Run(() => Start(log, ct), ct);
            IsReady = true;
        }
        finally
        {
            StartLock.Release();
        }
    }

    private static void Start(IProgress<string> log, CancellationToken ct)
    {
        if (_node is null)
        {
            log.Report("Starting the built-in tunnel (ZeroTier)...");
            var node = new ZeroTier.Core.Node();
            node.InitFromStorage(StorageDir);
            node.InitAllowPeerCaching(true);
            node.InitSetRandomPortRange(40000, 50000);
            node.InitSetEventHandler(OnEvent);
            node.Start();
            _node = node;
        }

        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!_node.Online)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new IOException("Could not reach the ZeroTier network. Check your internet connection.");
            ZtLockFix.Apply();
            Thread.Sleep(5);
        }

        _node.Join(NetworkId);
        // Ad-hoc networks have no routes, so the wrapper's IsNetworkTransportReady never turns true:
        // wait for our address instead.
        while (!ZtLockFix.Apply() || _node.GetNetworkAddresses(NetworkId).Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new IOException("Joined ZeroTier but got no tunnel address.");
            Thread.Sleep(5);
        }
        log.Report($"Tunnel ready. This PC's join code is {FormatCode(NodeId)}.");
    }

    private static void OnEvent(ZeroTier.Core.Event e)
    {
        // The wrapper's constants are static readonly, not const, so no switch here.
        if (e.Code == ZeroTier.Constants.EVENT_PEER_DIRECT) PathEvent?.Invoke("direct");
        else if (e.Code == ZeroTier.Constants.EVENT_PEER_RELAY) PathEvent?.Invoke("relay");
    }

    public static void Shutdown()
    {
        try { _node?.Stop(); } catch (Exception) { }
    }

    /// <summary>The 6PLANE address ad-hoc networks assign: fc + (nwid hi32 ^ lo32) + node id + ::1.</summary>
    public static IPAddress AddressOf(ulong nodeId)
    {
        var b = new byte[16];
        var x = (uint)(NetworkId >> 32) ^ (uint)NetworkId;
        b[0] = 0xfc;
        for (var i = 0; i < 4; i++) b[1 + i] = (byte)(x >> (24 - 8 * i));
        for (var i = 0; i < 5; i++) b[5 + i] = (byte)(nodeId >> (32 - 8 * i));
        b[15] = 1;
        return new IPAddress(b);
    }

    /// <summary>Node id as a join code, e.g. "8FDDB-95969".</summary>
    public static string FormatCode(ulong nodeId)
    {
        var hex = nodeId.ToString("X10");
        return $"{hex[..5]}-{hex[5..]}";
    }

    public static bool TryParseCode(string? text, out ulong nodeId)
    {
        nodeId = 0;
        var hex = new string((text ?? "").Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 10 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out nodeId)
            && nodeId != 0;
    }
}
